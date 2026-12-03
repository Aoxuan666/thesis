# `actuators.py` 超详细零基础代码说明文档

> **原文件**：[actuators.py](actuators.py)（共 320 行）  
> **重要程度**：★★★★★（所有执行器——风机、继电器、DS2 伺服——的统一出口与安全分流闸口）

---

## 一、一句话定位与通俗类比

**一句话定位**：`actuators.py` 是网关的**执行器统一调度层（硬件执行总闸口）**。所有已经翻译成“内部逻辑设备名”（如 `fan_group_01`、`heater_01`、`wetpad_01`、`light_01`、`baffle_01`、`window_01`）的命令，最终都要经过这里检查运行授权（`dry_run` + `allow_real_control`）、检查设备启用状态与动作合法性，然后精准分派给 PWM 风机驱动、RS485 继电器驱动或 DS2 伺服控制器，并把五花八门的底层返回结果包装成**统一格式的字典**还给上层。

**通俗类比**：它就像工地里的**设备总调度室**：
- 上层不管你是 V2 协议、legacy 协议、高温保护还是低温保护，只要开一张统一格式的工单交给调度室（调用 `execute()` 或 `execute_fan_plan()`），调度室自己看设备档案：
  - 是模拟演习（`dry_run=True`）？就在黑板上写一下演习记录，绝不动真电闸；
  - 是真枪实弹但没签双授权（`allow_real_control=False`）？直接驳回；
  - 授权齐全？那就按工种派单：风机找 `fan_controller` + `relay_controller`，继电器找 `relay_controller`，挡板/小窗找 `ds2_controller`！

---

## 二、上下游调用关系

### 2.1 谁调用了 `actuators.py`？

| 调用方文件 | 调用本文件的哪个函数？ | 场景 |
| :--- | :--- | :--- |
| [control_commands_v2.py](control_commands_v2.py)（L15、L387、L445） | `execute()`、`execute_fan_plan()` | 执行湿帘、灯带、挡板、小窗；或在无 `temperature_guard` 时直接批量执行风机。 |
| [control_dispatcher.py](control_dispatcher.py)（L15、L181） | `execute()` | 执行旧版 legacy 单设备命令（包在 `operation` 闭包中）。 |
| [temperature_guard.py](temperature_guard.py)（L16、L27、L245、L330） | `execute_fan_plan()` | 高温保护线程下发 100%/0% 风机计划，以及云端 V2 风机计划通过仲裁后执行。 |
| [cold_heater_guard.py](cold_heater_guard.py)（L17、L313） | `execute()` | 低温保护线程及云端 `heater_01` 通过仲裁后开关 `heater_01`（Y1）。 |

### 2.2 `actuators.py` 调用了谁？
- **顶层直接导入（L8~10）**：
  - `from protocol import RESERVED_UNSUPPORTED_ACTIONS`（拦截预留动作 `set_frequency`/`set_temperature`）；
  - `from safety import plan_window_action, validate_device_action`（设备动作合法性校验 + 旧式双继电器小窗互锁计划）；
  - `from ds2_controller import build_ds2_controller`（创建 DS2 伺服业务控制器）。
- **延迟导入（仅在真正进入真实控制分支时才 `import`，L63~64、L260~261、L282）**：
  - `from fan_controller import set_fan_speed`；
  - `from relay_controller import set_relay_state`。
  - **为什么要延迟导入？** 这样在没有装树莓派 `lgpio` 或没插串口的电脑上跑模拟测试（`dry_run=True`）时，不会提前加载真实硬件驱动！

---

## 三、统一返回值结构词典（`_result()`，第 36~42 行）

无论底层是风机、继电器还是伺服，无论成功还是失败，本文件**所有对外函数都返回同一个字典结构**，方便上层（`protocol.build_status` 和 `control_commands_v2._format_outcome`）统一处理：

```python
{
    'result': 'success' | 'failed' | 'nak' | 'disabled' | 'unsupported',  # 执行状态分类
    'error_code': None | 'REAL_CONTROL_NOT_ALLOWED' | 'DEVICE_DISABLED' | ...,  # 英文错误码
    'message': '给人看的中文结果说明',
    'extra': {                      # 附加信息字典（缺省为 {}）
        'points': ['device_name'],  # 本次涉及的内部点位列表
        'data': {...},              # 底层驱动返回的详细数据（PWM/继电器/伺服位置等）
    }
}
```

