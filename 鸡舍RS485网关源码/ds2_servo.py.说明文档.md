# `ds2_servo.py` 超详细零基础代码说明文档

> **原文件**：[ds2_servo.py](ds2_servo.py)（共 688 行，全项目最长、最底层的硬件协议文件）  
> **硬件对象**：DS2 系列交流伺服驱动器（挂在树莓派 `/dev/ttyUSB0`，串口格式固定 `19200 baud, 8E1`，挡板从站 `1`、小窗从站 `2`）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`ds2_servo.py` 是 **DS2 伺服驱动器的纯底层 Modbus RTU 通信与寄存器控制库**，负责 CRC16 校验计算、二进制补码转换、串口收发与抗干扰残帧过滤、Modbus `0x03/0x06/0x10` 帧构造，以及向 DS2 驱动器的各功能参数寄存器（P02/P0B/P0C/P0D/P10）发送使能、停止、读取状态、PP 位置模式和 PV 速度模式指令。

**通俗类比**：如果把 `ds2_controller.py` 比作“懂鸡舍业务的工地监工”，那 `ds2_servo.py` 就是**手握伺服驱动器厚厚一本寄存器手册的底层通信工程师**：
- 它根本不知道自己拉的是挡板还是小窗；
- 它只精通两件事：
  1. **ModbusRTU 类（收发员）**：把“读/写某号寄存器”打包成二进制十六进制报文、算好 CRC16 防错码发上 RS485 总线，并从嘈杂的串口字节流里精准捞出属于自己这台从站的有效回执帧；
  2. **DS2Servo 类（驱动器操作员）**：背熟了 DS2 驱动器的全部秘密地址（哪个地址切 Modbus 模式、哪个地址禁止刷 EEPROM、哪个地址写目标脉冲、哪个地址开使能、哪个地址读转速和报警码），按严格顺序发命令让电机安全启停。

---

## 二、上下游调用关系

### 2.1 谁调用了 `ds2_servo.py`？
1. **[ds2_controller.py](ds2_controller.py)**（L8）：导入 `DS2Config` 和 `DS2Servo`，是本文件的主要业务调用者（在项目运行中主要使用 `move_relative_pulse`、`stop`、`safe_stop_disable`、`read_speed_rpm`、`read_position_pulse`、`read_fault_code`、`read_status`）。
2. **[relay_controller.py](relay_controller.py)**（L13）：**仅导入 `crc16_modbus` 函数**，复用标准 Modbus CRC16 校验算法。
3. **[y1900b_poller.py](y1900b_poller.py)**（L20）：**仅导入 `crc16_modbus` 函数**，复用标准 Modbus CRC16 校验算法。

### 2.2 `ds2_servo.py` 调用了谁？
只依赖 Python 标准库和 `pyserial`，不导入项目其他任何文件：
- `from __future__ import annotations`（L9）：让类型标注（如 `list[int]`、`int | None`）延迟求值，提升不同 Python 3 版本兼容性；
- `from dataclasses import dataclass`（L11）：用来定义 `DS2Config` 参数配置类；
- `import time`（L12）：用于串口延时（`sleep`）和超时判断（`time.time()`）；
- `import serial`（L13）：第三方库 `pyserial`（来自 `python3-serial`），直接读写 Linux 串口设备。

---

## 三、核心技术词典：DS2 寄存器地址与控制字全表（第 355~396 行）

答辩时老师如果指着代码问“这些 `0x0B07`、`0x100E`、`507`、`511` 都是什么意思？”，直接照这张表回答：

### 3.1 驱动器寄存器地址常量（`DS2Servo` 类属性）

