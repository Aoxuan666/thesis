# `control_dispatcher.py` 超详细零基础代码说明文档

> **原文件**：[control_dispatcher.py](control_dispatcher.py)（共 287 行）  
> **重要程度**：★★★★★（全系统下行控制的总派单中心与线程隔离层）

---

## 一、一句话定位与通俗类比

**一句话定位**：`control_dispatcher.py` 是网关下行控制指令的**单队列串行派单中心**，负责把 MQTT 收到的一条条云端控制命令排好队，交给一条专门的后台工作线程按先来后到顺序执行、处理排队过期和运行异常，并把执行结果回传给云端。

**通俗类比**：想象一家餐厅的**前台点餐与后厨叫号机**：
- **前台收银员（MQTT 网络线程 `main.on_message`）** 接到顾客订单后，绝不能自己跑进后厨炒菜（炒一道伺服电机“大菜”可能要花 10 秒钟，前台就没法接新订单甚至心跳断线了！）。
- 收银员只需要把订单塞进 **叫号队列（`self._queue`）** 就立刻回去继续接单；
- 后厨有一名 **专职大厨（`control-command-worker` 线程）**，每次从队列里按顺序拿出一张单子做完、把“出餐结果”回传给云端（`_publish`），再拿下一张单子。
- **额外安全机制**：收银员把单子放进队列的那一瞬间，会顺手盖一个“**入队时高温保护有没有生效**”的时间章（`fan_context = guard.cloud_context()`），防止高温保护结束后，排队积压的旧风速单子莫名其妙生效！

---

## 二、上下游调用关系

### 2.1 谁调用了 `control_dispatcher.py`？
- **[main.py](main.py)**（L34、L206、L216、L420、L422、L486）：
  - L420：`dispatcher = ControlDispatcher(settings, logger)`（创建调度器）；
  - L422：`dispatcher.start()`（启动唯一后台线程 `control-command-worker`）；
  - L206：`dispatcher.submit_v2(client, raw_payload, message_id)`（收到合法 V2 消息后入队）；
  - L216：`dispatcher.submit_legacy(client, command)`（收到合法 legacy 消息后入队）；
  - L486：`dispatcher.stop()`（程序退出时优雅停线程）。

### 2.2 `control_dispatcher.py` 调用了谁？（对应代码第 10~18 行）

| 导入来源 | 导入的对象 | 在本文件里的作用 |
| :--- | :--- | :--- |
| `queue`（标准库） | `queue.Queue()` | 线程安全的先进先出（FIFO）队列，用于 MQTT 线程与控制工作线程之间安全传单。 |
| `threading`（标准库） | `threading.Event`、`threading.Thread` | 停止事件信号、后台工作线程。 |
| `time`（标准库） | `time.monotonic()` | 单调递增计时器，精确统计单条控制命令的执行耗时（`elapsed_ms`），不受系统校时影响。 |
| `dataclasses`（标准库） | `@dataclass` | 装饰器：帮 `_ControlTask` 自动生成 `__init__` 等样板代码，方便打包任务字段。 |
| [actuators.py](actuators.py) | `execute` | 执行 legacy 旧协议单设备命令。 |
| [control_commands_v2.py](control_commands_v2.py) | `PROTOCOL`、`execute_v2_snapshot` | 执行 V2 策略快照任务，并复用协议名 `'control.commands.v2'` 组装失败回执。 |
| [mqtt_client.py](mqtt_client.py) | `publish_status` | 把每条任务最终的执行回执发往 `poultry/status/relay`。 |
| [protocol.py](protocol.py) | `ProtocolError`、`build_status` | 捕获协议/过期错误，以及为 legacy 任务封装标准回执字典。 |
| *(经 `self._settings` 动态获取)* | `temperature_guard`、`cold_guard` | 入队时调用 `temperature_guard.cloud_context()`；legacy 任务执行风机/加热器时，调用它们的仲裁入口 `execute_cloud_call()` / `execute_cloud_heater()`。 |

### 2.3 任务流转图

