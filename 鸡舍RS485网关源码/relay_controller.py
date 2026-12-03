"""Verified ZS-DO-R-5A-16 Modbus RTU relay control."""

# ============================================================================
# 工程模块说明
# 模块定位：ZS-DO-R-5A-16 RS485 继电器模块的 Modbus RTU 写控制。；负责 Y1—Y16 通道号校验、单寄存器写入报文构造、CRC16
# 校验码附加及响应回读比对。；代码固定要求 38400 baud、8N1；配置不符合时会直接拒绝执行。
# ============================================================================

# 模块导读：本文件将逻辑继电器点位转换成 Modbus RTU 写单寄存器报文，通过 RS485 串口发送。上层负责判断能否真实控制，本模块没有 dry_run 参数。
import threading

# 复用 ds2_servo 中的 CRC16 函数，仅复用校验算法，不意味着继电器是 DS2 伺服设备。
from ds2_servo import crc16_modbus


# 0x06 为 Modbus 写单个保持寄存器功能码；以下通道和开关值是本继电器模块的约定，不应泛化到所有设备。
WRITE_SINGLE_REGISTER = 0x06
# 有效通道编号为 1 至 16；Y1 映射到地址 0，Y16 映射到地址 15。
CHANNEL_MIN = 1
CHANNEL_MAX = 16
# ON/OFF 对应写入 16 位数值 1/0，不是直接操作树莓派 GPIO。
ON_VALUE = 0x0001
OFF_VALUE = 0x0000
# RLock 为可重入互斥锁，模块内共享；串口事务串行执行，避免本模块多个线程交叉发送。它不自动约束其他进程或不使用该锁的模块。
_RELAY_LOCK = threading.RLock()



# 01  继电器通道编号检查
# 逻辑通道 Y1～Y16 对应编号 1～16，随后转换为从零开始的寄存器地址。
# 工程说明：将 Y1~Y16 字符串转换为从 1 开始的通道号，并拒绝超出范围或格式不正确的值。
# 输入通道名称（如 Y1），返回整数编号；此函数不访问串口。
def channel_number(channel):
    # 首先检查字符串类型与大写 Y 前缀，避免对无效对象切片。
    if not isinstance(channel, str) or not channel.startswith('Y'):
        raise ValueError('继电器通道必须使用 Y1~Y16 格式')
    # channel[1:] 取 Y 后面的字符，int 转整数；转换失败时统一抛出 ValueError。
    try:
        number = int(channel[1:])
    except ValueError as exc:
        raise ValueError('继电器通道必须使用 Y1~Y16 格式') from exc
    # 链式比较检查上下界；不合规时不继续构造报文。原代码允许 int 可解析的部分非标准拼写，如 Y01。
    if not CHANNEL_MIN <= number <= CHANNEL_MAX:
        raise ValueError('继电器通道必须使用 Y1~Y16 格式')
    return number



# 02  Modbus RTU 写入报文
# 将从站号、功能码、寄存器地址和写入值编码成字节，再附加 CRC。
# 工程说明：将继电器通道转换为从 0 开始的寄存器地址，构造功能码 0x06 写单寄存器报文并附加 CRC16。
# slave_id 是 Modbus 从站地址，channel 是输出通道，enabled 的真假决定写入值；返回 bytes 类型完整请求帧。
def build_write_frame(slave_id, channel, enabled):
    number = channel_number(channel)
    # 寄存器地址从 0 开始，而物理通道从 1 开始，因此减 1。
    address = number - 1
    # 三元表达式选择 ON_VALUE 或 OFF_VALUE；这里不读取继电器当前状态。
    value = ON_VALUE if enabled else OFF_VALUE
    # 请求帧主体共 6 字节：从站地址、功能码、寄存器高低字节、写入值高低字节。
    payload = bytes((
        slave_id,
        WRITE_SINGLE_REGISTER,
        # 右移 8 位取高字节，再与 0xFF 按位与保留低 8 位；下一行直接取原值的低字节。
        (address >> 8) & 0xFF,
        address & 0xFF,
        # 同样拆分 16 位写入值；Modbus 寄存器数据按高字节在前排列。
        (value >> 8) & 0xFF,
        value & 0xFF,
    ))
    # 拼接 CRC 校验字节形成完整 8 字节 RTU 帧；CRC 具体实现见 ds2_servo.py。
    return payload + crc16_modbus(payload)



