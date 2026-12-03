# `config_loader.py` 超详细零基础代码说明文档

> **原文件**：[config_loader.py](config_loader.py)（共 350 行）  
> **它读取的两份配置文件**：[config.yaml](config.yaml)（说明见 [config.yaml.说明文档.md](config.yaml.说明文档.md)）与 [device_map.yaml](device_map.yaml)（说明见 [device_map.yaml.说明文档.md](device_map.yaml.说明文档.md)）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`config_loader.py` 是整个网关的**配置安检员与档案整理员**，负责在程序启动第 1 步读取 `config.yaml` 和 `device_map.yaml`，给缺省项补默认值、把旧字段翻译成新字段、把占位符替换成真实 MQTT 主题、做极其严格的格式/范围校验，并把硬件拆分成 `actuators`（普通执行器）和 `servos`（DS2 伺服）两大块打包成 `settings` 字典交给 `main.py`。

**通俗类比**：就像工地开工前的**图纸审图师**。
- 如果图纸上漏写了串口号、温度上下限写反了（比如释放温度比触发温度还高）、继电器写成了 `Y99`、或者小窗角度范围没写 `0~90`，审图师会**立刻亮红灯叫停（抛出 `ConfigError`）**，坚决不让程序带着错误配置去通电驱动真硬件！
- 但审图师**只审纸面图纸**，**不会**去摸真电线、不会打开真串口，也不会验证传感器现在通没通电。

---

## 二、上下游调用关系

### 2.1 谁调用了 `config_loader.py`？
1. **`main.py` 第 30 行、第 354~356 行**：主程序启动第一件事就是 `settings = load_settings()`，并捕获 `ConfigError`；若配置不合格直接退出程序（返回码 `1`）。
2. **部署检查命令**（见 `DEPLOY.md` 第 132 行）：运维人员用 `python3 -c "from config_loader import load_settings; ..."` 单独测试配置文件写得对不对。

### 2.2 `config_loader.py` 调用了谁？
只依赖 2 个 Python 标准库和 1 个第三方库，**不导入本项目其他任何 `.py` 文件**（处于最干净的基础层）：
- `from pathlib import Path`（L8）：现代文件路径处理对象（检查文件是否存在、打开文件）。
- `import math`（L9）：提供 `math.isfinite()`，检查温度/时间参数是不是正常有限数字（拦截 `NaN` 和无穷大 `inf`）。
- `import yaml`（L11）：来自 `PyYAML` 第三方库，用 `yaml.safe_load()` 把 YAML 文本解析成 Python 字典。

### 2.3 内部函数调用流水线

```text
load_settings('config.yaml', 'device_map.yaml')   [L330 总入口]
   │
   ├── 1. _load_yaml(config_path)                 [L26 读 config.yaml]
   │        └── _normalize_config(config)         [L63 兼容旧字段 + 补默认值]
   │
   ├── 2. _load_yaml(device_map_path)             [L26 读 device_map.yaml]
   │
   ├── 3. _validate_system_config(config)         [L136 校验系统参数与保护阈值]
   │        ├── _require(...)                     [L49 逐层检查必填键]
   │        └── _resolve_topics(config)           [L109 展开 {house_id}/{target_imei} 模板]
   │
   ├── 4. _validate_device_map(device_map, buses) [L303 校验所有执行器与传感器]
   │        ├── _validate_actuator(...)           [L238 按 pwm_fan_group/relay/ds2 分类检查]
   │        │      └── _validate_point(...)       [L222 检查总线引用 + 从站号 1~247]
   │        ├── 检查风机 power_device 是否指向 relay
   │        └── _validate_point(...)              [L222 检查每个传感器点位]
   │
   └── 5. 拆分返回 settings 字典：
          { 'config': ..., 'actuators': 除ds2外, 'sensors': ..., 'servos': 仅ds2 }
```

---

## 三、核心数据结构词典：`load_settings()` 返回的 `settings` 长什么样？

全项目所有模块（`main.py`、`control_dispatcher.py`、`control_commands_v2.py`、`temperature_guard.py`、`cold_heater_guard.py`）都在传 `settings`，必须彻底看懂它的 4 个顶层键：