| 代码常量名 | 十六进制地址 | 驱动器手册参数号 | 读写类型 | 含义与数据格式 |
| :--- | :---: | :---: | :---: | :--- |
| `P02_00_CONTROL_MODE`（L356） | `0x0200` | P02-00 | 写 16 位 | 驱动器主控制模式；写 `9`（`MODE_MODBUS`）进入 Modbus 总线控制模式。 |
| `P0B_00_SPEED_RPM`（L359） | `0x0B00` | P0B-00 | 读 16 位有符号 | 电机当前实际转速（单位 `rpm`，补码支持正反转负值）。 |
| `P0B_07_POSITION`（L360） | `0x0B07` | P0B-07 | 读 32 位有符号 | 电机当前位置反馈（占 2 个连续 16 位寄存器：**低 16 位在前，高 16 位在后**，补码支持负数）。 |
| `P0B_22_FAULT_CODE`（L361） | `0x0B22` | P0B-34 | 读 16 位无符号 | 驱动器当前故障码（十进制 `34` = 十六进制 `0x22`，故地址 `0x0B22`；`0` 表示无故障）。 |
| `P0C_13_WRITE_EEPROM`（L364） | `0x0C0D` | P0C-13 | 写 16 位 | 通信写参数是否同时存进 EEPROM（`0`=不写 EEPROM 保护芯片寿命，`1`=写 EEPROM；`13` = `0x0D`）。 |
| `P0D_01_FAULT_RESET`（L367） | `0x0D01` | P0D-01 | 写 16 位 | 故障复位寄存器（写 `1` 请求清报警）。 |
| `P0D_08_CONTROL_WORD`（L368） | `0x0D08` | P0D-08 | 写 16 位 | **Modbus 总线运动控制字**（下达相对运动、绝对运动、点动、停止、急停、复位触发）。 |
| `P0D_17_FORCE_IO_ENABLE`（L369） | `0x0D11` | P0D-17 | 写 16 位 | 强制数字输入 IO（强制 DI）总使能（写 `1` 允许用通信替代物理使能端子；`17` = `0x11`）。 |
| `P0D_18_FORCE_DI_VALUE`（L370） | `0x0D12` | P0D-18 | 写 16 位 | 强制 DI 输入位数值（本项目使能写 `507`，断使能写 `511`；`18` = `0x12`）。 |
| `P10_03_RUN_MODE`（L373） | `0x1003` | P10-03 | 写 16 位 | 总线运行子模式：`1` = `PP`（位置模式），`3` = `PV`（速度模式）。 |
| `P10_14_PP_TARGET_POSITION`（L374） | `0x100E` | P10-14 | 写 32 位有符号 | 位置模式目标位置脉冲（相对增量或绝对目标，低字在前；`14` = `0x0E`）。 |
| `P10_25_PP_SPEED`（L375） | `0x1019` | P10-25 | 写 32 位 | 位置模式运行速度（指令单位/秒，低字在前；`25` = `0x19`）。 |
| `P10_27_PP_ACCEL`（L376） | `0x101B` | P10-27 | 写 32 位 | 位置模式加速度（可选；`27` = `0x1B`）。 |
| `P10_29_PP_DECEL`（L377） | `0x101D` | P10-29 | 写 32 位 | 位置模式减速度（可选；`29` = `0x1D`）。 |
| `P10_42_PV_SPEED`（L378） | `0x102A` | P10-42 | 写 32 位 | 速度模式（点动）目标速度（`42` = `0x2A`）。 |

### 3.2 控制字与使能值常量（第 381~396 行）
- **运行模式**：`MODE_MODBUS = 9`、`RUN_MODE_PP = 1`（位置模式）、`RUN_MODE_PV = 3`（速度模式）。
- **控制字 `P0D-08`**：`CW_RESET = 0`（清控制字，准备下一次上升沿触发）、`CW_RELATIVE_MOVE = 1`（相对运动）、`CW_ABSOLUTE_MOVE = 3`（绝对运动）、`CW_JOG_PLUS = 16`（正向点动）、`CW_JOG_MINUS = 32`（反向点动）、`CW_STOP = 256`（正常停止）、`CW_ESTOP = 512`（软件急停，**不能替代物理急停按钮**）。
- **强制 DI 值 `P0D-18`**：`DI_ENABLE = 507`（二进制 `111111011`，把第 2 位拉低触发低有效伺服使能 SON）、`DI_DISABLE = 511`（二进制 `111111111`，全拉高取消使能）。*(依赖驱动器端 DI 极性配置)*

---

## 四、逐段代码超详细拆解（从第 1 行到第 688 行）

### 第 1 段：基础字节运算与校验工具（第 21~56 行）
1. **`crc16_modbus(data: bytes) -> bytes`（L21~33）**：
   - **全项目被 3 个模块共用的核心校验函数**（DS2、继电器、Y1900B 都调它）！
   - 标准 Modbus RTU CRC-16 算法：初值 `0xFFFF`，对输入每个字节异或进 `crc`，循环 8 次（最低位是 1 就右移 1 位再异或多项式 `0xA001`，否则只右移 1 位）；最后按 Modbus 规范返回 **`[低字节, 高字节]`** 2 个字节。用于检测 RS485 线路干扰导致的错码。
