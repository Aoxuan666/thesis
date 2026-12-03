# `main.py` 超详细零基础代码说明文档

> **原文件**：[main.py](main.py)（共 502 行）  
> **配套阅读**：建议先看 [README.md](README.md) 的架构全景图。

---

## 一、一句话定位与通俗类比

**一句话定位**：`main.py` 是整套鸡舍 RS485 网关程序的**唯一推荐总入口与总指挥部**。

**通俗类比**：你可以把 `main.py` 想象成**鸡舍控制室的总班长**。
- 它自己**不直接拧螺丝、不直接发 Modbus 底层字节、也不写具体温控算法**；
- 它的核心职责是：**按正确顺序把所有工友喊来上班**（先读配置 → 建日记本 → 给危险设备上保险/先断电 → 把高温保护员、低温保护员、任务派单员、温湿度巡检员全拉起来 → 最后拨通云端 MQTT 电话值班），等下班（收到 `Ctrl+C` 或异常退出）时再把大家依次叫停。

---

## 二、上下游调用关系（谁调用它？它又调用谁？）

### 2.1 谁调用了 `main.py`？
1. **树莓派命令行直接运行**：`python3 main.py`（`DEPLOY.md` 唯一推荐方式）。
2. **Linux 系统服务 `systemd` 自动拉起**：`deploy/poultry-rs485-gateway.service` 第 33 行 `ExecStart=/usr/bin/python3 -u /home/pi/poultry-rs485-gateway/main.py`。
3. **历史兼容入口转发**：`mqtt_rs485_gateway.py` 第 11 行 `from main import main`，再调用 `main()`。

### 2.2 `main.py` 调用了哪些其他文件？（对应代码第 20~48 行）

| 导入语句（代码行号） | 来源（标准库/项目文件） | 导入的东西指代谁、在 `main.py` 里干嘛用？ |
| :--- | :--- | :--- |
| `import logging`（L20） | Python 自带标准库 | 日志系统：负责把运行状态打印到黑框终端和写入日志文件。 |
| `import os`（L22） | Python 自带标准库 | 操作系统路径工具：拼接日志路径（`os.path.join`）、自动建 `logs` 文件夹（`os.makedirs`）。 |
| `import json`（L24） | Python 自带标准库 | JSON 解析工具：把 MQTT 收到的字节串解码后转成 Python 字典，用来提取 `messageId`。 |
| `from logging.handlers import RotatingFileHandler`（L26） | Python 自带标准库 | 滚动日志文件处理器：单个日志文件超过 2 MiB 时自动切新文件，防止把树莓派 SD 卡写爆。 |
| `from config_loader import ConfigError, load_settings`（L30） | [config_loader.py](config_loader.py) | `load_settings`：读取并校验 `config.yaml` 和 `device_map.yaml`，返回总配置字典 `settings`；`ConfigError`：配置写错时抛出的专用异常。 |
| `from control_commands_v2 import is_v2_message, parse_v2_snapshot`（L32） | [control_commands_v2.py](control_commands_v2.py) | `is_v2_message`：判断云端发来的是不是 V2 策略快照；`parse_v2_snapshot`：在把任务放进队列前先预校验封套和过期时间。 |
| `from control_dispatcher import ControlDispatcher`（L34） | [control_dispatcher.py](control_dispatcher.py) | 控制任务单队列调度器类：`main.py` 建一个实例 `dispatcher` 并启动后台工作线程；收到云端指令后调用它的 `submit_v2` 或 `submit_legacy`。 |
| `from fan_controller import initialize_fans`（L36） | [fan_controller.py](fan_controller.py) | 风机 PWM 初始化函数：申请三组风机 GPIO 引脚并置为高电平（反相 0% 目标）。 |
| `from mqtt_client import connect_and_loop, create_client, publish_status`（L38） | [mqtt_client.py](mqtt_client.py) | `create_client` 造 MQTT 客户端对象；`connect_and_loop` 连上 Broker 并死循环收发；`publish_status` 把失败/重复回执发回云端状态主题。 |
| `from protocol import ProtocolError, build_status, parse_control_message`（L40） | [protocol.py](protocol.py) | `parse_control_message` 解析旧版（legacy）单设备命令；`ProtocolError` 捕获 V2 和旧版的协议异常；`build_status` 拼出标准失败回执（`nak`）。 |
| `from relay_controller import set_relay_state`（L42） | [relay_controller.py](relay_controller.py) | 底层继电器控制函数：启动初始化时用来把风机供电 `Y4/Y5/Y6` 和加热器 `Y1` 先强行写 `OFF`。 |
| `from y1900b_poller import Y1900BPoller`（L44） | [y1900b_poller.py](y1900b_poller.py) | Y1900B 温湿度传感器后台轮询器类：每 5 秒读 3 个传感器，回调给高低温保护并上报 MQTT。 |
| `from temperature_guard import TemperatureFanGuard`（L46） | [temperature_guard.py](temperature_guard.py) | 高温风机本地保护状态机类：超温自动接管三组风机拉到 100%。 |
| `from cold_heater_guard import ColdHeaterGuard`（L48） | [cold_heater_guard.py](cold_heater_guard.py) | 低温加热本地保护状态机类：过冷自动接管 `heater_01`（Y1）开启。 |

