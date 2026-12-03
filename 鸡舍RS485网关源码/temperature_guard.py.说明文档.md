# `temperature_guard.py` 超详细零基础代码说明文档

> **原文件**：[temperature_guard.py](temperature_guard.py)（共 350 行）  
> **重要程度**：★★★★★（全项目答辩含金量最高的模块之一：本地高温风机保护状态机 + 多线程仲裁 + `epoch`/`revision` 防竞态设计）

---

## 一、一句话定位与通俗类比

**一句话定位**：`temperature_guard.py` 是独立运行在树莓派本地的**高温应急风机保护状态机与云端风机命令仲裁器**。它每 5 秒接收 Y1900B 传感器温度，一旦触发高温条件，立刻**强行接管三组风机（`fan_group_01~03` 及供电 `Y4~Y6`）拉满 100% 降温**，拦截云端一切试图调低或关闭风机的命令；等温度恢复正常并连续确认后，先把三组风机安全归 `0%` 再交还控制权，并且利用 `epoch` 版本号彻底拦截高温保护前积压的旧云端命令。

**通俗类比**：你可以把它想象成鸡舍里的**“消防自动喷淋总阀 + 交警指挥员”**：
- **平时（未接管）**：云端想开几组风机、开多大风速，交警全部放行；
- **着火/高温瞬间（触发接管）**：只要**任意 1 个测点 ≥ 65℃**，或者**至少 2 个测点 ≥ 50℃**，交警立刻吹哨接管全部三组风机，后台专人马上去把 3 组风机全推到 `100%`；此时云端再发风机指令，交警直接亮红牌拦下（`OVERRIDDEN_BY_LOCAL_SAFETY`）！
- **火扑灭后（苛刻的释放条件）**：必须**全部 3 个预期测点全都在线**（一个都不能丢！）并且**全都 ≤ 35℃**，而且**连续 2 轮**保持正常（防传感器瞬间抖动），后台专人先成功把三组风机降回 `0%` 后，交警才真正交还控制权；
- **防“迟到的旧命令”作怪（`epoch` 机制）**：交警手里有个朝代计数器 `epoch`。高温前云端发的一条“把风机设为 30%”如果正好在队列里堵车，等高温解除后才轮到它，交警一看它入队时盖的印章还是旧朝代 `epoch`（或者入队时正好在保护中），直接盖章作废（`STALE_FAN_COMMAND`），要求云端必须基于最新环境重新发指令！

---

## 二、上下游调用关系

### 2.1 谁调用了 `temperature_guard.py`？
1. **[main.py](main.py)**（L46、L408~412、L435、L488）：
   - 创建实例、挂入 `settings['temperature_guard']`、调用 `.start()` 启动 `'temperature-fan-guard'` 后台线程；
   - 每轮传感器采集回调 `on_telemetry()` 调用 `temperature_guard.process_telemetry(payload)`；
   - 退出时调用 `.stop()`。
2. **[control_dispatcher.py](control_dispatcher.py)**（L97、L201）：
   - 任何控制任务入队瞬间调用 `guard.cloud_context()` 拍下 `(epoch, active)` 快照；
   - 执行旧版 legacy 风机/风机电源命令时，调用 `guard.execute_cloud_call(command, operation, task.fan_context)` 仲裁。
3. **[control_commands_v2.py](control_commands_v2.py)**（L443、L507）：
   - 执行 V2 策略快照里的风机分支时，调用 `guard.execute_cloud_fan_plan(commands, fan_context)` 仲裁。

### 2.2 `temperature_guard.py` 调用了谁？
- `import math`（L11）：`math.isfinite()` 过滤非法 `NaN`/`inf` 温度。
- `import threading`（L13）：`Thread`、`Condition`（状态锁+休眠唤醒）、`RLock`（风机硬件操作锁）。
- `from actuators import execute_fan_plan`（L16）：后台保护线程和云端放行时，都通过它执行两阶段风机控制（构造参数 `fan_executor=execute_fan_plan` 允许测试时注入假执行器）。

---

## 三、状态机全景图与所有状态变量词典（必须吃透！）

### 3.1 高温保护状态流转图

