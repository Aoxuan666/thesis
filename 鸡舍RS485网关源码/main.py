
# ============================================================================
# 工程模块说明
# 模块定位：鸡舍环境智能控制网关主程序入口。；负责加载配置、建立日志、执行真实设备启动安全初始化、启动本地保护线程、控制队列、传感器轮询线程及 MQTT 网络循环。；正式运行配置中
# dry_run=false 且 allow_real_control=true 时，启动过程和后续云端消息可能触发真实硬件访问。
# ============================================================================
# 阅读指南：本文件是树莓派侧网关的总入口，主要负责组织各模块，不是所有控制算法的实现文件。
# 启动流程：加载配置 -> 建立日志 -> 风机/加热器安全初始化 -> 启动本地保护
#           -> 启动控制调度器 -> 创建 MQTT 客户端 -> 启动传感器轮询 -> 进入 MQTT 网络循环。
# 下行流程：云端 -> MQTT Broker（例如 EMQX）-> on_message -> 协议识别/校验
#           -> dispatcher 提交命令 -> 后续设备控制（具体实现见调度器及其依赖）。
# 上行流程：Y1900BPoller 获取传感器数据 -> 按配置的遥测主题上报；
#           同时通过 on_telemetry 把数据传给高温与低温保护模块。
# 注意：MQTT 是消息通信协议，RS485 是设备侧串行通信接口，二者不是同一种技术。
# 本文件的注释只描述可见调用；其他模块中的阈值、引脚、寄存器、重连、优先级等需查看对应源码。
# ============================================================================
# 一、导入模块（import 只是引入后续需要使用的名称）
# 以下为 Python 标准库，无须在本项目单独编写这些模块。
# logging：输出运行状态、警告、异常等日志，便于终端查看和故障定位。
import logging
# os：处理操作系统相关事项，本文件用它拼接路径和创建日志目录。
import os
# json：将 MQTT 中的 JSON 文本转换为 Python 字典，以便读取 messageId 等字段。
import json
# RotatingFileHandler：按文件大小切换日志文件，避免单个日志文件无限增长。
from logging.handlers import RotatingFileHandler

# 以下为项目内部模块。from xxx import yyy 表示从 xxx 模块导入指定函数或类。
# config_loader：统一加载项目配置；ConfigError 是配置加载时使用的专用异常。
from config_loader import ConfigError, load_settings
# control_commands_v2：识别 V2 消息并解析、校验策略快照（strategy_snapshot）。
from control_commands_v2 import is_v2_message, parse_v2_snapshot
# control_dispatcher：控制命令调度器，负责接收主程序提交的控制任务。实际执行过程需查看该模块。
from control_dispatcher import ControlDispatcher
# fan_controller：风机控制模块；此处仅导入风机初始化函数，不在 main.py 内编写 PWM 底层逻辑。
from fan_controller import initialize_fans
# mqtt_client：创建 MQTT 客户端、连接 Broker 并维护网络循环、向状态主题发布消息。
from mqtt_client import connect_and_loop, create_client, publish_status
# protocol：处理旧版控制协议及协议异常，并构造状态反馈消息。
from protocol import ProtocolError, build_status, parse_control_message
# relay_controller：设置继电器状态；本文件调用它执行风机电源和加热器的启动关断。
from relay_controller import set_relay_state
# y1900b_poller：Y1900B 传感器轮询组件，接收串口总线配置、MQTT 客户端及遥测回调。
from y1900b_poller import Y1900BPoller
# temperature_guard：高温风机保护组件，接收环境遥测并处理保护逻辑。
from temperature_guard import TemperatureFanGuard
# cold_heater_guard：低温加热器保护组件，接收环境遥测并处理保护逻辑。
from cold_heater_guard import ColdHeaterGuard



