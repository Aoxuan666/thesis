# `control_commands_v2.py` 超详细零基础代码说明文档

> **原文件**：[control_commands_v2.py](control_commands_v2.py)（共 547 行）  
> **重要程度**：★★★★★（云端决策模型到鸡舍现场设备的“总翻译官”与并行执行编排器）

---

## 一、一句话定位与通俗类比

**一句话定位**：`control_commands_v2.py` 是新版云端策略快照协议（`control.commands.v2`）的**完整解析、翻译、校验、两分支并行执行与结果汇总模块**。

**通俗类比**：云端 AI/决策模型就像一位**“只懂农业术语、不懂鸡舍电线编号”的总设计师**。
- 总设计师一次发来一张整舍“施工蓝图（`strategy_snapshot`）”，上面写的是模型术语：“大风机（`fans.large`）开 6 台、加热（`heating`）关、山墙水泵（`waterPumps.gable`）开、侧墙水泵（`waterPumps.side`）关、照明（`light`）开、山墙卷帘进风口（`inlets.gableCurtain`）开、小窗（`inlets.smallWindows`）关”。
- **`control_commands_v2.py` 就是工地翻译官兼施工队长**：
  1. **核查蓝图日期与真伪**：检查协议名、消息号、`expiresAt` 过期没有；
  2. **把“农业模型术语”翻译成“现场内部逻辑设备名”**（例如 6 台大风机 → 开启 `fan_group_01` 和 `fan_group_02` 两组、`fan_group_03` 关；两个水泵只要有一个开 → 合并控制继电器 `wetpad_01` 开；进风口 ON/OFF → 伺服转到 `90°/0°`）；
  3. **派两队人马并行施工**：A 队负责风机和继电器（且必须过高温/低温保护仲裁），B 队负责 DS2 伺服（挡板、小窗依次动作）；
  4. **汇总验工报告**：把每个设备的成败、被本地保护覆盖的细节、伺服最终实测位置整理成标准 JSON（`strategy_snapshot_result`）交回给调度器上报云端。

---

## 二、上下游调用关系

### 2.1 谁调用了 `control_commands_v2.py`？
1. **[main.py](main.py)**（L32、L155、L197）：
   - `is_v2_message(raw_payload)`：区分收到的是 V2 还是 legacy；
   - `parse_v2_snapshot(raw_payload, settings)`：入队前预校验封套与有效期。
2. **[control_dispatcher.py](control_dispatcher.py)**（L16、L155）：
   - `PROTOCOL`：借用常量 `'control.commands.v2'`；
   - `execute_v2_snapshot(task.raw_payload, ...)`：后台工作线程取出任务后正式执行整条策略快照。

### 2.2 `control_commands_v2.py` 调用了谁？
- **标准库**：`json`、`time`、`concurrent.futures.ThreadPoolExecutor`（2 线程并行池）、`datetime/timezone`（解析 ISO 8601 过期时间）。
- **[actuators.py](actuators.py)**（L15）：`execute()`（执行普通设备和 DS2）、`execute_fan_plan()`（当没有高温保护对象时直接批量执行风机）。
- **[protocol.py](protocol.py)**（L16）：`ProtocolError`（统一抛协议和过期异常）。
- **经 `settings` 调用的两个保护对象**：
  - `settings['temperature_guard'].cloud_context()` / `.execute_cloud_fan_plan(commands, fan_context)`；
  - `settings['cold_guard'].execute_cloud_heater(command)`。

---

## 三、核心对照词典：云端模型设备名 ↔ 现场内部逻辑设备名

**答辩必考核心表！** `parse_v2_snapshot()` 的核心翻译规则全在这张表里：

