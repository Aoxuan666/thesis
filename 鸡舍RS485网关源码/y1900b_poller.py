"""Background Y1900B polling and environment telemetry publishing."""

# ============================================================================
# 工程模块说明
# 模块定位：Y1900B 温湿度传感器后台轮询与环境遥测发布。；通过 RS485/Modbus RTU 读取每个传感器的两个保持寄存器，校验响应长度、从站地址、功能码、字节数和
# CRC。；模块汇总有效测点的平均温湿度，生成 environment.telemetry.v1 消息，并调用本地保护回调后向 MQTT 发布。
# ============================================================================

# 模块导读：main.py 创建并启动 Y1900BPoller；本文件负责 RS485 读取温湿度 → 汇总有效测点 → 本地保护回调 → MQTT 环境遥测发布。
# 采集不依赖云端控制消息触发。
import json
# threading 提供后台线程与停止事件；time.monotonic 用于计算经过时长；datetime/timezone 用于生成 UTC 时间戳。
import threading
# time 提供 monotonic 等时间函数，使用单调时钟计算轮询耗时。
import time
# datetime 与 timezone 用于构建 UTC 时间戳。
from datetime import datetime, timezone

# 复用 DS2 模块中的 Modbus CRC16 校验函数，与伺服动作控制本身无关。
from ds2_servo import crc16_modbus


# 0x03 为读保持寄存器功能码；这里读取 Y1900B 的两个连续寄存器。
READ_HOLDING_REGISTERS = 0x03
# START_ADDRESS 声明为 0，但当前构帧直接写入两个 0 字节，并没有引用此常量。
START_ADDRESS = 0
# 两个寄存器各 16 位，共 4 字节数据；正常响应帧为 9 字节。
REGISTER_COUNT = 2
# READ_ATTEMPTS=2 表示总共最多两次尝试（首次加一次重试），不是首次之后再重试两次。
READ_ATTEMPTS = 2
# 失败重试等待 0.2 秒；不同传感器之间等待 0.15 秒，均由停止事件的 wait 实现。
RETRY_DELAY_S = 0.2
INTER_SENSOR_DELAY_S = 0.15



# 01  Y1900B 读取请求与响应解码
# 使用 Modbus 功能码 0x03 读取两个寄存器，并按项目约定解释温湿度。
# 工程说明：构造指定 Y1900B 从站读取起始地址 0、连续两个保持寄存器的功能码 0x03 请求帧。
# 输入从站地址，输出完整 RTU 请求；不打开串口、不执行采集。
def _build_read_frame(slave_id):
    # 6 字节请求主体依次是从站地址、0x03、起始地址高/低字节（0/0）、数量高/低字节（0/2）。
    payload = bytes((slave_id, READ_HOLDING_REGISTERS, 0, 0, 0, REGISTER_COUNT))
    # 附加 CRC 字节得到 8 字节请求；CRC 的具体实现和排列见 ds2_servo.py。
    return payload + crc16_modbus(payload)



# 工程说明：校验响应长度、从站地址、功能码、数据字节数和 CRC，并将温度/湿度寄存器按 0.01 单位换算。
# 输入 response 字节串与预期从站地址，校验成功返回 (摄氏温度, 相对湿度百分数) 元组。
def _decode_response(response, slave_id):
    # 正常 9 字节 = 地址1 + 功能码1 + 数据字节数1 + 数据4 + CRC2；长度不符立即报错，异常响应帧也不作为正常数据解析。
    if len(response) != 9:
        raise RuntimeError(f'Y1900B响应长度异常: expected=9 actual={len(response)}')
    # 响应从站地址及功能码必须匹配本次读取，避免将其他设备的数据当成本测点。
    if response[0] != slave_id or response[1] != READ_HOLDING_REGISTERS:
        raise RuntimeError(f'Y1900B响应地址或功能码异常: {response.hex()}')
    # 字节数应为两个寄存器乘 2，即 4；避免错误数据结构被解码。
    if response[2] != REGISTER_COUNT * 2:
        raise RuntimeError(f'Y1900B响应字节数异常: {response.hex()}')
    # response[:-2] 为去除尾部 CRC 的数据，response[-2:] 为收到的 CRC；重新计算并比较，不匹配则拒绝。
    if crc16_modbus(response[:-2]) != response[-2:]:
        raise RuntimeError(f'Y1900B响应CRC错误: {response.hex()}')

    # 将高字节左移 8 位后与低字节按位或，合成 16 位温度原始数值；湿度使用后两个字节同样组合。
    raw_temperature = (response[3] << 8) | response[4]
    raw_humidity = (response[5] << 8) | response[6]
    # 0x8000 是 16 位符号位掩码；符号位为 1 时减去 65536，把无符号表示转为有符号温度，支持负温度。
    if raw_temperature & 0x8000:
        raw_temperature -= 0x10000
    # 按寄存器每单位 0.01 换算并保留两位小数；例如温度原始值 2534 对应 25.34°C。这里没有额外检查物理合理范围。
    return round(raw_temperature / 100.0, 2), round(raw_humidity / 100.0, 2)



