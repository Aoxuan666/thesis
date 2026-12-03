# 鸡舍 RS485 网关源码 · 零基础全景说明与答辩速查手册

> **给没有 Python 基础同学的阅读建议**：
> 1. **先读本文档（约 10 分钟）**：建立整套系统的“地图”，搞懂每个文件分别是干什么的、它们怎么配合工作。
> 2. **再按需打开对应文件的 `.说明文档.md`**：本目录中**每一份源码、配置、部署文件旁边都有一份同名的 `.说明文档.md`**（例如 `main.py` 旁边就是 `main.py.说明文档.md`），里面把**每一段代码、每一个参数、每一次跨文件调用指代谁**都用大白话讲清楚了。
> 3. **遇到老师/同学提问**：直接翻到本文第三章《答辩/提问高频速查表》，1 秒钟定位“哪个功能在哪个文件、哪一行、哪个参数”。

---

## 一、零基础 5 分钟看懂本项目的必备常识

在看具体代码之前，只需要记住下面 10 个核心概念，你就已经能看懂 90% 的代码结构：

| 术语 / 代码写法 | 通俗类比 | 在本项目里干什么用？ |
| :--- | :--- | :--- |
| **模块（`.py` 文件）** | 一个独立工种的“工人”或“工具箱” | 比如 `relay_controller.py` 是专管继电器的电工，`y1900b_poller.py` 是专管读温湿度的巡检员。 |
| **`import A` / `from A import B`** | “把工友 A 叫过来” / “向工友 A 借工具 B” | 比如 `main.py` 里写 `from relay_controller import set_relay_state`，意思就是：“我主程序要调用 `relay_controller.py` 里的 `set_relay_state` 函数去开关继电器”。 |
| **函数 `def 名字(参数1, 参数2):`** | 一条“标准作业流程（SOP）” | 括号里的叫**参数**（交给它的原料/指令），最后 `return xxx` 叫**返回值**（它干完活交回来的结果）。 |
| **类 `class` 与对象、`self`** | `class` 是“图纸”，对象是按图纸造出来的“实体机器”，`self` 就是“我自己” | 比如 `Y1900BPoller` 是“传感器巡检员图纸”，`main.py` 里用 `poller = Y1900BPoller(...)` 造出一个真正的巡检员；在类内部写 `self._topic`，意思是“我自己身上记着的发布主题”。 |
| **字典 `dict`（花括号 `{键: 值}`）** | 一本“带目录标签的档案袋” | 本项目最常用的数据结构！比如 `settings['config']['mqtt']['host']` 就是从大档案袋 `settings` → 打开 `config` 夹子 → 打开 `mqtt` 夹子 → 拿出 `host`（服务器地址）。`字典.get('键', 默认值)` 表示“有这个标签就取它，没有就用默认值，不报错”。 |
| **列表 `list` `[a, b]` / 集合 `set` `{a, b}` / 元组 `tuple` `(a, b)`** | 列表=排队清单；集合=不能重复的名单；元组=装好不能改的打包盒 | 比如 `processed_message_ids = set()` 用来记已经处理过的消息 ID（防重复执行）；`results = []` 用来按顺序收集各设备结果。 |
| **回调函数（Callback）与闭包** | “留个电话号码，等事情发生时你再打给我” | 比如 `main.py` 定义了 `on_message` 并交给 `mqtt_client`，并不是立刻执行它，而是告诉 MQTT 库：“**以后**云端发来消息时，你再自动调用我给你的这个函数”。内层函数能直接用外层函数的变量，就叫**闭包**。 |
| **多线程（`Thread`）、队列（`Queue`）、锁（`RLock`/`Condition`）** | 多线程=多个员工同时干活；队列=排号取餐窗口；锁=卫生间门锁（一次只能进一人） | 网关同时要收云端消息、5 秒读一次传感器、执行慢速串口动作、监控高低温保护，所以开了多条后台线程；用锁（如 `_RELAY_LOCK`、`_fan_lock`、`_heater_lock`）防止两个线程同时抢同一个串口或同一个设备打架。 |
| **`try / except / finally`** | `try`=试着干；`except`=出错了怎么善后；`finally`=不管成不成，最后必须收拾现场 | 比如打开串口读写后，`finally` 里一定会关闭串口（`connection.close()`）或给伺服断使能，防止串口被永久占死。 |
| **MQTT vs RS485/Modbus RTU vs GPIO/PWM** | MQTT=连云端的“互联网对讲机”；RS485/Modbus=连现场硬件的“工业有线电话”；GPIO/PWM=树莓派主板直接伸出的“调速电线” | **答辩必考区分！** 三者完全不同：<br>① 树莓派与**云端**通过互联网走 **MQTT**（JSON 文本消息）；<br>② 树莓派与**温湿度传感器 Y1900B、继电器板、DS2 伺服电机**通过三条 USB 转 RS485 线走 **Modbus RTU**（二进制字节报文）；<br>③ 树莓派与**三组风机调速信号**直接通过主板 **GPIO 引脚输出 25kHz PWM 方波**（同时用继电器 Y4/Y5/Y6 控风机供电）。 |

---

## 二、整个系统到底在干什么？（全景架构与四大核心流程）

本目录是运行在 **树莓派 5（Raspberry Pi OS）** 上的**鸡舍环境智能控制边缘网关**。它就像鸡舍现场的“大管家”，向上对接云端平台（通过 MQTT），向下直接管着 **3 个温湿度传感器 + 1 块 16 路 RS485 继电器板 + 3 组 PWM 调速风机 + 2 台 DS2 伺服电机（挡板与小窗）**，并且内置了**即使断网也能独立工作**的本地高温风机保护和本地低温加热保护。

### 2.1 系统分层架构图