| 云端 V2 模型设备名 | 翻译成的内部逻辑设备名 | 对应物理硬件 | 翻译与合并规则（源码行号） |
| :--- | :--- | :--- | :--- |
| `fans.large` | `fan_group_01`<br>`fan_group_02`<br>`fan_group_03` | GPIO 18/13/12 PWM + 继电器 Y4/Y5/Y6 | **L172~240**：<br>① `state=='OFF'` 绝对优先，忽略一切旧数量/组数/速度，直接 3 组全 `0%`、全断电；<br>② `state=='ON'` 时：优先读显式整数 `groups`（0~3）；否则依次找 `targetCount`/`requestedCount`/`count` 按规则折算组数：**`<=0`→0 组、`1~4`→1 组、`5~8`→2 组、`>8`→3 组**；<br>③ 速度 `speed_pct` 缺省默认 `100`，提供了就钳制在 `[0, 100]`（超界不报错而是截断）；<br>④ 第 `1..groups` 组按目标速度运行且 `power_enabled=True`，其余未选中组速度 `0` 且 `power_enabled=False`。 |
| `heating` | `heater_01` | 继电器 `Y1`（基线注释为 `big_pump_01` 模拟负载） | **L242~257**：`ON` → `action='on', value=1`；`OFF` → `action='off', value=0`。执行时强制走 `cold_guard` 仲裁！ |
| `light` | `light_01` | 继电器 `Y3`（灯带） | **L242~257**：`ON` → `action='on', value=1`；`OFF` → `action='off', value=0`。 |
| `waterPumps.gable`<br>`waterPumps.side` | 合并映射到同一个 `wetpad_01` | 继电器 `Y2`（湿帘水泵） | **L259~290**：两路逻辑水泵共用一块物理继电器 `Y2`：<br>• 只要**任意一个明确是 `ON`** → 开 `wetpad_01`（`ON`）；<br>• 只有**两个都出现且全都是 `OFF`** → 关 `wetpad_01`（`OFF`）；<br>• 如果只出现一个 `OFF` 而另一个没发 → **不生成命令**（防误关另一路！）。 |
| `inlets.gableCurtain` | `baffle_01` | DS2 伺服从站 ID=1（挡板） | **L292~313**：当前 V2 只支持开关二值控制，忽略 `openPct`：<br>• `ON` → `move_to_angle(angleDeg=90, speed=配置move_speed)`，回执 `target='OPEN'`；<br>• `OFF` → `move_to_angle(angleDeg=0, speed=配置move_speed)`，回执 `target='CLOSED'`。 |
| `inlets.smallWindows` | `window_01` | DS2 伺服从站 ID=2（小窗） | **L292~313**：同挡板，`ON` → `90°`（`OPEN`），`OFF` → `0°`（`CLOSED`），速度从 `settings['servos']['window_01']['move_speed']`（5000）读取。 |

### 顶层常量说明（第 20~25 行）
- `PROTOCOL = 'control.commands.v2'`：V2 协议唯一标识字符串。
- `IGNORED_FIELDS`（元组）：`('mode', 'fans.small', 'curtains', 'inlets.sideCurtain', 'availableCount', 'limited', 'durationSeconds', 'waterAreaPct', 'oneSideOpenCount', 'openPct')`。这是回执中固定附带给云端看的一份声明清单，告诉云端：“当前现场硬件没接小风机/侧帘，也没用持续时长/开度百分比这些字段，我已忽略它们”。

---

## 四、逐段代码超详细拆解（从第 1 行到第 547 行）

### 第 1 段：协议识别与过期时间解析（第 33~59 行）
1. **`is_v2_message(raw_payload)`（L33~39）**：
   - 尝试 UTF-8 解码 + `json.loads`，解码失败返回 `False`；成功时检查它是不是字典且 `payload.get('protocol') == 'control.commands.v2'`。