---

## 四、逐段代码超详细拆解（从第 1 行到第 320 行）

### 第 1 段：模拟日志与统一结果构造函数（第 18~42 行）
1. **`_dry_run_operation(point_name, point, action, value, logger)`（L18~30）**：
   - 在模拟模式（`dry_run=True`）下，把点位名、类型、总线、从站地址、继电器通道、动作和值整整齐齐打印成一块醒目的日志框，**完全不打开串口、不写继电器**。
2. **`_result(result, error_code=None, message=None, extra=None)`（L36~42）**：
   - 构造上方第三章所述的统一 4 键字典（`extra or {}` 保证 `extra` 永远是字典而不是 `None`）。

---

### 第 2 段：三组风机“两阶段”批量执行 `execute_fan_plan(...)`（第 50~142 行）

> **核心工程设计亮点（答辩必讲！）**：
> 一组风机由两个完全不同的硬件配合驱动：① 树莓派 **GPIO PWM 信号线**决定风速百分比；② RS485 **供电继电器（Y4/Y5/Y6）**决定给不给风机通 24V/12V 电源。
> 如果先给风机上电再调 PWM，或者 PWM 写失败了还给它上电，风机就可能瞬间全速猛转或处于未知危险转速！
> 所以本函数严格采用 **“两阶段批量执行（Two-Stage Execution）”**：
> - **Stage 1（先调速）**：先把所有风机组的 PWM 目标全部写好，把每组 PWM 成功与否记录在 `staged` 字典里；如果某组 PWM 写失败，立刻把它的期望电源强制改成 `False`（断电）；
> - **Stage 2（再控电）**：只给那些 **`power_enabled == True` 并且 `pwm_ok == True`** 的风机组接通电源继电器；PWM 失败的组强制给它的供电继电器发 `OFF` 尝试断电！

- **输入参数详解**：

| 参数名 | 从哪来 / 指代谁 | 类型 | 作用 |
| :--- | :--- | :--- | :--- |
| `commands` | `control_commands_v2` 或 `temperature_guard` 生成的风机命令列表 | `list[dict]`，每项含 `device`、`params: {'speed_pct': ..., 'power_enabled': ...}` | 要批量执行的风机组目标清单（通常是 `fan_group_01~03`）。 |
| `actuators` | `settings['actuators']` | `dict` | 根据设备名查 `pwm_gpio` 和 `power_device`，再查电源继电器点位配置。 |
| `runtime` | `settings['config']['runtime']` | `dict` | 检查双重授权开关 `dry_run` 与 `allow_real_control`。 |
| `logger` | 共享日志对象 | `Logger` | 记录 PWM 或继电器失败的异常堆栈。 |
| `rs485_buses` | `settings['config']['rs485_buses']` | `dict` | 取出 `relay` 总线配置传给 `set_relay_state()`。 |

- **返回值**：字典 `{设备名: 统一结果字典}`，如 `{'fan_group_01': {...}, 'fan_group_02': {...}, 'fan_group_03': {...}}`。
- **逐段执行细节**：
  1. **双重安全授权检查（L53~60）**：如果 `dry_run=True` 或 `allow_real_control=False`，**直接全部返回 `failed`（`REAL_CONTROL_NOT_ALLOWED`）**。*(注意细节：与单设备 `execute()` 不同，`execute_fan_plan()` 在 `dry_run=True` 时不走模拟成功，而是直接拒绝！)*
  2. **收集全部 PWM 风机组配置（L67~70）**：构造 `fan_points` 列表，传给 `set_fan_speed` 以便一次性初始化所有风机 GPIO 引脚。
  3. **Stage 1：逐组设置 PWM（L76~95）**：
     - 取出 `speed_pct = command['params']['speed_pct']`，调用 `fan_controller.set_fan_speed(point, speed_pct, fan_points)`；
     - 成功：在 `staged[device]` 记 `pwm_ok=True`、`pwm=pwm_data`、`power_enabled=bool(command['params']['power_enabled'])`；
     - 异常：记堆栈日志，在 `staged[device]` 记 `pwm_ok=False`、`pwm_error=str(exc)`、并强制 `power_enabled=False`。
  4. **Stage 2：逐组设置供电继电器（L99~142）**：
     - 找出关联供电继电器 `power_name = point['power_device']`、`power_point = actuators[power_name]`；
     - **核心判据（L108）**：`desired_power = stage['power_enabled'] and stage['pwm_ok']`（两个都为真才通电，否则写 `OFF`）；
     - 调用 `relay_controller.set_relay_state(power_point, rs485_buses[power_point['bus']], desired_power)`；
     - 如果继电器自身失败（L117~123）→ 该组结果记 `FAN_POWER_RELAY_FAILED`；
     - 如果继电器成功（成功断了电）但 Stage 1 的 PWM 是失败的（L126~133）→ 该组整体结果仍然记失败 `FAN_PWM_FAILED`（并附带 `power_data` 证明已尝试断电）；
     - 两者都成功（L135~141）→ 返回 `result='success'`，并在 `extra.data` 中同时附带 `pwm` 和 `power` 驱动数据。