### 2.3 `main.py` 核心启动与运行流程图

```mermaid
flowchart TD
    S0["运行 python3 main.py<br/>L500: if __name__ == '__main__'"] --> S1["阶段1 (L352-362)<br/>load_settings() 读两份 YAML<br/>失败则返回退出码 1"]
    S1 --> S2["阶段2 (L365-393)<br/>setup_logger() 建终端+滚动文件日志<br/>打印运行模式/MQTT/主题/设备数"]
    S2 --> S3["阶段3 (L396-405)<br/>initialize_real_fans() 关 Y4~Y6 + 设 PWM=0%<br/>initialize_heater_off() 关 Y1<br/>失败则中止启动，不连 MQTT"]
    S3 --> S4["阶段4 (L408-418)<br/>创建并启动 temperature_guard 和 cold_guard<br/>把它们挂到 settings 字典里共享"]
    S4 --> S5["阶段5 (L420-424)<br/>创建并启动 dispatcher 控制队列线程<br/>make_on_message() 生成 MQTT 消息回调"]
    S5 --> S6["阶段6 (L426)<br/>create_client() 创建 MQTT 客户端<br/>把 on_message 绑定给它"]
    S6 --> S7["阶段7 (L433-461)<br/>定义 on_telemetry 回调(串行喂给两保护)<br/>创建并启动 poller 5秒传感器轮询线程"]
    S7 --> S8["阶段8 (L464-478)<br/>connect_and_loop() 连上 Broker 并常驻循环<br/>捕获 Ctrl+C 或异常"]
    S8 --> S9["阶段9 finally (L482-492)<br/>依次 stop(): poller → dispatcher → temperature_guard → cold_guard<br/>返回退出码 0"]
```

---

## 三、关键变量与对象词典（本文件里的名字分别指代谁？）

| 变量名 | 它到底指代谁？从哪里来？ | 类型与内部结构举例 | 在本文件中的作用 |
| :--- | :--- | :--- | :--- |
| `settings` | `config_loader.load_settings()` 返回的**全项目共享总档案袋** | `dict`，最初含 `'config'`、`'actuators'`、`'sensors'`、`'servos'`；在 L410、L416 又被 `main()` 塞进了 `'temperature_guard'` 和 `'cold_guard'` 两个对象！ | **极其重要！** 整个项目所有模块都靠传同一个 `settings` 共享配置和两个保护状态机对象。 |
| `config` | `settings['config']` 的简写 | `dict`，对应 `config.yaml` 校验归一化后的全部内容（加了展开后的 `control_topic` 和 `environment_telemetry_topic`） | 方便读写 `runtime`、`mqtt`、`rs485_buses`、`log` 等子配置。 |
| `runtime` | `config['runtime']` | `{'dry_run': False, 'allow_real_control': True}` | 决定是否允许操作真实硬件。 |
| `logger` | `setup_logger()` 创建的日志记录器（名字 `'poultry_rs485_gateway'`） | `logging.Logger` 对象 | 传给所有子模块，保证所有日志都统一按同一格式写进终端和 `logs/gateway.log`。 |
| `dispatcher` | `ControlDispatcher(settings, logger)` 实例 | `ControlDispatcher` 对象 | 控制任务派单员，负责异步排队执行 MQTT 发来的控制指令。 |
| `temperature_guard` | `TemperatureFanGuard(settings, logger)` 实例 | `TemperatureFanGuard` 对象 | 本地高温风机保护器；挂进 `settings['temperature_guard']` 让调度器和 V2 模块也能访问它。 |
| `cold_guard` | `ColdHeaterGuard(settings, logger)` 实例 | `ColdHeaterGuard` 对象 | 本地低温加热保护器；挂进 `settings['cold_guard']` 让调度器和 V2 模块也能访问它。 |
| `client` | `create_client(...)` 返回的 Paho MQTT 客户端 | `paho.mqtt.client.Client` 对象 | 既用来订阅下行控制主题、发状态回执，也传给 `Y1900BPoller` 用来发温湿度遥测。 |
| `poller` | `Y1900BPoller(...)` 实例 | `Y1900BPoller` 对象 | 后台 5 秒采集一次 Y1900B 传感器的巡检员。 |
| `processed_message_ids` | `make_on_message()` 内部建的空集合 `set()` | `set`，如 `{'msg-001', 'msg-002'}` | 记录当前进程已经通过预校验的 V2 `messageId`，用于拦截重复消息。**只存在内存里，重启清空**。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 502 行）

