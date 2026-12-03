# `y1900b_poller.py` 超详细零基础代码说明文档

> **原文件**：[y1900b_poller.py](y1900b_poller.py)（共 311 行）  
> **硬件对象**：挂在 `/dev/ttyUSB1`（`9600 baud, 8N1`）上的 3 台 Y1900B RS485 温湿度传感器（`y1900b_01` 从站 1、`y1900b_02` 从站 2、`y1900b_03` 从站 3）。

---

## 一、一句话定位与通俗类比

**一句话定位**：`y1900b_poller.py` 是网关的**后台温湿度自动巡检员与数据广播员**。它开一条独立后台线程，每隔 5 秒主动打开传感器串口，依次向 3 个 Y1900B 测点发 Modbus `0x03` 读温湿度寄存器，校验数据并算平均值，组装成标准 `environment.telemetry.v1` 消息，**先喂给本地高/低温保护模块，再在联网时发布给云端 MQTT**。

**通俗类比**：想象鸡舍里有一位**拿着记录本、每 5 秒巡逻一圈的专职温湿度巡检员**：
- 巡检员自己定好 5 秒闹钟，**根本不用等云端发命令**就会自动巡逻；
- 每圈按顺序去 1 号、2 号、3 号表前抄温度和湿度；某个表要是接触不良没读到，就等 0.2 秒再重试 1 次；实在读不到就在本子上记“离线（`online=False`，温湿度记空 `None`，**绝不用 `0℃` 瞎糊弄！**）”，然后继续抄下一块表，不耽误整圈工作；
- 抄完一圈算出所有在线表的平均温湿度后：
  1. **第一时间喊一嗓子告诉本地高温保护员和低温保护员**（哪怕此时断网了也照样喊！）；
  2. **再看对讲机（MQTT）通不通**，通的话就把整份数据发往云端大屏。

---

## 二、上下游调用关系

### 2.1 谁调用了 `y1900b_poller.py`？
- **[main.py](main.py)**（L44、L440~461、L484）：
  - L440~459：构造 `poller = Y1900BPoller(sensors=..., bus=..., mqtt_client=client, topic=..., house_id=..., target_imei=..., logger=logger, interval_s=..., on_telemetry=on_telemetry)`；
  - L461：`poller.start()`（启动名为 `'y1900b-poller'` 的后台线程）；
  - L484：`poller.stop()`（主程序退出时停止轮询）。

### 2.2 `y1900b_poller.py` 调用了谁？
- **标准库**：`json`（序列化遥测）、`threading`（后台线程与 `Event` 可中断等待）、`time`（`time.monotonic()` 单调时钟精确控 5 秒周期）、`datetime/timezone`（生成 UTC ISO 时间戳）。
- **[ds2_servo.py](ds2_servo.py)**（L20）：`from ds2_servo import crc16_modbus`（**仅复用 CRC16 算法**，与伺服无关）。
- **外部传入回调 `self._on_telemetry(payload)`**（L281）：指向 `main.py` 第 433 行的 `on_telemetry(payload)`，其内部依次调用 `temperature_guard.process_telemetry(payload)` 和 `cold_guard.process_telemetry(payload)`！
- **外部共享 `self._mqtt_client`**（L286~287）：由 `main.py` 传入的 Paho 客户端，调用 `.is_connected()` 和 `.publish(..., qos=1)`。
- **延迟导入 `serial`**（L146）：`pyserial` 真实串口库。

---

## 三、模块常量与遥测数据结构词典

### 3.1 顶层常量（第 24~33 行）