2. **`_parse_expiry(value)`（L45~59）**：
   - 把云端 `timing.expiresAt` 统一转成 **Unix 秒级浮点时间戳**，兼容 3 种格式：
     - **拒收 `bool`**（L46~47）；
     - **数字（int/float）（L48~49）**：如果数值 `> 10_000_000_000`（超过 100 亿，显然是毫秒时间戳，比如 `1764748800000`），自动除以 `1000.0` 转成秒；否则直接当秒；
     - **ISO 8601 时间字符串（L50~58）**：如 `'2026-11-10T08:00:00Z'`，把结尾 `'Z'` 替换成 `'+00:00'` 交给 `datetime.fromisoformat()` 解析；如果字符串没写时区默认按 UTC 处理，最后 `.timestamp()` 变 Unix 秒。
     - 其他任何格式全部抛 `ProtocolError('INVALID_EXPIRES_AT', ...)`。

---

### 第 2 段：通用结构抽取与字段校验小工具（第 67~130 行）
1. **`_command_items(payload)`（L67~78）**：兼容云端可能发来的 4 种 JSON 结构，按优先级抽出设备命令列表：
   - ① `payload['command']` 本身就是列表 `[...]`；
   - ② `payload['command']['devices']` 是列表；
   - ③ `payload['command']` 是含 `'device'` 键的单条字典（自动包成单元素列表 `[command]`）；
   - ④ 顶层 `payload['devices']` 是列表；
   - 四种都不是就抛 `ProtocolError('INVALID_COMMAND', ...)`。
2. **`_number(value, field)`（L84~87）** 与 **`_integer(value, field)`（L93~96）**：校验数字/整数且严格排除 `bool`，不合法抛 `ValueError`（注意：抛 `ValueError` 而不是 `ProtocolError`，是为了让单设备解析出错只影响那一个设备，**不会把整条快照里的其他正常设备连坐弄挂**！）。
3. **`_state(item, field)`（L102~106）**：取出 `item.get('state')` 转大写，只认 `'ON'` 或 `'OFF'`，否则抛 `ValueError`。
4. **`_entry(device, target, action=None, value=None, params=None, error=None)`（L112~123）** 与 **`_invalid(device, target, exc)`（L129~130）**：
   - 构造标准内部翻译条目字典：`{'device': ..., 'target': ..., 'command': None if error else {...}, 'error': error}`。
   - **设计亮点**：如果单个设备字段填错了（例如 `groups: 5` 越界），`_invalid()` 会生成一个 `command=None, error='...'` 的条目，保证它不会进入底层硬件驱动，但回执里仍能精准告诉云端这个设备为什么失败！

---

### 第 3 段：策略快照解析与翻译总函数 `parse_v2_snapshot(raw_payload, settings, now=None)`（第 138~315 行）
- **输入参数**：
  - `raw_payload`：原始 MQTT 字节串或文本；
  - `settings`：总配置字典（L306 要从 `settings['servos']` 读挡板和小窗的 `move_speed`）；
  - `now=None`：可选当前时间戳（测试时可注入假时间，正常运行时取 `time.time()`）。
- **返回值**：二元组 `(payload, translated)` —— `payload` 是解析后的原始云端字典，`translated` 是按固定顺序生成的内部命令条目列表。
- **执行流程**：
  1. **顶层封套校验（L139~152）**：依次检查合法 JSON → 是字典 → `protocol == 'control.commands.v2'` → `messageType == 'strategy_snapshot'` → `messageId` 非空；任意一项不合就抛 `ProtocolError` 拒绝整条消息。
  2. **有效期校验（L155~160）**：如果存在 `timing.expiresAt`，用 `_parse_expiry()` 解析后与当前时间对比；当前时间 `> expires_at` 则抛 `ProtocolError('COMMAND_EXPIRED', ...)`。
  3. **索引云端设备列表（L162~168）**：把 `_command_items(payload)` 转成按 `device` 名索引的字典 `by_device`（同设备重复出现时后者覆盖前者）。
  4. **按四大类设备依次翻译（L172~313）**：
     - ① `fans.large` → 3 条 `fan_group_01~03`（若解析抛 `ValueError`，L237~240 会给 3 组风机全部生成错误条目）；
     - ② `heating` / `light` → `heater_01` / `light_01`；
     - ③ `waterPumps.gable` + `waterPumps.side` → 合并为 0 或 1 条 `wetpad_01`；
     - ④ `inlets.gableCurtain` / `inlets.smallWindows` → `baffle_01` / `window_01`（从 `settings['servos']` 读 `move_speed`）。
     - **注意**：如果云端快照里没下发某个设备，就不会为它生成命令，现场该设备保持原状。