### 第 1 段：导入依赖模块（第 17~48 行）
- **作用**：把 Python 标准库（`logging`, `os`, `json`, `RotatingFileHandler`）和本项目其他 10 个内部模块的功能引进来，供下面的函数调用。
- **注意**：`import` 只引入名字，**不会**在这个时候就连接串口或 MQTT。详细对照见上方 2.2 节表格。

---

### 第 2 段：建立日志系统 `setup_logger(log_config)`（第 58~115 行）
- **功能定位**：给整个网关打造一个“既能实时打印在 SSH 屏幕上、又能自动存盘且不会撑爆硬盘”的日志系统。
- **谁调用它**：`main()` 第 367 行：`logger = setup_logger(config.get('log', {}))`。
- **输入参数详解**：

| 参数名 | 从哪来 / 指代谁 | 类型与示例 | 作用 |
| :--- | :--- | :--- | :--- |
| `log_config` | `config.yaml` 的 `log` 配置块（缺失时由 `main()` 传入 `{}`） | `dict`，含 `dir`、`file`、`level`、`max_bytes`、`backup_count` | 控制日志存在哪、文件名叫啥、记录级别多细、多大自动切文件、保留几份备份。 |

- **返回值**：配置完成的 `logging.Logger` 对象，名字固定为 `'poultry_rs485_gateway'`。
- **逐行逻辑拆解**：
  1. **拼接路径并建文件夹（L60~66）**：
     - `log_config.get('dir', 'logs')`：没配就默认放 `logs` 文件夹；
     - `log_config.get('file', 'gateway.log')`：没配就默认叫 `gateway.log`；
     - `os.path.join(log_dir, log_file)`：拼成 `logs/gateway.log`（相对当前工作目录，在树莓派服务里是 `/home/pi/poultry-rs485-gateway/logs/gateway.log`）；
     - `os.makedirs(log_dir, exist_ok=True)`：目录不存在就自动新建；`exist_ok=True` 表示已存在也不报错。
  2. **确定日志级别并重置处理器（L69~77）**：
     - 把配置的 `'info'` 转大写 `'INFO'`，通过 `getattr(logging, level_name, logging.INFO)` 变成 Python 内部的级别数字（如果配置写了个不存在的级别名，安全回退为 `INFO`）；
     - `logger.handlers.clear()`：如果某个脚本重复调用 `setup_logger`，先把旧处理器清掉，避免同一条日志打印两遍。
  3. **统一时间与文本格式（L80~85）**：
     - 格式为 `2026-11-30 12:00:00 [INFO] 日志正文`。
  4. **挂上两个输出通道（L88~113）**：
     - `console = logging.StreamHandler()`：输出到终端（SSH / `journalctl` 可实时看到）；
     - `file_handler = RotatingFileHandler(...)`：以 UTF-8 编码（防止中文乱码）写入磁盘；当 `gateway.log` 达到 `max_bytes`（默认 `2097152` 字节 = 2 MiB）时，自动改名为 `gateway.log.1` 并开新文件，最多留 `backup_count`（默认 5）个历史备份（`gateway.log.1`~`.5`）。

