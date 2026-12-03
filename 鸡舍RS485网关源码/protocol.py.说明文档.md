# `protocol.py` 超详细零基础代码说明文档

> **原文件**：[protocol.py](protocol.py)（共 206 行）  
> **对照文件**：新版云端策略快照协议在 [control_commands_v2.py](control_commands_v2.py)（说明见 [control_commands_v2.py.说明文档.md](control_commands_v2.py.说明文档.md)）；本文件负责**旧版（legacy）单设备控制协议**以及全项目通用的 **`ProtocolError` 异常类**和**状态回执封装**。

---

## 一、一句话定位与通俗类比

**一句话定位**：`protocol.py` 是网关的**旧版单设备指令翻译官 + 通用错误证件 + 回执单生成器**。

**通俗类比**：
- 云端发来一条旧格式的单个设备命令（比如 `{"msg_id": "101", "device": "light_01", "action": "on"}`），`protocol.py` 就像“前台收件员”：
  1. 先检查信封是不是合法 JSON、有没有不认识的乱写字段、必填的 `device` 和 `action` 全不全；
  2. 如果寄件人漏写了 `value`（如只写了 `action: "on"`），自动帮他补默认 `1`；如果寄件人用了老名字 `device_id`，自动帮他转成新名字 `device`；
  3. 检查无误后，抄成一张标准内部工单字典（`command`）交出去；
  4. 只要哪里不合格，就开一张统一的“退件凭条（`ProtocolError`）”；
  5. 最后不管成功还是失败，用 `build_status()` 填一张标准回执单（`status` 字典），方便 `mqtt_client.py` 寄回云端。

---

## 二、上下游调用关系

### 2.1 谁调用了 `protocol.py`？

| 调用方文件 | 导入与调用了本文件的什么？ | 作用 |
| :--- | :--- | :--- |
| [main.py](main.py)（L40、L210、L218、L236、L255） | `parse_control_message()`、`ProtocolError`、`build_status()` | 收到非 V2 的 MQTT 消息时调用 `parse_control_message` 解析；捕获 `ProtocolError`（包括 V2 抛出的！）并调 `build_status(..., 'nak', ...)` 生成失败回执。 |
| [control_commands_v2.py](control_commands_v2.py)（L16） | `ProtocolError` | V2 协议格式错误或指令过期（`COMMAND_EXPIRED`）时，也复用本文件定义的 `ProtocolError` 抛出异常！ |
| [control_dispatcher.py](control_dispatcher.py)（L18、L205、L240、L245、L269） | `ProtocolError`、`build_status()` | 捕获协议异常；把 legacy 任务执行结果或异常封装成标准回执字典。 |
| [actuators.py](actuators.py)（L8、L234） | `RESERVED_UNSUPPORTED_ACTIONS` | 判断动作是不是预留未实现动作（`set_frequency`、`set_temperature`），是就返回 `unsupported`。 |

### 2.2 `protocol.py` 调用了谁？
只用到两个 Python 标准库，**不调用本项目其他任何文件**，也不操作硬件或网络：
- `import json`（L9）：把 JSON 字符串解析成 Python 字典。
- `import time`（L11）：用 `int(time.time())` 生成当前 Unix 秒级时间戳放进回执单。

---

## 三、顶层常量与类词典（每个名字指代谁、有什么作用？）

| 名称（行号） | 类型与取值 | 含义与作用 |
| :--- | :--- | :--- |
| `SUPPORTED_ACTIONS`（L15~18） | `set`（集合）：`{'on', 'off', 'open', 'close', 'stop', 'set_frequency', 'set_temperature', 'move_relative', 'move_to_angle', 'status'}` | 旧版协议允许识别的 10 个动作白名单。<br>• `on/off`：开关类（继电器等）；<br>• `open/close/stop`：开合与停止（小窗/伺服停）；<br>• `set_frequency/set_temperature`：预留变频/温控闭环动作；<br>• `move_relative/move_to_angle`：DS2 伺服相对脉冲运动和角度运动；<br>• `status`：读取状态（如 DS2 查转速/位置/故障）。<br>**注意**：能通过协议白名单不等于底层设备都支持！具体设备是否支持由 `safety.py` 和 `actuators.py` 决定。 |
| `RESERVED_UNSUPPORTED_ACTIONS`（L20） | `set`：`{'set_frequency', 'set_temperature'}` | 协议中预留但目前硬件尚未实现的两个动作集合。**本文件自己不拒绝它们**，而是被 `actuators.py` L234 导入用来拦截并回复 `UNSUPPORTED_ACTION`。 |
| `ALLOWED_FIELDS`（L22） | `set`：`{'msg_id', 'device', 'device_id', 'action', 'value', 'unit', 'params'}` | 旧版单设备 JSON 消息最外层允许出现的 7 个字段白名单。多出任何一个字段都会直接报 `UNKNOWN_FIELD`（例如 V2 字段误发到这里就会被拒）。 |
| `ProtocolError`（L30~40） | 自定义异常类（继承 `Exception`） | 携带 3 个核心属性：`self.error_code`（机器识别的英文大写错误码，如 `'INVALID_JSON'`、`'COMMAND_EXPIRED'`）、`self.message`（给人看的中文说明）、`self.command`（出错前已解析出的部分命令字典，缺失时默认 `{}`）。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 206 行）

