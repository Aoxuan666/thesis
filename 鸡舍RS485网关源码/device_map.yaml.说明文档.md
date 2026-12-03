# `device_map.yaml` 超详细零基础点位映射说明文档

> **原文件**：[device_map.yaml](device_map.yaml)（共 203 行）  
> **校验并拆分它的代码**：[config_loader.py](config_loader.py)（把 `type: ds2` 拆进 `settings['servos']`，其余放进 `settings['actuators']`，传感器放进 `settings['sensors']`）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`device_map.yaml` 是网关的**“现场电线接线台账与机械标定本”**。它把程序里用的逻辑设备名（如 `fan_group_01`、`heater_01`、`baffle_01`、`y1900b_01`）与物理硬件坐标（树莓派 GPIO 引脚号、RS485 总线、Modbus 从站地址、继电器通道 `Y1~Y6`、伺服 0°/90° 实测位置）一一绑定起来。

**通俗类比**：它就像配电箱门内侧贴的那张**“空气开关编号对照表”**——哪根线插在哪号脚、哪个开关控哪台机器、窗户全开和全关分别是多少刻度，全写在这张表里。换接线只改这张表，不用改 Python 源码！

---

## 二、全鸡舍 14 个逻辑点位全景总览表

### 2.1 执行器点位 `actuators`（共 11 项，第 4~168 行）