```mermaid
flowchart LR
    M["main.py on_message<br/>(MQTT网络线程)"] -->|"submit_v2 / submit_legacy<br/>顺手记录 fan_context"| Q["self._queue (FIFO队列)"]
    Q -->|"get() 阻塞取出"| W["control-command-worker<br/>(唯一后台工作线程 _run)"]
    W -->|"kind=='v2'"| V2["_execute_v2()<br/>→ execute_v2_snapshot()<br/>(二次查过期 + 两分支并行)"]
    W -->|"kind=='legacy'"| LG["_execute_legacy()<br/>→ 保护仲裁 → actuators.execute()"]
    V2 --> P["_publish() → publish_status()<br/>发往 poultry/status/relay"]
    LG --> P
```

---

## 三、类属性与数据结构词典（每个变量指代谁？）

### 3.1 任务数据包 `class _ControlTask`（第 26~34 行）

| 字段名 | 类型 | 含义与来源 |
| :--- | :--- | :--- |
| `kind` | `str` | `'v2'` 或 `'legacy'`，标识这条任务走哪套协议路径。 |
| `client` | Paho `Client` 对象 | 收到该消息时的 MQTT 客户端引用，干完活靠它发回执。 |
| `message_id` | `str` | V2 的 `messageId`，或 legacy 的 `msg_id`（缺失时用占位符 `'legacy-no-message-id'`），用于日志追踪和回执关联。 |
| `raw_payload` | `bytes`（默认 `None`） | **仅 V2 使用**：保留原始字节串，出队执行时再重新解析和检查是否排队过期。 |
| `command` | `dict`（默认 `None`） | **仅 legacy 使用**：`main.py` 已解析好的旧版命令字典。 |
| `fan_context` | `(epoch, active)` 元组或 `None` | **核心防呆字段！** 在 `_submit()` 入队瞬间从 `temperature_guard.cloud_context()` 拍下的快照，供执行风机时判断自己是不是“高温保护前的过期旧命令”。 |

### 3.2 `ControlDispatcher` 内部成员变量（第 45~52 行）

| 属性名 | 指代谁 / 类型 | 作用 |
| :--- | :--- | :--- |
| `self._settings` | 总配置字典（含 `config`、`actuators`、`servos`、`temperature_guard`、`cold_guard`） | 传给执行器与保护仲裁器。 |
| `self._logger` | 共享日志对象 | 记录 `CONTROL_QUEUED`、`CONTROL_START`、`CONTROL_DONE`、`CONTROL_EXPIRED` 等生命周期日志。 |
| `self._queue` | `queue.Queue()`（无容量上限） | 线程安全任务队列，按先进先出顺序排队。 |
| `self._stop_sentinel` | `object()`（独一无二的空对象） | **停止哨兵**！停止时往队列塞这个特殊对象，工作线程用 `if task is self._stop_sentinel:` 认出它就知道该下班了（绝不会和正常任务搞混）。 |
| `self._stopping` | `threading.Event()` | 停止标志位，`stop()` 时置位，拒绝新任务入队并通知循环退出。 |
| `self._thread` | `threading.Thread` | 后台唯一工作线程，名字 `'control-command-worker'`，`daemon=True`。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 287 行）

### 第 1 段：初始化、启动与任务入队（第 41~101 行）

1. **`__init__(self, settings, logger)`（L45~52）**：建队列、建哨兵、建停止事件，**此时尚未启动线程**。
2. **`start(self)`（L57~65）**：如果线程已存活就不重复创建；否则创建并启动名为 `'control-command-worker'` 的守护线程（入口函数 `self._run`）。
3. **`submit_v2(self, client, raw_payload, message_id)`（L70~76）**：把 V2 原始负载封装成 `_ControlTask(kind='v2', ...)`，交给 `_submit()`。
4. **`submit_legacy(self, client, command)`（L81~87）**：把已解析的 legacy 命令字典封装成 `_ControlTask(kind='legacy', ...)`（无 `msg_id` 时给默认 `'legacy-no-message-id'`），交给 `_submit()`。
5. **`_submit(self, task)`（L92~100）**：
   - **存活检查（L93~94）**：如果调度器还没 `start()` 或正在停止，抛 `RuntimeError('ControlDispatcher尚未启动')`；
   - **拍下高温保护快照（L95~97）**：如果 `settings` 里有 `temperature_guard`，立刻把 `guard.cloud_context()`（即当时的 `(epoch, active)`）存进 `task.fan_context`；
   - **入队并打日志（L99~100）**：`self._queue.put(task)`，打印 `CONTROL_QUEUED messageId=...`。