# ============================================================================
# 二、日志系统：setup_logger(log_config)
# 输入：日志配置字典 log_config；输出：可供其他模块共享的 logger 对象。
# 程序入口调用本函数后，其他模块通过传入同一个 logger 记录运行信息。
# ============================================================================
# 工程说明：创建控制台日志和按大小轮转的文件日志；日志目录不存在时自动创建。
def setup_logger(log_config):
    # dict.get(键, 默认值)：有该键则读取其值，否则使用默认值。默认目录为 logs。
    log_dir = log_config.get('dir', 'logs')
    # 默认文件名为 gateway.log；如果配置另有指定，则以配置为准。
    log_file = log_config.get('file', 'gateway.log')
    # 把目录和文件名拼成路径，例如 logs/gateway.log；相对路径以进程工作目录为基准。
    log_path = os.path.join(log_dir, log_file)
    # 自动创建日志目录；exist_ok=True 表示目录已存在时不因这一原因报错。
    os.makedirs(log_dir, exist_ok=True)

    # 将日志等级转成大写字符串，例如 info -> INFO；没有配置时默认为 INFO。
    level_name = str(log_config.get('level', 'INFO')).upper()
    # 从 logging 模块取得对应等级常量，名称不存在时回退为 logging.INFO。
    level = getattr(logging, level_name, logging.INFO)
    # 获取名称固定的 logger，便于各处统一使用该日志对象。
    logger = logging.getLogger('poultry_rs485_gateway')
    # 设置 logger 的最低输出等级，例如 INFO 通常允许 INFO、WARNING、ERROR 等。
    logger.setLevel(level)
    # 清除该 logger 已有的处理器，避免重复配置时同一条日志被多个旧处理器重复输出。
    logger.handlers.clear()

    # 定义统一输出格式，例如 2026-11-30 12:00:00 [INFO] 正在启动鸡舍 MQTT-RS485 网关。
    formatter = logging.Formatter(
        # asctime 为时间，levelname 为日志等级，message 为日志正文。
        fmt='%(asctime)s [%(levelname)s] %(message)s',
        # 时间格式：年-月-日 时:分:秒。
        datefmt='%Y-%m-%d %H:%M:%S',
    )

    # 创建终端日志处理器（默认输出到标准错误流 stderr），使 SSH/Xterminal 中可看到日志。
    console = logging.StreamHandler()
    # 终端日志使用上面定义的格式。
    console.setFormatter(formatter)
    # 终端处理器也按指定等级过滤日志。
    console.setLevel(level)

    # 创建文件日志处理器，将日志写入磁盘，并按大小轮转。
    file_handler = RotatingFileHandler(
        # 指定日志文件完整路径。
        log_path,
        # maxBytes：单个日志文件轮转阈值，默认 2097152 字节（2 MiB）。
        maxBytes=int(log_config.get('max_bytes', 2097152)),
        # backupCount：默认保留 5 个轮转备份，另有当前正在写入的日志文件。
        backupCount=int(log_config.get('backup_count', 5)),
        # 以 UTF-8 写入，避免中文日志出现编码问题。
        encoding='utf-8',
    )
    # 文件日志使用同样的格式。
    file_handler.setFormatter(formatter)
    # 文件处理器同样设置输出等级。
    file_handler.setLevel(level)

    # 注册终端处理器。
    logger.addHandler(console)
    # 注册文件处理器；满足等级条件的日志可同时输出到终端和文件。
    logger.addHandler(file_handler)
    # 返回已经配置好的 logger，后续 main() 会把它传给各模块。
    return logger