### 第 1 段：自定义协议异常 `class ProtocolError`（第 30~40 行）
- **构造方法 `__init__(self, error_code, message, command=None)`（L34~40）**：
  - `super().__init__(message)`：把可读错误说明传给 Python 原生 `Exception`，保证打印异常时能看到文字；
  - `self.error_code = error_code`：存错误码，供 `main.py` 判断比如 `if exc.error_code == 'COMMAND_EXPIRED':`；
  - `self.message = message`：存错误描述，放进发给云端的回执；
  - `self.command = command or {}`：把已识别出的 `msg_id`/`device`/`action` 保留下来，这样即使中途报错，回执里依然能带回 `msg_id` 让云端知道是哪条指令失败了！

---

### 第 2 段：动作默认值与参数校验工具（第 48~106 行）

#### 2.1 `_default_value(action)`（L48~54）
- **作用**：当云端只发了 `action` 而没写 `value`（或者写了 `"value": null`）时，自动推导默认开关值：
  - `'on'` 或 `'open'` → 返回 `1`；
  - `'off'`、`'close'` 或 `'stop'` → 返回 `0`；
  - 其他动作（如 `move_to_angle`、`status`）→ 返回 `None`。

#### 2.2 `_validate_value(action, value)`（L60~68）
- **参数**：`action`（动作名）、`value`（动作值，已经过上面的默认值推导）。
- **检查规则**：
  - 若是开关/方向动作（`on/off/open/close/stop`）：检查 `value not in (0, 1)`，否则抛出 `ProtocolError('INVALID_VALUE', ...)`。（注：Python 中 `True == 1`、`False == 0`，此处未特意排除 `bool`。）
  - 若是预留可变量动作（`set_frequency/set_temperature`）：检查 `isinstance(value, (int, float))`，必须是数字，否则抛 `INVALID_VALUE`。

#### 2.3 `_validate_params(action, params)`（L74~106）
- **作用**：重点检查 DS2 伺服动作的扩展参数字典 `params`！
- **逐分支拆解**：
  1. **非伺服位置动作（L76~79）**：如果不是 `move_relative` 或 `move_to_angle`，允许 `params` 是 `None`；但如果提供了 `params`，它必须是字典（JSON 对象），否则报 `INVALID_PARAMS`。
  2. **伺服位置动作必须带 `params` 字典（L81~82）**：若不是字典，报 `MISSING_PARAMS`。
  3. **参数白名单检查（L84~88）**：
     - `move_relative` 只允许 `{'pulse', 'speed'}`；
     - `move_to_angle` 只允许 `{'angleDeg', 'speed', 'openPct'}`；
     - 用集合相减 `set(params) - allowed` 找出多余键，只要有多余键就报 `UNKNOWN_PARAM`。
  4. **必填参数与类型检查（L90~98）**：
     - `move_relative` 必填 `pulse`（整数）和 `speed`（整数）；
     - `move_to_angle` 必填 `angleDeg`（整数或浮点）和 `speed`（整数）；`openPct` 为可选字段；
     - 显式 `isinstance(value, bool)` 排除布尔值，不合法报 `INVALID_PARAMS`。
  5. **角度范围与 `openPct` 检查（L100~106）**：
     - `move_to_angle` 的 `angleDeg` 必须满足 `0 <= params['angleDeg'] <= 90`，越界报 `ANGLE_OUT_OF_RANGE`；
     - 如果提供了可选字段 `openPct`，要求它是数字且非布尔值（未限制 0~100 范围，也未核对它是否与 `angleDeg` 一致）。

---

### 第 3 段：旧版控制消息解析总入口 `parse_control_message(raw_payload)`（第 114~174 行）
- **谁调用它**：`main.py` 第 210 行（当 `is_v2_message` 为 `False` 时）。
- **输入参数**：`raw_payload` — MQTT 回调中 `msg.payload` 原始字节串（`bytes`），也兼容直接传入字符串。
- **返回值**：标准化的内部命令字典 `command`：
  ```python
  {
      'msg_id': '101',          # 原消息 ID（可为 None）
      'device': 'light_01',     # 统一后的设备名（已合并旧字段 device_id）
      'action': 'on',           # 动作名
      'value': 1,               # 数值（开关量缺失时已补默认 1/0）
      'unit': None,             # 可选单位
      'params': None,           # 可选扩展参数字典
      'legacy_device_id': False # 布尔标记：是否通过旧字段 device_id 兼容得来
  }
  ```