2. **`hexstr(data: bytes) -> str`（L39~40）**：把原始二进制字节变成人类可读的大写十六进制字符串（如 `"01 03 0B 07 00 02 77 EE"`），用于打印 TX/RX 调试日志。
3. **`to_s16(value: int) -> int`（L46~48）** 与 **`to_s32(value: int) -> int`（L54~56）**：
   - **零基础解释（什么是二进制补码？）**：串口传过来的是无符号正数（例如 16 位 `0~65535`），但转速和位置可能是负数！硬件约定最高位（第 15 位 `0x8000` 或第 31 位 `0x80000000`）是符号位：如果是 `1`，减去 `65536`（`0x10000`）或 `4294967296`（`0x100000000`）就还原成真实负数（如 `0xFFFF → -1`）。

---

### 第 2 段：底层配置数据类 `class DS2Config`（第 63~85 行）
用 `@dataclass` 集中保存所有默认参数（`ds2_controller.py` 会用 YAML 覆盖前 4 个串口参数，其余保留默认值）：

| 参数名 | 默认值 | 含义与作用 |
| :--- | :---: | :--- |
| `port` | `"/dev/ttyUSB0"` | Linux 串口设备节点路径 |
| `slave_id` | `1` | Modbus 从站地址（挡板=1，小窗=2） |
| `baudrate` | `19200` | 波特率 |
| `timeout` | `0.08` | 单次 `ser.read()` 超时秒数（`ds2_controller` 会从 YAML 覆盖为 `1.0`） |
| `pulses_per_motor_rev` | `10000` | 电机转一圈对应的指令脉冲数（仅给通用相对转角 `angle_to_pulse` 用，**本项目 `move_to_angle` 不用它，改用端点标定**） |
| `gear_ratio` | `1.0` | 机械减速比（同上，仅给通用 `angle_to_pulse` 用） |
| `default_position_speed` | `2000` | PP 位置模式缺省速度（指令单位/秒） |
| `default_jog_speed` | `1000` | PV 点动模式缺省速度 |
| `max_speed` | `20000` | 软件速度安全上限（指令单位/秒，注意 `device_map.yaml` 配的是 `5000`） |
| `min_pulse` / `max_pulse` | `-2000000` / `2000000` | 软件单次脉冲指令上下限（**不是**机械硬限位！） |
| `write_eeprom` | `False` | 通信写参数时不写入 EEPROM，保护驱动器存储器寿命 |

---

### 第 3 段：底层串口通信类 `class ModbusRTU`（第 93~346 行）

1. **打开、关闭与清缓存（L96~128）**：
   - `__init__(self, cfg)`：以固定 `bytesize=8, parity=serial.PARITY_EVEN (偶校验), stopbits=1` 打开串口，等待 0.2s 后调用 `drain()`；
   - `drain()`（L118~128）：每次新事务前睡 `0.30s` → 清空串口接收/发送缓存 → 再睡 `0.03s`，防止上一条延迟到达的旧回复干扰本次通信（注：这使单次 Modbus 事务自带 ~0.41s 基础开销）。
2. **4 个报文构造方法（L135~201）**：
   - `build_read(addr, count)`（L135~145）：功能码 `0x03`，8 字节读保持寄存器请求帧；
   - `build_write_one(addr, value)`（L150~161）：功能码 `0x06`，8 字节写单个 16 位寄存器请求帧；
   - `build_write_multi(addr, regs)`（L166~185）：功能码 `0x10`，连续写多个 16 位寄存器（头部 7 字节 + 每寄存器 2 字节 + 2 字节 CRC）；
   - **`build_write_i32_low_high(addr, value)`（L190~201，极重要！）**：把 32 位有符号整数写入连续 2 个寄存器。负数先加 `2^32` 转补码，再拆成 `low = value & 0xFFFF`（低 16 位）和 `high = (value >> 16) & 0xFFFF`（高 16 位），按 **`[low, high]` 低字在前**交给 `build_write_multi`！例如 `50000 = 0x0000C350` 写成两个寄存器 `C350` 和 `0000`。