# ============================================================================
# 三、云端下行指令：make_on_message(settings, logger, dispatcher)
# 这个函数不是直接处理一次消息，而是创建并返回内部函数 on_message（回调函数）。
# MQTT 客户端收到消息时，由网络库通过注册好的回调进入 on_message。
# settings：已加载的总配置；logger：日志对象；dispatcher：控制任务调度器。
# V2 为策略快照协议，legacy 为原有控制协议；两条路径均保留。
# ============================================================================
# 工程说明：生成 MQTT 消息回调：识别 V2 或 legacy 协议、执行消息预校验/重复 ID 拦截，并把有效命令提交控制队列。
def make_on_message(settings, logger, dispatcher):
    # settings 是总配置字典；其中 config 保存运行、MQTT、总线等配置。
    config = settings['config']
    # 从 config 中取出 runtime 子字典。
    runtime = config['runtime']
    # 读取 dry_run（试运行）标志并转换为布尔值；未配置时使用 True。此处用于状态反馈。
    dry_run = bool(runtime.get('dry_run', True))
    # status_topic 是反馈消息的 MQTT 主题；主题是 Broker 用于路由消息的逻辑地址，不是 IP。
    status_topic = config['mqtt']['status_topic']
    # 创建空集合 set，用来保存已通过 V2 预校验并准备提交的 messageId。
    # 集合属于本次 make_on_message 调用，通过闭包被内部 on_message 持续使用。
    # 它只保存在内存中，程序重启会清空；本文件也未设置清理上限或持久化记录。
    processed_message_ids = set()


    # 工程说明：处理一条 MQTT 下行消息；V2 消息先校验封套与过期时间，当前进程重复 messageId 会被拒绝；legacy 消息经 parse_control_message
    # 后排队。
    # MQTT 回调参数：client 是当前客户端，userdata 是用户附加数据（本函数未使用），
    # msg 是收到的消息对象，可通过 msg.payload 取出消息负载。
    # 每次收到消息时都会重新执行该函数体，但外层的 processed_message_ids 不会重新创建。
    def on_message(client, userdata, msg):
        # 保存原始 MQTT 负载（通常为 bytes 字节串），后续协议函数使用同一份数据。
        raw_payload = msg.payload
        # 先准备空命令字典；如果解析途中发生异常，异常分支仍有可用的 command 变量。
        command = {}
        # try/except 捕获消息处理过程的异常，使正常的协议错误可以生成失败反馈。
        try:
            # 第一步：判断消息是否属于 control.commands.v2 协议；判断细节见 is_v2_message 的实现。
            if is_v2_message(raw_payload):
                # 先用 UTF-8 将字节串解码为文本，再用 json.loads 解析为 Python 对象；此处期望字典。
                payload = json.loads(raw_payload.decode('utf-8'))
                # 读取云端消息的唯一标识 messageId；get 未找到该键时返回 None。
                message_id = payload.get('messageId')
                # 第二步：查重。若 ID 已存在于集合，拒绝本次重复提交。
                # 注意：本代码的查重位于过期校验之前，重复分支的 expired=False 是固定日志文本，
                # 并不表示该重复消息本次已经接受了有效期检查。
                if message_id in processed_message_ids:
                    # 记录警告日志，%s 是 logging 的格式占位符，由后续 message_id 参数填充。
                    logger.warning(
                        'V2 strategy_snapshot messageId=%s expired=False duplicate=True',
                        message_id,
                    )
                    # 构造 V2 重复消息专用的失败反馈字典；此分支不会向控制调度器再次提交命令。
                    status = {
                        # 标记反馈所对应的 V2 协议名称。
                        'protocol': 'control.commands.v2',
                        # 携带原消息 ID，方便云端将反馈与下发消息对应起来。
                        'messageId': message_id,
                        # 标记该消息为策略快照结果，而不是新的下行控制命令。
                        'messageType': 'strategy_snapshot_result',
                        # 在反馈中附带当前 dry_run 标志。
                        'dryRun': dry_run,
                        # success=False 表示本次重复请求被拒绝。
                        'success': False,
                        # 机器可识别的错误码：重复消息。
                        'errorCode': 'DUPLICATE_MESSAGE',
                        # 供人阅读的错误说明（保留原文）。注意集合记录的是预校验通过后待提交的 ID，并非硬件成功凭证。
                        'errorMessage': 'messageId 已在当前进程中执行，拒绝重复动作',
                        # 空结果列表表示此分支没有产生设备执行结果。
                        'results': [],
                    }
                    # 使用当前 MQTT 客户端向状态主题发送失败反馈；发布细节由 mqtt_client 模块负责。
                    publish_status(client, status_topic, status, logger)
                    # return 立即结束本次回调，不再继续后续校验和命令提交。
                    return

                # 第三步：只有非重复的 V2 消息才会执行策略快照预校验。
                # Validate expiry and the V2 envelope before execution.
                # 检查有效期及 V2 消息封套等（具体字段和校验规则以 control_commands_v2.py 为准）。
                # 本处没有接收解析函数的返回值，调用目的为预校验；若抛出异常，将进入下面的异常处理。
                parse_v2_snapshot(raw_payload, settings)
                # 预校验通过后写入正常接收日志；此时尚不能据此认定设备动作已成功。
                logger.info(
                    'V2 strategy_snapshot messageId=%s expired=False duplicate=False',
                    message_id,
                )
                # 将 ID 加入集合，然后才提交命令。若提交失败，原代码并未在这里移除该 ID。
                processed_message_ids.add(message_id)
                # 将原始 V2 消息与 ID 提交给调度器，并传入客户端供后续处理使用；具体执行逻辑不在此文件。
                dispatcher.submit_v2(client, raw_payload, message_id)
                # V2 路径完成提交后结束回调，不再进入旧协议解析。
                return
            # 若不是 V2，则走 legacy 旧协议路径；将原始负载解析为标准化控制命令。
            command = parse_control_message(raw_payload)
            # 检查解析结果中是否标记使用了旧字段 device_id。
            if command.get('legacy_device_id'):
                # 记录兼容性警告，提示旧字段已转换为 device；实际转换由解析函数完成。
                logger.warning('收到旧字段 device_id，已转换为 device: %s', command.get('device'))
            # 将解析后的旧版命令字典提交给同一调度器；这里没有对 legacy 使用上面的 V2 ID 集合。
            dispatcher.submit_legacy(client, command)
        # 专门处理协议层抛出的 ProtocolError；exc 保存异常对象及其错误信息。
        except ProtocolError as exc:
            # 若错误码为 COMMAND_EXPIRED，则额外记录一条过期消息日志，便于排查时效问题。
            if exc.error_code == 'COMMAND_EXPIRED':
                # 尝试再次解析原始消息，以提取用于日志定位的 messageId。
                try:
                    expired_id = json.loads(raw_payload.decode('utf-8')).get('messageId')
                # 如果再次解析仍失败，则不让这一辅助操作中断后续错误反馈。
                except Exception:
                    # 无法取得消息 ID 时，以 None 作为日志中的占位值。
                    expired_id = None
                # 记录过期消息日志；该标志用于区分前面的正常消息与重复消息日志。
                logger.warning(
                    'V2 strategy_snapshot messageId=%s expired=True duplicate=False',
                    expired_id,
                )
            # 记录协议异常的错误码与描述。
            logger.warning('协议错误: %s %s', exc.error_code, exc.message)
            # 调用通用状态构造函数，生成 NAK（否定应答，即失败反馈）。
            status = build_status(
                # 优先使用异常附带的命令；若其为假值，则使用当前 command 字典。
                exc.command or command,
                # nak 是传给 build_status 的状态值；最终反馈字段由 protocol 模块决定。
                'nak',
                # 传入协议异常的错误码。
                error_code=exc.error_code,
                # 传入协议异常的具体错误描述。
                message=exc.message,
                # 附带 dry_run 信息。
                dry_run=dry_run,
            )
            # 将协议错误反馈发布到状态主题。
            publish_status(client, status_topic, status, logger)
        # 兜底分支：捕获上述 try 中未被 ProtocolError 分支处理的其他 Exception。
        except Exception as exc:
            # logger.exception 会记录异常及调用堆栈（traceback），便于在日志中定位故障。
            logger.exception('处理 MQTT 控制消息时发生异常: %s', exc)
            # 构造通用内部异常反馈，不将完整堆栈直接发送给云端。
            status = build_status(
                command,
                'nak',
                # 使用统一的内部错误码 INTERNAL_ERROR。
                error_code='INTERNAL_ERROR',
                # 反馈给云端的可读提示，详细异常已交给日志系统。
                message='内部异常，已写入日志',
                dry_run=dry_run,
            )
            # 发布内部异常反馈；如果反馈发布本身出错，其处理需看相关函数，当前分支未另包 try。
            publish_status(client, status_topic, status, logger)

    # 返回函数对象本身（没有括号，不是立即调用），供 create_client 注册为 MQTT 消息回调。
    return on_message



