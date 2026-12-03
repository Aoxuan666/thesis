#!/usr/bin/env python3

# ============================================================================
# 工程模块说明
# 模块定位：DS2 伺服驱动器 Modbus RTU 通信及运动指令底层驱动。；包含
# CRC16、报文构造、有效响应帧提取、寄存器读写、伺服使能/停止、位置模式和速度模式操作。；本模块包含直接写驱动器寄存器的代码；任何真实运动测试都必须先核对驱动器型号、串口参数、从站地址、机械行程和急停条件。
# ============================================================================
# 延迟解释类型注解，便于使用 list[int]、int | None 等表达；serial 是 pyserial 库，负责真实串口收发。
from __future__ import annotations

from dataclasses import dataclass
import time
import serial



# 01  基础字节处理与 CRC 校验
# 字节、寄存器以及有符号补码是后续 Modbus 数据编解码的基础。
# 工程说明：计算 Modbus RTU CRC16，返回低字节在前、高字节在后的两字节校验码。
# CRC16 用于检验报文传输错误，不是加密或身份认证；初始值 0xFFFF，多项式反向表示 0xA001。
def crc16_modbus(data: bytes) -> bytes:
    crc = 0xFFFF
    for b in data:
        # 把当前字节异或进入 CRC 寄存器，每字节再进行8次移位运算。
        crc ^= b
        for _ in range(8):
            # 检查最低位；为1时右移后异或多项式，否则仅右移。
            if crc & 1:
                crc = (crc >> 1) ^ 0xA001
            else:
                crc >>= 1
    # Modbus RTU CRC 低字节先发送，高字节后发送；&0xFF 截取低8位。
    return bytes([crc & 0xFF, (crc >> 8) & 0xFF])



# 工程说明：将二进制报文转换为便于日志查看的两位大写十六进制字符串。
# 将每字节格式化为两位大写十六进制，空格连接，供 TX/RX 日志阅读。
def hexstr(data: bytes) -> str:
    return " ".join(f"{b:02X}" for b in data)



# 工程说明：将 16 位无符号寄存器值按二进制补码解释为有符号整数。
# 16位补码最高位为符号位；例如 0xFFFF 转为 -1。
def to_s16(value: int) -> int:
    value &= 0xFFFF
    return value - 0x10000 if value & 0x8000 else value



# 工程说明：将 32 位无符号组合值按二进制补码解释为有符号整数。
# 32位补码最高位为符号位；先掩码限制位宽，再按符号位还原负数。
def to_s32(value: int) -> int:
    value &= 0xFFFFFFFF
    return value - 0x100000000 if value & 0x80000000 else value



# 02  串口与运动参数
# 数据类集中保存默认串口和运动限制；项目业务控制器会覆盖部分默认值。
# 工程说明：DS2 串口、从站、脉冲换算、默认速度、速度/脉冲限制和 EEPROM 写入策略的数据配置类。
@dataclass
# dataclass 配置对象：端口、地址、串口超时、脉冲换算和运动限制；业务层会覆盖部分默认值。
class DS2Config:
    port: str = "/dev/ttyUSB0"
    slave_id: int = 1
    baudrate: int = 19200
    timeout: float = 0.08

    # 默认每电机一圈10000指令脉冲；实际必须与驱动器电子齿轮/机械配置一致，gear_ratio 用于通用角度换算。
    pulses_per_motor_rev: int = 10000
    gear_ratio: float = 1.0

    # PP/PV 默认速度及软件上限以驱动器指令单位每秒表示，不是 rpm。
    default_position_speed: int = 2000
    default_jog_speed: int = 1000
    max_speed: int = 20000

    # 软件脉冲数边界不是挡板/小窗机械硬限位；不要仅依赖它保护机构。
    min_pulse: int = -2000000
    max_pulse: int = 2000000

    # 默认不让常规参数写入 EEPROM，减少频繁写入造成的存储器磨损；具体行为由驱动器参数 P0C-13 决定。
    write_eeprom: bool = False



