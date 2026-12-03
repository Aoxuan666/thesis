# `ds2_controller.py` 超详细零基础代码说明文档

> **原文件**：[ds2_controller.py](ds2_controller.py)（共 280 行）  
> **硬件对象**：两台 DS2 伺服电机 —— `baffle_01`（挡板，从站 ID=1，0°=224234 ↔ 90°=204234）和 `window_01`（小窗，从站 ID=2，0°=7500 ↔ 90°=0），共用 `/dev/ttyUSB0`（`19200, 8E1`）。  
> **与 `ds2_servo.py` 的分工**：本文件是**项目业务层**（懂鸡舍挡板/小窗 0°~90° 标定、懂模拟模式、懂闭环修正 3 次）；`ds2_servo.py` 是**通用底层驱动**（只懂 Modbus 寄存器、字节和脉冲）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`ds2_controller.py` 是 DS2 伺服驱动器的**项目级业务封装层**，负责把“把挡板/小窗开到 X 度”通过机械标定端点线性插值成伺服绝对位置值，检查真实控制授权与故障码，通过**最多 3 次读取当前位置 + 相对脉冲微调**实现闭环精准到位，并在每次运动结束或出错时尝试安全停止和断使能。

**通俗类比**：想象你在给一台精密电动窗帘下指令：
- 你只知道“把小窗开到 90°”（机构角度），但伺服电机脑子里只认编码器位置刻度（比如闭合在 `7500`，全开在 `0`）；
- `ds2_controller.py` 就是那个**拿着尺子现场监工的老师傅**：
  1. 先查标定本算出目标刻度（`angle_to_position`）；
  2. 先看电机有没有亮红灯故障（`read_fault`），有故障立刻停机拒绝干活；
  3. 拿尺子量一下现在在哪（`read_position`），算出还差多少步（`delta = target - current`）；
  4. 如果差值超过 50 个单位，就让底层工人 `DS2Servo` 走 `delta` 步；走完再量一次！最多连调 3 轮；
  5. 最后验收：没亮故障灯，且最终误差在 `±100` 个位置单位以内，才盖章“执行成功”！

---

## 二、上下游调用关系

### 2.1 谁调用了 `ds2_controller.py`？
- **[actuators.py](actuators.py)**（L10、L153~196）：
  - 在 `_execute_ds2()` 中调用 `build_ds2_controller(device, servos, rs485_buses, runtime, logger)` 造出一个 `DS2Controller` 实例，再按动作分别调用它的 `control_allowed`、`read_fault()`、`move_relative()`、`move_to_angle()`、`stop()`、`safe_stop_disable()`、`read_speed()`、`read_position()`。

### 2.2 `ds2_controller.py` 调用了谁？
- 唯一导入 **[ds2_servo.py](ds2_servo.py)**（L8）：`from ds2_servo import DS2Config, DS2Servo`。
  - `DS2Config`：把 YAML 串口配置转换成底层配置对象；
  - `DS2Servo`：通过 `with DS2Servo(cfg) as servo:` 打开串口执行底层寄存器读写，退出 `with` 自动关串口。

---

## 三、核心算法与类属性词典

### 3.1 机械标定线性插值公式（`angle_to_position`，第 16~37 行）
给定 `device['calibration']` 中的 4 个参数：
- `minimum = min_angle_deg`（固定 `0`）
- `maximum = max_angle_deg`（固定 `90`）
- `position_0 = position_at_0_deg`（挡板 `224234`，小窗 `7500`）
- `position_90 = position_at_90_deg`（挡板 `204234`，小窗 `0`）

换算公式（L35~37）：
$$\text{ratio} = \frac{\text{angle\_deg} - \text{minimum}}{\text{maximum} - \text{minimum}}, \quad \text{target\_position} = \text{round}\big(\text{position\_0} + \text{ratio} \times (\text{position\_90} - \text{position\_0})\big)$$

- **代入实算举例**：
  - 挡板开到 `90°`：`ratio = 1.0` → `224234 + 1.0 × (204234 - 224234) = 204234`；
  - 挡板开到 `45°`：`ratio = 0.5` → `224234 + 0.5 × (-20000) = 214234`；
  - 小窗开到 `90°`：`ratio = 1.0` → `7500 + 1.0 × (0 - 7500) = 0`；
  - 小窗闭到 `0°`：`ratio = 0.0` → `7500`。
- **关键特点**：即使 90° 的位置值比 0° 小（负斜率），公式自然兼容！如果端点还没标定（为 `None`），L31~32 直接抛 `ValueError('DS2 机械端点标定未完成，禁止真实运动')`。

### 3.2 `DS2Controller` 成员变量（第 55~61 行）

