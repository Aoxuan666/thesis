# `relay_controller.py` 超详细零基础代码说明文档

> **原文件**：[relay_controller.py](relay_controller.py)（共 133 行）  
> **硬件对象**：ZS-DO-R-5A-16 型 16 路 RS485 继电器模块（连接树莓派 `/dev/ttyUSB2`，固定 `38400 baud, 8N1`，从站号 `1`，实际接有 `Y1` 加热/模拟泵、`Y2` 湿帘、`Y3` 灯带、`Y4~Y6` 三组风机供电）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`relay_controller.py` 是 **RS485 继电器板的底层通信驱动**，负责把“打开/关闭通道 `Y1~Y16`”翻译成标准 **Modbus RTU 0x06 写单寄存器**的 8 字节二进制报文，排队锁住串口发给继电器板，并把继电器板回传的 8 字节原样核对一遍，确认没发丢没传错。

**通俗类比**：就像一个**严格按规矩打电话遥控电闸的电工**：
1. 先核对电话线路参数（必须是 `38400 8N1`，错一个就拒绝拨打）；
2. 把“把 Y3 灯带合闸”翻译成 8 个数字组成的电报码（含防错验证码 CRC16）；
3. 锁上电话间门（`_RELAY_LOCK`，防止高温保护、低温保护和云端指令同时抢这根线说话串音）；
4. 拿起听筒清空杂音 → 念出 8 字节指令 → 等对面把 8 个字节**一字不差复述一遍**（回显核对）才算成功，说完立刻挂断释放串口。

---

## 二、上下游调用关系

### 2.1 谁调用了 `relay_controller.py`？
1. **[main.py](main.py)**（L42、L303、L336）：
   - `initialize_real_fans()`：开机先把 `Y4/Y5/Y6`（风机供电）写 `False`（OFF）；
   - `initialize_heater_off()`：开机先把 `Y1`（`heater_01`）写 `False`（OFF）。
2. **[actuators.py](actuators.py)**（L64、L112、L261、L273、L282、L285）：
   - `execute_fan_plan()` 第二阶段控制风机供电继电器；
   - `execute()` 控制单组风机供电或普通继电器（`heater_01`、`wetpad_01`、`light_01`）。

### 2.2 `relay_controller.py` 调用了谁？
- `import threading`（L10）：提供可重入互斥锁 `threading.RLock()`，防止本进程多个线程同时读写 `/dev/ttyUSB2`。
- `from ds2_servo import crc16_modbus`（L13）：**仅仅复用 CRC16-Modbus 校验码计算函数**！不要误以为继电器和 DS2 伺服共用驱动或共用总线，它们只是都用标准 Modbus RTU，所以借用同一段算校验码的代码。
- `import serial`（L89 延迟导入）：来自系统包 `python3-serial`（`pyserial`），操作真实 Linux 串口 `/dev/ttyUSB2`。

---

## 三、模块常量与全局锁词典（第 17~25 行）

| 常量/变量名 | 取值 | 含义与作用 |
| :--- | :--- | :--- |
| `WRITE_SINGLE_REGISTER`（L17） | `0x06`（十进制 6） | Modbus RTU 标准功能码：**写单个保持寄存器**。 |
| `CHANNEL_MIN` / `CHANNEL_MAX`（L19~20） | `1` / `16` | 继电器板有效物理通道编号范围 `Y1` ~ `Y16`（共 16 路）。 |
| `ON_VALUE`（L22） | `0x0001`（整数 1） | 写入寄存器代表“继电器吸合（ON）”的 16 位数值。 |
| `OFF_VALUE`（L23） | `0x0000`（整数 0） | 写入寄存器代表“继电器断开（OFF）”的 16 位数值。 |
| `_RELAY_LOCK`（L25） | `threading.RLock()` | **模块级串口互斥锁**。因为高温保护线程（控 Y4~Y6）、低温保护线程（控 Y1）和云端调度线程（控 Y2/Y3/Y4~Y6）都可能同时发继电器指令，共用这把锁让串口事务严格串行，绝不撞车！（注：它只锁本 Python 进程内的线程，管不了外部其他程序抢串口。） |