# ============================================================================
# 四、真实设备启动初始化：initialize_real_fans(settings, logger)
# 目的：在满足真实控制条件时，先关闭各风机的电源继电器，再初始化 PWM 风机组件。
# 这里只处理配置中 type 为 pwm_fan_group 的设备，不等同于所有设备的安全停机。
# ============================================================================
# 工程说明：仅在非 dry_run 且 allow_real_control 授权时，将各风机电源继电器置 OFF，再初始化 PWM GPIO。
def initialize_real_fans(settings, logger):
    # 取得运行模式配置，用于决定是否允许本函数访问硬件。
    runtime = settings['config']['runtime']
    # 双重条件：只有 dry_run 为假 AND allow_real_control 为真，才继续向下执行。
    # or 表示任一禁止条件成立即跳过；默认 dry_run=True、allow_real_control=False。
    # 此判断的作用范围是本函数，其他模块的硬件访问条件需查阅各自实现。
    if runtime.get('dry_run', True) or not runtime.get('allow_real_control', False):
        # 返回 False 表示本次初始化未执行，不一定代表发生故障。
        return False
    # 列表推导式：遍历所有执行器配置，从中筛出风机组配置，组成 fan_points 列表。
    fan_points = [
        # values() 只取执行器字典中的配置值，不取设备名称键。
        point for point in settings['actuators'].values()
        # 筛选条件：设备类型必须是 pwm_fan_group；这里没有额外检查 enabled 字段。
        if point.get('type') == 'pwm_fan_group'
    ]
    # 获取继电器使用的 RS485 总线配置（实际串口、波特率等取决于配置文件）。
    relay_bus = settings['config']['rs485_buses']['relay']
    # 逐个处理筛选出的风机组。
    for point in fan_points:
        # 获取该风机组所关联的电源设备名称（不是 GPIO 编号）。
        power_name = point['power_device']
        # 在执行器字典中按名称找到电源继电器的详细配置。
        power_point = settings['actuators'][power_name]
        # 调用继电器模块写入 OFF（False）；真实电平、报文和确认机制由该模块决定。
        set_relay_state(power_point, relay_bus, False)
        # 记录已经完成该次调用的日志，日志本身不代替独立的物理状态反馈。
        logger.info('启动安全状态: %s OFF', power_name)
    # 在所有风机电源关断调用完成后，才调用风机模块初始化 PWM；GPIO 细节见 fan_controller.py。
    initialize_fans(fan_points)
    # 保留原有固定日志文本：三组风机、目标 0%；%% 用于输出字面百分号。实际组数由配置决定。
    logger.info('三组风机已由主程序接管并初始化为目标 0%%')
    # 返回 True 表示本函数正常执行到末尾；硬件状态需结合底层结果或现场反馈确认。
    return True