| 顶层键名 | 来源 | 里面放着什么？（按当前基线 YAML） | 谁会用到它？ |
| :--- | :--- | :--- | :--- |
| `settings['config']` | `config.yaml` 归一化+展开主题后的结果 | 包含 `runtime`、`mqtt`（多了展开后的 `control_topic` 和 `environment_telemetry_topic`）、`device_identity`、`topics`、`sensor_polling`、`temperature_guard`、`cold_guard`、`rs485_buses`、`safety`、`log`。 | 几乎所有模块 |
| `settings['actuators']` | `device_map.yaml` 的 `actuators` 中 **`type != 'ds2'` 的全部设备** | 含 9 个逻辑设备：`fan_group_01~03`、`heater_01`、`wetpad_01`、`light_01`、`fan_group_01_power~03_power`。**注意：不含 `baffle_01` 和 `window_01`！** | `main.py`、`actuators.py`、`control_dispatcher.py`、`control_commands_v2.py`、`temperature_guard.py`、`cold_heater_guard.py` |
| `settings['servos']` | `device_map.yaml` 的 `actuators` 中 **`type == 'ds2'` 的全部设备** | 含 2 个伺服设备：`baffle_01`（挡板，从站 1）、`window_01`（小窗，从站 2）。 | `main.py`、`actuators.py`、`control_commands_v2.py`、`ds2_controller.py` |
| `settings['sensors']` | `device_map.yaml` 的 `sensors` | 含 3 个温湿度测点：`y1900b_01`、`y1900b_02`、`y1900b_03`（从站 1、2、3）。 | `main.py`、`y1900b_poller.py`、`temperature_guard.py`、`cold_heater_guard.py` |

*(另外，`main.py` 拿到 `settings` 后，会在运行期额外往里面加挂两个键：`settings['temperature_guard']` 和 `settings['cold_guard']`。)*

---

## 四、逐段代码超详细拆解（从第 1 行到第 350 行）

### 第 1 段：自定义异常与基础读取工具（第 15~55 行）

#### 1.1 `class ConfigError(Exception): pass`（L19~20）
- **作用**：定义一个项目专属的异常名字 `ConfigError`。`pass` 在 Python 里表示“直接继承标准 `Exception` 的全部能力，不用多写内容”。这样做的好处是 `main.py` 可以精准地写 `except ConfigError`，把“配置文件写错了”和“代码出 bug 了”区分开。

#### 1.2 `_load_yaml(path)`（L26~43）
- **参数**：`path` — 文件路径（字符串或 `Path` 对象，相对当前工作目录解析）。
- **返回值**：解析后的 Python 字典 `dict`。
- **执行步骤**：
  1. `path = Path(path)` 转成路径对象；如果文件不存在（`not path.exists()`），直接抛 `ConfigError('配置文件不存在: ...')`。
  2. 用 UTF-8 编码打开文件，调用 `yaml.safe_load(handle)` 安全解析（相比 `yaml.load`，`safe_load` 只解析普通数据，不会执行恶意代码）。
  3. 如果 YAML 语法错（如缩进乱了、冒号缺空格）捕获 `yaml.YAMLError`；如果无读权限捕获 `OSError`，全部统一包装成 `ConfigError` 抛出。
  4. 如果文件是空的（`data is None`）先返回空字典 `{}`（后面必填项检查会报错）；如果文件最外层不是字典（比如写成了列表）则报错拒绝。

#### 1.3 `_require(mapping, path)`（L49~55）
- **参数**：
  - `mapping`：要查找的字典（如 `config`）；
  - `path`：层层深入的键名列表（如 `['mqtt', 'host']` 或 `['rs485_buses', 'ds2']`）。
- **返回值**：找到的对应值。
- **执行逻辑**：用一个 `for key in path:` 循环一层层往下剥洋葱。只要中途某一层不是字典，或者找不到这个键，就拼出完整路径报错，例如 `'缺少必要配置字段: mqtt.host'`，让人一眼就知道少写了哪一项！

---