3. **抗干扰流式帧提取 `_extract_one_valid_frame(buf)` 与超时等待 `read_valid_frame(...)`（L208~300）**：
   - **为什么这么写？** RS485 半双工串口偶尔会有电磁干扰杂字节、分包到达（一次 `read` 只收到半帧）或者上一条超时后迟到的旧帧。
   - `_extract_one_valid_frame(buf)` 在字节缓冲 `buf` 里逐字节滑动扫描：
     - 首字节不是当前 `slave_id` → 删掉首字节继续找；
     - 识别功能码推断预期帧长：异常帧（`func & 0x80`）长 `5` 字节、`0x03` 读响应长 `5 + buf[2]` 字节、`0x06/0x10` 写响应固定 `8` 字节、不认识的功能码丢弃首字节；
     - 缓冲还没收齐 `frame_len` → 返回 `None` 等下一次读串口凑齐；
     - 收齐后重新算 CRC16 比对末尾 2 字节 → 通过就切出来返回，CRC 不对就滑动删 1 字节继续找！
   - `read_valid_frame(expected_len, expected_func, timeout=2.0)` 在 2 秒截止时间内循环读串口并调用提取器：
     - 收到匹配当前请求功能的 **Modbus 异常帧**（如功能码 `0x86` 表示 `0x06` 出错）→ 立刻抛 `RuntimeError("Modbus exception response: ...")`；
     - 收到功能码和长度都匹配的正常帧 → 返回该帧；
     - 收到其他迟到旧帧 → 记入 `discarded` 列表丢弃；
     - 超时仍未收到 → 抛 `TimeoutError` 并把残留缓冲和丢弃帧全打印出来便于排错！
4. **事务封装与读写接口（L307~346）**：
   - `transact(frame, expected_len, label="")`：`drain()` → 写入 + `flush()` → `read_valid_frame()` → 有 `label` 时打印 TX/RX 十六进制 → `sleep(0.08)` 后返回响应帧；
   - `read_regs(addr, count, label="")`：调 `0x03`，从 `resp[3:]` 每 2 字节按高字节在前拼成 16 位无符号整数列表返回；
   - `write_one(addr, value, label="")`：调 `0x06`，期望 8 字节响应；
   - `write_i32(addr, value, label="")`：调 `0x10` 低字在前写 2 个寄存器，期望 8 字节响应。

---

### 第 4 段：驱动器控制核心类 `class DS2Servo`（第 354~688 行）

1. **生命周期与 `with` 上下文协议（L400~419）**：
   - `__init__` 创建 `self.mb = ModbusRTU(cfg)` 打开串口；
   - `__enter__` / `__exit__` 支持 `with DS2Servo(cfg) as servo:` 写法，退出代码块时自动关闭串口（**注意**：`__exit__` 只关串口，不会自动发停机或断使能，所以 `ds2_controller.py` 另写了 `finally: servo.safe_stop_disable()`）。
2. **模式配置方法（L426~464）**：
   - `set_write_eeprom(enable)`：写 `P0C-13` 控制是否刷 EEPROM；
   - `prepare_common()`：公共 3 步前置配置 → ① 设 EEPROM 策略（0 不写）；② `P02-00 = 9` 切 Modbus 模式；③ `P0D-17 = 1` 开启强制 DI 使能；
   - `configure_pp(speed, accel, decel)`：校验速度 → `prepare_common()` → `P10-03 = 1`（PP 位置模式）→ 写 `P10-25` 速度（以及可选的加减速 `P10-27/29`）；
   - `configure_pv(speed)`：校验速度 → `prepare_common()` → `P10-03 = 3`（PV 速度模式）→ 写 `P10-42` 点动速度。
3. **使能、停机、断使能与清故障（L471~507）**：
   - `enable()`：写 `P0D-18 = 507`；
   - `disable()`：写 `P0D-18 = 511`（仅断伺服使能，**非切断主电源**）；
   - `stop()`：写 `P0D-08 = 256`（停机），再写 `0` 复位控制字；
   - `emergency_stop()`：写 `P0D-08 = 512`（软件总线急停）；
   - `safe_stop_disable()`（L496~501）：循环依次调用 `self.stop()` 和 `self.disable()`，即使其中一个通信失败也 `except` 打印后继续尝试另一个，尽力保安全；
   - `reset_fault()`：写 `P0D-01 = 1` 清报警（本项目运行时未自动调用，需人工确认故障原因后再清）。
4. **状态读取（L514~541）**：
   - `read_speed_rpm()`：读 `P0B-00` 1 个寄存器并 `to_s16()`；
   - `read_position_pulse()`：读 `P0B-07` 2 个寄存器，按**低字在前**合成 `raw = (regs[1] << 16) | regs[0]` 再 `to_s32()`；
   - `read_fault_code()`：读 `P0B-34`（`0x0B22`）1 个寄存器；
   - `read_status()`：依次调用上面 3 个方法拼成 `{"speed_rpm": ..., "position_pulse": ..., "fault_code": ...}`。