# 03  串口事务与执行结果
# 在进程内共享继电器锁，检查总线参数、发送请求并核对响应；应答不是独立触点反馈。
# 工程说明：检查继电器总线固定参数 38400/8N1，打开串口发送写帧，并要求回读响应与请求帧完全一致。
# 真实串口操作：point 提供 bus/slave_id/channel；bus 提供端口和串口参数；serial_factory 可注入测试替身。直接调用此函数可能操作真实硬件。
def set_relay_state(point, bus, enabled, serial_factory=None):
    # 8N1 指 8 数据位、无校验 N、1 停止位；任何一个不符合既定配置即抛出异常。
    if bus['bytesize'] != 8 or str(bus['parity']).upper() != 'N' or bus['stopbits'] != 1:
        raise ValueError('ZS-DO-R-5A-16 总线必须保持已验证的 8N1 配置')
    # 波特率固定要求 38400；拒绝错误配置而不是自行修改设备通信参数。
    if int(bus['baudrate']) != 38400:
        raise ValueError('ZS-DO-R-5A-16 波特率必须保持已验证的 38400')

    # 未提供工厂时延迟导入 pyserial，并使用 serial.Serial；测试可传入模拟串口工厂而不连接设备。
    if serial_factory is None:
        import serial

        serial_factory = serial.Serial

    # 根据点位生成完整写帧；bool(enabled) 将输入转为真假值，非空字符串也会被视为 True，调用方应传入正确类型。
    frame = build_write_frame(point['slave_id'], point['channel'], bool(enabled))
    # with 自动获取并在退出时释放锁，覆盖打开串口、发送、接收和关闭过程。
    with _RELAY_LOCK:
        # 建立串口连接：port 为设备路径；baudrate 为波特率；bytesize/parity/stopbits 为帧格式；timeout 为读取超时秒数。
        connection = serial_factory(
            port=bus['port'],
            baudrate=int(bus['baudrate']),
            bytesize=int(bus['bytesize']),
            parity=str(bus['parity']).upper(),
            stopbits=int(bus['stopbits']),
            timeout=float(bus['timeout']),
        )
        # try/finally 确保成功打开的串口在读写结束或异常后都尝试关闭。
        try:
            # 清空上次遗留的接收数据，减少旧应答影响本次判断的可能。
            connection.reset_input_buffer()
            # 发送完整 Modbus 请求；flush 等待发送缓冲区完成输出，不代表从站已执行。
            connection.write(frame)
            connection.flush()
            # 读取与请求帧相同长度的应答（正常 8 字节）；超时可能只收到部分字节。
            response = connection.read(len(frame))
            # 0x06 正常响应应回显原请求；逐字节比较同时覆盖地址、功能码、寄存器、数值和 CRC。
            # 不一致时抛异常，日志信息使用 hex() 展示预期与实际报文；这不是独立的触点或负载物理状态反馈。
            if response != frame:
                raise RuntimeError(
                    f'继电器 Modbus 响应异常: expected={frame.hex()} actual={response.hex()}'
                )
        # 无论应答是否正确均关闭已建立的连接，避免持续占用串口。
        finally:
            connection.close()

    # 返回本次成功通过回显检查的操作信息，便于上层记录或构造状态回执；enabled 是请求目标，不是额外读取的真实触点状态。
    return {
        'bus': point['bus'],
        'slave_id': point['slave_id'],
        'channel': point['channel'],
        'enabled': bool(enabled),
        'register': channel_number(point['channel']) - 1,
        'function_code': WRITE_SINGLE_REGISTER,
    }