```mermaid
flowchart TB
    Cloud["云端控制平台 / MQTT Broker<br/>(203.176.92.165:1883)"]

    subgraph Entry["1. 入口与配置层"]
        LegacyEntry["mqtt_rs485_gateway.py<br/>(历史兼容入口)"] --> Main["main.py<br/>(唯一推荐总入口)"]
        CfgYaml["config.yaml<br/>(网络/串口/阈值配置)"] --> CfgLoader["config_loader.py<br/>(配置加载与校验)"]
        DevYaml["device_map.yaml<br/>(设备映射与机械标定)"] --> CfgLoader
        CfgLoader --> Main
    end

    subgraph Network["2. 通信与协议层"]
        MqttCli["mqtt_client.py<br/>(Paho MQTT 连接/订阅/发布)"]
        V2Proto["control_commands_v2.py<br/>(V2 策略快照解析与分流执行)"]
        LegacyProto["protocol.py<br/>(旧版单设备协议解析与回执)"]
        Dispatcher["control_dispatcher.py<br/>(单队列串行控制调度器)"]
    end

    subgraph Guard["3. 传感器轮询与本地安全保护层"]
        Poller["y1900b_poller.py<br/>(5秒轮询3路温湿度)"]
        TempGuard["temperature_guard.py<br/>(高温风机保护状态机与仲裁)"]
        ColdGuard["cold_heater_guard.py<br/>(低温加热保护状态机与仲裁)"]
        Safety["safety.py<br/>(设备动作校验/旧小窗互锁)"]
    end

    subgraph Driver["4. 统一执行器与底层硬件驱动层"]
        Actuators["actuators.py<br/>(执行器统一调度层)"]
        FanCtrl["fan_controller.py<br/>(lgpio 25kHz 反相 PWM)"]
        RelayCtrl["relay_controller.py<br/>(Modbus 0x06 继电器控制)"]
        DS2Ctrl["ds2_controller.py<br/>(角度↔位置线性插值与闭环)"]
        DS2Servo["ds2_servo.py<br/>(Modbus RTU 0x03/0x06/0x10 伺服底层)"]
    end

    subgraph HW["5. 鸡舍现场物理硬件"]
        HW_Y1900B["/dev/ttyUSB1 (9600 8N1)<br/>3台 Y1900B 温湿度传感器<br/>从站 ID=1,2,3"]
        HW_Relay["/dev/ttyUSB2 (38400 8N1)<br/>16路继电器板 (ID=1)<br/>Y1加热/Y2湿帘/Y3灯/Y4~Y6风机供电"]
        HW_GPIO["树莓派 gpiochip0<br/>PWM: GPIO 18 / 13 / 12"]
        HW_DS2["/dev/ttyUSB0 (19200 8E1)<br/>2台 DS2 伺服电机<br/>ID=1挡板 / ID=2小窗"]
    end

    Cloud <-->|"MQTT 下行控制 / 上行状态与遥测"| MqttCli
    Main --> MqttCli
    Main --> Dispatcher
    Main --> TempGuard
    Main --> ColdGuard
    Main --> Poller

    MqttCli -->|"on_message 回调"| Main
    Main -->|"预校验与去重"| V2Proto
    Main -->|"旧协议解析"| LegacyProto
    Main -->|"submit_v2 / submit_legacy"| Dispatcher

    Dispatcher -->|"V2 任务"| V2Proto
    Dispatcher -->|"legacy 任务"| Actuators
    Dispatcher -->|"legacy 风机仲裁"| TempGuard
    Dispatcher -->|"legacy 加热仲裁"| ColdGuard

    V2Proto -->|"风机批次仲裁"| TempGuard
    V2Proto -->|"加热器仲裁"| ColdGuard
    V2Proto -->|"普通设备/DS2"| Actuators

    Poller -->|"on_telemetry 回调"| TempGuard
    Poller -->|"on_telemetry 回调"| ColdGuard
    Poller -->|"MQTT 发布遥测"| MqttCli

    TempGuard -->|"execute_fan_plan"| Actuators
    ColdGuard -->|"execute(heater_01)"| Actuators
    Actuators --> Safety
    Actuators --> FanCtrl
    Actuators --> RelayCtrl
    Actuators --> DS2Ctrl
    DS2Ctrl --> DS2Servo

    Poller <-->|"RS485"| HW_Y1900B
    RelayCtrl <-->|"RS485"| HW_Relay
    FanCtrl -->|"PWM"| HW_GPIO
    DS2Servo <-->|"RS485"| HW_DS2
```

### 2.2 四条核心运行流程（一图读懂代码怎么跑起来）

#### 流程 A：网关启动流程（`python3 main.py` 执行后发生了什么？）
1. **读配置**：`main.py` 调用 `config_loader.load_settings()`，读取 `config.yaml` 和 `device_map.yaml`，检查格式、展开 MQTT 主题模板，把 `ds2` 伺服拆分到 `settings['servos']`，其余执行器留在 `settings['actuators']`。
2. **建日志**：`main.py` 调用 `setup_logger()`，建立终端 + 滚动文件日志（`logs/gateway.log`，单文件 2 MiB，保留 5 份备份）。
3. **启动安全初始化**（仅当 `dry_run=false` 且 `allow_real_control=true`）：
   - `initialize_real_fans()`：先把三组风机供电继电器 `Y4/Y5/Y6` 全部写 OFF，再初始化三路 PWM 引脚（GPIO 18/13/12 输出高电平 = 反相 0% 目标）。
   - `initialize_heater_off()`：把 `heater_01`（继电器 `Y1`）写 OFF。
   - 若这一步出错，直接退出，不连 MQTT。