---

## 四、逐段代码超详细拆解（从第 1 行到第 133 行）

### 第 1 段：继电器通道编号解析 `channel_number(channel)`（第 33~45 行）
- **输入参数**：`channel` — 来自 `device_map.yaml` 的通道名字符串（如 `'Y1'`、`'Y6'`）。
- **返回值**：整数通道号（`1` ~ `16`）。
- **逐行拆解**：
  1. L35~36：检查必须是字符串且以大写 `'Y'` 开头，否则抛 `ValueError`；
  2. L38~41：`channel[1:]` 表示切片去掉开头的 `'Y'`（例如 `'Y6'` 变成 `'6'`），用 `int()` 转成整数；转失败抛 `ValueError`；
  3. L43~44：检查 `1 <= number <= 16`，超界抛 `ValueError`；合法则返回 `number`。

---

### 第 2 段：构造 8 字节 Modbus RTU 写报文 `build_write_frame(slave_id, channel, enabled)`（第 53~71 行）
- **输入参数**：
  - `slave_id`：Modbus 从站地址（`device_map.yaml` 中为 `1`）；
  - `channel`：逻辑通道名（`'Y1'`~`'Y16'`）；
  - `enabled`：布尔值，`True` 表示吸合（ON），`False` 表示断开（OFF）。
- **返回值**：完整 8 字节 `bytes` 请求帧。
- **零基础看懂位运算与报文结构（举例：从站 1、打开通道 `Y3` 灯带）**：
  1. **通道号转寄存器地址（L54~56）**：`number = channel_number('Y3')` 得到 `3`；因为继电器硬件寄存器地址从 `0` 开始数，所以 `address = number - 1 = 2`（`Y1→0`、`Y2→1`、`Y3→2`、`Y4→3`、`Y5→4`、`Y6→5`）。
  2. **选择写入值（L58）**：`enabled=True` → `value = 0x0001`；`False` → `0x0000`。
  3. **拼出 6 字节主体 `payload`（L60~69）**：
     - 字节 0：`slave_id` → `0x01`
     - 字节 1：`WRITE_SINGLE_REGISTER` → `0x06`
     - 字节 2：`(address >> 8) & 0xFF`（右移 8 位取 16 位地址的**高 8 位**）→ `0x00`
     - 字节 3：`address & 0xFF`（保留**低 8 位**）→ `0x02`
     - 字节 4：`(value >> 8) & 0xFF`（写入值高字节）→ `0x00`
     - 字节 5：`value & 0xFF`（写入值低字节）→ `0x01`
  4. **拼上 2 字节 CRC16 校验码（L71）**：`payload + crc16_modbus(payload)` → 得到完整 8 字节帧 `01 06 00 02 00 01 E9 CA`（其中最后两字节 `E9 CA` 是 CRC16，低字节在前高字节在后）。

---

### 第 3 段：串口收发事务 `set_relay_state(point, bus, enabled, serial_factory=None)`（第 79~133 行）
- **重要警示**：本函数**没有 `dry_run` 检查**！上层（`main.py` / `actuators.py`）必须先检查授权，一旦调用本函数就会立刻操作真实串口！
- **全部 4 个输入参数详解**：

| 参数名 | 从哪来 / 指代谁 | 类型 | 作用 |
| :--- | :--- | :--- | :--- |
| `point` | `device_map.yaml` 中单个继电器点位字典 | `dict`，含 `bus`、`slave_id`、`channel` | 决定发给哪个从站、哪一路通道。 |
| `bus` | `config.yaml` 中 `rs485_buses['relay']` | `dict`，含 `port`、`baudrate`、`bytesize`、`parity`、`stopbits`、`timeout` | 决定打开哪个串口设备节点及通信参数。 |
| `enabled` | 上层目标开关状态 | `bool` | `True`=开（ON），`False`=关（OFF）。 |
| `serial_factory` | 默认 `None`（测试时可传入假串口类） | 可调用对象或 `None` | 方便单元测试在不插真继电器板时验证报文和逻辑。 |