| 常量名 | 取值 | 含义与作用 |
| :--- | :---: | :--- |
| `READ_HOLDING_REGISTERS`（L24） | `0x03` | Modbus RTU 功能码：读保持寄存器。 |
| `START_ADDRESS`（L26） | `0` | 声明起始寄存器地址为 0（注意：L43 构帧时直接写了 `0, 0`，未实际引用此常量）。 |
| `REGISTER_COUNT`（L28） | `2` | 连续读 2 个 16 位寄存器（寄存器 0 = 温度，寄存器 1 = 湿度，共 4 字节数据）。 |
| `READ_ATTEMPTS`（L30） | `2` | 每个传感器单轮最多尝试次数 = **2 次**（即首次 + 最多重试 1 次，不是重试 2 次！）。 |
| `RETRY_DELAY_S`（L32） | `0.2` | 单点读取失败后，等待 `0.2` 秒再重试。 |
| `INTER_SENSOR_DELAY_S`（L33） | `0.15` | 读完一个传感器后，等待 `0.15` 秒再读下一个传感器（留给 RS485 总线切换收发方向的稳定时间）。 |

### 3.2 `poll_once()` 生成的 `environment.telemetry.v1` 消息结构（第 252~274 行）
全项目的云端上报和本地高/低温保护都吃这份字典：
```json
{
  "protocol": "environment.telemetry.v1",
  "houseId": "120101000700402",
  "targetImei": "Y1900B01",
  "timestamp": "2026-11-10T08:00:05.123456Z",
  "sensors": [
    {"device": "y1900b_01", "temperatureC": 25.34, "humidityPct": 62.15, "online": true},
    {"device": "y1900b_02", "temperatureC": 25.10, "humidityPct": 61.80, "online": true},
    {"device": "y1900b_03", "temperatureC": null,  "humidityPct": null,  "online": false}
  ],
  "aggregate": {
    "temperatureC": 25.22,
    "humidityPct": 61.98,
    "validSensorCount": 2
  }
}
```
*(**重要细节**：`aggregate` 只供云端展示用；本地高温和低温保护状态机**不使用 `aggregate` 平均值**，而是逐个查看 `sensors` 列表里每个在线测点的独立温度！)*

---

## 四、逐段代码超详细拆解（从第 1 行到第 311 行）

### 第 1 段：Modbus 读请求与温湿度解码（第 41~72 行）

#### 1.1 `_build_read_frame(slave_id)`（L41~45）
- 拼出 6 字节请求主体：`[slave_id, 0x03, 0x00, 0x00, 0x00, 0x02]`（读从站 `slave_id`、起始地址 `0x0000`、数量 `2` 个寄存器），再拼接 2 字节 `crc16_modbus(payload)` 返回完整 8 字节请求帧。

#### 1.2 `_decode_response(response, slave_id)`（L51~72）
- **输入**：从串口读回的 `response` 字节串和期望的 `slave_id`。
- **返回值**：二元组 `(temperatureC, humidityPct)`（保留两位小数）。
- **4 道铁律校验（L53~63，错一道就抛 `RuntimeError`）**：
  1. 长度必须恰好等于 `9` 字节（1 从站 + 1 功能码 + 1 字节数 + 4 数据 + 2 CRC）；
  2. `response[0] == slave_id` 且 `response[1] == 0x03`（防窜台或异常帧）；
  3. `response[2] == 4`（2 个寄存器 × 2 字节 = 4）；
  4. `crc16_modbus(response[:-2]) == response[-2:]`（重新算前 7 字节 CRC 核对最后 2 字节）。
- **温湿度数值解码与负数温度处理（L66~72）**：
  - 温度原始值：`raw_temperature = (response[3] << 8) | response[4]`（高字节左移 8 位拼低字节）；
  - 湿度原始值：`raw_humidity = (response[5] << 8) | response[6]`；
  - **支持零下负温度（L69~70）**：如果最高符号位 `0x8000` 为 1（例如 `-5.20℃` 的 16 位补码是 `0xFDF8 = 65016`），减去 `0x10000`（`65536`）得到 `-520`；
  - 除以 `100.0` 并四舍五入保留 2 位小数返回（如 `2534 → 25.34℃`，`-520 → -5.2℃`）。