4. **启动 4 个后台工作线程**（彼此并发）：
   - `temperature_guard.start()` → `temperature-fan-guard` 线程（高温风机保护）。
   - `cold_guard.start()` → `cold-heater-guard` 线程（低温加热保护）。
   - `dispatcher.start()` → `control-command-worker` 线程（控制指令单队列调度）。
   - `poller.start()` → `y1900b-poller` 线程（每 5 秒轮询 3 路 Y1900B 温湿度）。
5. **进入 MQTT 主循环**：创建 Paho MQTT 客户端并调用 `connect_and_loop()` 连接 Broker，连上后自动订阅 `control/120101000700402/Y1900B01/command`，主线程阻塞在这里持续收发网络事件；收到 `Ctrl+C` 时断开 MQTT 并在 `finally` 中依次停止 4 个后台线程。

#### 流程 B：温湿度采集与本地保护闭环（每 5 秒自动循环，断网也能运行）
1. `y1900b_poller.py` 打开 `/dev/ttyUSB1`（9600, 8N1），按名字排序依次给从站 `1`、`2`、`3` 发 Modbus `0x03` 读 2 个保持寄存器（失败最多试 2 次，间隔 0.2s；测点之间隔 0.15s）。
2. 校验 9 字节响应帧和 CRC16，将原始值除以 `100` 得到摄氏温度（支持 16 位补码负温）和相对湿度，计算所有在线测点的平均值，组装成 `environment.telemetry.v1` 字典。
3. **先走本地回调（不依赖联网！）**：调用 `main.py` 传入的 `on_telemetry(payload)`：
   - 先交给 `temperature_guard.process_telemetry(payload)` 判断是否触发高温保护（任一有效测点 ≥ 65℃ 或 ≥ 2 个有效测点 ≥ 50℃）或释放（全部 3 个预期测点在线且 ≤ 35℃ 连续 2 轮）。
   - 再交给 `cold_guard.process_telemetry(payload)` 判断是否触发低温保护（任一有效测点 ≤ 13℃ 连续 2 轮）、失联保护（全部测点丢失满 5 秒）、最长通电限制（满 300 秒）或释放（有效测点全部 ≥ 15℃ 连续 3 轮）。
4. **再发给云端**：如果此时 `mqtt_client.is_connected()` 为真，用 QoS 1 发布到 `telemetry/120101000700402/Y1900B01/environment`。

#### 流程 C：云端 V2 策略快照下行控制（主业务控制通道）
1. 云端往 `control/120101000700402/Y1900B01/command` 发一条 JSON 消息（含 `"protocol": "control.commands.v2"`）。
2. `mqtt_client` 触发 `main.py` 里的 `on_message` 回调：
   - 用 `is_v2_message()` 认出这是 V2 消息；
   - 检查 `messageId` 是否已在内存集合 `processed_message_ids` 中（重复就直接回传 `DUPLICATE_MESSAGE` 拒绝）；
   - 调用 `parse_v2_snapshot()` 预校验格式和 `timing.expiresAt` 过期时间；
   - 把 `messageId` 记入去重集合，调用 `dispatcher.submit_v2()` 放进控制队列（入队瞬间顺手保存当前高温保护的 `fan_context = (epoch, active)`）。
3. 后台线程 `control-command-worker` 按先来后到（FIFO）从队列取出任务，调用 `execute_v2_snapshot()`：
   - 再次解析并检查是否“在排队期间过期了”；
   - 把云端名字翻译成内部逻辑设备名（如 `fans.large` → `fan_group_01~03`、`heating` → `heater_01`、`waterPumps.gable/side` → `wetpad_01`、`light` → `light_01`、`inlets.gableCurtain` → `baffle_01`、`inlets.smallWindows` → `window_01`）；
   - 开 2 个线程**并行执行两个互不干扰的硬件分支**：
     - **普通执行器分支**：先批量执行三组风机（经 `temperature_guard.execute_cloud_fan_plan` 仲裁 → 两阶段先设 PWM 再开供电继电器），再依次执行 `heater_01`（经 `cold_guard.execute_cloud_heater` 仲裁）、`wetpad_01`、`light_01`。
     - **DS2 伺服分支**：按顺序先执行 `baffle_01`（挡板），再执行 `window_01`（小窗），因为两台伺服共用同一根 `/dev/ttyUSB0` 总线。
4. 两分支全部完成后，汇总每个设备的成败和伺服最终位置，组装成 `strategy_snapshot_result` 发回状态主题 `poultry/status/relay`。

#### 流程 D：云端 legacy 旧协议单设备控制（兼容通道）
1. 若消息不是 V2 格式，`on_message` 调用 `protocol.parse_control_message()` 解析单设备命令（兼容旧字段 `device_id` → `device`），再调用 `dispatcher.submit_legacy()` 入队。
2. 工作线程取出后，按设备归属走相应保护仲裁（`heater_01` 走 `cold_guard`，风机组及风机供电继电器走 `temperature_guard`，其余直接走 `actuators.execute`），最后用 `protocol.build_status()` 组装回执发往 `poultry/status/relay`。

---

## 三、答辩 / 提问高频速查表：「哪个功能在哪个文件里？」

老师或评审最常问的问题，都可以直接对照下表 1 秒找到精确文件、函数与说明文档：