---

### 第 3 段：云端下行消息回调工厂 `make_on_message(settings, logger, dispatcher)`（第 127~268 行）

> **零基础重点理解（什么是“函数里面套函数”/ 闭包？）**：
> Paho MQTT 库规定消息回调函数的参数格式**只能是固定 3 个**：`(client, userdata, msg)`，不能多传 `settings`、`logger`、`dispatcher`。
> 于是作者用了 Python 经典技巧——**外层函数 `make_on_message(settings, logger, dispatcher)` 像“加工厂”一样，把这三个东西提前打包封存，然后造出并返回一个内层函数 `on_message(client, userdata, msg)`**。
> 以后 MQTT 每次收到消息，就只传 `(client, userdata, msg)` 调用内层 `on_message`，而内层函数因为记住外层的东西（这叫**闭包**），所以既能读配置、记日志、往 `dispatcher` 派单，还能一直共用同一个去重集合 `processed_message_ids`！

- **谁调用它**：
  - 外层 `make_on_message(...)`：`main()` 第 424 行调用一次，拿到返回的函数对象 `on_message`，再在 L426 传给 `mqtt_client.create_client()`；
  - 内层 `on_message(client, userdata, msg)`：**每当云端往订阅的控制主题发来一条消息**，由 Paho MQTT 网络循环自动触发调用。
- **参数详解**：

| 层级 | 参数名 | 指代谁 | 类型 | 作用 |
| :--- | :--- | :--- | :--- | :--- |
| 外层 | `settings` | 总配置字典 | `dict` | 读取 `dry_run`、`status_topic` 及传给 `parse_v2_snapshot` 做校验。 |
| 外层 | `logger` | 共享日志对象 | `Logger` | 打印收到消息、重复拒绝、过期和错误日志。 |
| 外层 | `dispatcher` | `ControlDispatcher` 对象 | 对象 | 把通过初步校验的命令塞进后台控制队列。 |
| 内层 | `client` | 当前 Paho MQTT 客户端 | `Client` | 出错或重复时，用来往状态主题发回执（`publish_status`），以及一起交给 `dispatcher` 供执行完发回执。 |
| 内层 | `userdata` | Paho 用户附加数据 | 任意（未使用） | Paho 规定的固定占位参数，本函数不用它。 |
| 内层 | `msg` | 收到的 MQTT 消息对象 | `MQTTMessage` | `msg.payload` 是云端发来的原始字节串（`bytes`）。 |

