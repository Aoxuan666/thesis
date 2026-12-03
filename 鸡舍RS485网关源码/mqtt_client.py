
# ============================================================================
# 工程模块说明
# 模块定位：Paho MQTT 客户端创建、连接回调、控制主题订阅和状态消息发布。；本模块不实现业务协议解析；收到的 MQTT 消息交由 main.py 注册的 on_message
# 回调处理。；Broker 地址、端口、Client ID、QoS 和主题来自 config.yaml。
# ============================================================================
# 模块导读：main.py 调用 create_client 创建客户端，connect_and_loop 建立连接并接收消息；publish_status 负责结果上报。
# MQTT Broker 是消息转发服务器，本文件不直接操作 GPIO 或 RS485。
# json 是 Python 标准库，负责字典与 JSON 文本之间的转换。
import json

# Paho MQTT 是第三方客户端库；mqtt 是本文件中的简写，便于调用 Client 等接口。
import paho.mqtt.client as mqtt



# 01  连接结果的兼容判断
# Paho 新旧版本的连接回调参数类型不同，统一判断后再决定是否订阅。
# 工程说明：兼容 Paho MQTT 不同回调 API 的连接成功状态表达方式。
# reason_code 可能是旧版整数，也可能是新版 ReasonCode 对象；本函数统一返回布尔值。
def _is_connect_success(reason_code):
    # 旧版成功返回码为 0；这里先处理能够直接与 0 比较的情况。
    if reason_code == 0:
        return True
    # getattr 获取对象属性；属性不存在时返回 None，避免直接访问引发 AttributeError。
    value = getattr(reason_code, 'value', None)
    # 新版对象的 value 为 0 时也认定连接成功。
    if value == 0:
        return True
    # 最后尝试字符串形式，lower() 将大小写统一。非上述成功表达均返回 False。
    return str(reason_code).lower() == 'success'



# 02  客户端创建与回调注册
# 连接成功时订阅下行主题；消息到达时执行 main.py 提供的业务回调。
# 工程说明：按配置创建 Paho MQTT 客户端，兼容 Callback API VERSION2 与旧构造方式，并注册连接、断开和消息回调。
# 创建客户端：mqtt_config 是 MQTT 配置字典；on_message 由 main.py 提供，logger 用于记录运行日志。此时仅创建对象，还没有连接服务器。
def create_client(mqtt_config, on_message, logger):
    # Client ID 是 Broker 识别连接的客户端标识，与业务设备号、主题不是同一个概念。
    client_id = mqtt_config['client_id']
    # 优先使用新版 Paho 的 VERSION2 回调 API；旧版本不支持该参数时进入 except。
    try:
        client = mqtt.Client(
            callback_api_version=mqtt.CallbackAPIVersion.VERSION2,
            client_id=client_id,
        )
    # 仅捕获属性不存在或参数类型不兼容；其他异常仍向调用者传播。
    except (AttributeError, TypeError):
        client = mqtt.Client(client_id=client_id)

    # control_topic 是下行控制主题；实际字符串来自配置，不在此处硬编码。
    control_topic = mqtt_config['control_topic']


    # 工程说明：连接成功后订阅配置中的控制主题；连接失败时记录错误。
    # 连接回调由 Paho 在收到连接应答时调用；userdata 为用户上下文，flags 为连接标志，properties 为协议属性（本函数不使用）。
    # 嵌套函数可读取外层的 logger、control_topic 和 mqtt_config，这种关系称为闭包。
    def on_connect(client, userdata, flags, reason_code, properties=None):
        # 只有 Broker 应答成功才订阅控制主题；日志不是执行器已上线的证明。
        if _is_connect_success(reason_code):
            logger.info('已连接 MQTT Broker')
            logger.info('订阅控制主题: %s', control_topic)
            # subscribe 发起订阅请求，QoS 默认 1（至少一次交付语义）；此处未等待 SUBACK 确认，也不做业务去重。
            client.subscribe(control_topic, qos=int(mqtt_config.get('qos', 1)))
        # 连接应答失败只记录错误，本回调没有主动重连代码。
        else:
            logger.error('连接 MQTT Broker 失败: %s', reason_code)


    # 工程说明：兼容不同 Paho 回调参数布局，提取断开原因并记录日志。
    # *callback_args 收集额外位置参数为元组，以兼容不同版本的断开回调签名。
    def on_disconnect(client, userdata, *callback_args):
        # Callback API v2 passes disconnect_flags before reason_code.
        # 新版通常先传 disconnect_flags，再传 reason_code；旧版常只传一个原因参数。
        if len(callback_args) >= 2:
            reason_code = callback_args[1]
        elif callback_args:
            reason_code = callback_args[0]
        # 若没有额外参数，使用 unknown 占位，避免访问不存在的元组元素。
        else:
            reason_code = 'unknown'
        # 记录断开原因；这里只记录，不直接执行风机关断或其他安全动作。
        logger.warning('MQTT 连接断开: %s', reason_code)

    # 将本地函数绑定到 Paho 的事件属性；后续连接、断开由库触发，不是现在手动调用。
    client.on_connect = on_connect
    client.on_disconnect = on_disconnect
    # 收到订阅消息时，Paho 调用 main.py 传入的业务回调；本模块不解释控制协议。
    client.on_message = on_message
    # 返回同一客户端对象，后续可交给传感器轮询器和状态发布函数共享使用。
    return client



# 03  执行结果上报
# 将上层生成的状态字典转换为 JSON 并交给 MQTT 客户端发送。
# 工程说明：将状态字典序列化为 JSON 并发布到状态主题。
# 状态上报：status 是已经构建的结果字典；status_topic 是上行状态主题，不是控制主题。
def publish_status(client, status_topic, status, logger):
    # ensure_ascii=False 保留中文字符，便于终端日志阅读；JSON 序列化不会修改原字典。
    payload = json.dumps(status, ensure_ascii=False)
    # publish 将消息交给 Paho；未指定 qos 时使用库默认 QoS 0。这里没有检查返回码或等待发布确认，因此日志不等同于云端已收到。
    client.publish(status_topic, payload)
    # 记录发送目标和内容，供排查主题错误、业务状态异常。
    logger.info('状态已发布到主题: %s', status_topic)
    logger.info('状态内容: %s', payload)



# 04  连接 Broker 与持续收发
# 网络循环与控制任务线程分工：前者收发消息，后者执行实际设备动作。
# 工程说明：按配置连接 Broker，并运行 Paho 的 loop_forever 网络循环。
# 连接与持续运行：一般由 main.py 在本地组件启动后调用；本函数执行网络连接和循环。
def connect_and_loop(client, mqtt_config, logger):
    # host 是 Broker 主机地址；port 是监听端口。int() 将配置中可能的数字字符串转换为整数。
    broker = mqtt_config['host']
    port = int(mqtt_config['port'])
    # keepalive 单位秒，缺省 60，用于 MQTT 保活机制，不是传感器采样周期。
    keepalive = int(mqtt_config.get('keepalive', 60))
    logger.info('MQTT Broker: %s:%s', broker, port)
    # 建立连接；连接应答及订阅回调依赖网络循环处理。此处未设置用户名密码或 TLS，不代表其他部署一定没有认证。
    client.connect(broker, port, keepalive)
    # loop_forever 持续处理网络事件，通常阻塞当前调用线程；返回或抛异常后由 main.py 负责后续清理。
    client.loop_forever()