```mermaid
stateDiagram-v2
    [*] --> NORMAL: 启动初始状态<br/>active=False, epoch=0
    NORMAL --> ACTIVE_COOLING: 任一有效测点 ≥ 65℃ (ANY_SENSOR_CRITICAL)<br/>或 ≥2个有效测点 ≥ 50℃ (TWO_SENSORS_HIGH)<br/>【active=True, epoch+1, revision+1, 调度100%】

    ACTIVE_COOLING --> ACTIVE_COOLING: 温度未达释放条件 或 有测点离线<br/>【release_count 归 0】<br/>(若 100% 执行失败，下轮遥测继续重调)

    ACTIVE_COOLING --> RELEASE_PENDING: 全部预期启用测点均在线<br/>且全部 ≤ 35℃ 连续 2 轮<br/>【release_pending=True, revision+1, 调度 0%】

    RELEASE_PENDING --> ACTIVE_COOLING: 还没成功降到0%前，温度反弹 >35℃ 或测点掉线<br/>【release_count 归 0, release_pending=False,<br/>revision+1, 重新调度 100%】

    RELEASE_PENDING --> NORMAL: 后台线程成功把3组风机下发到 0%<br/>且期间 revision 未变<br/>【active=False, epoch+1, 云端需重新下发】
```

### 3.2 类成员变量逐个揭秘（第 29~58 行）

| 变量名 | 初始值 / 类型 | 它指代谁？干什么用？ |
| :--- | :---: | :--- |
| `self._settings` | 总配置字典 | 读取 `actuators`、`runtime`、`rs485_buses`。 |
| `self._config` | `config.yaml` 的 `temperature_guard` | 当前基线：`enabled=True`、`critical_any_sensor_c=65`、`high_two_sensors_c=50`、`normal_release_c=35`、`release_confirm_samples=2`、`fan_speed_pct=100`。 |
| `self._expected_sensors` | `set`，如 `{'y1900b_01', 'y1900b_02', 'y1900b_03'}` | 所有 `enabled=True` 的传感器名集合。**释放时必须集合一模一样全在线！** |
| `self._condition` | `threading.Condition()` | **状态锁 + 条件变量**：既保护下方所有布尔/计数状态字段不被并发改乱，又让后台线程在没活干时休眠等待被 `_schedule()` 唤醒。 |
| `self._fan_lock` | `threading.RLock()` | **风机硬件操作互斥锁**：确保本地保护线程写风机与云端命令写风机绝不同时打架！**死锁预防铁律**：本类所有需要同时拿两把锁的地方，**永远严格按“先拿 `_fan_lock`，再拿 `_condition`”的顺序**！ |
| `self._pending` | `False` | 是否有待执行的保护目标（布尔标志，合并多次触发，不堆积队列）。 |
| `self._active` | `False` | **核心接管标记**：`True` 表示本地高温保护正在接管风机，拦截云端命令。 |
| `self._reason` | `None` | 触发原因：`'ANY_SENSOR_CRITICAL'`（单点危急优先）或 `'TWO_SENSORS_HIGH'`（双点高温）。 |
| `self._epoch` | `0` | **保护周期代号（给云端防呆）**：每次触发接管 `+1`（L159），每次成功释放再 `+1`（L276）。 |
| `self._revision` | `0` | **本地计划版本号（给后台线程自己防呆）**：触发时 `+1`（L160），`release_pending` 变化时 `+1`（L194）。 |
| `self._release_count` | `0` | 连续满足释放条件的轮数计数器；只要有一轮不满足立刻清零（要求**连续**而非累计）。 |
| `self._release_pending` | `False` | 是否已经连续满 2 轮正常、正在等待后台线程把风机降到 `0%`。 |
| `self._applied` | `False` | 当前 `revision` 对应的风机目标（100% 或 0%）是否已经被执行器报告成功应用。如果硬件偶发报错导致 `False`，下一轮 5 秒遥测到来时 L197 会自动再次触发重试！ |

---

## 四、逐段代码超详细拆解（从第 1 行到第 350 行）

### 第 1 段：查询接口与线程生命周期（第 65~115 行）
1. **`@property def active(self)`（L65~68）**：加 `_condition` 锁安全返回 `self._active`。
2. **`cloud_context(self)`（L73~75）**：加 `_condition` 锁原子地返回二元组 `(self._epoch, self._active)`，供 `ControlDispatcher._submit()` 在任务入队瞬间盖章。
3. **`start(self)`（L82~98）**：仅当 `self._config['enabled']` 为 `True` 才启动 `'temperature-fan-guard'` 守护线程，并打印 4 个核心阈值日志。
4. **`stop(self, timeout=10)`（L103~108）**：在 `_condition` 内置 `self._stopping = True` 并 `notify_all()` 唤醒线程，等最多 10 秒退出（**注意**：高温保护停止时**不会**主动关风机，区别于低温保护停止时会关加热器）。
5. **`_schedule(self)`（L113~115）**：内部辅助函数（调用前必须已持有 `_condition`），设 `self._pending = True` 并 `notify_all()` 叫醒 `_run()` 干活。