# 03  串口生命周期与缓冲区管理
# 底层通信对象负责收发和数据清理，不负责 MQTT 或业务设备映射。
# 工程说明：DS2 底层 Modbus RTU 通信类，负责串口生命周期、报文构造、响应帧筛选及寄存器读写。
# 串口通信层不识别业务设备角度，只接收寄存器地址、数值及期望响应格式。
class ModbusRTU:

    # 工程说明：按 DS2Config 打开 pyserial 串口，固定使用 8E1，并在打开后清理残留数据。
    def __init__(self, cfg: DS2Config):
        self.cfg = cfg
        # 实际打开指定 USB-RS485 设备，固定8数据位、偶校验、1停止位；此构造不是模拟路径。
        self.ser = serial.Serial(
            port=cfg.port,
            baudrate=cfg.baudrate,
            bytesize=8,
            parity=serial.PARITY_EVEN,
            stopbits=1,
            timeout=cfg.timeout,
        )
        time.sleep(0.2)
        self.drain()


    # 工程说明：关闭底层串口连接。
    def close(self) -> None:
        self.ser.close()


    # 工程说明：在新事务前等待并清理输入/输出缓冲区，降低旧响应残留对本次收发的干扰。
    # 每次事务前清理残留缓冲并等待，降低旧帧干扰；会增加通信耗时，不能视为严格实时控制。
    def drain(self) -> None:
        """
        Clear stale serial data before a new Modbus transaction.
        """
        time.sleep(0.30)
        self.ser.reset_input_buffer()
        try:
            self.ser.reset_output_buffer()
        except Exception:
            pass
        time.sleep(0.03)


    # 04  读写请求帧的构造
    # 0x03 读取保持寄存器、0x06 写单寄存器、0x10 写多个寄存器；每个寄存器内部高字节在前。
    # 工程说明：构造功能码 0x03 的保持寄存器读取请求，并附加 CRC16。
    # 0x03 请求由从站号、功能码、地址高低字节、数量高低字节、CRC组成；count 是寄存器数量。
    def build_read(self, addr: int, count: int) -> bytes:
        frame = bytes([
            self.cfg.slave_id,
            0x03,
            # 地址右移8位并掩码得到高字节，下一字节取低8位；每个寄存器内部按高字节在前编码。
            (addr >> 8) & 0xFF,
            addr & 0xFF,
            (count >> 8) & 0xFF,
            count & 0xFF,
        ])
        return frame + crc16_modbus(frame)


    # 工程说明：构造功能码 0x06 的单寄存器写请求，并附加 CRC16。
    # 0x06 单寄存器写请求长度8字节（含CRC），value 经16位掩码保留低16位。
    def build_write_one(self, addr: int, value: int) -> bytes:
        value &= 0xFFFF
        frame = bytes([
            self.cfg.slave_id,
            0x06,
            # 地址右移8位并掩码得到高字节，下一字节取低8位；每个寄存器内部按高字节在前编码。
            (addr >> 8) & 0xFF,
            addr & 0xFF,
            (value >> 8) & 0xFF,
            value & 0xFF,
        ])
        return frame + crc16_modbus(frame)


    # 工程说明：构造功能码 0x10 的多寄存器写请求，按寄存器高字节在前编码数据区。
    # 0x10 连续写多个寄存器，payload 为数据区，每个寄存器2字节，count 与 len(payload) 分别表示寄存器数和字节数。
    def build_write_multi(self, addr: int, regs: list[int]) -> bytes:
        payload = bytearray()
        for reg in regs:
            reg &= 0xFFFF
            # 一个16位寄存器拆成高/低字节；跨两个寄存器的字序由调用者决定。
            payload += bytes([(reg >> 8) & 0xFF, reg & 0xFF])

        count = len(regs)
        frame = bytes([
            self.cfg.slave_id,
            0x10,
            # 地址右移8位并掩码得到高字节，下一字节取低8位；每个寄存器内部按高字节在前编码。
            (addr >> 8) & 0xFF,
            addr & 0xFF,
            (count >> 8) & 0xFF,
            count & 0xFF,
            len(payload),
        ]) + bytes(payload)

        return frame + crc16_modbus(frame)


    # 工程说明：将 32 位数值拆为低 16 位和高 16 位，按该项目 DS2 串口案例要求的低字在前顺序写入。
    # 32位值拆成低16位、再高16位；与寄存器内部高字节在前是两个不同的字节/字顺序概念。
    def build_write_i32_low_high(self, addr: int, value: int) -> bytes:
        """
        DS2 485 case uses low 16-bit first, high 16-bit second for 32-bit values.
        Example: 50000 = 0x0000C350 is written as C350 0000.
        """
        # 对负数加2的32次方得到补码；本函数只负责编码，运动值范围由上层检查。
        if value < 0:
            value = (1 << 32) + value
        low = value & 0xFFFF
        high = (value >> 16) & 0xFFFF
        # 例如50000=0x0000C350，按 C350 0000 两个寄存器写入，沿用项目字序。
        return self.build_write_multi(addr, [low, high])


    # 05  响应帧筛选与超时处理
    # 按从站号、功能码、长度及 CRC 识别响应；不能仅凭字节到达判定事务成功。
    # 工程说明：从接收缓冲区中寻找当前从站的完整有效帧；根据功能码判断帧长并校验 CRC，丢弃不匹配字节。
    # 在可变 bytearray 中逐字节寻找匹配当前从站的完整帧；找到后删除已消费内容，供后续扫描。
    def _extract_one_valid_frame(self, buf: bytearray) -> bytes | None:
        while buf:
            # 地址不符则丢弃首字节并重新扫描；没有足够字节时保留缓冲等待后续数据。
            if buf[0] != self.cfg.slave_id:
                del buf[0]
                continue

            if len(buf) < 2:
                return None

            func = buf[1]

            # 功能码最高位为1时视为异常帧，长度5；0x03 长度为5+数据字节数，0x06/0x10 固定8。
            if func & 0x80:
                frame_len = 5
            elif func == 0x03:
                if len(buf) < 3:
                    return None
                frame_len = 5 + buf[2]
            elif func in (0x06, 0x10):
                frame_len = 8
            else:
                del buf[0]
                continue

            # 未收齐返回 None，而非立即报错；外层继续读串口。
            if len(buf) < frame_len:
                return None

            candidate = bytes(buf[:frame_len])
            # 最后两个字节与重新计算的 CRC 比较；CRC错则移动一个字节继续寻找帧边界。
            if candidate[-2:] == crc16_modbus(candidate[:-2]):
                del buf[:frame_len]
                return candidate

            del buf[0]

        return None


    # 工程说明：在超时时间内持续读取并筛选响应帧；匹配功能码和长度才返回，匹配的 Modbus 异常响应则抛出异常。
    # 多次读取并筛选响应，expected_func/expected_len 来自当前请求；默认事务等待2秒，单次串口读取也可能消耗时间。
    def read_valid_frame(
        self,
        expected_len: int,
        expected_func: int,
        timeout: float = 2.0,
    ) -> bytes:
        """
        Wait for a response frame matching current request.
        Delayed old frames are discarded.
        """
        buf = bytearray()
        discarded: list[str] = []
        # 以系统墙钟计算截止时间，不是 monotonic；串口 read 阻塞可能令实际等待略超期限。
        deadline = time.time() + timeout

        while time.time() < deadline:
            chunk = self.ser.read(64)
            if chunk:
                buf.extend(chunk)

            while True:
                before_len = len(buf)
                frame = self._extract_one_valid_frame(buf)

                if frame is None:
                    # 如果没有提取帧且缓冲长度未变，停止内层扫描，避免对同一段未完成数据无限循环。
                    if len(buf) == before_len:
                        break
                    continue

                func = frame[1]

                # 功能码最高位为1时视为异常帧，长度5；0x03 长度为5+数据字节数，0x06/0x10 固定8。
                if func & 0x80:
                    # 清除异常标志位得到原功能码；匹配当前请求则抛出 Modbus 异常，否则丢弃。
                    normal_func = func & 0x7F
                    if normal_func == expected_func:
                        raise RuntimeError(f"Modbus exception response: {hexstr(frame)}")
                    discarded.append(hexstr(frame))
                    continue

                # 只凭从站、CRC、功能码和长度匹配，并未核对写响应寄存器地址/值；不能彻底排除同类迟到旧帧。
                if func == expected_func and len(frame) == expected_len:
                    return frame

                discarded.append(hexstr(frame))

        raise TimeoutError(
            f"No valid response frame for func=0x{expected_func:02X}. "
            f"Buffer={hexstr(bytes(buf))}. Discarded={discarded}"
        )


    # 06  完整事务及寄存器读写接口
    # 先清理缓冲区，再发送请求并匹配响应；有标签时打印 TX/RX 供调试。
    # 工程说明：执行一次 Modbus 请求/响应事务：清缓冲、写请求、等待有效响应，并可打印 TX/RX 十六进制报文。
    # 一个串口请求/响应周期：清缓冲、写入、flush 等待发送、读响应，最后可打印十六进制日志。
    def transact(self, frame: bytes, expected_len: int, label: str = "") -> bytes:
        self.drain()
        self.ser.write(frame)
        self.ser.flush()

        expected_func = frame[1]
        # 返回通过当前筛选条件的响应，不代表机械动作已经完成。
        resp = self.read_valid_frame(expected_len=expected_len, expected_func=expected_func)

        if label:
            print(f"\n[{label}]")
            print("TX:", hexstr(frame))
            print("RX:", hexstr(resp))

        time.sleep(0.08)
        return resp


    # 工程说明：读取指定数量寄存器并将响应数据区按 16 位无符号数解析为列表。
    # 0x03 响应前三字节是从站、功能码、数据长度；取数据区并按每两字节组成16位寄存器。
    def read_regs(self, addr: int, count: int, label: str = "") -> list[int]:
        expected_len = 5 + count * 2
        resp = self.transact(self.build_read(addr, count), expected_len, label)
        data = resp[3:3 + count * 2]
        regs: list[int] = []
        for i in range(0, len(data), 2):
            regs.append((data[i] << 8) | data[i + 1])
        return regs


    # 工程说明：通过单寄存器写入方法写入一个寄存器。
    # 构造0x06报文并期望8字节响应；没有返回值，异常由上层捕获。
    def write_one(self, addr: int, value: int, label: str = "") -> None:
        self.transact(self.build_write_one(addr, value), 8, label)


    # 工程说明：通过低字在前的多寄存器写入方法写入 32 位参数。
    # 通过0x10写两个连续寄存器，沿用低字在前顺序。
    def write_i32(self, addr: int, value: int, label: str = "") -> None:
        self.transact(self.build_write_i32_low_high(addr, value), 8, label)