# ============================================================================
# 五、真实设备启动初始化：initialize_heater_off(settings, logger)
# 目的：在真实控制授权且 heater_01 有效配置的情况下，调用继电器模块关闭加热器。
# ============================================================================
# 工程说明：仅在真实控制已授权且 heater_01 启用时，将 heater_01 对应继电器写为 OFF。
def initialize_heater_off(settings, logger):
    # 取得运行模式配置。
    runtime = settings['config']['runtime']
    # 与风机初始化采用相同的双重授权检查。
    if runtime.get('dry_run', True) or not runtime.get('allow_real_control', False):
        # 未满足真实控制条件时直接返回，不执行本函数的继电器操作。
        return False
    # 从执行器配置中查找逻辑设备 heater_01；不存在时 get 返回 None。
    point = settings['actuators'].get('heater_01')
    # 若设备未配置或 enabled 为假，则跳过；enabled 未配置时默认 True。
    if point is None or not point.get('enabled', True):
        # 本次未执行关断操作，返回 False。
        return False
    # 取出继电器总线配置，与风机电源初始化使用同一个配置键 relay。
    relay_bus = settings['config']['rs485_buses']['relay']
    # 请求关闭加热器继电器，data 保存底层函数返回值（具体含义需查看 relay_controller）。
    data = set_relay_state(point, relay_bus, False)
    # 将关断操作及底层返回值写入日志，便于排查通信问题。
    logger.info('启动安全状态: heater_01 OFF data=%s', data)
    # 正常执行至此返回 True；这里没有额外读取继电器物理状态。
    return True



