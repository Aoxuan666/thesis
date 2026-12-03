# `config.yaml` 超详细零基础参数说明文档

> **原文件**：[config.yaml](config.yaml)（共 145 行）  
> **校验它的代码**：[config_loader.py](config_loader.py)（说明见 [config_loader.py.说明文档.md](config_loader.py.说明文档.md)）

---

## 一、一句话定位与 YAML 零基础语法

**一句话定位**：`config.yaml` 是整套网关的**“总开关与运行参数面板”**——不用改任何 Python 代码，改这个文件就能切换模拟/真机模式、换 MQTT 服务器、改鸡舍编号、换 USB 串口路径、调高低温保护阈值和日志滚动大小。

**给零基础同学的 3 条 YAML 铁律（改配置防报错必看！）**：
1. **冒号后面必须有一个空格**：比如 `port: 1883`（不能写成 `port:1883`）；
2. **靠左边的空格缩进表示上下级从属关系**（固定用 2 个空格，**严禁按 Tab 键**）；
3. **布尔值和字符串不能乱加/乱去引号**：
   - `true` / `false` 不能加引号（加了引号 `'false'` 会被 `config_loader.py` 直接拒绝！）；
   - 纯数字组成的业务编号如 `house_id: '120101000700402'` **必须保留引号**，否则 YAML 会把它当整数而不是字符串，也会被 `config_loader.py` 拒绝！

---

## 二、全文件 10 大配置块逐项超详细解读（从第 1 行到第 145 行）

### 01 运行模式与硬件授权 `runtime`（第 4~10 行）

| 参数路径（行号） | 当前正式值 | 类型 | 谁在读取它？ | 意义、作用与修改后果 |
| :--- | :---: | :---: | :--- | :--- |
| `runtime.dry_run`（L7） | `false` | 布尔 | `main.py`、`actuators.py`、`ds2_controller.py`、`control_dispatcher.py`、`control_commands_v2.py` | **是否演习模拟模式**。<br>• `true`：执行器不碰真实 GPIO/继电器/伺服，只打印模拟日志；<br>• `false`：脱离模拟模式。<br>**注意**：Y1900B 传感器轮询不管该值，照常尝试读串口。 |
| `runtime.allow_real_control`（L10） | `true` | 布尔 | `main.py`、`actuators.py`、`ds2_controller.py` | **真实硬件控制授权开关**。只有 `dry_run: false` **并且** `allow_real_control: true` 同时成立时，程序才真正驱动风机、继电器和 DS2 伺服！安全测试时把任一个改掉（推荐 `dry_run: true`）即可锁死真硬件输出。 |

---

### 02 MQTT 网络连接 `mqtt`（第 15~27 行）

| 参数路径（行号） | 当前正式值 | 谁在读取它？ | 意义与避坑提醒 |
| :--- | :---: | :--- | :--- |
| `mqtt.host`（L17） | `'203.176.92.165'` | `mqtt_client.py` L117、`main.py` L372 | 远程 MQTT Broker 服务器 IP 地址（**不是**树莓派本身的 SSH IP）。 |
| `mqtt.port`（L19） | `1883` | `mqtt_client.py` L118 | MQTT TCP 端口（标准非加密明文端口，勿误称为 TLS 加密连接）。 |
| `mqtt.status_topic`（L21） | `'poultry/status/relay'` | `main.py` L135、`control_dispatcher.py` L126 | 网关往云端回报**控制指令执行结果回执**的固定主题。 |
| `mqtt.client_id`（L23） | `'poultry-rs485-gateway'` | `mqtt_client.py` L41 | 本网关在 Broker 上的客户端唯一 ID。如果同一台 Broker 上同时跑两个相同 `client_id` 的程序（比如电脑测试和树莓派一起连），会被 Broker 互相踢下线！ |
| `mqtt.keepalive`（L25） | `60` | `mqtt_client.py` L120 | MQTT 网络心跳保活周期（秒），仅用于维持 TCP 长连接，**不是**传感器采集周期。 |
| `mqtt.qos`（L27） | `1` | `mqtt_client.py` L65 | 订阅控制主题时的服务质量（QoS 1 = 至少交付一次，可能重复，故 `main.py` 有 V2 去重集合）。 |