| 属性名 | 来源 / 类型 | 作用 |
| :--- | :--- | :--- |
| `self.device_name` | `'baffle_01'` 或 `'window_01'` | 逻辑设备名，用于日志与模拟结果。 |
| `self.device` | `settings['servos'][device_name]` | 该伺服的点位字典（含 `bus`、`slave_id`、`move_speed`、`calibration`）。 |
| `self.bus` | `settings['config']['rs485_buses']['ds2']` | DS2 串口参数字典（`/dev/ttyUSB0`, `19200`, `8E1`, `timeout=1`）。 |
| `self.dry_run` | `bool(runtime.get('dry_run', True))` | 是否模拟模式。 |
| `self.allow_real_control` | `bool(runtime.get('allow_real_control', False))` | 是否授权真实硬件控制。 |
| `self.logger` | 共享日志对象 | 打印模拟结果或清理异常堆栈。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 280 行）

### 第 1 段：工具函数 `angle_to_position` 与 `_value`（第 16~44 行）
1. **`angle_to_position(device, angle_deg)`（L16~37）**：检查 `angle_deg` 是非布尔数字 → 检查 `calibration` 字典与上下界 → 检查 `position_at_0_deg`/`position_at_90_deg` 都非 `None` → 线性插值取整返回目标绝对位置整数。
2. **`_value(result)`（L43~44）**：统一拆包器。因为模拟模式（`dry_run=True`）下 `read_position()` 返回的是字典 `{'dry_run': True, ..., 'value': None}`，而真实模式下返回的是纯整数（如 `204234`），这个函数把两种格式统一取出核心值。

---

### 第 2 段：授权检查、底层配置转换与模拟模板（第 51~103 行）
1. **`@property def control_allowed(self)`（L65~68）**：只要 `self.dry_run` 或 `self.allow_real_control` 任意一个为 `True`，就允许进入控制逻辑；当且仅当“既不是模拟模式，又没给真实授权”时返回 `False`。
2. **`_require_real_control(self)`（L73~75）**：在每条真正打开串口操作硬件的代码之前把关，如果 `not self.allow_real_control` 立刻抛 `RuntimeError`。
3. **`_driver_config(self)`（L80~88）**：强制检查串口格式必须是 **`8E1`**（8 数据位、偶校验 `E`、1 停止位），否则抛 `ValueError`；然后构造并返回 `DS2Config(port=..., slave_id=..., baudrate=..., timeout=...)`（其余如 `max_speed=20000`、`write_eeprom=False` 等沿用 `DS2Config` 默认值）。
4. **`_dry_run_result(self, operation, **parameters)`（L93~103）**：`**parameters` 把额外关键字参数全部收成字典并合并进返回值，打印 `DS2 DRY_RUN: ...` 日志后返回，不碰串口。

---

### 第 3 段：相对脉冲运动 `move_relative(self, pulse, speed)`（第 110~119 行）
- **参数**：`pulse`（相对当前位置的有符号脉冲增量，正负号决定方向）、`speed`（驱动器位置速度，单位：指令单位/秒，**不是 rpm**）。
- **逻辑**：
  - 模拟模式 → 返回 `_dry_run_result`；
  - 真实模式 → 验授权 → `with DS2Servo(self._driver_config()) as servo:` 打开串口，调用 `servo.move_relative_pulse(int(pulse), speed=int(speed))`；
  - **关键安全收尾（L118~119）**：用 `try ... finally: servo.safe_stop_disable()` 确保不管这次相对运动是正常跑完还是中途超时/报警抛异常，**都会尝试停止并给伺服断使能**，退出 `with` 后自动关闭串口！

---