### 第 2 段：旧配置兼容与默认值补全 `_normalize_config(config)`（第 63~101 行）
- **参数**：`config` — 刚从 `config.yaml` 读出来的原始字典。
- **返回值**：在内存中补齐默认值后的 `config`（**不会修改磁盘上的 `config.yaml` 原文件**）。
- **核心语法说明**：`字典.setdefault(键, 默认值)` 的意思是“**如果这个键还不存在，就填上默认值；如果配置文件里已经写了，就保持原样不动**”。
- **逐项干了什么？**
  1. **兼容老版本 `control.dry_run`（L65~69）**：如果新字段 `runtime.dry_run` 没写，就去旧位置 `control.dry_run` 找；都没写就保守默认 `dry_run = True`（模拟模式）且 `allow_real_control = False`（禁止真硬件控制），安全第一！
  2. **补全默认 `temperature_guard`（L71~78）**：整个块缺失时，默认 `enabled: False`（关闭保护），阈值默认 65 / 50 / 35℃、2 轮、100%。
  3. **补全默认 `cold_guard`（L80~88）**：整个块缺失时，默认 `enabled: False`，阈值默认 13 / 15℃、触发 2 轮、释放 3 轮、最长 300s、失联 5s。
  4. **补全默认 `log`（L89~95）**：默认 `logs/gateway.log`、`INFO`、2 MiB、5 份备份。
  5. **补全默认 `safety`（L96）**：默认 `{'window_max_run_time_s': 20}`。
  6. **兼容旧字段 `mqtt.broker`（L97~100）**：如果 `mqtt.host` 没写但写了老名字 `mqtt.broker`，自动复制到 `mqtt.host`。
- **注意坑点**：`setdefault` 只在**整个大块完全不存在**时才填默认值；如果 `config.yaml` 里写了 `temperature_guard:` 块但漏写里面某个子键，这里不会替你补子键，后面的校验函数会直接报错提醒你补全。

---

### 第 3 段：MQTT 主题模板展开 `_resolve_topics(config)`（第 109~128 行）
- **功能定位**：把 `config.yaml` 里带花括号占位符的模板，替换成真正的 MQTT 主题，写入 `config['mqtt']`。
- **具体转换效果**（按当前基线值 `house_id='120101000700402'`、`target_imei='Y1900B01'`）：
  - 读取 `topics.control_command` = `'control/{house_id}/{target_imei}/command'`  
    → 展开写入 **`config['mqtt']['control_topic']`** = `'control/120101000700402/Y1900B01/command'`
  - 读取 `topics.environment_telemetry` = `'telemetry/{house_id}/{target_imei}/environment'`  
    → 展开写入 **`config['mqtt']['environment_telemetry_topic']`** = `'telemetry/120101000700402/Y1900B01/environment'`
- **安全检查（L116~127）**：检查模板必须是非空字符串；调用 `template.format(...)` 时如果写错了占位符名字（如 `{house}`）捕获 `KeyError`/`ValueError` 报错；展开后如果还残留 `{` 或 `}` 也报错拒绝。

---

### 第 4 段：系统参数与保护阈值严格校验 `_validate_system_config(config)`（第 136~214 行）
这个函数对 `config.yaml` 里的每一项参数做“全身安检”，所有强制规则汇总如下表（**改配置前必看，违背任意一条程序都无法启动！**）：