---

### 第 2 段：停止线程与状态发布工具（第 107~146 行）

1. **`stop(self, timeout=120)`（L107~117）**：
   - 若线程没启动或已死直接返回 `True`；
   - 设置停止事件 `self._stopping.set()`，并往队列放停止哨兵 `self._queue.put(self._stop_sentinel)`（把可能卡在 `queue.get()` 睡觉的线程叫醒）；
   - `self._thread.join(timeout=120)` 最多等 120 秒（因为如果当前正好在跑一个耗时的伺服运动，要等它做完）；超时还活着就打警告并返回 `False`。
   - **注意**：工作线程在完成当前手头任务后看到 `self._stopping.is_set()` 就会直接退出（L286），**不会**把队列里积压的剩下任务全跑完。
2. **`_publish(self, client, status)`（L122~131）**：
   - 调用 `mqtt_client.publish_status()` 把结果发到 `config['mqtt']['status_topic']`（`poultry/status/relay`）；
   - 包了 `try/except`，哪怕 MQTT 发回执失败也只打异常日志，**绝不让后台控制线程崩溃**。
3. **`_expired_status(self, task, exc)`（L136~146）**：
   - 构造 V2 协议格式的失败回执字典（`protocol='control.commands.v2'`、`messageType='strategy_snapshot_result'`、`success=False`、`errorCode=exc.error_code`、`errorMessage=exc.message`、`results=[]`）。不仅给过期错误用，L245 也复用来构造其他 V2 协议错误回执。

---

### 第 3 段：V2 任务执行 `_execute_v2(self, task)`（第 153~167 行）
- **干什么**：调用 `control_commands_v2.execute_v2_snapshot(task.raw_payload, self._settings, self._logger, fan_context=task.fan_context)`。
- **为什么入队前 `main.py` 查过一次过期，这里还要再查一次？**
  - 假设前面一条伺服运动任务卡了 25 秒，这条任务在队列里干等了 25 秒，轮到它执行时已经超过云端规定的 `timing.expiresAt` 了！
  - `execute_v2_snapshot` 会再次解析并检查有效期，如果过期就抛 `ProtocolError('COMMAND_EXPIRED', ...)`；本函数 L160~166 捕获后打专门的警告日志 `CONTROL_EXPIRED messageId=... while_waiting=True` 并直接返回失败回执，**坚决不执行过期的旧策略**！如果是其他协议错误则 `raise` 交给外层 `_run()` 统一处理。

---

### 第 4 段：旧版 legacy 任务执行与本地保护仲裁 `_execute_legacy(self, task)`（第 174~212 行）
这是保护机制无缝覆盖旧版协议的关键段！逐行拆解：
1. **定义延迟执行闭包 `operation()`（L180~185）**：
   - **零基础解释**：这里 `def operation():` 只是“把真正调用 `actuators.execute(...)` 的动作先包成一个锦囊”，**此时还没有立刻执行它**！为什么要包起来？因为接下来要先把锦囊交给高温/低温保护仲裁员，只有仲裁员点头放行后，才会拆开锦囊调用 `operation()` 去动硬件！
2. **动态找出所有受高温保护管辖的“风机家族设备名”（L187~194）**：
   - 第 1 步（L187~190）：找出所有 `type == 'pwm_fan_group'` 的设备名 → `{'fan_group_01', 'fan_group_02', 'fan_group_03'}`；
   - 第 2 步（L191~194）：把它们各自的 `power_device` 也加进来 → 再加上 `{'fan_group_01_power', 'fan_group_02_power', 'fan_group_03_power'}`！
   - **精妙之处**：防止有人通过旧协议直接给继电器点位 `fan_group_01_power` 发 `off` 来“偷袭”绕过高温风机保护！