# 02  轮询对象与线程生命周期
# main.py 传入测点配置、总线、MQTT 客户端、主题和本地保护回调。
# 工程说明：Y1900B 多测点轮询器，维护串口参数、设备映射、MQTT 发布目标、本地保护回调和后台线程。
# 类将传感器配置、串口连接参数、MQTT 客户端及采集线程组织起来；main.py 通常只创建一个实例。
class Y1900BPoller:

    # 工程说明：按设备名排序保存传感器配置，并保存 RS485 总线、MQTT 客户端、主题、业务身份、采集周期和可注入依赖。
    # 构造函数只保存参数并初始化线程状态，不马上打开串口。sensors 为设备名到配置的字典，bus 为 RS485 串口配置。
    def __init__(
        self,
        sensors,
        bus,
        # mqtt_client 是 main.py 创建的共享客户端；topic 是环境数据发布主题，house_id/target_imei 用于业务身份标识。
        mqtt_client,
        topic,
        house_id,
        target_imei,
        logger,
        # interval_s 是目标轮询周期（秒），默认 5；serial_factory 可传入模拟串口；on_telemetry 可传入本地保护回调。
        interval_s=5,
        serial_factory=None,
        on_telemetry=None,
    ):
        # 按设备名称排序，使轮询顺序稳定；本类没有在此过滤 enabled，实际传入哪些点位取决于上层配置。
        self._sensors = dict(sorted(sensors.items()))
        self._bus = bus
        self._mqtt_client = mqtt_client
        self._topic = topic
        self._house_id = house_id
        self._target_imei = target_imei
        self._logger = logger
        # float 转换周期，保存可注入依赖，后续由 _open_serial 和 poll_once 使用。
        self._interval_s = float(interval_s)
        self._serial_factory = serial_factory
        self._on_telemetry = on_telemetry
        # Event 初始未设置，用于停止通知以及可中断等待；_thread 初始为 None，表示还没有创建工作线程。
        self._stop_event = threading.Event()
        self._thread = None


    # 工程说明：若轮询线程尚未运行则启动 daemon 线程；重复 start 不会创建第二条采集线程。
    # 启动线程前检查是否已有存活线程，避免重复 start 创建第二条轮询线程。
    def start(self):
        if self._thread and self._thread.is_alive():
            return
        # target=self._run 指定线程入口；daemon=True 表示不会阻止主进程退出，不代表硬实时执行。
        self._thread = threading.Thread(
            target=self._run,
            name='y1900b-poller',
            daemon=True,
        )
        self._thread.start()


    # 工程说明：设置停止事件并在指定超时时间内等待轮询线程退出。
    # stop 设置事件并等待线程退出；默认最多等待 3 秒，不强行杀死线程。
    def stop(self, timeout=3):
        # set 可唤醒 event.wait；已进行的串口阻塞读取仍依赖自身超时，当前代码也未在每个测点前检查停止标志。
        self._stop_event.set()
        if self._thread and self._thread.is_alive():
            self._thread.join(timeout=timeout)


    # 03  串口连接与单个测点读取
    # 按 sensors 总线配置打开串口；同一轮内依次读取各从站并记录失败。
    # 工程说明：使用配置中的串口端口、波特率、数据位、校验位、停止位和超时创建串口连接。
    # 串口创建：若调用者提供工厂则使用它，否则延迟加载 pyserial 的 Serial 类。
    def _open_serial(self):
        serial_factory = self._serial_factory
        if serial_factory is None:
            import serial

            serial_factory = serial.Serial
        # port 是设备文件路径，baudrate 是波特率，bytesize 数据位、parity 校验、stopbits 停止位；timeout 为读超时秒数。
        # 参数来自传感器总线配置，不在这里套用继电器的固定串口参数。
        return serial_factory(
            port=self._bus['port'],
            baudrate=int(self._bus['baudrate']),
            bytesize=int(self._bus['bytesize']),
            parity=str(self._bus['parity']).upper(),
            stopbits=int(self._bus['stopbits']),
            timeout=float(self._bus['timeout']),
        )


    # 工程说明：向指定从站发送读取帧，最多按 READ_ATTEMPTS 重试，校验并记录温湿度数据，成功时返回 online=True 记录。
    # 单点读取：connection 是已打开串口，device 是业务测点名，point 是其配置（含 slave_id）；成功返回一个 online=True 的字典，
    # 失败抛异常给 poll_once。
    def _read_sensor(self, connection, device, point):
        # 从配置读取从站号并构造请求帧；设备名不等同于 Modbus 地址。
        frame = _build_read_frame(int(point['slave_id']))
        last_error = None
        # 循环编号从 1 到 READ_ATTEMPTS；异常且尚有次数时才会继续下一次尝试。
        for attempt in range(1, READ_ATTEMPTS + 1):
            try:
                # 清除串口旧接收数据，发送读取请求，再 flush 等待输出；不代表收到有效应答。
                connection.reset_input_buffer()
                connection.write(frame)
                connection.flush()
                # 读取预期的 9 字节正常响应；超时可能返回不足 9 字节，随后由解码函数识别。
                response = connection.read(9)
                # 校验并解码温湿度；成功则 break 跳出重试循环。
                temperature, humidity = _decode_response(
                    response, int(point['slave_id'])
                )
                break
            # 捕获本次串口或解码异常并保存；达到最后一次尝试时直接重新抛出原异常。
            except Exception as exc:
                last_error = exc
                if attempt >= READ_ATTEMPTS:
                    raise
                # 日志中的 attempt+1 表示即将进行的下一次尝试编号，而不是已失败的编号。
                self._logger.info(
                    'Y1900B读取重试 device=%s attempt=%s error=%s',
                    device, attempt + 1, exc,
                )
                # 等待重试间隔，停止事件可提前结束等待，但此处未据此跳出重试循环。
                self._stop_event.wait(RETRY_DELAY_S)
        # for/else 仅在循环没有 break 时执行；正常成功走 break，最终失败通常已在 except 中抛出。
        else:
            raise last_error
        # 日志记录测点名及解码后的温湿度，方便从终端追踪采集成功情况。
        self._logger.info(
            'Y1900B读取成功 device=%s temperatureC=%s humidityPct=%s',
            device, temperature, humidity,
        )
        # 返回统一测点记录；online=True 表示此次通信与解码通过，不等于已验证传感器校准精度。
        return {
            'device': device,
            'temperatureC': temperature,
            'humidityPct': humidity,
            'online': True,
        }


    # 04  整轮采集、汇总及数据发布
    # 本地温度保护使用测点数据；MQTT 已连接时再发布环境遥测，不以云端在线为本地回调前提。
    # 工程说明：执行一轮所有传感器采集；单个测点失败记为离线，计算有效测点平均值，调用本地保护回调并在 MQTT 已连接时发布遥测。
    # 整轮采集：一次打开串口，依次访问所有传入的测点，随后关闭串口，构建一份完整遥测。
    def poll_once(self):
        # results 保存本轮结果，connection 初始为空；打开失败时记录错误但继续为每个测点生成离线记录。
        results = []
        connection = None
        try:
            connection = self._open_serial()
        except Exception as exc:
            self._logger.error('Y1900B总线打开失败: %s', exc)

        # 将有序映射转换为列表；enumerate 同时提供下标和 (设备名, 配置) 元组，以判断是否为最后一个测点。
        sensor_items = list(self._sensors.items())
        for index, (device, point) in enumerate(sensor_items):
            try:
                # 串口不可用时主动抛异常，统一进入单点失败分支；成功则将 _read_sensor 的记录追加到 results。
                if connection is None:
                    raise RuntimeError('传感器总线不可用')
                results.append(self._read_sensor(connection, device, point))
            # 一个测点读取失败不会直接中止整轮；失败记录温湿度为 None（JSON null），online=False，不用 0 伪装测量结果。
            except Exception as exc:
                self._logger.warning('Y1900B读取失败 device=%s error=%s', device, exc)
                results.append({
                    'device': device,
                    'temperatureC': None,
                    'humidityPct': None,
                    'online': False,
                })
            # 不是最后一个测点时等待间隔；避免给轮尾额外增加相同等待。
            if index + 1 < len(sensor_items):
                self._stop_event.wait(INTER_SENSOR_DELAY_S)

        # 正常遍历结束后关闭串口；这里不是 finally，若此前出现未处理异常不保证执行到此处。
        if connection is not None:
            connection.close()

        # 只筛选 online 为真的记录参与平均值；未另行按合理范围或 enabled 筛选。
        valid = [item for item in results if item['online']]
        # 遥测协议：environment.telemetry.v1 是环境数据消息格式，与下行 control.commands.v2 不同。
        payload = {
            'protocol': 'environment.telemetry.v1',
            # houseId 与 targetImei 使用构造时传入的业务身份；timestamp 为构建本轮 payload 时的 UTC ISO 格式时间，
            # Z 代表 UTC，并非每个传感器各自采样时间。
            'houseId': self._house_id,
            'targetImei': self._target_imei,
            'timestamp': datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z'),
            # sensors 保留所有本轮测点记录，包括离线项；aggregate 为有效测点的算术平均温湿度以及有效数量。
            'sensors': results,
            'aggregate': {
                # 如果 valid 非空，sum / len 计算等权平均并保留两位；没有有效测点时返回 None，避免除以零。
                'temperatureC': (
                    round(sum(item['temperatureC'] for item in valid) / len(valid), 2)
                    if valid else None
                ),
                # 湿度按同一有效记录集合计算平均；validSensorCount 用于说明本轮平均值的样本数量。
                'humidityPct': (
                    round(sum(item['humidityPct'] for item in valid) / len(valid), 2)
                    if valid else None
                ),
                'validSensorCount': len(valid),
            },
        }
        # JSON 序列化供 MQTT 发布使用，ensure_ascii=False 使中文直接保留。
        encoded = json.dumps(payload, ensure_ascii=False)
        # 先把 Python 字典交给本地保护回调；main.py 会向高温风机及低温加热器保护传递该数据。
        # 本地回调不要求 MQTT 已连接，因此网络断开时采集仍可供本地保护使用；具体执行是否成功需看保护模块。
        if self._on_telemetry is not None:
            try:
                self._on_telemetry(payload)
            # 回调异常记录堆栈，后面仍可尝试发布已经生成的 JSON 数据。
            except Exception:
                self._logger.exception('本地温度保护回调失败')
        # 只有 MQTT 客户端报告已连接才调用 publish，使用 QoS 1；此处不检查发布结果或等待 PUBACK，也没有离线缓存和补发逻辑。
        if self._mqtt_client.is_connected():
            self._mqtt_client.publish(self._topic, encoded, qos=1)
            self._logger.info('环境数据已发布 topic=%s payload=%s', self._topic, encoded)
        # 无论是否联网，都返回本轮 payload；便于测试或其他本地调用者使用。
        return payload


    # 05  循环采集与周期调度
    # 以单调时钟测量整轮耗时，剩余时间用于等待；采集超时时实际周期可能超过目标值。
    # 工程说明：按 interval_s 周期执行 poll_once；用 monotonic 计算本轮耗时并等待剩余周期，未处理异常写入日志。
    # 后台调度：线程循环执行 poll_once，直到停止事件被设置；本文件没有单独执行主程序的入口。
    def _run(self):
        self._logger.info('Y1900B后台采集已启动，周期=%ss', self._interval_s)
        while not self._stop_event.is_set():
            # monotonic 是单调时钟，不随系统墙钟调整而跳变；适用于计算采集耗时。
            started = time.monotonic()
            # 捕获单轮中未处理的异常并记录，避免普通轮询异常直接结束后台循环。
            try:
                self.poll_once()
            except Exception:
                self._logger.exception('Y1900B轮询周期发生未处理异常')
            # remaining = 目标周期减本轮耗时，最小为 0；若采集耗时超过周期则立即进入下一轮，不是固定每轮结束后再睡 interval_s 秒。
            remaining = max(0, self._interval_s - (time.monotonic() - started))
            # 事件等待剩余周期，停止请求可以提前唤醒；退出依赖下一次 while 条件判断。
            self._stop_event.wait(remaining)