---

### 03 业务身份标识 `device_identity`（第 32~36 行）

| 参数路径（行号） | 当前正式值 | 谁在读取它？ | 意义与作用 |
| :--- | :---: | :--- | :--- |
| `device_identity.house_id`（L34） | `'120101000700402'` | `config_loader.py` L120、`main.py` L450、`y1900b_poller.py` | 鸡舍业务唯一 ID（**必须带引号作为字符串**），用于展开下方 `topics` 模板，并写入遥测 JSON 的 `houseId`。 |
| `device_identity.target_imei`（L36） | `'Y1900B01'` | `config_loader.py` L121、`main.py` L452、`y1900b_poller.py` | 网关终端业务编号，用于展开主题模板，并写入遥测 JSON 的 `targetImei`。 |

---

### 04 上行和下行主题模板 `topics`（第 41~45 行）

| 参数路径（行号） | 当前模板值 | `config_loader.py` 展开后的真实主题 | 方向与用途 |
| :--- | :--- | :--- | :--- |
| `topics.control_command`（L43） | `'control/{house_id}/{target_imei}/command'` | `control/120101000700402/Y1900B01/command`（存入 `config['mqtt']['control_topic']`） | **下行**：云端发控制指令给树莓派，树莓派连接成功后订阅它。 |
| `topics.environment_telemetry`（L45） | `'telemetry/{house_id}/{target_imei}/environment'` | `telemetry/120101000700402/Y1900B01/environment`（存入 `config['mqtt']['environment_telemetry_topic']`） | **上行**：`Y1900BPoller` 每 5 秒往这个主题上报 3 路温湿度与均值。 |

---

### 05 传感器轮询周期 `sensor_polling`（第 49~51 行）
- **`sensor_polling.interval_s: 5`**（L51）：由 `main.py` L456 传给 `Y1900BPoller`。目标采集周期为 **5 秒/轮**（正数即可）。注意：如果某传感器掉线超时，单轮串口读取耗时变长，实际周期会大于 5 秒；同时修改它也会同比拉长/缩短高低温保护的“连续确认 N 轮”对应的实际时间！

---

### 06 本地高温风机保护 `temperature_guard`（第 56~67 行）
全部由 [temperature_guard.py](temperature_guard.py) 读取，且在启动时经 `config_loader.py` L175~189 严格校验：

| 参数名（行号） | 当前值 | 约束条件 | 实际业务作用 |
| :--- | :---: | :--- | :--- |
| `enabled`（L57） | `true` | 布尔 | 是否启用高温风机保护线程与拦截仲裁。 |
| `critical_any_sensor_c`（L59） | `65` | `>= high_two_sensors_c` | **单点危急温度（℃）**：任一有效在线测点 ≥ 65℃，立刻触发高温接管。 |
| `high_two_sensors_c`（L61） | `50` | `> normal_release_c` | **双点高温温度（℃）**：至少 2 个有效测点 ≥ 50℃，立刻触发高温接管。 |
| `normal_release_c`（L63） | `35` | `< high_two_sensors_c` | **释放恢复温度（℃）**：必须**全部预期启用测点都在线**且都 ≤ 35℃ 才计入一轮正常。 |
| `release_confirm_samples`（L65） | `2` | 正整数（单位：**轮**） | 连续 2 轮（约 10 秒）满足释放条件，才先将风机降到 0% 并解除接管。 |
| `fan_speed_pct`（L67） | `100` | **`config_loader.py` L188 强锁必须为 `100`** | 高温接管期间三组风机的目标转速百分比。 |

---

### 07 本地低温加热保护 `cold_guard`（第 72~85 行）
全部由 [cold_heater_guard.py](cold_heater_guard.py) 读取，且经 `config_loader.py` L192~209 校验：