- **返回值（L126~133）**：成功通过回显校验后返回操作摘要字典：
  ```python
  {
      'bus': 'relay',
      'slave_id': 1,
      'channel': 'Y3',
      'enabled': True,      # 本次请求的目标值（非独立触点实测）
      'register': 2,        # 底层寄存器地址 (通道号-1)
      'function_code': 6,   # 0x06
  }
  ```
- **7 步执行流程逐行拆解**：
  1. **硬核串口格式校验（L81~85）**：强制核对 `bytesize==8, parity=='N', stopbits==1` 且 `baudrate==38400`；任何一个不符直接抛 `ValueError`，拒绝拿错的波特率乱发乱码。
  2. **准备串口类（L88~91）**：未传 `serial_factory` 时延迟 `import serial` 并使用 `serial.Serial`。
  3. **生成 8 字节请求帧（L94）**：调用 `build_write_frame(...)`。
  4. **加锁打开串口（L96~105）**：`with _RELAY_LOCK:` 获取模块全局锁，打开 `/dev/ttyUSB2`。
  5. **清空旧缓冲 → 写 → 等发出 → 读 8 字节回显（L107~114）**：
     - `connection.reset_input_buffer()`：清掉串口里可能残留的垃圾字节；
     - `connection.write(frame)` + `connection.flush()`：把 8 字节推上 RS485 总线；
     - `response = connection.read(len(frame))`：在 `timeout`（1 秒）内读取 8 字节响应。
  6. **严格逐字节回显比对（L117~120）**：按 Modbus RTU 规范，`0x06` 写单寄存器成功时，从站必须把收到的 8 字节请求**原封不动回显回来**！代码用 `if response != frame:` 一次性校验了从站号、功能码、寄存器地址、写入值、长度和 CRC；不一致（如超时读到空字节或通信受干扰）立刻抛 `RuntimeError` 并把期望和实际十六进制报文打印出来。
  7. **`finally` 必关串口（L122~123）**：无论成功还是抛异常，立刻 `connection.close()` 释放串口，离开 `with _RELAY_LOCK:` 自动解锁。

---

## 五、如果你想修改 `relay_controller.py`：常见修改点

1. **换了一块波特率是 `9600` 的新型号 RS485 继电器板**：
   - 除了改 `config.yaml` 的 `rs485_buses.relay.baudrate`，还必须修改本文件 L84 的 `if int(bus['baudrate']) != 38400:`！
2. **换了一块使用 Modbus 功能码 `0x05`（写单个线圈，ON=`0xFF00`）的继电器板**：
   - 需修改 L17 `WRITE_SINGLE_REGISTER = 0x05` 和 L22 `ON_VALUE = 0xFF00`。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么通道 `Y1` 对应的寄存器地址是 `0` 而不是 `1`？**
  - **答**：ZS-DO-R-5A-16 继电器板壳体丝印从 `Y1` 编号到 `Y16`（1-based），而其 Modbus 协议内部保持寄存器地址是从 `0x0000` 到 `0x000F`（0-based），所以 `build_write_frame()` 第 56 行执行 `address = number - 1` 做换算。
- **Q2：如果 `set_relay_state` 返回成功了，能 100% 证明现场水泵/灯已经通电运行了吗？**
  - **答**：严格来说，回显校验通过只能证明**继电器板的 Modbus 通信芯片成功收到了 0x06 写命令并应答正确**，并不等同于检测了负载回路电流或触点物理吸合状态（例如外接 220V 空开跳闸或触点烧蚀时，RS485 通信仍会返回正常回显）。