| 可能会问的问题（功能点） | 所在文件 | 具体函数 / 类 / 配置项 | 详细说明文档 |
| :--- | :--- | :--- | :--- |
| **整个程序从哪里启动？启动顺序是什么？** | `main.py` | `main()`（L350~L492）、入口 `if __name__ == '__main__'` | [main.py.说明文档.md](main.py.说明文档.md) |
| **为什么还有个 `mqtt_rs485_gateway.py`？** | `mqtt_rs485_gateway.py` | 仅做历史兼容转发，内部直接调用 `main.main()` | [mqtt_rs485_gateway.py.说明文档.md](mqtt_rs485_gateway.py.说明文档.md) |
| **开机自动启动、进程崩了自动重启在哪配？** | `deploy/poultry-rs485-gateway.service` | systemd 单元文件（`ExecStart`、`Restart=always`） | [deploy/poultry-rs485-gateway.service.说明文档.md](deploy/poultry-rs485-gateway.service.说明文档.md) |
| **配置文件怎么读取和校验？为什么有 `servos` 和 `actuators` 两个字典？** | `config_loader.py` | `load_settings()`（L330~L350）、`_validate_system_config()`、`_validate_device_map()` | [config_loader.py.说明文档.md](config_loader.py.说明文档.md) |
| **MQTT 服务器 IP、端口、主题、保活时间、日志大小在哪改？** | `config.yaml` | `mqtt`、`device_identity`、`topics`、`log` 节 | [config.yaml.说明文档.md](config.yaml.说明文档.md) |
| **模拟模式（不操作真硬件）和真实控制开关在哪控制？** | `config.yaml` + 多处代码校验 | `runtime.dry_run` 与 `runtime.allow_real_control`（必须 `false` + `true` 才真控） | [config.yaml.说明文档.md](config.yaml.说明文档.md) |
| **三条 RS485 串口路径、波特率、校验位在哪配？** | `config.yaml` | `rs485_buses.ds2`（19200 8E1）、`sensors`（9600 8N1）、`relay`（38400 8N1） | [config.yaml.说明文档.md](config.yaml.说明文档.md) |
| **每个设备对应的 GPIO、继电器通道 Y1~Y6、Modbus 从站号在哪改？** | `device_map.yaml` | `actuators`、`sensors` 节 | [device_map.yaml.说明文档.md](device_map.yaml.说明文档.md) |
| **MQTT 怎么连接 Broker、怎么订阅主题、怎么发状态回执？** | `mqtt_client.py` | `create_client()`、`connect_and_loop()`、`publish_status()` | [mqtt_client.py.说明文档.md](mqtt_client.py.说明文档.md) |
| **怎么防止同一条 V2 指令被重复执行？** | `main.py` | `make_on_message()` 里的 `processed_message_ids = set()`（内存去重） | [main.py.说明文档.md](main.py.说明文档.md) |
| **指令过期（`expiresAt`）在哪判断？排队期间过期怎么办？** | `control_commands_v2.py` + `control_dispatcher.py` | `_parse_expiry()`、`parse_v2_snapshot()`（入队前预校验 + 出队执行时二次校验） | [control_commands_v2.py.说明文档.md](control_commands_v2.py.说明文档.md) |
| **云端名字怎么翻译成现场设备？（如大风机数量怎么折算成 1~3 组、两个水泵怎么合并到 Y2？）** | `control_commands_v2.py` | `parse_v2_snapshot()`（L172~L315） | [control_commands_v2.py.说明文档.md](control_commands_v2.py.说明文档.md) |
| **为什么普通设备和 DS2 伺服能并行，但不会两条命令同时抢总线？** | `control_dispatcher.py` + `control_commands_v2.py` | 外部单队列 FIFO 串行（`ControlDispatcher`），单条 V2 快照内部用 `ThreadPoolExecutor(max_workers=2)` 分两支并行 | [control_dispatcher.py.说明文档.md](control_dispatcher.py.说明文档.md) |
| **旧版单设备 JSON 协议在哪解析？状态回执怎么拼？** | `protocol.py` | `parse_control_message()`、`build_status()`、`ProtocolError` | [protocol.py.说明文档.md](protocol.py.说明文档.md) |
| **启动时怎么保证风机和加热器默认处于安全关闭状态？** | `main.py` | `initialize_real_fans()`（先断 Y4~Y6 再初始化 PWM）、`initialize_heater_off()`（断 Y1） | [main.py.说明文档.md](main.py.说明文档.md) |
| **执行器总入口在哪？怎么判断把命令发给风机、继电器还是伺服？** | `actuators.py` | `execute()`（L213~L320）、`execute_fan_plan()`（L50~L142） | [actuators.py.说明文档.md](actuators.py.说明文档.md) |
| **为什么三组风机要“先全设 PWM，再开电源继电器”两阶段执行？** | `actuators.py` | `execute_fan_plan()`（Stage 1 设 PWM，Stage 2 仅对 PWM 成功的组上电） | [actuators.py.说明文档.md](actuators.py.说明文档.md) |
| **风机 25kHz PWM 怎么生成？为什么占空比是 `100 - speed_pct` 反相的？** | `fan_controller.py` | `FanPWMController.set_speed()`（L60~L95）、`PWM_FREQUENCY_HZ = 25_000` | [fan_controller.py.说明文档.md](fan_controller.py.说明文档.md) |
| **继电器 Y1~Y16 怎么转成 Modbus 报文？怎么确保发送成功？** | `relay_controller.py` | `channel_number()`、`build_write_frame()`（功能码 `0x06`，地址 `通道号-1`）、`set_relay_state()`（回显全帧比对 + `_RELAY_LOCK`） | [relay_controller.py.说明文档.md](relay_controller.py.说明文档.md) |
| **挡板/小窗的 0°~90° 角度怎么换算成伺服脉冲位置？标定值在哪？** | `ds2_controller.py` + `device_map.yaml` | `angle_to_position()`（两点线性插值）、`move_to_angle()`（最多 3 次闭环修正，容差 50/100） | [ds2_controller.py.说明文档.md](ds2_controller.py.说明文档.md) |
| **DS2 伺服底层 Modbus 寄存器地址、控制字、CRC16、32位低字在前在哪实现？** | `ds2_servo.py` | `crc16_modbus()`、`ModbusRTU`、`DS2Servo`（P02/P0B/P0C/P0D/P10 寄存器） | [ds2_servo.py.说明文档.md](ds2_servo.py.说明文档.md) |
| **温湿度传感器怎么每 5 秒读一次？负数温度怎么解析？离线怎么处理？** | `y1900b_poller.py` | `Y1900BPoller`、`_build_read_frame()`、`_decode_response()`（0.01 倍率 + 16 位补码） | [y1900b_poller.py.说明文档.md](y1900b_poller.py.说明文档.md) |
| **高温自动开满速风机、拦截云端指令、防旧指令恢复在哪实现？** | `temperature_guard.py` | `TemperatureFanGuard`（65℃单点 / 50℃双点触发，35℃全在线连续2轮释放，`epoch`/`revision`机制） | [temperature_guard.py.说明文档.md](temperature_guard.py.说明文档.md) |
| **低温自动开加热、最长通电 300 秒锁存、传感器掉线 5 秒断电在哪实现？** | `cold_heater_guard.py` | `ColdHeaterGuard`（≤13℃连续2轮触发，≥15℃连续3轮释放，`SENSOR_LOST`/`MAX_ON` 锁存） | [cold_heater_guard.py.说明文档.md](cold_heater_guard.py.说明文档.md) |
| **小窗正反转防同时通电的互锁在哪？超时保护实现了吗？** | `safety.py` | `plan_window_action()`（仅旧双继电器小窗模拟路径使用）、`check_timeout()`（目前是预留空壳，固定返回 True） | [safety.py.说明文档.md](safety.py.说明文档.md) |
| **项目需要装哪些系统包和 Python 第三方库？** | `system-packages.txt` + `requirements.txt` + `DEPLOY.md` | `python3-serial`、`python3-lgpio`、`paho-mqtt`、`PyYAML` | [DEPLOY.md.说明文档.md](DEPLOY.md.说明文档.md) |