---

### 第 2 段：`Y1900BPoller` 构造与线程启停（第 80~136 行）

#### 2.1 `__init__(self, sensors, bus, mqtt_client, topic, house_id, target_imei, logger, interval_s=5, serial_factory=None, on_telemetry=None)`（L84~113）
- **全部 10 个参数详解**：
  - `sensors`：`settings['sensors']` 字典；L100 用 `dict(sorted(sensors.items()))` 按测点名字母排序，保证每轮永远固定按 `y1900b_01 → y1900b_02 → y1900b_03` 顺序采集！*(注意：本类未在此处过滤 `enabled=false` 的传感器，但保护状态机会过滤。)*
  - `bus`：`config['rs485_buses']['sensors']`（`/dev/ttyUSB1, 9600, 8N1, timeout=1`）；
  - `mqtt_client`：`main.py` 共享客户端；
  - `topic`：展开后的遥测主题 `telemetry/120101000700402/Y1900B01/environment`；
  - `house_id` / `target_imei`：业务标识，填入上报 JSON 的 `houseId`/`targetImei`；
  - `logger`：共享日志对象；
  - `interval_s=5`：目标轮询周期（秒）；
  - `serial_factory=None`：测试注入假串口工厂用；
  - `on_telemetry=None`：本地保护回调函数。
- 初始化 `self._stop_event = threading.Event()`（优雅停止信号 + 可中断延时器）和 `self._thread = None`。

#### 2.2 `start(self)`（L118~127）与 `stop(self, timeout=3)`（L132~136）
- `start()`：防重复启动，起一条名为 `'y1900b-poller'` 的守护线程跑 `self._run`；
- `stop()`：置位 `_stop_event`（立刻唤醒正在 `wait()` 睡觉的线程），最多等 `timeout=3` 秒退出。

---

### 第 3 段：串口打开与单传感器带重试读取（第 143~208 行）
1. **`_open_serial(self)`（L143~158）**：未注入 `serial_factory` 时延迟 `import serial`，用 `self._bus` 里的 6 个串口参数打开串口并返回连接对象。
2. **`_read_sensor(self, connection, device, point)`（L164~208）**：
   - 根据 `point['slave_id']` 构造 8 字节读帧；
   - `for attempt in range(1, READ_ATTEMPTS + 1):` 循环（最多试 2 次）：
     - 清接收缓存 → 写请求 + `flush()` → 读 9 字节 → 调 `_decode_response()` 解码 → 成功立刻 `break`；
     - 失败则记录 `last_error`：如果已经是最后一次尝试（`attempt >= 2`）直接 `raise` 把异常抛给 `poll_once`；否则打重试日志，用 `self._stop_event.wait(0.2)` 等 0.2 秒后试第 2 次；
   - 成功打日志并返回 `{'device': device, 'temperatureC': temperature, 'humidityPct': humidity, 'online': True}`。

---

### 第 4 段：整轮采集、本地回调与云端发布 `poll_once(self)`（第 215~290 行）
逐段拆解一轮完整采集的 6 个动作：
1. **整轮只打开一次串口（L217~222）**：尝试 `_open_serial()`；如果串口线松了导致打开失败，记录错误日志但**不崩溃**，`connection` 保持 `None`，后面会为全部 3 个传感器生成 `online=False` 的离线记录（**极其重要！这样低温保护就能检测到“所有传感器都失联了”，满 5 秒后自动切断加热器锁存！**）。
2. **遍历所有测点依次采集（L225~243）**：
   - 单个测点读失败时（L233~240），捕获异常打警告，填入 `temperatureC: None, humidityPct: None, online: False`，**不影响继续读后面的传感器**；
   - 不是最后一个测点时（`index + 1 < len(sensor_items)`），等待 `0.15s`（`INTER_SENSOR_DELAY_S`）。