| 内部逻辑设备名（行号） | `type` 类型 | 加载后归属字典 | 物理接口与寻址参数 | 关联/备注与对应云端设备名 |
| :--- | :---: | :---: | :--- | :--- |
| **`fan_group_01`**（L7~16） | `pwm_fan_group` | `settings['actuators']` | PWM: **BCM GPIO 18**<br>TACH: GPIO 17 *(未读)* | 关联供电：`power_device: fan_group_01_power`（Y4）；对应云端 `fans.large` 第 1 组 |
| **`fan_group_02`**（L19~28） | `pwm_fan_group` | `settings['actuators']` | PWM: **BCM GPIO 13**<br>TACH: GPIO 27 *(未读)* | 关联供电：`power_device: fan_group_02_power`（Y5）；对应云端 `fans.large` 第 2 组 |
| **`fan_group_03`**（L31~40） | `pwm_fan_group` | `settings['actuators']` | PWM: **BCM GPIO 12**<br>TACH: GPIO 22 *(未读)* | 关联供电：`power_device: fan_group_03_power`（Y6）；对应云端 `fans.large` 第 3 组 |
| **`heater_01`**（L43~54） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y1`**（寄存器 0） | `physical_device: big_pump_01` *(详见下方特别提醒！)*；对应云端 `heating` 与本地低温保护 |
| **`wetpad_01`**（L57~68） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y2`**（寄存器 1） | `physical_device: wetpad_pumps_01`；对应云端 `waterPumps.gable` + `waterPumps.side` 合并控制 |
| **`light_01`**（L115~126） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y3`**（寄存器 2） | `physical_device: light_strip_01`；对应云端 `light`（照明灯带） |
| **`fan_group_01_power`**（L129~140） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y4`**（寄存器 3） | 风机组 1 电源供电继电器 |
| **`fan_group_02_power`**（L143~154） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y5`**（寄存器 4） | 风机组 2 电源供电继电器 |
| **`fan_group_03_power`**（L157~168） | `relay` | `settings['actuators']` | 总线 `relay`（ttyUSB2）<br>从站 `1`、通道 **`Y6`**（寄存器 5） | 风机组 3 电源供电继电器 |
| **`baffle_01`**（L71~90） | `ds2` | **`settings['servos']`** | 总线 `ds2`（ttyUSB0）<br>从站 **`1`**、速度 `5000` | 挡板伺服；标定 **`0°=224234 ↔ 90°=204234`**（行程 20,000 单位）；对应云端 `inlets.gableCurtain` |
| **`window_01`**（L93~112） | `ds2` | **`settings['servos']`** | 总线 `ds2`（ttyUSB0）<br>从站 **`2`**、速度 `5000` | 小窗伺服；标定 **`0°=7500 ↔ 90°=0`**（行程 7,500 单位）；对应云端 `inlets.smallWindows` |

### 2.2 温湿度传感器点位 `sensors`（共 3 项，第 173~203 行）

| 内部测点名（行号） | `type` | 总线 `bus` | Modbus 从站号 `slave_id` | `enabled` | 说明 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **`y1900b_01`**（L176~183） | `y1900b` | `sensors`（ttyUSB1） | `1` | `true` | 1 号温湿度测点 |
| **`y1900b_02`**（L186~193） | `y1900b` | `sensors`（ttyUSB1） | `2` | `true` | 2 号温湿度测点 |
| **`y1900b_03`**（L196~203） | `y1900b` | `sensors`（ttyUSB1） | `3` | `true` | 3 号温湿度测点 |

---

## 三、每一类字段的精确含义与代码对应关系

### 3.1 PWM 风机组字段（`pwm_fan_group`）
- **`pwm_gpio`**：树莓派 **BCM 逻辑 GPIO 编号**（不是 40 针物理排针编号！），交给 `fan_controller.py` 的 `lgpio` 输出 25 kHz 反相 PWM。
- **`tach_gpio`**：四线风机测速反馈引脚的 BCM 编号，经 `config_loader.py` 校验为非负整数；**当前 `fan_controller.py` 未读取该引脚**。
- **`power_device`**：引用同一文件里的继电器逻辑设备名（如 `fan_group_01_power`），`config_loader.py` L315~319 会强制核查它必须存在且 `type == 'relay'`。
- **`enabled`**：启用标记。*(注意细节：`actuators.execute()` 会检查它，`main.initialize_real_fans()` 和 `actuators.execute_fan_plan()` 收集 `fan_points` 时未额外过滤它。)*

### 3.2 继电器字段（`relay`）
- **`bus`**：必须等于 `config.yaml` 中 `rs485_buses` 的键名（此处为 `'relay'`）。
- **`slave_id`**：Modbus 从站号（1~247）。注意：**不同 RS485 总线上可以重复使用 `slave_id: 1`**（如继电器板是 ttyUSB2 的 1 号，挡板是 ttyUSB0 的 1 号，1 号传感器是 ttyUSB1 的 1 号，彼此物理隔离互不冲突！）。
- **`channel`**：继电器板丝印通道 `Y1~Y16`；`relay_controller.py` L56 会减 1 转成底层寄存器地址 `0~15`。
- **`physical_device`**：给人看和做记录用的物理负载说明文字，**程序逻辑完全不靠这个字段决定控制哪台设备**！
  > **答辩特别提醒**：看第 41~52 行——`heater_01` 的 `physical_device` 写着 `big_pump_01`，且 `DEPLOY.md` 第 93 行说明 11-10 测试基线现场 `Y1` 接的是小泵作为低温保护模拟负载而非真实大功率加热器。通电前务必看清现场实际接线！

### 3.3 DS2 伺服字段（`ds2`）
- **`move_speed`**：`5000`，单位是**驱动器位置指令单位/秒**（不是 5000 转/分 rpm！），由 `control_commands_v2.py` L306 读取后作为 V2 进风口开合速度下发，上限受 `ds2_servo.py` `max_speed = 20000` 约束。
- **`calibration`（机械端点两点线性标定字典）**：
  - `min_angle_deg: 0`、`max_angle_deg: 90`：被 `config_loader.py` L286 锁定为固定 `0~90`；
  - `position_at_0_deg`（全闭 0° 对应位置反馈值）与 `position_at_90_deg`（全开 90° 对应位置反馈值）：由 `ds2_controller.angle_to_position()` 做线性插值。允许 `position_at_90_deg < position_at_0_deg`（如挡板 `224234 → 204234`、小窗 `7500 → 0`）。**未经现场往返实测绝不能乱改这两个数，否则可能撞坏机械限位！**

### 3.4 传感器字段（`sensors`）
- 3 台传感器共用 `bus: sensors`（`/dev/ttyUSB1`），靠不同的 `slave_id`（`1`、`2`、`3`）区分。
- `enabled: true` 决定该传感器是否会被 `TemperatureFanGuard` 和 `ColdHeaterGuard` 纳入 `self._expected_sensors` 参与高/低温保护判断！