- **内层 `on_message` 执行步骤逐段拆解（L147~266）**：
  1. **准备变量（L149~151）**：取出原始字节 `raw_payload = msg.payload`；先设 `command = {}` 兜底，防止后面中途报错时 `except` 分支里找不到 `command` 变量。
  2. **分支 1：识别并处理 V2 策略快照消息（L155~208）**：
     - **步骤 ① 协议识别（L155）**：调用 `control_commands_v2.is_v2_message(raw_payload)`，判断是不是 JSON 对象且 `"protocol": "control.commands.v2"`。
     - **步骤 ② 提取 `messageId` 并查重（L157~191）**：
       - 把字节串按 UTF-8 解码并用 `json.loads()` 变字典，取出 `message_id = payload.get('messageId')`。
       - 检查 `if message_id in processed_message_ids:`：如果以前已经收过相同 ID：
         - 打警告日志（注意：此时还没做过期校验，日志里 `expired=False` 是写死的固定文本）；
         - 构造 V2 失败回执字典（`success: False`, `errorCode: 'DUPLICATE_MESSAGE'`, `results: []`）；
         - 调用 `publish_status(client, status_topic, status, logger)` 发给云端，然后 `return` 立即结束，**不进入控制队列**。
     - **步骤 ③ 预校验封套与有效期（L197）**：
       - 调用 `parse_v2_snapshot(raw_payload, settings)`。注意这行**故意没有用变量接返回值**，纯粹是为了让它在入队前先把格式、必填字段、`timing.expiresAt` 过期时间全部检查一遍；只要不合法就会立刻抛出 `ProtocolError` 跳到 L218。
       - （真正的命令翻译与硬件执行，等后台线程取出队列任务时会再调用一次 `execute_v2_snapshot`。）
     - **步骤 ④ 登记去重并提交给调度器（L199~208）**：
       - `processed_message_ids.add(message_id)`：把 ID 放进内存集合；
       - `dispatcher.submit_v2(client, raw_payload, message_id)`：把任务放进控制队列，立刻 `return` 释放 MQTT 网络线程（**关键设计**：绝不在 MQTT 回调里直接操作慢速串口，防止 MQTT 心跳超时断线！）。
  3. **分支 2：处理旧版 legacy 单设备消息（L210~216）**：
     - 不是 V2 就走到这里，调用 `protocol.parse_control_message(raw_payload)` 解析出标准化 `command` 字典。
     - 如果消息里用了老字段 `device_id`（`command.get('legacy_device_id')` 为真），打一条兼容警告日志。
     - 调用 `dispatcher.submit_legacy(client, command)` 提交到同一个控制队列（注意：legacy 路径**没有**使用上面的 `processed_message_ids` 去重集合）。
  4. **异常处理 1：协议/校验错误 `except ProtocolError as exc`（L218~249）**：
     - 如果错误码是 `'COMMAND_EXPIRED'`（指令已过期），再尝试从原始负载里抠出 `messageId` 打印专门的过期警告日志（抠失败也不影响后面）；
     - 用 `protocol.build_status(exc.command or command, 'nak', error_code=exc.error_code, message=exc.message, dry_run=dry_run)` 生成失败回执；
     - 调用 `publish_status(...)` 发布到 `status_topic`。
  5. **异常处理 2：其他未预料内部错误 `except Exception as exc`（L251~265）**：
     - 用 `logger.exception(...)` 把完整报错堆栈写入日志（方便排查 bug）；
     - 给云端只发统一的 `error_code='INTERNAL_ERROR'` 和提示 `'内部异常，已写入日志'`，不把内部报错堆栈暴露给云端。

---

### 第 4 段：真实设备启动安全初始化 —— 风机 `initialize_real_fans(settings, logger)`（第 278~311 行）
- **功能定位**：网关刚启动、还没连 MQTT 之前，先把所有风机的**电源继电器全部断开**，再把**PWM 调速信号初始化到 0%**，防止树莓派开机或重启瞬间风机意外乱转。
- **谁调用它**：`main()` 第 398 行。
- **内部调用谁**：
  - `relay_controller.set_relay_state(power_point, relay_bus, False)`（L303）
  - `fan_controller.initialize_fans(fan_points)`（L307）
- **参数详解**：
  - `settings`：总配置字典，用来读 `runtime`、`actuators`、`rs485_buses['relay']`；
  - `logger`：日志对象。
- **返回值**：`False`（当前是模拟模式或未授权真实控制，直接跳过）或 `True`（安全初始化完成）。
- **逻辑拆解**：
  1. **双重安全门槛（L284）**：`if runtime.get('dry_run', True) or not runtime.get('allow_real_control', False): return False`。只有 `dry_run=False` **并且** `allow_real_control=True` 才会动真硬件。
  2. **筛出所有风机组（L288~293）**：用列表推导式遍历 `settings['actuators'].values()`，找出 `type == 'pwm_fan_group'` 的 3 组风机配置（注意：此处**没有**过滤 `enabled` 字段）。
  3. **先断电（L295~305）**：对每组风机，按它的 `power_device`（即 `fan_group_01_power`~`03_power`，对应继电器 `Y4/Y5/Y6`）取出继电器点位配置，逐个调用 `set_relay_state(..., False)` 写 `OFF`。
  4. **再初始化 PWM（L307~311）**：所有风机断电后，调用 `initialize_fans(fan_points)` 申请 GPIO 18/13/12 并输出高电平（因为本项目 PWM 反相，高电平 = 0% 目标风速）。

---

