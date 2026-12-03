# `cold_heater_guard.py` 超详细零基础代码说明文档

> **原文件**：[cold_heater_guard.py](cold_heater_guard.py)（共 380 行）  
> **重要程度**：★★★★★（全项目另一大核心本地安全保护状态机：独立管 `heater_01` 即继电器 `Y1`，带温度回差、最长通电限时与全传感器失联锁存防干烧）

---

## 一、一句话定位与通俗类比

**一句话定位**：`cold_heater_guard.py` 是独立于高温风机保护的**本地低温加热保护状态机与云端加热仲裁器**。它专门接管 `heater_01`（映射继电器 `Y1`）：过冷时自动开加热防鸡群受冻；回温后自动关加热；并且内置两道极其关键的防过热/防干烧“熔断锁存”机制——**所有传感器失联满 5 秒**或**单次连续通电满 300 秒**，都会立刻强制关闭并**锁存（`_latched=True`）禁止重新开启**，直到温度恢复正常并连续确认 3 轮后才解除锁存！

**通俗类比**：把它想象成**带“干烧断电保护器”的智能暖风机管家**：
- **防冻自动开**：任意 1 个在线传感器 ≤ 13℃ **连续 2 轮** → 自动合闸开 `heater_01`；期间云端如果发来“关加热”，管家直接拦下（`OVERRIDDEN_BY_LOCAL_COLD`）：“现在太冷了，不许关！”；云端如果发来“开加热”，管家微笑回复成功：“已经在开了！”。
- **正常回温自动关**：当前所有在线传感器 ≥ 15℃ **连续 3 轮** → 自动断开 `heater_01`，恢复正常由云端控制。
- **两道安全熔断锁存（`latched = True`）**：
  1. **瞎了眼不许硬烧（`SENSOR_LOST`）**：加热过程中，如果所有温湿度传感器全掉线满 `5 秒`，管家不知道鸡舍现在热成什么样了，立刻断电并上安全锁！
  2. **烧太久必须休息（`MAX_ON`）**：如果连着开了 `300 秒`（5 分钟）还没升温到 15℃（可能是加热设备故障或窗户大开），管家立刻强制断电并上安全锁，防止温度依然 ≤ 13℃ 时马上又反复通电！
  - **上锁期间**：哪怕温度还是 10℃，也坚决禁止本地重新触发、也坚决拒绝云端发 `ON`；直到传感器恢复且全部有效测点 ≥ 15℃ **连续 3 轮**才自动开锁（`COLD_GUARD_LATCH_CLEARED`）。

---

## 二、上下游调用关系

### 2.1 谁调用了 `cold_heater_guard.py`？
1. **[main.py](main.py)**（L48、L414~418、L437、L490）：
   - 创建实例、挂入 `settings['cold_guard']`、调用 `.start()` 启动 `'cold-heater-guard'` 后台线程；
   - 每轮遥测回调 `on_telemetry()` 调用 `cold_guard.process_telemetry(payload)`；
   - 主程序退出时调用 `cold_guard.stop()`（**注意**：`stop()` 会额外主动下发一次 `heater_01 OFF`！）。
2. **[control_commands_v2.py](control_commands_v2.py)**（L415、L468）：
   - V2 策略快照里的 `heating → heater_01` 强制调用 `settings['cold_guard'].execute_cloud_heater(item['command'])`。
3. **[control_dispatcher.py](control_dispatcher.py)**（L198~199）：
   - 旧版 legacy 协议里的 `heater_01` 强制调用 `cold_guard.execute_cloud_heater(command, operation)`。

### 2.2 `cold_heater_guard.py` 调用了谁？
- `import math`（L13）：`math.isfinite()` 过滤非法温度。
- `import threading`（L14）：`Thread`、`Condition`、`RLock`。
- `import time`（L15）：默认单调时钟 `time.monotonic`（用于算 5 秒失联和 300 秒最长通电）。
- `from actuators import execute`（L17）：本地保护线程和 V2 放行时，构造 `heater_01` 的 `on/off` 命令走统一执行器（构造参数 `executor=None` 和 `clock=time.monotonic` 允许测试注入替身）。