# 07  驱动器功能码与控制字
# 常量定义软件访问的寄存器地址及控制值；现场参数和机械行程应与项目配置匹配。
# 工程说明：DS2 驱动器寄存器级控制类，定义控制模式、运行模式、控制字和状态寄存器，并封装伺服操作。
# 在 ModbusRTU 之上封装驱动器专用参数与动作。下列十六进制常量是寄存器地址或控制值，不是 GPIO 编号。
class DS2Servo:
    # P02-00 控制模式寄存器；9 表示 Modbus 总线模式。
    P02_00_CONTROL_MODE = 0x0200

    # P0B-00 实际转速、P0B-07 位置反馈；P0B-34 故障码的十进制参数序号34换算十六进制22，故地址0x0B22。
    P0B_00_SPEED_RPM = 0x0B00
    P0B_07_POSITION = 0x0B07
    P0B_22_FAULT_CODE = 0x0B22

    # P0C-13 通讯写入是否更新 EEPROM，默认配置选择不更新。
    P0C_13_WRITE_EEPROM = 0x0C0D

    # P0D 组辅助功能：故障复位、总线控制字、强制 IO 使能与 DI 输入值。
    P0D_01_FAULT_RESET = 0x0D01
    P0D_08_CONTROL_WORD = 0x0D08
    P0D_17_FORCE_IO_ENABLE = 0x0D11
    P0D_18_FORCE_DI_VALUE = 0x0D12

    # P10 组运行模式及目标位置、速度、加减速参数；PP 为位置模式，PV 为速度模式。
    P10_03_RUN_MODE = 0x1003
    P10_14_PP_TARGET_POSITION = 0x100E
    P10_25_PP_SPEED = 0x1019
    P10_27_PP_ACCEL = 0x101B
    P10_29_PP_DECEL = 0x101D
    P10_42_PV_SPEED = 0x102A

    # 驱动器模式值：9总线模式、1 PP、3 PV；与寄存器地址不同。
    MODE_MODBUS = 9
    RUN_MODE_PP = 1
    RUN_MODE_PV = 3

    # 总线控制字含相对/绝对位置、正负点动、停止、急停、复位等；值来自原代码，未修改。
    CW_RELATIVE_MOVE = 1
    CW_ABSOLUTE_MOVE = 3
    CW_JOG_PLUS = 16
    CW_JOG_MINUS = 32
    CW_STOP = 256
    CW_ESTOP = 512
    CW_RESET = 0

    # 强制 DI 的项目使能值507与断使能值511，依赖驱动器输入功能与极性配置；不能脱离现场配置判断安全。
    DI_ENABLE = 507
    DI_DISABLE = 511


    # 工程说明：按 DS2Config 打开 pyserial 串口，固定使用 8E1，并在打开后清理残留数据。
    def __init__(self, cfg: DS2Config):
        self.cfg = cfg
        self.mb = ModbusRTU(cfg)


    # 工程说明：关闭底层串口连接。
    def close(self) -> None:
        self.mb.close()


    # 工程说明：支持 with 语句，返回当前 DS2Servo 实例。
    # 支持 with DS2Servo(...) as servo，返回当前实例；退出时关闭串口，并不自动执行停止断使能。
    def __enter__(self) -> "DS2Servo":
        return self


    # 工程说明：退出 with 语句时关闭 Modbus 串口连接。
    # 上下文退出包括正常和异常退出；本方法只关闭串口。
    def __exit__(self, exc_type, exc, tb) -> None:
        self.close()


    # 08  EEPROM 策略与 PP/PV 模式配置
    # 准备总线控制模式、强制 DI 和目标运行模式；保持原有驱动器参数写入顺序。
    # 工程说明：设置驱动器 EEPROM 写入许可位；是否允许写 EEPROM 由 DS2Config.write_eeprom 控制。
    # P0C-13=0/1 控制参数写入策略，避免频繁存储；不表示修改了所有 EEPROM 内容。
    def set_write_eeprom(self, enable: bool) -> None:
        self.mb.write_one(
            self.P0C_13_WRITE_EEPROM,
            1 if enable else 0,
            f"P0C-13={'1 EEPROM' if enable else '0 no EEPROM'}",
        )


    # 工程说明：设置 Modbus 控制模式并启用强制 DI 控制相关配置，为后续 PP/PV 操作准备驱动器。
    # 先设置 EEPROM 策略，再设 Modbus 模式与强制 DI，使 PP/PV 后续命令具有共同前置配置。
    def prepare_common(self) -> None:
        self.set_write_eeprom(self.cfg.write_eeprom)
        self.mb.write_one(self.P02_00_CONTROL_MODE, self.MODE_MODBUS, "P02-00=9 Modbus mode")
        self.mb.write_one(self.P0D_17_FORCE_IO_ENABLE, 1, "P0D-17=1 force DI enable")


    # 工程说明：配置位置模式 PP，设置运行模式、位置速度及可选加减速参数。
    # 速度缺省用 default_position_speed，先检查边界，再写运行模式与速度，只有提供 accel/decel 时才写对应寄存器。
    def configure_pp(self, speed: int | None = None, accel: int | None = None, decel: int | None = None) -> None:
        speed = speed if speed is not None else self.cfg.default_position_speed
        self._check_speed_range(speed)
        self.prepare_common()
        self.mb.write_one(self.P10_03_RUN_MODE, self.RUN_MODE_PP, "P10-03=1 PP position mode")
        self.mb.write_i32(self.P10_25_PP_SPEED, speed, f"P10-25={speed} PP speed")

        if accel is not None:
            self.mb.write_i32(self.P10_27_PP_ACCEL, accel, f"P10-27={accel} PP accel")
        if decel is not None:
            self.mb.write_i32(self.P10_29_PP_DECEL, decel, f"P10-29={decel} PP decel")


    # 工程说明：配置速度模式 PV，并写入点动/速度运行给定。
    # PV 速度模式写入 P10-42，正反方向由后续控制字决定。
    def configure_pv(self, speed: int | None = None) -> None:
        speed = speed if speed is not None else self.cfg.default_jog_speed
        self._check_speed_range(speed)
        self.prepare_common()
        self.mb.write_one(self.P10_03_RUN_MODE, self.RUN_MODE_PV, "P10-03=3 PV speed mode")
        self.mb.write_i32(self.P10_42_PV_SPEED, speed, f"P10-42={speed} PV speed")


    # 09  使能、停止、断使能与故障复位
    # 这些方法写驱动器控制寄存器；safe_stop_disable 尝试多个动作但不保证每次都成功。
    # 工程说明：向强制 DI 值寄存器写入使能值，使伺服进入使能状态。
    # 发送使能请求，不能作为机械机构已安全准备好的独立确认。
    def enable(self) -> None:
        self.mb.write_one(self.P0D_18_FORCE_DI_VALUE, self.DI_ENABLE, "P0D-18=507 enable")


    # 工程说明：向强制 DI 值寄存器写入断使能值。
    # 发送断使能请求；并非切断驱动器主回路电源。
    def disable(self) -> None:
        self.mb.write_one(self.P0D_18_FORCE_DI_VALUE, self.DI_DISABLE, "P0D-18=511 disable")


    # 工程说明：写入停止控制字并随后写入控制字复位值。
    # 写停止控制字后复位控制字；复位不是清除驱动器故障。
    def stop(self) -> None:
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_STOP, "P0D-08=256 stop")
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_RESET, "P0D-08=0 reset")


    # 工程说明：写入紧急停止控制字；该寄存器操作不替代现场独立急停回路。
    # 软件总线急停控制字，不等价于独立硬件急停或安全继电器。
    def emergency_stop(self) -> None:
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_ESTOP, "P0D-08=512 emergency stop")


    # 工程说明：依次尝试 stop 和 disable；单项失败会打印信息并继续尝试另一项。
    # 依次调用 stop 和 disable，单项异常只打印并继续；函数正常返回不保证两项均成功。
    def safe_stop_disable(self) -> None:
        for fn in (self.stop, self.disable):
            try:
                fn()
            except Exception as exc:
                print("Safe action failed, continue:", exc)


    # 工程说明：向故障复位寄存器写入复位命令。
    # 仅发故障复位请求，不判断报警原因是否已排除。
    def reset_fault(self) -> None:
        self.mb.write_one(self.P0D_01_FAULT_RESET, 1, "P0D-01=1 fault reset")


    # 10  驱动器状态读取
    # 分别读取速度、位置和故障码；组合状态字典不是同一瞬间的原子采样。
    # 工程说明：读取转速寄存器并转换为有符号 16 位 RPM 值。
    # 读取一个16位寄存器，补码转有符号 rpm，正负用于方向。
    def read_speed_rpm(self) -> int:
        regs = self.mb.read_regs(self.P0B_00_SPEED_RPM, 1, "Read P0B-00 speed rpm")
        return to_s16(regs[0])


    # 工程说明：读取两个位置寄存器，按低字在前组合为 32 位有符号位置脉冲。
    # 两个16位寄存器按低字在前组合，to_s32 处理负位置；业务标定也使用该单位。
    def read_position_pulse(self) -> int:
        regs = self.mb.read_regs(self.P0B_07_POSITION, 2, "Read P0B-07 position")
        raw = (regs[1] << 16) | regs[0]
        return to_s32(raw)


    # 工程说明：读取驱动器故障码寄存器并返回数值。
    # P0B-34 对应地址0x0B22，读取实际故障码，0 在上层被视为无故障。
    def read_fault_code(self) -> int:
        regs = self.mb.read_regs(self.P0B_22_FAULT_CODE, 1, "Read P0B-34 fault code")
        return regs[0]


    # 工程说明：组合读取转速、位置脉冲和故障码，形成状态字典。
    # 三次串口读取依次获得速度、位置和故障，不是原子状态采样。
    def read_status(self) -> dict:
        return {
            "speed_rpm": self.read_speed_rpm(),
            "position_pulse": self.read_position_pulse(),
            "fault_code": self.read_fault_code(),
        }


    # 11  脉冲换算与运动限制
    # 此处为电机转角和脉冲的换算；机构 0°～90° 标定由 ds2_controller 另行处理。
    # 工程说明：根据每转脉冲数和齿轮比，将角度换算为相对脉冲量。
    # 通用相对角度换算：角度/360 × 每转指令数 × 齿轮比；区别于 ds2_controller 的机构端点插值。
    def angle_to_pulse(self, angle_deg: float) -> int:
        pulse = angle_deg / 360.0 * self.cfg.pulses_per_motor_rev * self.cfg.gear_ratio
        return int(round(pulse))


    # 工程说明：根据每转脉冲数和齿轮比，将脉冲量换算为角度。
    # 上述换算的逆过程，只有脉冲数和齿轮比与实际一致时才有物理意义。
    def pulse_to_angle(self, pulse: int) -> float:
        return pulse * 360.0 / (self.cfg.pulses_per_motor_rev * self.cfg.gear_ratio)


    # 工程说明：检查运动脉冲是否落在 DS2Config 定义的安全范围内。
    # 检查指令数是否在软件范围；不判断真实当前位置加增量后是否碰到机械限位。
    def _check_pulse_range(self, pulse: int) -> None:
        if pulse < self.cfg.min_pulse or pulse > self.cfg.max_pulse:
            raise ValueError(
                f"Pulse {pulse} out of safety range "
                f"[{self.cfg.min_pulse}, {self.cfg.max_pulse}]"
            )


    # 工程说明：检查速度给定是否处于 1 至 max_speed 范围。
    # 正速度且不超 max_speed；单位为指令单位每秒，而非 rpm。
    def _check_speed_range(self, speed: int) -> None:
        if speed < 1 or speed > self.cfg.max_speed:
            raise ValueError(f"Speed {speed} out of range [1, {self.cfg.max_speed}]")


    # 工程说明：根据运动脉冲量和速度估算等待超时，并设置最小等待时间。
    # 以绝对脉冲量/速度估计时间，再乘4并加15秒缓冲；非实际到位保证。
    def _estimate_timeout(self, pulse: int, speed: int | None) -> float:
        speed = abs(speed if speed is not None else self.cfg.default_position_speed)
        speed = max(speed, 1)
        return max(15.0, abs(pulse) / speed * 4.0 + 15.0)


    # 12  等待停止与运动执行
    # 根据速度及故障反馈判断停止，低速判定不等于已到指定机械位置。
    # 工程说明：周期读取驱动器状态；检测故障码并判断转速是否低于阈值，超时仍未停止则抛出 TimeoutError。
    # 周期读取状态，非零故障即异常；速度绝对值不超过2rpm则返回，未额外判断位置到达位。
    def wait_until_stopped(self, timeout_s: float = 15.0, speed_threshold: int = 2) -> dict:
        # 以系统墙钟计算截止时间，不是 monotonic；串口 read 阻塞可能令实际等待略超期限。
        deadline = time.time() + timeout_s
        last_status = {}

        while time.time() < deadline:
            last_status = self.read_status()

            if last_status["fault_code"] != 0:
                raise RuntimeError(f"DS2 fault during wait: {last_status}")

            # 速度低于阈值只是停止判据，不代表目标位置正确；业务层另查最终位置误差。
            if abs(last_status["speed_rpm"]) <= speed_threshold:
                return last_status

            time.sleep(0.20)

        raise TimeoutError(f"DS2 did not stop within {timeout_s}s. Last status={last_status}")


    # 工程说明：执行相对位置运动：先停止/断使能，再配置 PP、使能、写入目标脉冲和相对运动控制字，按需等待停止。
    # 相对运动目标为当前位置增量；先检查脉冲范围，尝试停止断使能后配置 PP、使能、下发目标及控制字。
    def move_relative_pulse(self, pulse: int, speed: int | None = None, wait: bool = True) -> dict:
        self._check_pulse_range(pulse)

        self.safe_stop_disable()
        time.sleep(0.2)

        self.configure_pp(speed=speed)
        self.enable()

        # 写相对目标增量；下一句控制字启动，随后复位控制字。等待并不保证到位，需要读取反馈。
        self.mb.write_i32(self.P10_14_PP_TARGET_POSITION, pulse, f"P10-14={pulse} relative target")
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_RELATIVE_MOVE, "P0D-08=1 relative move")
        time.sleep(0.15)
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_RESET, "P0D-08=0 reset")

        # 默认等待停止，False 则只读取当前状态后返回；底层运动方法自身未统一使用 finally 断使能。
        if wait:
            timeout_s = self._estimate_timeout(pulse, speed)
            time.sleep(0.5)
            return self.wait_until_stopped(timeout_s=timeout_s)

        return self.read_status()


    # 工程说明：将角度换算为相对脉冲后调用 move_relative_pulse。
    # 先按电机脉冲和齿轮比换算相对角度，再复用相对位置运动；非挡板端点标定方法。
    def move_relative_angle(self, angle_deg: float, speed: int | None = None, wait: bool = True) -> dict:
        pulse = self.angle_to_pulse(angle_deg)
        print(f"Angle {angle_deg} deg -> relative pulse {pulse}")
        return self.move_relative_pulse(pulse, speed=speed, wait=wait)


    # 工程说明：执行绝对位置运动：配置 PP、使能、写入绝对目标位置和绝对运动控制字，按需等待停止。
    # 直接使用绝对目标位置，控制字不同于相对运动；超时估算使用 target_pulse 本身而不是实际位移差。
    def move_absolute_pulse(self, target_pulse: int, speed: int | None = None, wait: bool = True) -> dict:
        self._check_pulse_range(target_pulse)

        self.safe_stop_disable()
        time.sleep(0.2)

        self.configure_pp(speed=speed)
        self.enable()

        self.mb.write_i32(self.P10_14_PP_TARGET_POSITION, target_pulse, f"P10-14={target_pulse} absolute target")
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_ABSOLUTE_MOVE, "P0D-08=3 absolute move")
        time.sleep(0.15)
        self.mb.write_one(self.P0D_08_CONTROL_WORD, self.CW_RESET, "P0D-08=0 reset")

        # 默认等待停止，False 则只读取当前状态后返回；底层运动方法自身未统一使用 finally 断使能。
        if wait:
            timeout_s = self._estimate_timeout(target_pulse, speed)
            time.sleep(0.5)
            return self.wait_until_stopped(timeout_s=timeout_s)

        return self.read_status()


    # 13  速度模式点动
    # 指定方向、运行时长和速度，结束后调用停止并读取状态。
    # 工程说明：按 plus/minus 选择点动控制字，配置 PV 速度模式并使能，持续指定时间后停止并读取状态。
    # 选择正向/负向点动，配置 PV 并使能，按 duration_s 等待后发送停止；该方法未用 finally 确保异常时停机。
    def jog(self, direction: str, duration_s: float, speed: int | None = None) -> dict:
        if direction not in ("plus", "minus"):
            raise ValueError("direction must be 'plus' or 'minus'")

        self.safe_stop_disable()
        time.sleep(0.2)

        self.configure_pv(speed=speed)
        self.enable()

        command = self.CW_JOG_PLUS if direction == "plus" else self.CW_JOG_MINUS
        self.mb.write_one(self.P0D_08_CONTROL_WORD, command, f"P0D-08={command} jog {direction}")

        time.sleep(duration_s)

        self.stop()
        time.sleep(0.3)
        return self.read_status()