### 第 5 段：真实设备启动安全初始化 —— 加热器 `initialize_heater_off(settings, logger)`（第 320~340 行）
- **功能定位**：网关刚启动时，确保 `heater_01`（继电器 `Y1`）处于关闭状态，防止上次程序异常退出后加热器一直通着电。
- **谁调用它**：`main()` 第 400 行。
- **内部调用谁**：`relay_controller.set_relay_state(point, relay_bus, False)`（L336）。
- **逻辑拆解**：
  1. 同样的双重硬件授权检查（L324）；
  2. 在 `settings['actuators']` 里找 `'heater_01'`，找不到或 `enabled` 为 `False` 就返回 `False` 跳过（L328~332）；
  3. 取出 `relay` 总线配置，调用 `set_relay_state(point, relay_bus, False)` 关闭 `Y1`，把底层返回结果 `data` 记入日志，返回 `True`（L334~340）。

---

### 第 6 段：主生命周期总调度 `main()`（第 350~492 行）
- **功能定位**：按严格的 9 个阶段管理整个网关从出生（启动）到死亡（退出）的全生命周期。
- **参数**：无参数。
- **返回值**：整数退出码（`0` 表示正常退出，`1` 表示配置失败、初始化失败或运行异常）。
- **9 大阶段逐行拆解**：
  - **阶段 1：加载配置（L352~362）**：调用 `load_settings()`。若抛出 `ConfigError`，因为此时正式日志器还没建立，先用 `logging.basicConfig(level=logging.ERROR)` 临时打错误日志，然后返回 `1` 终止启动。
  - **阶段 2：建日志并打印开机自检摘要（L365~393）**：调用 `setup_logger()`；把 `dry_run`、MQTT 地址端口、`house_id`、`target_imei`、三个实际展开后的主题、配置里的执行器/传感器/DS2 数量全部打印出来，方便运维人员看一眼日志就知道配得对不对。
  - **阶段 3：真实设备启动安全初始化（L396~405）**：先调 `initialize_real_fans()`，再调 `initialize_heater_off()`。只要其中任何一步抛异常（例如串口插错、继电器板没通电、GPIO 被占用），立刻记录完整异常堆栈并返回 `1`，**坚决不进入 MQTT 连接**。
  - **阶段 4：创建并启动高/低温本地保护（L408~418）**：
    - 创建 `temperature_guard = TemperatureFanGuard(settings, logger)` → 写进 `settings['temperature_guard']` → 调用 `.start()`；
    - 创建 `cold_guard = ColdHeaterGuard(settings, logger)` → 写进 `settings['cold_guard']` → 调用 `.start()`。
    - **为什么要先写进 `settings` 再创建 `dispatcher`？** 因为后面的 `ControlDispatcher` 和 `control_commands_v2` 都要从 `settings` 里把这两个保护对象拿出来做云端命令仲裁！顺序不能颠倒。
  - **阶段 5：创建并启动控制调度器 + 生成消息回调（L420~424）**：
    - `dispatcher = ControlDispatcher(settings, logger)` → `dispatcher.start()`；
    - `on_message = make_on_message(settings, logger, dispatcher)`。
  - **阶段 6：创建 MQTT 客户端（L426）**：`client = create_client(config['mqtt'], on_message, logger)`（此时仅创建对象，还未联网）。
  - **阶段 7：定义遥测回调并启动 Y1900B 传感器轮询（L433~461）**：
    - 定义内部函数 `on_telemetry(payload)`：收到一轮温湿度数据时，**按顺序**先交给 `temperature_guard.process_telemetry(payload)`，再交给 `cold_guard.process_telemetry(payload)`。
    - 构造 `Y1900BPoller(...)`（把传感器字典、传感器 RS485 总线、共享 `client`、环境主题、`house_id`、`target_imei`、`logger`、轮询间隔 `interval_s`、回调 `on_telemetry` 全传进去），然后调用 `poller.start()`。
    - **注意细节**：这里**先启动轮询，再连 MQTT**！这样即使一开机就没网，本地传感器采集和高低温保护也已经正常工作了。
  - **阶段 8：进入 MQTT 网络循环（L464~478）**：
    - 调用 `connect_and_loop(client, config['mqtt'], logger)`，主线程在这里一直阻塞着收发消息。
    - 按 `Ctrl+C` 触发 `KeyboardInterrupt` → 打日志并 `client.disconnect()` 正常结束；
    - 发生其他异常 → 记堆栈并准备返回 `1`。
  - **阶段 9：`finally` 顺序收尾清理（L482~492）**：
    - 不管上面是正常结束、按 `Ctrl+C` 还是抛异常，都会执行：
      1. `poller.stop()`（先停采集，不再产生新数据）；
      2. `dispatcher.stop()`（停控制队列线程）；
      3. `temperature_guard.stop()`（停高温保护线程）；
      4. `cold_guard.stop()`（停低温保护线程，且低温保护配置启用时会自动发一次 `heater_01 OFF`）。