---

## 四、全项目 22 个文件清单与对应说明文档导航

按“从上到下、从入口到底层”的推荐学习顺序排列：

### 第 1 组：入口、配置与系统框架
| 序号 | 原文件 | 行数 | 一句话作用 | 配套零基础说明文档 |
| :---: | :--- | :---: | :--- | :--- |
| 1 | [main.py](main.py) | 502 | 网关唯一推荐总入口，负责组装启动所有模块和退出清理 | [main.py.说明文档.md](main.py.说明文档.md) |
| 2 | [mqtt_rs485_gateway.py](mqtt_rs485_gateway.py) | 19 | 历史兼容启动入口，仅把调用转发给 `main.main()` | [mqtt_rs485_gateway.py.说明文档.md](mqtt_rs485_gateway.py.说明文档.md) |
| 3 | [config.yaml](config.yaml) | 145 | 系统核心运行配置（开关、MQTT、主题、三条串口、高低温阈值、日志） | [config.yaml.说明文档.md](config.yaml.说明文档.md) |
| 4 | [device_map.yaml](device_map.yaml) | 203 | 硬件点位映射表（风机 GPIO、继电器 Y1~Y6、DS2 标定、3 路传感器） | [device_map.yaml.说明文档.md](device_map.yaml.说明文档.md) |
| 5 | [config_loader.py](config_loader.py) | 350 | 读取、补全默认值并严格校验两份 YAML，拆出 `actuators` 与 `servos` | [config_loader.py.说明文档.md](config_loader.py.说明文档.md) |

### 第 2 组：云端通信、协议解析与任务调度
| 序号 | 原文件 | 行数 | 一句话作用 | 配套零基础说明文档 |
| :---: | :--- | :---: | :--- | :--- |
| 6 | [mqtt_client.py](mqtt_client.py) | 125 | Paho MQTT 客户端封装：连接 Broker、订阅控制主题、发布状态回执 | [mqtt_client.py.说明文档.md](mqtt_client.py.说明文档.md) |
| 7 | [protocol.py](protocol.py) | 206 | 旧版（legacy）单设备 JSON 控制协议解析、异常类与状态回执构造 | [protocol.py.说明文档.md](protocol.py.说明文档.md) |
| 8 | [control_commands_v2.py](control_commands_v2.py) | 547 | 新版（V2）云端策略快照协议解析、设备翻译、两分支并行执行与结果汇总 | [control_commands_v2.py.说明文档.md](control_commands_v2.py.说明文档.md) |
| 9 | [control_dispatcher.py](control_dispatcher.py) | 287 | 单队列异步任务调度器：顺序执行控制任务、处理过期/异常并发布回执 | [control_dispatcher.py.说明文档.md](control_dispatcher.py.说明文档.md) |

### 第 3 组：传感器轮询与本地安全保护（高含金量核心）
| 序号 | 原文件 | 行数 | 一句话作用 | 配套零基础说明文档 |
| :---: | :--- | :---: | :--- | :--- |
| 10 | [y1900b_poller.py](y1900b_poller.py) | 311 | 后台每 5 秒轮询 3 台 Y1900B 温湿度传感器，触发本地保护并上报云端 | [y1900b_poller.py.说明文档.md](y1900b_poller.py.说明文档.md) |
| 11 | [temperature_guard.py](temperature_guard.py) | 350 | 本地高温风机保护状态机与云端风机命令仲裁器（含 `epoch` 防旧指令） | [temperature_guard.py.说明文档.md](temperature_guard.py.说明文档.md) |
| 12 | [cold_heater_guard.py](cold_heater_guard.py) | 380 | 本地低温加热保护状态机与仲裁器（独立管 `heater_01`，含掉线与超时锁存） | [cold_heater_guard.py.说明文档.md](cold_heater_guard.py.说明文档.md) |
| 13 | [safety.py](safety.py) | 113 | 设备动作合法性校验、旧式双继电器小窗互锁步骤规划及预留超时接口 | [safety.py.说明文档.md](safety.py.说明文档.md) |