3. **三路仲裁分流（L195~203）**：
   - 若设备是 `'heater_01'` 且存在 `cold_guard` → 交给 `cold_guard.execute_cloud_heater(command, operation)` 仲裁；
   - 否则若设备属于上面的 `fan_names` 且存在 `temperature_guard` → 交给 `guard.execute_cloud_call(command, operation, task.fan_context)` 仲裁；
   - 否则（如湿帘 `wetpad_01`、灯带 `light_01`、挡板 `baffle_01`、小窗 `window_01`）→ 直接拆锦囊 `result = operation()` 执行！
4. **组装旧版回执返回（L205~212）**：调用 `protocol.build_status(...)` 打包成回执字典返回给 `_run()`。

---

### 第 5 段：工作线程主循环 `_execute_task` 与 `_run`（第 219~287 行）
- `_execute_task(self, task)`（L219~222）：非常简单，看 `task.kind == 'v2'` 走 `_execute_v2`，否则走 `_execute_legacy`。
- `_run(self)`（L227~287）无限循环：
  1. `task = self._queue.get()`（L230）：没任务时安心阻塞休眠（0% CPU 占用），有任务或哨兵到达立刻醒来；
  2. `if task is self._stop_sentinel: return`（L232~233）：收到停止哨兵直接下班；
  3. 记录开始时间 `started = time.monotonic()`，打印 `CONTROL_START`（L235~236）；
  4. 调用 `status = self._execute_task(task)`（L238），并且包了两层异常兜底：
     - `except ProtocolError as exc`（L240~251）：按 `v2` 或 `legacy` 生成对应格式的协议错误回执；
     - `except Exception as exc`（L253~275）：把驱动报错或未知代码异常记录完整堆栈，并统一封装成 `INTERNAL_ERROR` 回执（保证单条命令崩了不会把整个控制线程弄死！）；
  5. `self._publish(task.client, status)`（L277）：把结果发回 MQTT；
  6. 计算并打印执行耗时 `elapsed_ms`（L278~282，注意只算实际执行时间，不含排队等待时间）；
  7. `finally: self._queue.task_done()`（L283~285）：标准 `Queue` 配对操作，标记这一单已处理完；
  8. `if self._stopping.is_set(): return`（L286~287）：若刚才干活期间主程序叫停了，做完手头这一单后立刻退出循环。

---

## 五、如果你想修改 `control_dispatcher.py`：常见修改点

1. **想限制队列最大长度（防止极端情况下消息暴增积压太多）**：
   - 把 L48 `queue.Queue()` 改为 `queue.Queue(maxsize=100)`，并在 `_submit()` 处理队列满异常 `queue.Full`。
2. **想缩短程序关闭时的最大等待时间**：
   - 修改 L107 `stop(self, timeout=120)` 的默认 `timeout`（注意与 `deploy/poultry-rs485-gateway.service` 中的 `TimeoutStopSec=20` 配合理解）。

---

## 六、答辩高频提问与标准回答

- **Q1：既然外层 `ControlDispatcher` 是单队列串行执行，为什么论文/架构里又说支持并行执行？**
  - **答**：这是**两级并发模型**：
    - **任务级（跨消息）串行**：`ControlDispatcher` 用单队列保证先到达的控制策略完全执行完，再执行下一条策略，避免两条云端指令打架乱序；
    - **分支级（单消息内部）并行**：在 `control_commands_v2.py` 执行一条 V2 策略快照内部时，会开 2 个工作线程把“普通执行器分支（风机/继电器）”和“DS2 伺服分支（挡板/小窗）”并行跑起来，因为它们用不同的 USB 串口和 GPIO，互不冲突，可以显著缩短整条快照的响应耗时。
- **Q2：为什么要把 `fan_group_01_power ~ 03_power` 也放进 `_execute_legacy` 的 `fan_names` 集合里？**
  - **答**：防止安全漏洞！如果只拦截 `fan_group_01~03`，那么在高温保护期间，云端旧协议若直接向 `fan_group_01_power` 发 `off` 命令，就会直接把风机供电继电器拉闸断电，从而绕过高温保护。把它一并纳入 `fan_names` 仲裁后，彻底堵死了这条绕行通道。