| 参数名（行号） | 当前值 | 约束条件 | 实际业务作用 |
| :--- | :---: | :--- | :--- |
| `enabled`（L73） | `true` | 布尔 | 是否启用低温加热保护（独立接管 `heater_01` 即 `Y1`）。 |
| `trigger_c`（L75） | `13` | `< release_c` | **触发低温阈值（℃）**：任一有效测点 ≤ 13℃ 记一轮触发。 |
| `release_c`（L77） | `15` | `> trigger_c` | **释放/解锁温度（℃）**：当前所有有效测点 ≥ 15℃ 记一轮释放（与 13℃ 形成 2℃ 回差防抖）。 |
| `trigger_confirm_samples`（L79） | `2` | 正整数（轮次） | 连续 2 轮（约 10 秒）满足 ≤ 13℃ 才真正打开 `heater_01`。 |
| `release_confirm_samples`（L81） | `3` | 正整数（轮次） | 连续 3 轮（约 15 秒）满足 ≥ 15℃ 才关闭加热器或清除锁存。 |
| `max_on_seconds`（L83） | `300` | `> 0`（秒） | 单次连续接管最长 300 秒（5 分钟），超时强制关闭并进入锁存（`MAX_ON`），防持续盲烧。 |
| `sensor_loss_grace_s`（L85） | `5` | `>= 0`（秒） | 加热期间若**所有有效测点全丢失**满 5 秒，强制关闭并锁存（`SENSOR_LOST`），防失控干烧。 |

---

### 08 三条独立 RS485 总线配置 `rs485_buses`（第 89~124 行）

| 总线键名 | 当前 `port` | 波特率 `baudrate` | 串口帧格式（数据位/校验/停止位） | 超时 `timeout` | 对应硬件与底层代码强制限制 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **`ds2`**（L92~100） | `'/dev/ttyUSB0'` | `19200` | **`8E1`**（`8`, `'E'` 偶校验, `1`） | `1` 秒 | 挡板+小窗两台 DS2 伺服；`ds2_controller.py` L81 **强校验必须 8E1**！ |
| **`sensors`**（L104~112） | `'/dev/ttyUSB1'` | `9600` | **`8N1`**（`8`, `'N'` 无校验, `1`） | `1` 秒 | 3 台 Y1900B 温湿度传感器；由 `y1900b_poller.py` 读取。 |
| **`relay`**（L116~124） | `'/dev/ttyUSB2'` | `38400` | **`8N1`**（`8`, `'N'` 无校验, `1`） | `1` 秒 | 16 路继电器板；`relay_controller.py` L81~85 **强校验必须 38400 且 8N1**！ |

> **现场运维头号避坑点**：树莓派重新插拔 3 根 USB-RS485 转换器后，Linux 分配的 `/dev/ttyUSB0/1/2` 序号可能互换！开机前务必核对哪根线对应哪个设备节点。

---

### 09 通用安全预留 `safety`（第 128~130 行）
- **`safety.window_max_run_time_s: 20`**（L130）：历史遗留配置项，由 `config_loader.py` L172 校验存在，但对应函数 `safety.check_timeout()` 目前尚未实现（固定返回 `True`），**当前并未实际用于停机计时**。

---

### 10 日志记录 `log`（第 135~145 行）
全部由 `main.py` 第 58~115 行 `setup_logger()` 读取：
- `dir: 'logs'`（L137）：相对工作目录的日志文件夹（不存在会自动创建）；
- `file: 'gateway.log'`（L139）：主日志文件名；
- `level: 'INFO'`（L141）：日志级别（可改为 `'DEBUG'` 看更细日志，或 `'WARNING'` 减少输出）；
- `max_bytes: 2097152`（L143）：单个日志文件达到 **2 MiB**（$2 \times 1024 \times 1024$ 字节）自动轮转切分；
- `backup_count: 5`（L145）：最多保留 5 份历史备份（`gateway.log.1`~`.5`），总磁盘占用上限约 12 MiB。