---

### 第 3 段：DS2 伺服单命令分派 `_execute_ds2(...)`（第 150~204 行）
- **谁调用它**：仅由下方 `execute()` 第 231 行在 `if device in servos:` 时调用。
- **输入参数**：`command`、`servos`（`settings['servos']`）、`rs485_buses`、`runtime`、`logger`。
- **逐段执行细节**：
  1. **构建控制器并查授权（L153~161）**：调用 `ds2_controller.build_ds2_controller(...)` 得到 `controller` 对象（如果设备禁用或不存在会在里面抛异常）。检查 `if not controller.control_allowed:`（即 `dry_run=False` 且 `allow_real_control=False` 时），返回 `REAL_CONTROL_NOT_ALLOWED`。
  2. **按 4 种 DS2 动作分派（L164~198）**：
     - **`action == 'move_relative'`（相对脉冲运动，L164~178）**：
       - **运动前先查故障码**：调用 `controller.read_fault()`，兼容模拟返回字典或真实返回整数取出 `fault_value`；
       - 如果 `fault_value not in (None, 0)`（真实伺服有未清除报警）：立刻调 `controller.safe_stop_disable()` 并返回失败 `DS2_FAULT_ACTIVE`，坚决不让带病电机乱动！
       - 无故障则调 `controller.move_relative(params['pulse'], params['speed'])`。
     - **`action == 'move_to_angle'`（目标角度运动，L180~182）**：直接调 `controller.move_to_angle(params['angleDeg'], params['speed'])`（其内部自己会先查故障、换算位置并最多 3 次闭环修正）。
     - **`action == 'stop'`（停止，L183~186）**：依次调 `controller.stop()` 和 `controller.safe_stop_disable()`，把两次结果一起装进 `data`。
     - **`action == 'status'`（读状态，L188~196）**：依次调用 `read_speed()`、`read_position()`、`read_fault()`，把 3 个值整理进 `data` 字典（注：分三次串口事务读取，并非严格同一微秒的快照）。
     - 其他不支持的动作（L197~198）→ 返回 `nak`（`UNSUPPORTED_DS2_ACTION`）。
  3. **包装成功结果（L200~204）**：根据 `dry_run` 区分文案 `'DS2 DRY_RUN 模拟执行成功'` 或 `'DS2 执行成功'`，返回统一结果字典。

---

### 第 4 段：全系统统一执行入口 `execute(...)`（第 213~320 行）
- **全部 7 个输入参数详解**：
  - `command`：内部命令字典（含 `device`、`action`、`value`、`params`）；
  - `actuators`：`settings['actuators']`（普通执行器映射）；
  - `runtime`：`settings['config']['runtime']`（`dry_run`、`allow_real_control`）；
  - `safety_config`：`settings['config'].get('safety', {})`（预留传入，当前函数体内未实际使用）；
  - `logger`：共享日志对象；
  - `servos=None`：`settings['servos']`（DS2 伺服映射）；
  - `rs485_buses=None`：`settings['config']['rs485_buses']`（三条串口配置）。