---

### 第 7 段：Python 脚本启动入口（第 500~502 行）
```python
if __name__ == '__main__':
    raise SystemExit(main())
```
- **零基础解释**：
  - `__name__` 是 Python 给每个文件自动贴的身份标签。
  - 当你在终端直接敲 `python3 main.py` 时，它的标签是 `'__main__'`，所以会执行 `main()`；
  - 当别人测试语法或执行 `from main import main` 导入它时，标签是 `'main'`，不会立刻把整套网关拉起来。
  - `raise SystemExit(main())` 把 `main()` 返回的 `0` 或 `1` 交给 Linux/systemd，让操作系统知道程序是正常退出还是出错了。

---

## 五、如果你想修改 `main.py`：常见修改点与避坑指南

1. **想让 `systemd` 发的 `SIGTERM` 停止信号也能像 `Ctrl+C` 一样优雅断开 MQTT 并跑完 `finally` 清理**：
   - 当前代码只捕获 `KeyboardInterrupt`（对应 `SIGINT`），未注册 `signal.signal(signal.SIGTERM, ...)`。如果要补齐，可在 `main()` 进入 `connect_and_loop` 前引入标准库 `signal`，收到 `SIGTERM` 时调用 `client.disconnect()` 跳出 `loop_forever()`。
2. **想防止 `processed_message_ids` 长期运行无限占用内存**：
   - 当前 L139 使用普通 `set()`，永不淘汰旧 ID。如果要限制容量（例如只保留最近 5000 条），可改用 `collections.deque(maxlen=5000)` 配合 `set`。
3. **想让启动安全初始化时也把湿帘 `Y2` 和灯带 `Y3` 关掉**：
   - 可模仿 L320~340 的 `initialize_heater_off()`，增加对 `wetpad_01` 和 `light_01` 调用 `set_relay_state(..., False)`，并在 L400 后调用。
4. **想把 `config.yaml` / `device_map.yaml` 的路径改成命令行参数**：
   - 修改 L354 `load_settings(config_path=..., device_map_path=...)` 即可（`config_loader.py` 已经支持这两个参数）。

---

## 六、答辩高频提问与标准回答

- **Q1：`main.py` 里面为什么没有直接写 Modbus 报文和 PWM 算法？**
  - **答**：本项目采用分层模块化设计，`main.py` 只负责“装配和生命周期调度”（读配置、建日志、开机安全初始化、拉起 4 个后台线程、连接 MQTT、退出清理），把具体协议解析、任务排队、安全保护和硬件驱动拆分到各自独立的模块中，职责清晰、便于单独测试和维护。
- **Q2：为什么要先执行 `initialize_real_fans` 和 `initialize_heater_off`，再连接 MQTT？**
  - **答**：防止程序刚启动或异常重启时，现场风机或加热器残留上一次的通电状态；且在连 MQTT 之前先验证串口和 GPIO 可用，如果硬件初始化失败就直接退出（返回码 1），避免网关带着故障硬件上线接收云端指令。
- **Q3：为什么 `on_message` 收到控制消息后不直接操作继电器或伺服，而是交给 `dispatcher`？**
  - **答**：`on_message` 运行在 Paho MQTT 的网络收发线程里。操作 DS2 伺服电机一次可能需要几秒到十几秒，如果直接在 `on_message` 里同步执行，会卡死 MQTT 网络线程导致心跳超时断线、无法接收新消息。所以 `on_message` 只做极快的查重和预校验，立刻把任务丢给 `ControlDispatcher` 队列，由独立工作线程慢慢执行。
- **Q4：如果网关断网（连不上 MQTT Broker），本地高低温保护还能工作吗？**
  - **答**：可以！在 `main.py` 第 461 行，传感器轮询线程 `poller.start()` 先于 MQTT 连接启动；并且 `Y1900BPoller.poll_once()` 是**先执行本地 `on_telemetry` 回调喂给高低温保护，再判断 MQTT 是否连上才上报云端**，因此断网不影响本地安全保护。