---

## 三、状态机全景图与所有状态变量词典

### 3.1 低温保护三态流转图（`IDLE` / `ACTIVE` / `LATCHED`）

```mermaid
stateDiagram-v2
    [*] --> IDLE: 初始状态<br/>active=False, latched=False

    IDLE --> ACTIVE: 任一有效测点 ≤ 13℃ 连续 2 轮<br/>【active=True, on_since=now,<br/>revision+1, 调度 ON】

    ACTIVE --> LATCHED_OFF: ① 全部有效测点丢失 ≥ 5秒 (SENSOR_LOST)<br/>或 ② 持续 active ≥ 300秒 (MAX_ON)<br/>【active=False, latched=True,<br/>revision+1, 调度 OFF】

    ACTIVE --> IDLE: 当前所有有效测点 ≥ 15℃ 连续 3 轮<br/>【active=False, latched=False,<br/>revision+1, 调度 OFF】

    LATCHED_OFF --> IDLE: 有有效测点 且全部 ≥ 15℃ 连续 3 轮<br/>【latched=False, 清除锁存<br/>(不发ON，等后续轮次正常评估)】
```

### 3.2 类成员变量全解（第 29~56 行）

| 变量名 | 初始值 / 类型 | 它指代谁？干什么用？ |
| :--- | :---: | :--- |
| `self._config` | `config.yaml` 的 `cold_guard` | 当前基线：`enabled=True`、`trigger_c=13`、`release_c=15`、`trigger_confirm_samples=2`、`release_confirm_samples=3`、`max_on_seconds=300`、`sensor_loss_grace_s=5`。 |
| `self._expected_sensors` | `set`，如 `{'y1900b_01', 'y1900b_02', 'y1900b_03'}` | 允许参与判断的已启用传感器名集合。 |
| `self._condition` | `threading.Condition()` | 状态锁 + 条件变量（唤醒 `_run` 线程）。 |
| `self._heater_lock` | `threading.RLock()` | 加热器 `heater_01` 操作锁（同样严守 **先 `_heater_lock` 后 `_condition`** 防死锁顺序）。 |
| `self._active` | `False` | `True` 表示低温保护正在接管并请求开加热器。 |
| `self._latched` | `False` | `True` 表示因 `SENSOR_LOST` 或 `MAX_ON` 熔断锁存，强制维持 OFF 且禁止再次开启。 |
| `self._reason` | `None` | 当前状态原因：`'ANY_SENSOR_LOW'`、`'SENSOR_LOST'` 或 `'MAX_ON'`。 |
| `self._applied` | `True`（初始为真） | 最近一次目标是否已被执行器报告成功；如果写继电器失败变成 `False`，下轮遥测到 L139 会自动重新 `_schedule()` 重试！ |
| `self._revision` | `0` | 状态版本号，防止后台线程慢速写继电器期间状态已变，用旧结果覆写新状态。 |
| `self._trigger_count` | `0` | 连续低温轮数计数（满 `2` 轮触发，中断归零）。 |
| `self._release_count` | `0` | 连续高温/回温释放轮数计数（满 `3` 轮释放或解琐，中断归零）。 |
| `self._no_sensor_since` | `None` | `active` 期间**首次出现全部有效传感器都丢失**的单调时间戳；只要有任意传感器回来立刻清回 `None`。 |
| `self._on_since` | `None` | 进入 `active` 状态的单调时间戳（软件状态切换时间，非继电器触点物理通电反馈）。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 380 行）

### 第 1 段：线程管理与停机主动断电（第 62~109 行）
1. **`@property def active(self)`（L62~65）**：线程安全读取 `self._active`。
2. **`start(self)`（L70~86）**：配置 `enabled=True` 时启动 `'cold-heater-guard'` 守护线程，打印 6 个保护参数。
3. **`stop(self, timeout=10)`（L91~102）**：
   - 先设置 `_stopping=True`、唤醒并等待工作线程退出（最多 10 秒）；
   - **安全亮点（L97~102）**：如果 `cold_guard` 是启用状态，**退出网关前额外主动调用一次 `self._execute(False)` 请求把 `heater_01`（Y1）写为 `OFF`**，防止网关关机时加热器还一直通着电无人监管！