---

### 第 4 段：设备执行结果格式化工具（第 324~372 行）
将下层各种返回值统一整理成云端期望的驼峰（camelCase）格式字典：
- **`_invalid_result(item)`（L324~331）**：解析阶段报错 → `success=False, errorCode='INVALID_DEVICE_COMMAND'`。
- **`_exception_result(item, exc)`（L337~344）**：硬件执行抛异常 → `success=False, errorCode='EXECUTION_EXCEPTION'`。
- **`_format_outcome(item, outcome)`（L350~372）**：把 `actuators.py` 或保护仲裁器返回的 `outcome` 字典转换成云端格式：
  - `success = (outcome['result'] == 'success')`；失败时把内部的 `error_code`/`message` 转成 `errorCode`/`errorMessage`；
  - **透传本地保护覆盖详情（L362~365）**：如果驱动返回数据 `data` 里含有 `'override_source'`（说明被高温或低温保护接管/拦截了），把 `requested_target`（云端原本想要的）、`effective_target`（本地保护实际执行的）、`override_source`（覆盖来源）原样附进回执！
  - **透传 DS2 伺服闭环详情（L366~371）**：如果设备是 `baffle_01` 或 `window_01`，把 `requested_angle_deg`、`target_position`、`final_position`、`fault`、`already_at_target` 全部附进回执，让云端能看见真实实测到位位置！

---

### 第 5 段：单设备执行与两硬件分支并行编排（第 380~547 行）

1. **`_execute_item(item, settings, logger, message_id)`（L380~402）**：
   - 执行单条普通设备（湿帘、灯带）或 DS2 伺服（挡板、小窗）。
   - 如果 `item['error']` 非空直接返回 `_invalid_result`；否则调用 `actuators.execute(...)` 并格式化结果；异常被单独捕获，不影响其他设备。
2. **`_execute_heater_item(item, settings, logger, message_id)`（L408~422）**：
   - 专门给 `heater_01` 用！不直接调 `actuators.execute()`，而是调用 **`settings['cold_guard'].execute_cloud_heater(item['command'])`**，确保云端加热指令绝不绕过本地低温保护！
3. **A 分支：普通执行器分支 `_run_actuator_branch(...)`（L430~474）**：
   - 第 1 步（L434~461）：筛出所有 `fan_group_*` 风机条目；把无错误的风机命令打包成一个列表 `commands`：
     - 若存在 `temperature_guard` → 交给 `guard.execute_cloud_fan_plan(commands, fan_context)` 仲裁后两阶段执行；
     - 否则直接调用 `actuators.execute_fan_plan(...)` 两阶段执行；
     - 最后逐组格式化放进 `results`。
   - 第 2 步（L464~471）：按固定顺序 `('heater_01', 'wetpad_01', 'light_01')` 依次执行（其中 `heater_01` 有 `cold_guard` 时走 `_execute_heater_item`）。
   - `finally` 记录 `ACTUATOR_BRANCH_DONE`。
4. **B 分支：DS2 伺服分支 `_run_ds2_branch(...)`（L482~494）**：
   - 按固定顺序先 `'baffle_01'` 再 `'window_01'` 串行调用 `_execute_item()`。
   - **为什么两台伺服不能同时并发？** 因为挡板（ID=1）和小窗（ID=2）共用同一根 `/dev/ttyUSB0` RS485 串口线，必须一前一后发报文！