# ============================================================================
# 六、主函数 main()：整个网关的启动、运行和退出顺序
# 执行 python main.py 后，文件末尾的入口语句调用本函数。
# 下文中的 start() 是后台组件的启动接口；各自线程实现、保护阈值等应查看相应模块。
# ============================================================================
# 工程说明：程序主生命周期：加载配置、建日志、执行启动安全状态、启动本地保护和控制线程、启动传感器轮询，再进入 MQTT 循环；退出时停止后台组件。
def main():
    # 阶段 1：加载配置。先取得统一 settings 字典，后续组件依赖它。
    try:
        # 由 config_loader 完成配置文件读取和组织；这里未写死配置文件的路径。
        settings = load_settings()
    # 若加载时抛出 ConfigError，进入配置失败分支，不再启动其他组件。
    except ConfigError as exc:
        # 此时正式 logger 还未创建，因此先配置标准 logging，输出 ERROR 及以上等级的日志。
        logging.basicConfig(level=logging.ERROR)
        # 显示配置失败的具体异常信息。
        logging.error('配置加载失败: %s', exc)
        # 返回退出码 1；作为脚本运行时，这一值最终通过 SystemExit 传递给操作系统。
        return 1

    # 阶段 2：配置日志并打印关键运行参数，便于启动时核对连接目标和设备配置。
    config = settings['config']
    # 使用配置中的 log 字典创建日志对象；未提供 log 时用空字典触发默认设置。
    logger = setup_logger(config.get('log', {}))
    logger.info('正在启动鸡舍 MQTT-RS485 网关')
    # 打印 dry_run 当前配置值，用于辨别运行模式。
    logger.info('runtime.dry_run=%s', config['runtime']['dry_run'])
    # 打印 MQTT Broker 的主机地址和端口。Broker 是消息转发服务，客户端需要连接到它。
    logger.info('MQTT broker: %s:%s', config['mqtt']['host'], config['mqtt']['port'])
    # house_id：本项目配置中的鸡舍标识，用于区分不同鸡舍。
    logger.info('house_id: %s', config['device_identity']['house_id'])
    # target_imei：本项目配置中的目标设备标识；实际格式由项目配置定义。
    logger.info('target_imei: %s', config['device_identity']['target_imei'])
    # control_topic：配置的控制指令订阅主题；真正订阅操作由 MQTT 模块完成，此行只是打印。
    logger.info('实际订阅topic: %s', config['mqtt']['control_topic'])
    # environment_telemetry_topic：环境遥测上报主题，供后续轮询组件使用。
    logger.info('环境数据topic: %s', config['mqtt']['environment_telemetry_topic'])
    # status_topic：状态反馈主题，供下行控制回调等逻辑使用。
    logger.info('状态主题: %s', config['mqtt']['status_topic'])
    # len() 统计执行器配置项数；这不是已在线或已成功连接的设备数量。
    logger.info('执行器数量: %s', len(settings['actuators']))
    # 统计传感器配置项数；不代表所有传感器都已经成功采集。
    logger.info('传感器配置数量: %s', len(settings['sensors']))
    # 统计 DS2 伺服配置项数；本行仅打印，并未对伺服发送指令。
    logger.info('DS2 配置数量: %s', len(settings['servos']))
    # 根据 dry_run 打印模式说明。此处没有检查 allow_real_control，不能仅靠这条日志判断真实控制授权。
    if config['runtime']['dry_run']:
        logger.info('说明: 当前为 DRY_RUN，不访问真实硬件')
    else:
        logger.info('说明: 当前为真实控制模式，设备按需打开')

    # 阶段 3：在连接 MQTT 之前执行真实设备的启动安全初始化（是否实际执行由两个函数内部判断）。
    try:
        # 先处理风机组的电源关断与 PWM 初始化。
        initialize_real_fans(settings, logger)
        # 再处理加热器继电器关断；两次函数返回值没有被 main() 接收或判断。
        initialize_heater_off(settings, logger)
    # 只要上述初始化调用抛出 Exception，就记录错误并取消后续 MQTT 启动。
    except Exception as exc:
        logger.exception('安全初始化失败，取消MQTT连接: %s', exc)
        # 返回非零退出码；本文件没有在此处额外执行全设备回滚或关断。
        return 1

    # 阶段 4：创建高温风机保护对象；构造参数为总配置和共享日志。
    temperature_guard = TemperatureFanGuard(settings, logger)
    # 把保护对象写入 settings，后续收到同一配置对象的模块可以访问它。
    settings['temperature_guard'] = temperature_guard
    # 启动高温保护组件。具体监测周期及控制规则见 temperature_guard.py。
    temperature_guard.start()
    # 创建低温加热器保护对象。
    cold_guard = ColdHeaterGuard(settings, logger)
    # 把低温保护对象也写入 settings，以便后续模块使用。
    settings['cold_guard'] = cold_guard
    # 启动低温保护组件；实际生效条件和温度阈值见 cold_heater_guard.py。
    cold_guard.start()
    # 阶段 5：创建控制命令调度器。此时 settings 已包含两个保护对象。
    dispatcher = ControlDispatcher(settings, logger)
    # 启动调度器，随后 MQTT 回调可以通过 submit_v2 / submit_legacy 提交任务。
    dispatcher.start()
    # 创建 MQTT 消息回调（返回函数对象），并将配置、日志和调度器绑定到它的闭包中。
    on_message = make_on_message(settings, logger, dispatcher)
    # 阶段 6：创建 MQTT 客户端并传入回调函数；此行不等于 Broker 已成功连接。
    client = create_client(config['mqtt'], on_message, logger)


    # 阶段 7：配置传感器遥测回调及轮询组件。
    # 本地保护和云端上报使用同一轮采集组件；具体发布与回调的先后由 Y1900BPoller 实现决定。
    # 工程说明：将每轮传感器遥测同时交给高温风机保护和低温加热器保护状态机。
    # 定义内部遥测回调函数，payload 是轮询组件传来的遥测数据（具体结构见轮询模块）。
    def on_telemetry(payload):
        # 先把这一轮数据交给高温风机保护处理。
        temperature_guard.process_telemetry(payload)
        # 再把同一数据交给低温加热器保护处理；这两个调用在本回调内是顺序执行的。
        cold_guard.process_telemetry(payload)

    # 创建 Y1900B 轮询对象，以下每一项是传给构造函数的关键字参数。
    poller = Y1900BPoller(
        # 传感器配置列表或字典，具体结构以配置加载器和轮询器实现为准。
        sensors=settings['sensors'],
        # 传感器使用的 RS485 总线配置；与前面的继电器总线使用不同配置键。
        bus=config['rs485_buses']['sensors'],
        # 共享刚创建的 MQTT 客户端，用于轮询器的遥测通信。
        mqtt_client=client,
        # 指定环境数据的 MQTT 发布主题。
        topic=config['mqtt']['environment_telemetry_topic'],
        # 传入鸡舍标识，用于轮询组件组织相关环境数据。
        house_id=config['device_identity']['house_id'],
        # 传入目标设备标识。
        target_imei=config['device_identity']['target_imei'],
        # 让轮询器使用相同的日志对象。
        logger=logger,
        # 传感器轮询间隔参数，名称中的 _s 表示秒；实际调度机制见轮询组件。
        interval_s=config['sensor_polling']['interval_s'],
        # 将本地遥测回调函数交给轮询器，而不是在构造对象时直接调用该回调。
        on_telemetry=on_telemetry,
    )
    # 启动轮询组件。原代码顺序是先启动轮询，再进入 MQTT 连接循环；首次发布行为取决于轮询器和客户端实现。
    poller.start()

    # 阶段 8：进入 MQTT 网络运行阶段。以下 try/finally 管理这段运行过程及退出清理。
    try:
        # 调用 MQTT 模块的连接和循环函数；正常情况下主线程在该阶段维持网关的网络运行。
        connect_and_loop(client, config['mqtt'], logger)
    # 如果用户在终端按 Ctrl+C 导致 KeyboardInterrupt，则执行主动停止分支。
    except KeyboardInterrupt:
        # 输出停止提示。
        logger.info('收到 Ctrl+C，正在停止网关')
        # 主动请求 MQTT 客户端断开 Broker 连接。
        client.disconnect()
    # 若 MQTT 运行阶段抛出其他 Exception，进入异常退出分支。
    except Exception as exc:
        # 记录异常及完整调用堆栈。
        logger.exception('网关运行异常: %s', exc)
        # 准备以退出码 1 退出，但 Python 会先执行下面 finally 中的清理语句。
        return 1
    # 阶段 9：清理后台组件。只要进入上面的 try，正常结束、Ctrl+C 或异常退出时都会尝试执行 finally。
    # 注意：更早的组件构造/start() 不在此 try 范围内；若某个 stop() 抛异常，后续 stop() 也可能未执行。
    # 此处仅调用各组件的停止接口，并未显式给全部执行器发 OFF；实际停机动作需查看各 stop() 实现。
    finally:
        # 先请求停止传感器轮询，避免继续产生新的遥测数据。
        poller.stop()
        # 再请求停止控制调度器；待处理任务如何结束由该模块实现决定。
        dispatcher.stop()
        # 请求停止高温风机保护组件。
        temperature_guard.stop()
        # 请求停止低温加热器保护组件。
        cold_guard.stop()
    # 若正常执行到此处，则返回 0，表示主函数按正常路径结束。
    return 0


# ============================================================================
# 七、Python 程序入口
# __name__ 是 Python 自动设置的模块名称。直接执行 main.py 时它等于 '__main__'；
# 若其他文件 import 此模块，则不会进入下面的 if 分支（但顶层 import 仍会执行）。
# ============================================================================
if __name__ == '__main__':
    # 执行 main()，再用 SystemExit 将返回值作为进程退出码（通常 0 正常、1 失败）传给操作系统。
    raise SystemExit(main())