---

### 第 2 段：有效测点清洗与核心状态机 `process_telemetry(self, payload)`（第 116~256 行）
1. **`_temperatures(self, payload)`（L116~127）**：与高温保护相同，只提取在 `_expected_sensors` 中、在线、非 `bool` 且有限的数字温度。
2. **`process_telemetry(self, payload)`（L132~256）**：
   - 获取当前单调时钟 `now = self._clock()`，进入 `with self._condition:`：
   - **第 0 步：失败自动重调（L139~140）**：只要 `not self._applied`，顺手调一次 `self._schedule()` 让后台线程重试未成功的继电器写操作。
   - **分支 1：当前正在接管 `if self._active:`（L143~210）—— 按严格优先级依次检查 3 件事**：
     - **① 最高优先：全传感器失联检查（L145~166）**：
       - 如果 `not temperatures`（所有测点全离线或无有效数）：首次发生记 `self._no_sensor_since = now`；后续轮次若 `now - self._no_sensor_since >= 5` 秒 → 解除 `_active=False`、**锁存 `_latched=True`**、记 `_reason='SENSOR_LOST'`、清计数、`_applied=False`、`_revision+=1`、打警告并 `_schedule()` 下发 OFF！然后直接 `return`（注意：无传感器数据时不走下面的 `max_on`）。
     - **② 次优先：最长通电时间检查（L168~187）**：
       - 只要有有效测点，先清掉 `self._no_sensor_since = None`；
       - 如果 `now - self._on_since >= 300` 秒 → 解除 `_active=False`、**锁存 `_latched=True`**、记 `_reason='MAX_ON'`、清计数、`_applied=False`、`_revision+=1`、打警告并 `_schedule()` 下发 OFF，然后 `return`！
       - *(细节提醒：300 秒是由每 5 秒一轮的遥测回调来检查的，不是精确到毫秒的硬件倒计时器。)*
     - **③ 正常回温释放检查（L190~210）**：
       - 如果**当前所有有效测点**都 `>= 15℃` → `_release_count += 1`；一旦满 `3` 轮 → 解除 `_active=False`、`_latched=False`、清原因和计数、`_applied=False`、`_revision+=1`、打 `COLD_GUARD_RELEASED` 并 `_schedule()` 下发 OFF！
       - 否则把 `_release_count` 归 `0` 并 `return`。
   - **分支 2：当前处于锁存期 `if self._latched:`（L213~230）**：
     - 锁存期内绝对不评估低温触发！
     - 只有当存在有效测点**且**全部 `>= 15℃` 时累计 `_release_count`，连续满 `3` 轮后清除锁存（`_latched = False`、`COLD_GUARD_LATCH_CLEARED`），再等后续轮次按正常逻辑评估；中间任何一轮低于 15℃ 或失联则 `_release_count` 归零。
   - **分支 3：正常空闲态（既不 `active` 也不 `latched`，L232~256）**：
     - 如果存在有效测点**且**任一测点 `<= 13℃` → `_trigger_count += 1`（不要求两轮必须是同一个测点）；
     - 连续满 `2` 轮 → 触发接管：`_active=True`、`_latched=False`、`_reason='ANY_SENSOR_LOW'`、`_on_since=now`、清零计数、`_applied=False`、`_revision+=1`、打 `COLD_GUARD_TRIGGER` 并 `_schedule()` 唤醒工作线程发 ON！
     - 否则 `_trigger_count` 归 `0`。

---