---

### 第 2 段：状态机大脑 `process_telemetry(self, payload)`（第 123~198 行）
- **重要设计原则**：本函数运行在 Y1900B 采集线程的回调里，**只做极快的内存逻辑计算和状态更新，绝对不直接写串口或 GPIO**！真正慢速的硬件操作全部异步交由 `_run()` 线程去干。
- **逐段执行拆解**：
  1. **开关检查（L125~126）**：没启用直接返回。
  2. **清洗有效测点温度（L128~138）**：遍历 `payload.get('sensors', [])`，只有同时满足 4 个条件才收入 `temperatures` 字典：① 名字在 `self._expected_sensors` 里；② `online` 为真；③ 不是 `bool` 且是 `int/float`；④ `math.isfinite(value)`（排掉 `NaN`/`inf`）。
  3. **计算两个触发指标（L141~149）**：
     - `critical = any(value >= 65 for value in temperatures.values())`（单点 ≥ 65℃？）；
     - `high_count = sum(value >= 50 for value in temperatures.values())`（在 Python 里 `True` 当 `1`、`False` 当 `0`，所以 `sum(...)` 直接数出有几个测点 ≥ 50℃！）。
  4. **持锁更新状态机（`with self._condition:`，L151~198）**：
     - **分支 A：当前未接管（`if not self._active:`，L153~176）**：
       - 如果既没有 `critical` 且 `high_count < 2` → 一切平安，直接 `return`；
       - 否则触发保护！设 `_active = True`、`_epoch += 1`、`_revision += 1`、记录原因（同时满足时优先记 `'ANY_SENSOR_CRITICAL'`）、清零释放计数、设 `_applied = False`、打 WARNING 告警日志、调用 `self._schedule()` 唤醒工作线程、立刻 `return`。
     - **分支 B：当前正在接管（L179~198）**：
       - 判断本轮是否完全正常（L179~186）：必须三条件全满足——① 预期测点非空；② `set(temperatures) == self._expected_sensors`（**3 个传感器一个都不能掉线！**）；③ `all(value <= 35 ...)`；
       - 更新连续计数（L188）：正常就 `+1`，不正常立刻归 `0`；
       - 计算是否达到释放意向（L190）：`release = (self._release_count >= 2)`；
       - 如果 `release` 与原先 `self._release_pending` 不一样（包括刚满 2 轮变成 `True`，或者在还没执行完 0% 时温度又反弹变回 `False`！）→ 更新 `_release_pending`、`_revision += 1`、`_applied = False`（L192~195）；
       - 如果 `not self._applied`（刚变了目标，或者上一轮硬件写失败了）→ 再次调用 `self._schedule()` 叫工作线程去执行/重试（L197~198）！

---

### 第 3 段：保护目标生成与异步工作线程 `_commands` & `_run`（第 205~283 行）
1. **`_commands(self, speed)`（L205~215）**：用列表推导式生成 `fan_group_01`、`fan_group_02`、`fan_group_03` 共 3 条标准风机命令，其中 `power_enabled: speed > 0`（100% 时开电源，0% 时断电源）。
2. **`_run(self)`（L220~283）** 无限循环：
   - **步骤 ① 休眠等唤醒（L222~229）**：在 `_condition` 下用 `wait_for(lambda: self._pending or self._stopping)` 安心睡眠；收到停止请求直接 `return`；否则把 `_pending` 消费重置为 `False`。
   - **步骤 ② 拿风机锁并读取计划快照（L232~242）**：先拿 `_fan_lock`，再拿 `_condition` 二次确认仍处于 `_active` 且未停止，拷贝一份局部变量 `revision = self._revision` 和 `release = self._release_pending`，然后**释放 `_condition` 锁**（绝不在慢速串口操作期间占着状态锁卡住传感器回调！）。根据 `release` 决定目标速度：`0` 或 `100`（`fan_speed_pct`）。
   - **步骤 ③ 调用执行器（L243~263）**：调用 `self._fan_executor(...)`（即 `actuators.execute_fan_plan`），检查三组风机是不是**全部**返回 `'result' == 'success'` 得出 `success` 布尔值；抛异常记堆栈置 `success = False`。
   - **步骤 ④ 回写状态与 `revision` 防覆写检查（L265~283）**：
     - 重新拿 `_condition` 锁；
     - **关键竞态防护（L267~269）**：如果 `revision != self._revision`（说明我刚才写 100% 的这几百毫秒里，温度状态机已经变化并推进了版本号！），不能把刚才过时的结果当成新版本已应用，直接 `self._schedule()` 重新干最新一版！
     - 否则记 `self._applied = success`；
     - **真正解除接管的唯一出口（L273~283）**：只有当 `release` 为真 **并且** `0%` 计划执行 `success` 为真时，才把 `self._active = False`、`self._epoch += 1`、清空计数与原因，打印 `TEMP_GUARD_RELEASED fan_target_pct=0 cloud_requires_new_command=True`！(**注意：就算温度降到 30℃，只要写 0% 继电器通信失败了，就不会解除接管，5 秒后自动重试！**)