### 第 4 组：执行器分派与底层硬件驱动
| 序号 | 原文件 | 行数 | 一句话作用 | 配套零基础说明文档 |
| :---: | :--- | :---: | :--- | :--- |
| 14 | [actuators.py](actuators.py) | 320 | 统一执行器调度层：按设备类型分派至风机两阶段、继电器、DS2 或模拟路径 | [actuators.py.说明文档.md](actuators.py.说明文档.md) |
| 15 | [fan_controller.py](fan_controller.py) | 136 | 树莓派 `lgpio` 25kHz 反相 PWM 风机调速底层驱动 | [fan_controller.py.说明文档.md](fan_controller.py.说明文档.md) |
| 16 | [relay_controller.py](relay_controller.py) | 133 | ZS-DO-R-5A-16 继电器板 Modbus RTU（0x06）写控制与回显校验 | [relay_controller.py.说明文档.md](relay_controller.py.说明文档.md) |
| 17 | [ds2_controller.py](ds2_controller.py) | 280 | DS2 伺服业务层：0°~90° 端点线性插值、最多 3 次位置闭环修正与故障拦截 | [ds2_controller.py.说明文档.md](ds2_controller.py.说明文档.md) |
| 18 | [ds2_servo.py](ds2_servo.py) | 688 | DS2 伺服 Modbus RTU 底层驱动：CRC16、帧解析、寄存器读写与 PP/PV 运动 | [ds2_servo.py.说明文档.md](ds2_servo.py.说明文档.md) |

### 第 5 组：依赖清单与树莓派部署运维
| 序号 | 原文件 | 行数 | 一句话作用 | 配套零基础说明文档 |
| :---: | :--- | :---: | :--- | :--- |
| 19 | [requirements.txt](requirements.txt) | 4 | Python 应用层第三方依赖清单（`paho-mqtt`、`PyYAML`） | [requirements.txt.说明文档.md](requirements.txt.说明文档.md) |
| 20 | [system-packages.txt](system-packages.txt) | 5 | 树莓派 Debian 系统级 apt 依赖包清单（pip、pyserial、lgpio） | [system-packages.txt.说明文档.md](system-packages.txt.说明文档.md) |
| 21 | [deploy/poultry-rs485-gateway.service](deploy/poultry-rs485-gateway.service) | 53 | Linux `systemd` 后台常驻与开机自启服务配置文件 | [deploy/poultry-rs485-gateway.service.说明文档.md](deploy/poultry-rs485-gateway.service.说明文档.md) |
| 22 | [DEPLOY.md](DEPLOY.md) | 169 | 现场正式运行基线部署手册与上线检查步骤 | [DEPLOY.md.说明文档.md](DEPLOY.md.说明文档.md) |

---

## 五、跨文件调用关系全景表（谁调了谁？传什么？返回什么？）

当别人问你“这个函数是从哪里调进来的？里面又调了哪个文件？”，直接查这张表：

| 调用方（从哪来） | 被调用方（到哪去） | 调用的具体函数 / 类 | 干什么用？ |
| :--- | :--- | :--- | :--- |
| `mqtt_rs485_gateway.py` | `main.py` | `main()` | 历史兼容入口直接启动主程序 |
| `main.py` | `config_loader.py` | `load_settings()`, `ConfigError` | 读取并校验两份 YAML，得到全项目共享的 `settings` 字典 |
| `main.py` | `relay_controller.py` | `set_relay_state()` | 启动安全初始化：关断三组风机供电 `Y4~Y6` 和加热器 `Y1` |
| `main.py` | `fan_controller.py` | `initialize_fans()` | 启动安全初始化：申请 GPIO 18/13/12 并置高电平（0% 目标） |
| `main.py` | `temperature_guard.py` | `TemperatureFanGuard` | 创建并启动高温风机保护对象，存入 `settings['temperature_guard']`，接收 `on_telemetry` |
| `main.py` | `cold_heater_guard.py` | `ColdHeaterGuard` | 创建并启动低温加热保护对象，存入 `settings['cold_guard']`，接收 `on_telemetry` |
| `main.py` | `control_dispatcher.py` | `ControlDispatcher` | 创建并启动控制队列调度线程；在 `on_message` 里提交 V2/legacy 任务 |
| `main.py` | `control_commands_v2.py` | `is_v2_message()`, `parse_v2_snapshot()` | 识别 V2 协议并在入队前做消息封套与过期时间预校验 |
| `main.py` | `protocol.py` | `parse_control_message()`, `build_status()`, `ProtocolError` | 解析旧版控制消息、捕获协议错误并构造失败回执 |
| `main.py` | `mqtt_client.py` | `create_client()`, `connect_and_loop()`, `publish_status()` | 创建 MQTT 客户端、进入网络主循环、发布重复/错误回执 |
| `main.py` | `y1900b_poller.py` | `Y1900BPoller` | 启动每 5 秒轮询 3 路传感器的后台线程，并传入 `on_telemetry` 回调 |
| `control_dispatcher.py` | `control_commands_v2.py` | `execute_v2_snapshot()`, `PROTOCOL` | 工作线程取出 V2 任务后，执行整条策略快照 |
| `control_dispatcher.py` | `actuators.py` | `execute()` | 工作线程通过 `operation` 闭包执行 legacy 单设备命令 |
| `control_dispatcher.py` | `temperature_guard.py` | `cloud_context()`, `execute_cloud_call()` | 入队时取保护上下文快照；执行 legacy 风机命令时经高温保护仲裁 |
| `control_dispatcher.py` | `cold_heater_guard.py` | `execute_cloud_heater()` | 执行 legacy `heater_01` 命令时经低温保护仲裁 |
| `control_dispatcher.py` | `mqtt_client.py` | `publish_status()` | 任务执行完或报错后，向 `poultry/status/relay` 发回执 |
| `control_dispatcher.py` | `protocol.py` | `ProtocolError`, `build_status()` | 处理协议错误并组装 legacy 状态回执 |
| `control_commands_v2.py` | `temperature_guard.py` | `cloud_context()`, `execute_cloud_fan_plan()` | V2 风机分支必须经过高温保护仲裁，不能绕过本地高温接管 |
| `control_commands_v2.py` | `cold_heater_guard.py` | `execute_cloud_heater()` | V2 加热器必须经过低温保护仲裁，不能绕过本地低温接管 |
| `control_commands_v2.py` | `actuators.py` | `execute()`, `execute_fan_plan()` | 调用统一执行器（普通设备、DS2、无高温保护时的风机批次） |
| `control_commands_v2.py` | `protocol.py` | `ProtocolError` | 抛出统一的 V2 协议/过期异常 |
| `temperature_guard.py` | `actuators.py` | `execute_fan_plan()` | 高温保护线程下发三组风机 100% 或 0% 计划；云端放行时也调用它 |
| `cold_heater_guard.py` | `actuators.py` | `execute()` | 低温保护线程下发 `heater_01` 的 `on` 或 `off` |
| `actuators.py` | `safety.py` | `validate_device_action()`, `plan_window_action()` | 检查设备类型是否允许该动作；规划旧式双继电器小窗互锁步骤 |
| `actuators.py` | `protocol.py` | `RESERVED_UNSUPPORTED_ACTIONS` | 拦截预留未实现动作（`set_frequency`、`set_temperature`） |
| `actuators.py` | `fan_controller.py` | `set_fan_speed()` | 真实模式下设置风机 PWM 占空比（延迟导入） |
| `actuators.py` | `relay_controller.py` | `set_relay_state()` | 真实模式下控制风机供电继电器和普通继电器（延迟导入） |
| `actuators.py` | `ds2_controller.py` | `build_ds2_controller()` | 构造指定伺服（`baffle_01`/`window_01`）的业务控制器 |
| `ds2_controller.py` | `ds2_servo.py` | `DS2Config`, `DS2Servo` | 下发真实 Modbus 寄存器指令（运动、停止、断使能、读位置/转速/故障） |
| `relay_controller.py` | `ds2_servo.py` | `crc16_modbus()` | **仅复用 CRC16 校验算法**，与伺服逻辑无关 |
| `y1900b_poller.py` | `ds2_servo.py` | `crc16_modbus()` | **仅复用 CRC16 校验算法**，与伺服逻辑无关 |