### 第 3 段：后台执行线程 `_run` 与命令封装 `_execute`（第 263~321 行）
1. **`_run(self)`（L263~296）**：
   - 休眠等待 `_pending or _stopping` → 在 `with self._heater_lock:` 内再拿 `_condition` 读取最新意图：
     ```python
     desired_on = self._active and not self._latched
     ```
     （一句话概括全部安全逻辑：**只有处于保护接管且未被锁存时才发 ON，其余一切情况发 OFF！**）；
   - 释放 `_condition` 锁后调用 `self._execute(desired_on)` 写继电器，记 `COLD_GUARD_HEATER_APPLY` 日志；
   - 写完重新拿 `_condition` 锁核对 `revision`：如果写串口期间状态机版本号变了，立刻重调最新目标；否则记 `self._applied = success`。
2. **`_execute(self, on)`（L303~321）**：
   - 拼装固定目标 `device='heater_01'`、`action='on'/'off'`、`value=1/0` 的命令字典；有测试注入 `self._executor` 就调替身，正常情况调 `actuators.execute(...)`。

---

### 第 4 段：云端加热命令仲裁 `execute_cloud_heater`（第 328~380 行）
这是保护规则与云端策略和平共处的精妙之处！请看 3 种状态下的完整仲裁矩阵：

| 当前本地保护状态 | 云端发来 `heating: ON` | 云端发来 `heating: OFF` |
| :--- | :--- | :--- |
| **`_active == True`**（低温保护接管加热中） | 返回 **`success`**（`_success_override('ON', 'ON')`）：告诉云端“本地保护已经帮你维持 ON 了”，无需重复写串口 | 返回 **`failed`**（`OVERRIDDEN_BY_LOCAL_COLD`, `requested='OFF', effective='ON'`）：拒绝云端关加热！ |
| **`_latched == True`**（传感器失联/超 300s 锁存中） | 返回 **`failed`**（`OVERRIDDEN_BY_LOCAL_COLD`, `requested='ON', effective='OFF'`）：拒绝云端强行再开加热！ | 返回 **`success`**（`_success_override('OFF', 'OFF')`）：与本地锁存 OFF 目标一致，返回成功！ |
| **正常空闲态**（既不 `active` 也不 `latched`） | **放行！** legacy 调用 `operation()`，V2 调用 `self._execute(True)`，并更新 `self._applied` | **放行！** legacy 调用 `operation()`，V2 调用 `self._execute(False)`，并更新 `self._applied` |

---

## 五、答辩必考对比：`TemperatureFanGuard` vs `ColdHeaterGuard`

老师特别爱把这两个文件放一起对比提问，直接背下这张对比表！

| 对比维度 | 高温风机保护（`temperature_guard.py`） | 低温加热保护（`cold_heater_guard.py`） |
| :--- | :--- | :--- |
| **管辖设备** | `fan_group_01~03` 及供电 `Y4~Y6` | 仅 `heater_01`（映射 `Y1`） |
| **触发条件（当前基线）** | 任一有效测点 ≥ 65℃ **或** ≥2 个有效测点 ≥ 50℃（**1 轮立即触发**） | 任一有效测点 ≤ 13℃ **连续 2 轮** |
| **释放条件（关键差异！）** | 必须**全部预期启用测点都在线**且全 ≤ 35℃ 连续 2 轮，**且成功降到 0% 后才解除** | **当前所有有效测点**全 ≥ 15℃ 连续 3 轮（不强制要求缺席传感器全部在线） |
| **超时与失联熔断锁存** | 无锁存（测点掉线时直接阻止释放，维持满速降温保鸡命！） | **有双锁存**：全测点丢失 ≥ 5s（`SENSOR_LOST`）或持续开 ≥ 300s（`MAX_ON`）立刻强关并锁存 |
| **防排队旧指令机制** | 有 `epoch` 周期上下文拦截（`STALE_FAN_COMMAND`） | 无 `epoch`，直接按实时 `_active`/`_latched` 仲裁 |
| **程序退出 `stop()` 动作** | 仅停线程，不额外发关风机指令 | 停线程后**主动发一次 `heater_01 OFF`** |
| **为什么这样设计差异？** | 高温对肉鸡最致命（短时间热应激死亡），所以故障/掉线时倾向**保守保持满速通风** | 加热器无人监控盲烧有火灾/过热风险，所以掉线或超时倾向**故障安全断电锁存（Fail-Safe OFF）** |