5. **总入口：`execute_v2_snapshot(raw_payload, settings, logger, now=None, fan_context=None)`（L502~547）**：
   - L503：再次调用 `parse_v2_snapshot()`（确保排队期间没过期，并得到翻译好的列表 `translated`）；
   - L506~507：若外部没传 `fan_context`（如直接测试调用），现取一份 `temperature_guard.cloud_context()`；
   - L508~514：把 `translated` 分成两拨：`actuator_items`（风机+继电器）和 `ds2_items`（挡板+小窗）；
   - **L518~535（并行核心！）**：创建 `ThreadPoolExecutor(max_workers=2, thread_name_prefix='control-branch')`，把 `_run_actuator_branch` 和 `_run_ds2_branch` 同时提交给两个线程并发执行！然后遍历 `futures` 调用 `future.result()` 等两条分支都干完并收集结果（若某分支意外崩了，给该分支所有缺失设备补上 `EXECUTION_EXCEPTION`）；
   - **L538~547（有序汇总）**：按最初 `translated` 的设备顺序重组 `results` 列表（而不是看哪个线程先跑完），用 `all(result['success'] for result in results)` 计算整条快照的总体 `success`，打包成完整 `strategy_snapshot_result` 字典返回给 `ControlDispatcher` 发布到 MQTT！

---

## 五、如果你想修改 `control_commands_v2.py`：常见修改点

1. **想改大风机“请求台数 → 开启组数”的换算规则**（例如改成每 3 台算 1 组）：
   - 修改 L207~214 的 `if/elif` 分段判断。
2. **想让 V2 进风口支持按 `openPct`（如 50% 开度 → 45°）连续调角度**：
   - 修改 L301~311：读取 `item.get('openPct')`，按 `angle = open_pct * 90 / 100` 计算目标角（注意检查范围 0~90），并把 `'openPct'` 从 L24 的 `IGNORED_FIELDS` 中移除。
3. **想让云端新增控制一台设备（如加第 2 个灯带 `light2` → `light_02`）**：
   - ① 在 `device_map.yaml` 配置 `light_02`；
   - ② 在本文件 L242~246 元组加上 `('light2', 'light_02')`；
   - ③ 在 L465 元组和 L510 的 `actuator_devices` 集合里都加上 `'light_02'`！(**千万别漏掉 L465 和 L510**，否则翻译了也不会被分支执行！)

---

## 六、答辩高频提问与标准回答

- **Q1：为什么云端有两个水泵（`waterPumps.gable` 和 `waterPumps.side`），代码里却只控一个 `wetpad_01`？怎么避免误关？**
  - **答**：因为现场硬件上两路湿帘水泵共用继电器 `Y2`（`wetpad_01`）。代码在 L276~281 采用了保守的“或逻辑 + 显式双关”策略：只要任一水泵明确为 `ON` 就开 `Y2`；只有两个水泵字段同时出现且都为 `OFF` 才关 `Y2`；若只收到一个 `OFF` 而另一个未下发，则不发动作，防止误把另一侧正在运行的湿帘关掉。
- **Q2：大风机 `fans.large` 收到 `state: "OFF"` 但消息里还残留着 `"groups": 3, "speed_pct": 80` 时会怎么处理？**
  - **答**：代码 L177~179 明确设计为“`OFF` 具有绝对权威（`OFF is authoritative`）”，直接忽略所有残留的 `groups`/`count`/`speed_pct`，把三组风机全部设为 `0%` 且 `power_enabled=False`。
- **Q3：为什么普通执行器和 DS2 伺服可以并行，而挡板和小窗之间不能并行？**
  - **答**：因为三组风机走树莓派 GPIO + 继电器 `/dev/ttyUSB2`，其他继电器也走 `/dev/ttyUSB2`，而 DS2 伺服走独立的 `/dev/ttyUSB0`，两者物理总线完全隔离，用 `ThreadPoolExecutor(max_workers=2)` 并行可以大幅缩短单次快照总耗时；但挡板（ID=1）和小窗（ID=2）挂在同一根 RS485 半双工总线上，必须在 `_run_ds2_branch` 内串行执行防止总线冲突。