| 代码行号 | 校验对象 | 必须满足的严格条件 | 不满足时的报错信息 |
| :--- | :--- | :--- | :--- |
| L137~142 | `runtime` 与 `mqtt` 必填键 | 必须存在 `runtime.dry_run`、`runtime.allow_real_control`、`mqtt.host`、`mqtt.port`、`mqtt.status_topic`、`mqtt.client_id` | `缺少必要配置字段: ...` |
| L143~149 | `device_identity` 与 `topics` | `house_id` 和 `target_imei` 必须是**非空字符串**（所以在 YAML 里纯数字的 `house_id` 必须加引号 `'120101000700402'`！），随后展开主题模板 | `...必须是非空字符串` |
| L151~153 | `sensor_polling.interval_s` | 必须是正数（`int`/`float` 且 `> 0`，且不能是布尔值 `True`/`False`） | `sensor_polling.interval_s 必须是正数` |
| L154~171 | `rs485_buses` 三条总线 | 必须同时包含 `ds2`、`sensors`、`relay` 三个字典，每条都必须有 `port`（非空字符串）、`baudrate`、`bytesize`（只能是 `5/6/7/8`）、`parity`（只能是 `'N'/'E'/'O'`）、`stopbits`（只能是 `1/2`）、`timeout` | `RS485 总线 ... 无效` |
| L172 | `safety.window_max_run_time_s` | 必须存在该键 | `缺少必要配置字段: safety.window_max_run_time_s` |
| L175~189 | `temperature_guard` 高温保护 | ① `enabled` 必须是布尔值；<br>② `critical_any_sensor_c`、`high_two_sensors_c`、`normal_release_c`、`fan_speed_pct` 必须是有限数字（排除 `bool`、`NaN`、`inf`）；<br>③ **严格大小关系**：`normal_release_c < high_two_sensors_c <= critical_any_sensor_c`；<br>④ `release_confirm_samples` 必须是 `>= 1` 的整数；<br>⑤ **`fan_speed_pct` 必须严格等于 `100`**！ | `超温阈值必须满足...` / `temperature_guard.fan_speed_pct 必须为100` |
| L192~209 | `cold_guard` 低温保护 | ① `enabled` 必须是布尔值；<br>② `trigger_c`、`release_c`、`max_on_seconds`、`sensor_loss_grace_s` 必须是有限数字；<br>③ **温度回差约束**：`trigger_c < release_c`（防临界点抖动频繁开关）；<br>④ `max_on_seconds > 0`；`sensor_loss_grace_s >= 0`；<br>⑤ `trigger_confirm_samples`、`release_confirm_samples` 必须是 `>= 1` 的整数 | `cold_guard 必须满足 trigger_c < release_c` 等 |
| L212~214 | `runtime` 布尔类型复检 | `dry_run` 和 `allow_real_control` 必须是真正的布尔值 `true`/`false`，拒绝加了引号的字符串 `'true'`/`'false'`（在 Python 里非空字符串 `'false'` 转布尔会变成 `True`，极度危险！） | `runtime.xxx 必须是布尔值` |

> **零基础小贴士**：为什么代码里到处写 `isinstance(value, bool)` 专门把布尔值踢出去？因为在 Python 里，布尔类型 `bool`（`True`/`False`）底层其实是整数 `int` 的子类（`True == 1, False == 0`）！如果不特意排除，写了个 `trigger_c: true` 就会被误判成数字 `1` 蒙混过关。作者在这里写得非常严谨！

---

### 第 5 段：设备点位与硬件映射校验（第 222~322 行）

#### 5.1 通用 RS485 点位检查 `_validate_point(section, name, point, required, buses)`（L222~232）
- **参数**：
  - `section`：中文分类名（`'执行器'` 或 `'传感器'`），用于报错文案；
  - `name`：设备逻辑名（如 `'heater_01'`、`'y1900b_01'`）；
  - `point`：该设备的配置字典；
  - `required`：该类设备必须具备的字段名列表；
  - `buses`：`config['rs485_buses']` 字典。
- **检查内容**：`point` 必须是字典 → 必填字段齐全 → `point['bus']` 必须能在 `config.yaml` 的 `rs485_buses` 里找到 → `slave_id` 必须是 `1 ~ 247` 之间的整数（Modbus 协议合法从站号范围）。

#### 5.2 执行器分类检查 `_validate_actuator(name, point, buses)`（L238~297）
按 `point.get('type')` 分成 3 条支路（不认识的 type 直接报错）：
1. **`type == 'pwm_fan_group'`（L243~249，如 `fan_group_01~03`）**：
   - 必填：`pwm_gpio`、`tach_gpio`、`power_device`、`enabled`；
   - `pwm_gpio` 和 `tach_gpio` 必须是非负整数（注意：采用树莓派 BCM GPIO 编号，不是物理排针脚号；这里不查两个引脚是否配冲突）。
2. **`type == 'relay'`（L251~261，如 `heater_01`、`wetpad_01`、`light_01`、`fan_group_01~03_power`）**：
   - 先过 `_validate_point`，必填 `type/bus/slave_id/channel/physical_device/enabled`；
   - `channel` 必须是以大写 `'Y'` 开头、后面全数字，且数字在 `1 ~ 16` 之间（即 `Y1`~`Y16`）。
3. **`type == 'ds2'`（L263~295，如 `baffle_01`、`window_01`）**：
   - 先过 `_validate_point`，必填 `type/bus/slave_id/enabled/calibration`；
   - `calibration` 必须是字典且含 4 个键：`min_angle_deg`、`max_angle_deg`、`position_at_0_deg`、`position_at_90_deg`；
   - **硬性锁定（L286~287）**：`min_angle_deg` 必须等于 `0`，`max_angle_deg` 必须等于 `90`，不允许随意改动机构角度范围；
   - `position_at_0_deg` 和 `position_at_90_deg` 必须是整数或 `null`（允许先填 `null` 过启动校验，等真正执行角度运动时再由 `ds2_controller.py` 拦截）；
   - `move_speed` 必须是正整数（如 `5000`）。