---

## 六、常见改参数 / 改代码实战速查手册

如果老师或现场需求让你修改某个参数或功能，先看这里就知道**改哪儿、改完要注意什么**：

| 你想实现什么修改？ | 要改哪个文件？ | 怎么改 & 避坑提醒 |
| :--- | :--- | :--- |
| **切换到“只模拟不动真设备”的安全测试模式** | `config.yaml` | 把 `runtime.dry_run` 改为 `true`（或把 `allow_real_control` 改为 `false`）。注意：Y1900B 传感器轮询仍会尝试打开 `/dev/ttyUSB1`，只是执行器不再写硬件。 |
| **修改 MQTT 服务器地址、端口或鸡舍号/终端号** | `config.yaml` | 改 `mqtt.host`、`mqtt.port`、`device_identity.house_id`（必须带引号保持字符串！）、`device_identity.target_imei`。改完后 `topics` 里的 `{house_id}` 和 `{target_imei}` 会自动展开，无需改 Python 代码。 |
| **换了 USB 插口导致串口号变了（例如 ttyUSB0 和 ttyUSB1 对调）** | `config.yaml` | 修改 `rs485_buses` 下 `ds2`、`sensors`、`relay` 各自的 `port`。注意不要改错波特率和校验位（DS2 固定 8E1，继电器固定 38400 8N1，改错会被代码校验直接报错拒绝）。 |
| **调整高温保护阈值（如改成单点 60℃ 或释放 32℃）** | `config.yaml` | 修改 `temperature_guard` 下的 `critical_any_sensor_c`、`high_two_sensors_c`、`normal_release_c`、`release_confirm_samples`。**必须满足** `normal_release_c < high_two_sensors_c <= critical_any_sensor_c`，且 `fan_speed_pct` 目前被 `config_loader.py` 强制限制必须为 `100`（若想改非 100%，需同步改 `config_loader.py` 第 188 行）。 |
| **调整低温加热保护阈值或最长通电时间** | `config.yaml` | 修改 `cold_guard` 下的 `trigger_c`、`release_c`、`trigger_confirm_samples`、`release_confirm_samples`、`max_on_seconds`、`sensor_loss_grace_s`。**必须满足** `trigger_c < release_c`、`max_on_seconds > 0`。 |
| **修改传感器采集频率（比如改成 10 秒采一次）** | `config.yaml` | 修改 `sensor_polling.interval_s`（正数即可）。注意：同时会影响高低温保护的“连续确认 N 轮”对应的实际时间（例如 2 轮从 ~10 秒变成 ~20 秒）！ |
| **修改某个继电器接到了哪一路（如灯带从 Y3 换到 Y7）** | `device_map.yaml` | 把 `actuators.light_01.channel` 改成 `Y7`（范围 `Y1~Y16`），无需改 Python 代码。 |
| **修改挡板或小窗的开关到位位置（机械重新标定）** | `device_map.yaml` | 修改 `baffle_01` 或 `window_01` 下 `calibration.position_at_0_deg` 和 `position_at_90_deg`，以及运动速度 `move_speed`。**严禁凭空乱改**，必须先实测记录原值，且 `min_angle_deg` 和 `max_angle_deg` 被 `config_loader.py` 锁定为 0 和 90。 |
| **修改大风机“请求台数 → 开启组数”的映射规则** | `control_commands_v2.py` | 修改 `parse_v2_snapshot()` 第 207~214 行（当前规则：`<=0` → 0 组，`1~4` → 1 组，`5~8` → 2 组，`>8` → 3 组）。 |
| **让 V2 支持小窗/挡板指定任意角度（如 45°）而非只有开关** | `control_commands_v2.py` | 当前第 304 行把 `ON/OFF` 写死成 `90 / 0` 并忽略 `openPct`；若要支持任意角度，需要修改 `parse_v2_snapshot()` 第 292~313 行并调整 `IGNORED_FIELDS`。 |
| **新增第 4 个 Y1900B 温湿度传感器** | `device_map.yaml` | 在 `sensors` 下仿照 `y1900b_03` 新增 `y1900b_04`（设置 `slave_id: 4` 等），`y1900b_poller.py` 和两个保护模块会自动把它纳入轮询和预期测点集合，无需改 Python 代码！ |
| **更改项目部署目录（不再放 `/home/pi/poultry-rs485-gateway`）** | `deploy/poultry-rs485-gateway.service` | 同步修改 `WorkingDirectory` 和 `ExecStart` 路径，然后执行 `sudo systemctl daemon-reload` 并重启服务。 |