3. **本轮结束关闭串口（L246~247）**：`if connection is not None: connection.close()`。
4. **统计有效平均值并组装 `payload`（L250~274）**：
   - `valid = [item for item in results if item['online']]`；
   - 若 `valid` 非空，计算等权算术平均温湿度保留 2 位小数；若全部离线，均值填 `None`（避免除以 0 报错！）；
   - `timestamp` 用 `datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')` 生成标准 UTC 时间。
5. **先喂给本地保护回调（L279~284，不要求联网！）**：
   - `if self._on_telemetry is not None:` 调用 `self._on_telemetry(payload)`；包在 `try/except` 里，就算回调异常也记日志不耽误后面发 MQTT。
6. **联网才发 MQTT（L286~290）**：
   - 检查 `if self._mqtt_client.is_connected():`，连着网才用 **QoS 1** 发布 JSON 字符串并打日志（断网时直接跳过发布，没有离线补发缓存），最后返回 `payload`。

---

### 第 5 段：后台定时循环 `_run(self)`（第 297~310 行）
- `while not self._stop_event.is_set():`
  1. `started = time.monotonic()` 记录本轮开始的单调时间戳；
  2. `try: self.poll_once() except Exception: self._logger.exception(...)` 保护后台线程永不因单轮异常而死掉；
  3. **精准周期补偿（L308~310）**：`remaining = max(0, self._interval_s - (time.monotonic() - started))`，然后 `self._stop_event.wait(remaining)`。
  - **怎么理解 L308？** 如果目标周期是 `5s`，本轮读 3 个串口花了 `0.6s`，那就只睡 `4.4s`（不是傻傻再睡 5 秒导致周期变成 5.6 秒！）；如果某传感器超时导致本轮花了 `6.5s`，`remaining = 0` 就立刻开始下一轮。

---

## 五、如果你想修改 `y1900b_poller.py`：常见修改点

1. **想改轮询周期（比如改成 10 秒）**：不用改本文件！直接改 `config.yaml` 的 `sensor_polling.interval_s`。
2. **想增加重试次数或调整传感器间隔**：修改顶部 L30 `READ_ATTEMPTS`、L32 `RETRY_DELAY_S`、L33 `INTER_SENSOR_DELAY_S`。
3. **如果换了另一款传感器，温度倍率是 0.1（而非 0.01）或者湿度在前温度在后**：修改 `_decode_response()` L66~72。
4. **想防止某个测点异常损坏导致串口未关**：可把 L225~247 放进 `try ... finally: if connection is not None: connection.close()` 中进一步加固。

---

## 六、答辩高频提问与标准回答

- **Q1：如果有一台传感器坏了（或整条传感器串口线松了），网关会卡死吗？温湿度会显示 `0℃` 吗？**
  - **答**：不会卡死，也绝不会用 `0℃` 伪装！单台读取失败重试 1 次后记为 `temperatureC: None, online: False`，继续读下一台；即使整条总线打开失败，也会为所有测点生成 `online: False` 的离线遥测传给本地保护模块（从而触发低温保护的 5 秒传感器失联断电保护，并防止高温保护误释放）。
- **Q2：为什么要先调用 `self._on_telemetry(payload)`，再判断 `is_connected()` 发布 MQTT？**
  - **答**：这是“本地安全优先于云端通信”的设计原则。即使鸡舍外网断了、MQTT 掉线，Y1900B 依然每 5 秒采集真实温湿度并送入 `TemperatureFanGuard` 和 `ColdHeaterGuard`，确保鸡群不会因为断网而闷死或冻死。
- **Q3：为什么 `_run()` 要用 `time.monotonic()` 而不是 `time.time()` 算周期耗时？**
  - **答**：`time.time()` 是系统墙钟，树莓派联网做 NTP 自动校时时可能突然往前或往后跳几秒甚至几小时；`time.monotonic()` 是只增不减的单调时钟，绝对不受系统改时间影响，用来算耗时最可靠。