#### 5.3 设备映射表总检 `_validate_device_map(device_map, buses)`（L303~322）
1. 确认 `actuators` 和 `sensors` 都是非空字典（L304~309）；
2. 逐个调用 `_validate_actuator()` 检查所有执行器（L310~311）；
3. **交叉引用检查（L312~319）**：遍历所有 `pwm_fan_group` 风机组，检查它的 `power_device`（例如 `fan_group_01_power`）必须真实存在于 `actuators` 中，**并且类型必须是 `'relay'`**！防止风机配了一个不存在或配错类型的电源设备；
4. 逐个调用 `_validate_point()` 检查 `sensors` 下的每个温湿度传感器，必填 `['type', 'enabled', 'bus', 'slave_id']`（L320~322）。

---

### 第 6 段：配置加载总入口 `load_settings(...)`（第 330~350 行）
- **参数**：
  - `config_path='config.yaml'`（默认值）；
  - `device_map_path='device_map.yaml'`（默认值）。
- **核心动作**：
  1. 依次读取、归一化并校验两份 YAML（L331~334）；
  2. **关键拆分动作（L335~344）**：用两个字典推导式，把 `device_map['actuators']` 里的设备一分为二：
     - `servos`：只保留 `type == 'ds2'` 的设备（`baffle_01`、`window_01`）；
     - `actuators`：保留除 `ds2` 外的所有普通执行器（风机组、继电器）。
  3. 打包返回 `{'config': config, 'actuators': actuators, 'sensors': ..., 'servos': servos}`。

---

## 五、如果你想修改 `config_loader.py`：常见修改点

1. **想让高温保护风速不再强制限定为 `100%`（比如改成 `80%`）**：
   - 除了改 `config.yaml` 里的 `temperature_guard.fan_speed_pct`，还**必须修改本文件 L188~189**（把 `if guard['fan_speed_pct'] != 100:` 改成范围校验 `if not 0 < guard['fan_speed_pct'] <= 100:`），否则启动校验会报错拦截。
2. **想把某机构角度范围扩展到 0~120°**：
   - 除了改 `device_map.yaml`，还必须同步放宽本文件 L286~287 的 `if minimum != 0 or maximum != 90:`，以及 `protocol.py` L100 的 `0 <= angleDeg <= 90`。
3. **想支持新的执行器类型（例如真正的变频器 `vfd`）**：
   - 需要在 `_validate_actuator()`（L296 之前）增加一个新的 `elif device_type == 'vfd':` 分支，否则会被 L297 报“执行器 type 不支持”。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么 `device_map.yaml` 里 `baffle_01` 和 `window_01` 明明写在 `actuators` 下面，代码里却变成了 `settings['servos']`？**
  - **答**：在 `config_loader.py` 第 337~344 行，`load_settings()` 主动按 `type == 'ds2'` 把伺服设备从普通执行器里拆分了出来，分别放入 `settings['servos']` 和 `settings['actuators']`。这样后面的 `actuators.py` 和 `control_commands_v2.py` 就能一眼区分普通开关/PWM 设备与 DS2 伺服，走各自独立的总线、控制协议和并发分支。
- **Q2：如果 `config.yaml` 启动校验通过了，是不是就说明现场所有硬件接线和串口都正常了？**
  - **答**：不是！`config_loader.py` 只做静态配置的结构、类型、数值范围和引用关系检查，**不打开任何串口、不连 MQTT、也不探测硬件在不在**。硬件通信验证是在后续 `main.py` 的初始化和实际运行阶段才发生的。
- **Q3：代码中为什么特意写 `if not isinstance(config['runtime'][key], bool):`？**
  - **答**：防止运维人员在 YAML 里误把 `dry_run: false` 写成带引号的字符串 `dry_run: 'false'`。在 Python 中非空字符串 `'false'` 做真假判断会被当成 `True`，会导致运行模式完全搞反。强制要求真正的布尔类型能彻底杜绝这类事故。