- **8 步逐行校验流水线**：
  1. **UTF-8 解码（L116~119）**：`bytes` 转文字失败 → 抛 `PAYLOAD_DECODE_ERROR`。
  2. **JSON 解析（L122~125）**：不是合法 JSON → 抛 `INVALID_JSON`。
  3. **顶层必须是对象/字典（L128~129）**：比如发了个 JSON 数组 `[1,2]` → 抛 `INVALID_PAYLOAD`。
  4. **顶层字段白名单（L132~134）**：存在 `ALLOWED_FIELDS` 之外的键 → 抛 `UNKNOWN_FIELD`。
  5. **提取字段与兼容 `device_id`（L137~148）**：
     - 若没传 `device` 但传了旧字段 `device_id`，则 `device = legacy_device_id`，并把标记 `command['legacy_device_id']` 设为 `True`（`main.py` 第 212 行看到这个 `True` 会打兼容警告日志）；
     - 若 `value is None`（注意：写 `0` 不是 `None`，不会被覆盖！），调用 `_default_value(action)` 补默认值。
  6. **构造统一 `command` 字典（L151~160）**。
  7. **检查必填与动作白名单（L163~169）**：缺 `device` 抛 `MISSING_DEVICE`（附带 `command`）；缺 `action` 抛 `MISSING_ACTION`；不在 `SUPPORTED_ACTIONS` 抛 `UNKNOWN_ACTION`。
  8. **校验 `value` 和 `params`（L172~174）**：依次调 `_validate_value()` 和 `_validate_params()`，全部通过才返回 `command`。

---

### 第 4 段：统一状态回执构造 `build_status(...)`（第 182~206 行）
- **谁调用它**：`main.py`（L236、L255 协议/内部错误时）、`control_dispatcher.py`（L205 legacy 正常执行完、L245/L269 异常时）。
- **全部 6 个输入参数详解**：

| 参数名 | 默认值 | 指代谁 / 含义 |
| :--- | :--- | :--- |
| `command` | 无（必填） | 原始命令字典（若是 `None` 或空，L184 自动转成 `{}` 防止报错）。 |
| `result` | 无（必填） | 执行结果字符串，如 `'success'`、`'failed'`、`'nak'`、`'disabled'`、`'unsupported'`。 |
| `error_code` | `None` | 错误码（成功时为 `None`，失败如 `'UNKNOWN_DEVICE'`、`'INVALID_JSON'`）。 |
| `message` | `None` | 给人看的结果说明文本。 |
| `dry_run` | `True` | 当前网关是否处于模拟模式（布尔值）。 |
| `extra` | `None` | 可选扩展字典（例如执行器返回的 `{'points': [...], 'data': {...}}`）。 |

- **返回值**：拼装好的 Python 字典 `status`（随后由 `mqtt_client.publish_status()` 转 JSON 发往 `poultry/status/relay`）：
  - 基础字段：`msg_id`、`device`、`action`、`result`、`error_code`、`message`、`dry_run`、`timestamp`（`int(time.time())` 当前 Unix 秒级时间戳）；
  - 条件字段：如果 `command` 中有 `'value'` 键则带上 `value`；如果 `command.get('unit')` 不是 `None` 则带上 `unit`；
  - 扩展合并（L203~204）：如果 `extra` 非空，用 `status.update(extra)` 把里面的键值对直接合并进顶层（注意：若 `extra` 含有同名键会覆盖上面的字段）。

---

## 五、如果你想修改 `protocol.py`：常见修改点

1. **想给 legacy 协议新增一个动作（例如 `reset_fault` 伺服故障复位）**：
   - 把 `'reset_fault'` 加到 L15 `SUPPORTED_ACTIONS` 集合中；
   - 若需要带参数，在 `_validate_params()` 增加检查规则；
   - 并同步在 `actuators.py` 和 `ds2_controller.py` 中添加实际处理分支。
2. **想修改旧协议允许的 JSON 字段**：
   - 修改 L22 `ALLOWED_FIELDS` 集合，并在 `parse_control_message()` L151~160 把新字段放进 `command` 字典。
3. **想放宽 `move_to_angle` 的角度范围（不再限于 0~90°）**：
   - 修改 L100 `0 <= params['angleDeg'] <= 90`（注意还要同步改 `config_loader.py` L286 和 `ds2_controller.py`）。

---

## 六、答辩高频提问与标准回答

- **Q1：`protocol.py` 和 `control_commands_v2.py` 有什么区别？为什么项目里有两套协议？**
  - **答**：`protocol.py` 是早期单设备控制协议（legacy），一次 MQTT 消息只控一个内部设备，如开关某路继电器或单独测试伺服 `move_relative`/`status`；`control_commands_v2.py` 是面向云端决策模型的新版策略快照协议（V2），一次消息可以下发整栋鸡舍的风机、加热、湿帘、灯带、挡板、小窗全套目标。两套协议并存是为了**既支持生产级云端策略下发，又保留单设备精细调试和历史兼容能力**。
- **Q2：在 `protocol.py` 里，校验通过的命令是不是就一定能操作成功？**
  - **答**：不是。`protocol.py` 只检查消息的语法和结构合法性（比如 JSON 对不对、字段是不是白名单、动作名认不认识），不查设备是否存在、不查设备是否被禁用，也不查高低温保护有没有接管。那些业务和硬件检查由后面的 `control_dispatcher.py`、保护模块和 `actuators.py` 负责。