### 第 4 段：核心闭环角度运动 `move_to_angle(self, angle_deg, speed)`（第 124~197 行）
这是本文件**最重要、最体现工程思维**的函数！逐行拆解：
1. **角度边界检查（L125~131）**：检查 `angle_deg` 是非布尔数字且在 `[min_angle_deg, max_angle_deg]`（即 `0~90`）内。
2. **模拟模式分支（L134~148）**：如果两个标定端点都不为空（`complete=True`），顺手用 `angle_to_position()` 算出 `target_position` 方便核对公式，但不开串口，`final_position` 和 `fault` 保持 `None`。
3. **真实模式 6 步闭环控制（L150~197）**：
   - **步骤 ① 验授权并查初始故障码（L150~156）**：读取 `fault = _value(self.read_fault())`；只要 `fault != 0`，先调 `safe_stop_disable()` 再抛 `RuntimeError('DS2 故障未清除，禁止角度运动: ...')`。
   - **步骤 ② 算绝对目标位置（L159）**：`target_position = angle_to_position(self.device, angle_deg)`。
   - **步骤 ③ 最多 3 轮位置反馈闭环修正循环（L160~170）**：
     - 每轮先调用 `self.read_position()` 读取驱动器**当前真实反馈位置** `current_position`；
     - 计算差值 `delta = target_position - current_position`（正负号自动决定正反转！）；
     - **循环收敛阈值 = `50`（L167~168）**：如果 `abs(delta) <= 50`（个位置指令单位，**不是 50 度！**），说明已经非常精准到位了，立刻 `break` 退出循环（如果第 1 轮就已经在 50 以内，则 `moved` 保持 `False`，完全不动电机，省磨损！）；
     - 否则标记 `moved = True`，调用 `self.move_relative(delta, int(speed))` 向目标逼近（每次相对运动完内部都会自动断使能），再进入下一轮重新量位置。
   - **步骤 ④ 运动后最终验收（L172~181）**：
     - 重新读一次 `final_position` 和 `final_fault`；
     - 若运动后出现故障（`final_fault != 0`）→ 调 `safe_stop_disable()` 并抛异常；
     - **最终合格容差 = `100`（L178~181）**：如果 `abs(final_position - target_position) > 100`，说明连调 3 次还没到目标（比如机械卡死），抛 `RuntimeError('DS2 未到目标位置: ...')`！
   - **步骤 ⑤ 返回详细验收报告（L182~189）**：返回 `requested_angle_deg`、`target_position`、`final_position`、`fault`、`already_at_target`（`= not moved`，告诉云端“原本就已经在目标位没动”还是“刚刚驱动到位”）。
   - **步骤 ⑥ 外层异常兜底安全停机（L191~197）**：以上任何一步抛异常，都会进入 `except Exception:` 再次尝试调用 `self.safe_stop_disable()`（连清理本身也包了 `try/except` 记日志，防止掩盖真正的原始报错），然后 `raise` 把原始异常继续抛给上层记入回执！

---

### 第 5 段：停止、断使能、状态读取与工厂函数（第 204~280 行）
1. **`stop(self)`（L204~211）**：写停止控制字并读回状态字典（不自动断使能）。
2. **`safe_stop_disable(self)`（L216~223）**：依次尝试停机 + 断使能并读回状态字典。
3. **`read_speed(self)`（L228~234）**：真实读转速（有符号 rpm）；模拟返回 `value=None`。
4. **`read_position(self)`（L239~245）**：真实读 32 位反馈位置指令脉冲；模拟返回 `value=None`。
5. **`read_fault(self)`（L250~256）**：真实读驱动器故障码寄存器；模拟返回 `value=None`。
6. **工厂函数 `build_ds2_controller(device_name, servos, rs485_buses, runtime, logger)`（L264~280）**：
   - `actuators.py` 通过它按名字创建控制器：检查设备是否在 `servos` 中存在 → 检查 `enabled` 是否为真 → 检查引用的 `bus` 是否存在 → 构造并返回 `DS2Controller` 对象。

---

## 五、如果你想修改 `ds2_controller.py`：常见修改点

1. **想放宽或收紧挡板/小窗的到位误差阈值（例如机械间隙较大导致偶尔报“未到目标位置”）**：
   - 调整 L167 的循环停止死区 `abs(delta) <= 50` 和 L178 的最终验收死区 `abs(final_position - target_position) > 100`，以及 L162 的最大修正次数 `range(3)`。
2. **注意**：修改机械 0°/90° 位置标定值、伺服运动速度 `move_speed`、从站号不需要改本文件，直接改 `device_map.yaml`！

---

## 六、答辩高频提问与标准回答

- **Q1：为什么 `move_to_angle` 不直接用底层 `DS2Servo.move_absolute_pulse()` 发绝对位置，而是用“读位置 + 最多 3 次相对脉冲 `move_relative`”？**
  - **答**：① 结合 `read_position()` 实时读反馈值算 `delta = target - current`，形成**软件位置闭环**，可以抵消机械传动回差或单次定位微小误差；② 如果当前就已经在目标 `±50` 单位内（`already_at_target=True`），完全不发运动指令，避免重复动作；③ 每次相对运动后自动 `safe_stop_disable()`，且运动结束再次校验最终误差 `≤100` 和故障码 `==0`，可靠性远高于盲发一次绝对脉冲。
- **Q2：代码里 `50` 和 `100` 两个数字是什么意思？为什么不设为一样的数？**
  - **答**：它们都是**驱动器位置指令单位**（不是角度！例如挡板全程 90° 跨度是 `20000` 个单位，50 约等于 `0.225°`，100 约等于 `0.45°`）。`50` 是循环内的**提前停止死区**（进入 50 以内就不再微调），`100` 是最终验收的**允许误差上界**（给电机断使能后的微小机械滑行留出余量，避免误报失败）。
- **Q3：为什么挡板 0°=224234 而 90°=204234（角度越大位置值反而越小），程序不会算反吗？**
  - **答**：不会。`angle_to_position()` 的插值公式是 `position_0 + ratio * (position_90 - position_0)`，当 `position_90 < position_0` 时斜率自然为负；随后 `delta = target_position - current_position` 会得出负数脉冲，底层 `ds2_servo.py` 用 32 位二进制补码把负数发给驱动器，电机就会朝反方向精准移动。