5. **通用换算、安全校验与超时估算（L548~581）**：
   - `angle_to_pulse()` / `pulse_to_angle()`：按电机每转脉冲数和齿轮比做通用相对转角换算（当前鸡舍业务走 `ds2_controller.angle_to_position`，不走这两个）；
   - `_check_pulse_range(pulse)`：检查是否在 `[-2000000, 2000000]` 内；
   - `_check_speed_range(speed)`：检查是否在 `[1, 20000]` 内；
   - **`_estimate_timeout(pulse, speed)`（L578~581）**：按公式 $\max\big(15.0,\ \frac{|\text{pulse}|}{\text{speed}} \times 4.0 + 15.0\big)$ 估算等待停止的超时上限（例如走 `20000` 脉冲、速度 `5000` → `20000/5000*4 + 15 = 31` 秒）。
6. **等待停止与三大运动执行方法（L588~688）**：
   - **`wait_until_stopped(timeout_s=15.0, speed_threshold=2)`（L588~605）**：在超时前每 0.2s 读一次 `read_status()`；一旦发现 `fault_code != 0` 立刻抛 `RuntimeError`；一旦 `abs(speed_rpm) <= 2` 认为电机已停下并返回最后状态；超时抛 `TimeoutError`。
   - **`move_relative_pulse(pulse, speed=None, wait=True)`（L610~631，项目主用！）**：
     1. 检查脉冲范围 → `safe_stop_disable()` 睡 0.2s（确保干净起点）；
     2. `configure_pp(speed)` → `enable()` 上使能；
     3. 写 `P10-14 = pulse`（32 位相对增量）→ 写控制字 `P0D-08 = 1` 启动相对运动 → 等 0.15s → 写 `P0D-08 = 0` 复位控制字；
     4. 若 `wait=True`（默认）：估算超时、等 0.5s 让电机起速，再调 `wait_until_stopped()` 等它停稳返回状态。
   - **`move_relative_angle(...)`（L636~639）**、**`move_absolute_pulse(...)`（L644~664，写 `CW_ABSOLUTE_MOVE = 3`）**、**`jog(direction, duration_s, speed)`（L671~688，PV 模式按时间正反点动）**：通用底层接口，方便单独在台架测试伺服（鸡舍正常云端运行主要通过 `ds2_controller` 调用 `move_relative_pulse`）。

---

## 五、如果你想修改 `ds2_servo.py`：常见修改点

1. **想提高或降低软件允许的最大伺服速度（默认 `20000`）**：
   - 修改 L78 `DS2Config.max_speed`。
2. **想减少每次通信的等待延迟以加快挡板/小窗响应速度**：
   - 注意 L122 `drain()` 里的 `time.sleep(0.30)` 和 L321 的 `time.sleep(0.08)`，这两处是为现场 RS485 抗干扰留的稳定余量；若要调小必须先在现场实测不能丢帧或串帧！
3. **更换了不同品牌的伺服驱动器**：
   - 需要对照新驱动器的 Modbus 手册全面修改 L356~396 的寄存器地址、模式值、控制字及 32 位高低字序。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么代码里 16 位寄存器内部是“高字节在前”，而 32 位位置/速度却是“低 16 位字在前、高 16 位字在后”？**
  - **答**：这是 DS2 伺服驱动器硬件手册规定的字序（俗称 **CDAB / 小端字序、大端字节序**）：每个 16 位寄存器内部遵守标准 Modbus 大端（高字节在前），但 32 位整数拆成两个连续寄存器时，低 16 位存低地址寄存器、高 16 位存高地址寄存器。因此写入 `build_write_i32_low_high()` 用 `[low, high]`，读取 `read_position_pulse()` 用 `(regs[1] << 16) | regs[0]`。
- **Q2：为什么每次配置驱动器前都要写 `P0C-13 = 0`（`write_eeprom=False`）？**
  - **答**：伺服驱动器内部的 EEPROM 闪存有擦写寿命限制（通常约 10 万次）。鸡舍运行期间可能每天调节几十上百次挡板和小窗，如果不关闭 EEPROM 写入，频繁修改目标位置和速度参数会把驱动器 EEPROM 写坏。
- **Q3：`read_valid_frame` 为什么要写复杂的字节滑动扫描，而不是直接 `ser.read(expected_len)`？**
  - **答**：工业现场 RS485 总线存在电机启停干扰、分包到达或前一帧延迟响应。直接定长读取一旦多出一个干扰字节就会整帧错位失败；通过逐字节滑动检查“从站号 + 功能码推算长度 + CRC16 校验”并丢弃非预期旧帧，能极大提高现场通信鲁棒性。