---

## 七、答辩必知：本项目最容易被问倒的 10 个细节（避坑指南）

这些都是**源码里真实存在的工程细节**，提前知道，在答辩被深挖时反而会显得你非常专业、实事求是：

1. **`heater_01` 是逻辑名，不一定连着真加热器**：在当前基线 `device_map.yaml` 中，`heater_01` 映射到继电器 `Y1`，备注 `physical_device: big_pump_01`；`DEPLOY.md` 也明确注明现场测试时 `Y1` 接的是小泵模拟负载。答辩时要区分“代码逻辑名称”和“现场实际接线负载”。
2. **风机 PWM 是反相的，且目前是开环控制**：`fan_controller.py` 中 `gpio_duty = 100.0 - float(speed_pct)`，所以目标 `0%` 输出恒高电平（1），目标 `100%` 输出恒低电平（0）。虽然 `device_map.yaml` 配了 `tach_gpio`（测速引脚），但当前代码**没有读取转速**，不是闭环 PID 调速。
3. **高温保护和低温保护完全独立，释放条件有重要区别**：
   - 高温保护（`TemperatureFanGuard`）只管 `fan_group_01~03`（及其供电 `Y4~Y6`）；释放条件非常严格：必须**所有预期启用传感器都在线**且全部 ≤ 35℃ 连续 2 轮，并且必须**成功把风机下发到 0%** 后才解除接管。
   - 低温保护（`ColdHeaterGuard`）只管 `heater_01`（`Y1`）；释放时只要求**当前有效在线测点**全部 ≥ 15℃ 连续 3 轮，且额外有**全部传感器丢失 5 秒**和**单次最长通电 300 秒**的锁存保护（`_latched=True`）。
4. **为什么高温保护有 `epoch` 和 `revision` 两个编号？**
   - `epoch`（保护周期代号）：用来给**云端命令**防呆。在高温触发和解除时都会 `+1`，这样高温前排队积压的旧云端风速指令，在高温解除后会被认出 `STALE_FAN_COMMAND` 而拒绝，防止莫名其妙恢复高温前的旧速度。
   - `revision`（计划版本号）：用来给**本地保护工作线程自己**防呆。如果线程正在慢速写串口执行 100% 风速时，状态机已经切到了“准备释放 0%”，写完回来对比 `revision` 发现变了，就不会误把旧状态记成已应用，而是立刻重新调度最新目标。
5. **两个云端水泵共用一个继电器 `Y2`**：`waterPumps.gable` 和 `waterPumps.side` 都映射到 `wetpad_01`（`Y2`）。只要任一明确为 `ON` 就打开 `Y2`；只有两个字段**同时存在且都是 `OFF`** 才关闭 `Y2`（防止只发了一个水泵 `OFF` 而误关另一路）。
6. **`safety.py` 里的 `check_timeout` 还没真正实现**：`config.yaml` 中配了 `safety.window_max_run_time_s: 20`，但 `safety.check_timeout()` 目前固定返回 `True`，是预留接口。同样，`actuators.py` 末尾的 `type == 'window'` 双继电器小窗互锁也是旧版预留（且只做模拟打印），当前现场真实小窗是 `window_01`（`type: ds2`，走伺服控制）。
7. **DS2 伺服的位置值可以“越开越小”**：挡板 `0°=224234`、`90°=204234`；小窗 `0°=7500`、`90°=0`。因为 `ds2_controller.py` 的线性插值公式 `position_0 + ratio * (position_90 - position_0)` 自然支持负斜率，驱动器也支持有符号负数相对脉冲。
8. **DS2 的 32 位数据字序陷阱**：在 Modbus 中，单个 16 位寄存器内部是**高字节在前、低字节在后**；但 DS2 伺服的 32 位参数（位置、速度）跨两个 16 位寄存器时采用**低 16 位字在前、高 16 位字在后**（见 `ds2_servo.py` 的 `build_write_i32_low_high` 和 `read_position_pulse`）。
9. **V2 去重只存在内存中**：`main.py` 中的 `processed_message_ids = set()` 进程重启就会清空，且它在过期校验之前执行，未设置容量上限。
10. **退出时的两个差异**：`main.py` 的 `try/except KeyboardInterrupt` 响应手动按 `Ctrl+C`（`SIGINT`），而 `systemd` 停止服务发的是 `SIGTERM`，二者进入 `finally` 清理的路径可能不同；且 `main.py` 退出时调用 `cold_guard.stop()` 会主动发一次 `heater_01 OFF`，但其他设备（如风机、湿帘、灯带）并未在 `main.py` 的 `finally` 中强制发全关。