---

### 第 4 段：云端风机命令仲裁（第 290~350 行）
1. **`_block_reason(self, context)`（L290~298）**：
   - 情况 1：`if self._active:` → 返回 `('OVERRIDDEN_BY_LOCAL_SAFETY', 100)`（本地高温正在接管，拒绝云端！）；
   - 情况 2：已解除保护，但如果传入了 `context = (cmd_epoch, cmd_active)` 且 `cmd_epoch != self._epoch or cmd_active` → 返回 `('STALE_FAN_COMMAND', 0)`（这条云端命令是在高温触发前或保护期间入队的旧指令，已过时作废！）；
   - 情况 3：否则返回 `(None, None)` → 允许放行！
2. **`_blocked_result(self, requested, code, effective)`（L303~312）**：构造标准失败字典，在 `extra.data` 中带上 `requested_target`、`effective_target`、`override_source: 'LOCAL_HIGH_TEMPERATURE'`。
3. **`execute_cloud_fan_plan(self, commands, context=None)`（L317~334，给 V2 用）**：
   - 在 `with self._fan_lock:` 内检查 `_block_reason(context)`：被拦截则给每组风机返回 `_blocked_result`；放行则直接调用 `self._fan_executor(...)`。
4. **`execute_cloud_call(self, command, operation, context=None)`（L339~350，给 legacy 用）**：
   - 同样在 `with self._fan_lock:` 内检查 `_block_reason(context)`：被拦截返回 `_blocked_result`；放行则调用传入的 `operation()` 闭包执行单组风机或电源继电器操作。

---

## 五、如果你想修改 `temperature_guard.py`：常见修改点

1. **想改触发/释放温度和确认轮数**：直接改 `config.yaml` 下的 `temperature_guard`，**无需改本文件**。
2. **想把 3 组风机扩展成 4 组风机（`fan_group_01~04`）**：
   - 修改 `_commands()` 第 214 行 `range(1, 4)` 为 `range(1, 5)`（或者改成动态遍历 `self._settings['actuators']` 中所有 `type == 'pwm_fan_group'` 的设备名）。
3. **想在高温释放时不再强行降到 0% 而是维持 50%**：
   - 修改 `_run()` L241 `speed = 0 if release else ...` 和 L282 日志文案（需评估现场通风安全）。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么高温保护触发条件是“单点 ≥ 65℃ 或 双点 ≥ 50℃”，而释放条件要求“全部预期测点在线且 ≤ 35℃ 连续 2 轮”？**
  - **答**：① **单点 65℃ 立即触发**是为了极端局部高温/火灾隐患零延迟响应；**双点 50℃ 触发**是防单一传感器漂移误报同时覆盖整舍普遍过热；② **释放要求全部预期测点在线**是防“热区传感器烧坏掉线、剩下冷区正常”导致的误释放；③ **35℃ 回差 + 连续 2 轮确认**防止温度在临界线上下抖动造成风机频繁启停；④ **必须先成功下发 0% 才解除接管**，保证不会在硬件通信失败时错误交还控制权。
- **Q2：代码中同时存在 `_fan_lock` 和 `_condition` 两把锁，会不会死锁？**
  - **答**：不会。整个类严格遵守单一的加锁顺序：**只要同时需要两把锁，永远是先获取外层 `_fan_lock`，再获取内层 `_condition`**（见 `_run` L232~233、`execute_cloud_fan_plan` L319→320→291、`execute_cloud_call` L342→343→291），绝对没有反过来在 `_condition` 内部去拿 `_fan_lock` 的情况，从根本上消除了循环等待死锁。
- **Q3：请解释 `epoch` 和 `revision` 两个计数器分别解决什么问题？**
  - **答**：`epoch` 面向**云端排队命令**：触发和释放时都会递增，防止高温保护解除后，队列里积压的高温前旧风速指令突然生效覆盖掉 0% 状态；`revision` 面向**本地保护工作线程自身**：当工作线程正在慢速写硬件（如 100%）的途中，状态机已切到新意向（如准备释放 0%），写完回来看见 `revision` 变了就不会用旧成功标志覆盖新状态，而是立即重调最新计划。