- **5 级优先级路由逻辑（按源码从上到下顺序）**：
  1. **优先级 1：DS2 伺服设备（L230~231）**：只要 `device in servos`（即 `baffle_01` 或 `window_01`），立刻转交 `_execute_ds2()` 返回。
  2. **优先级 2：预留未实现动作（L234~235）**：如果 `action in RESERVED_UNSUPPORTED_ACTIONS`（`set_frequency`/`set_temperature`），直接返回 `result='unsupported', error_code='UNSUPPORTED_ACTION'`。
  3. **优先级 3：普通执行器（`device in actuators`，L238~301）**：
     - 检查启用标记：`if not point.get('enabled', True):` → 返回 `disabled`（`DEVICE_DISABLED`）；
     - 检查动作匹配：调用 `safety.validate_device_action(point.get('type'), action)` → 不匹配返回 `nak`（`INVALID_ACTION_FOR_DEVICE`）；
     - 如果是 `pwm_fan_group`：检查 `params.speed_pct` 必须是 `0~100` 的非布尔数字，否则返回 `INVALID_FAN_SPEED`（L245~250）；
     - **若 `not dry_run`（真实硬件控制路径，L252~295）**：
       - 必须满足 `allow_real_control == True`，否则返回 `REAL_CONTROL_NOT_ALLOWED`；
       - 若是 `pwm_fan_group`（单组风机控制，如 legacy 下发单组）：先调 `set_fan_speed()`，再调 `set_relay_state(..., speed_pct > 0)`（注意细节：单组路径用 `speed_pct > 0` 决定通断电，而批量路径 `execute_fan_plan` 用显式 `power_enabled` 字段！）；
       - 若是 `relay`（加热/湿帘/灯带/风机供电）：调 `set_relay_state(point, bus, action == 'on')`；
       - 其他未接入真实驱动的 `type` → 返回 `REAL_DRIVER_NOT_IMPLEMENTED`；
       - 成功返回 `result='success'` 及底层驱动数据 `data`。
     - **若 `dry_run == True`（模拟路径，L297~301）**：调用 `_dry_run_operation()` 打印模拟日志并返回 `success`（`DRY_RUN 模拟执行成功`）。
  4. **优先级 4：旧式双继电器小窗组（L304~317）**：在 `actuators` 里找 `type == 'window'` 且 `group == device` 的点位；调 `validate_device_action` 和 `plan_window_action` 生成互锁步骤，**仅打印模拟日志，不写真实继电器**（当前基线 `device_map.yaml` 里没有任何 `type: window` 设备）。
  5. **优先级 5：兜底未知设备（L320）**：以上全没匹配到，返回 `nak`（`UNKNOWN_DEVICE`）。

---

## 五、如果你想修改 `actuators.py`：常见修改点

1. **想让 `execute_fan_plan()` 在 `dry_run=True` 时也能模拟跑通 V2 策略测试（不报错 `REAL_CONTROL_NOT_ALLOWED`）**：
   - 修改 L53~60：把 `if runtime.get('dry_run', True)` 单独拆出来打印 `_dry_run_operation` 并返回模拟成功，只在 `not dry_run and not allow_real_control` 时返回 `REAL_CONTROL_NOT_ALLOWED`。
2. **想接入新的真实设备类型（例如 0-10V 调光或变频器）**：
   - 在 `execute()` 的 L287 之前增加 `elif point.get('type') == '你的新类型':`，导入并调用新驱动。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么控制三组风机要设计 `execute_fan_plan` 两阶段执行，而不直接循环调用单组的 `execute`？**
  - **答**：因为每组风机同时涉及 PWM 调速引脚和电源继电器。如果按单组逐个调速+通电，一旦某组 PWM 写入失败或者三组切换不同步，可能出现不安全的状态。两阶段执行先在 Stage 1 给所有风机建立安全 PWM 电平，任何一组 PWM 失败都会把它的期望电源强制置 `False`；Stage 2 只给 PWM 成功的组通电，并对 PWM 失败的组执行继电器关断，安全性更高。
- **Q2：为什么需要同时配置 `dry_run: false` 和 `allow_real_control: true` 两个开关才能操作真实硬件？**
  - **答**：这是工业控制常见的“双保险/双重授权”机制，防止开发人员调试时手滑改错一个配置项就导致现场大功率风机、加热器或伺服电机意外启动伤人。
