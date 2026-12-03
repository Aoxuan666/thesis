
# ============================================================================
# 工程模块说明
# 模块定位：legacy 控制消息协议校验与状态结果封装。；负责 JSON 解码、字段白名单、设备/动作/参数检查、默认开关量值和统一状态消息构造。；V2 策略快照由
# control_commands_v2.py 处理，不应将两套消息结构混为一谈。
# ============================================================================
# 模块导读：main.py 收到 legacy 下行消息后调用 parse_control_message，再交给调度器；发生协议错误或需要反馈时调用 build_status。
# 本模块不直接操作设备，也不解析 V2 快照。
import json
# time 用于生成 Unix 时间戳（秒），与 MQTT 保活时间无关。
import time

# 集合 set 用于快速检查动作名称是否属于旧协议的识别范围；识别不等于底层设备一定支持。
# on/off 为开关；open/close/stop 为方向或停止；move_relative/move_to_angle 为伺服位置动作；status 为状态查询名称。
SUPPORTED_ACTIONS = {
    'on', 'off', 'open', 'close', 'stop', 'set_frequency', 'set_temperature',
    'move_relative', 'move_to_angle', 'status',
}
# 预留但尚不支持的动作集合；本文件并未用它直接拒绝命令，实际执行能力需查阅调度与执行模块。
RESERVED_UNSUPPORTED_ACTIONS = {'set_frequency', 'set_temperature'}
# 顶层 JSON 字段白名单：不在集合中的键会被拒绝；这是消息结构检查，不是设备权限验证。
ALLOWED_FIELDS = {'msg_id', 'device', 'device_id', 'action', 'value', 'unit', 'params'}



# 01  协议错误的统一表达
# 将错误码、错误说明和命令上下文一起传递给调用者。
# 工程说明：携带 error_code、message 和原始 command 上下文的协议校验异常。
# 自定义异常继承 Exception，调用者可用 except ProtocolError 单独处理业务协议错误。
class ProtocolError(Exception):

    # 工程说明：初始化协议错误码、错误文本和关联命令对象。
    # error_code 是机器可识别的错误码，message 是可读说明，command 是可选的关联命令。
    def __init__(self, error_code, message, command=None):
        # super() 调用父类构造方法，使异常本身也携带 message 文本。
        super().__init__(message)
        self.error_code = error_code
        self.message = message
        # command 缺失或为假值时使用空字典，方便错误回执读取字段。
        self.command = command or {}



# 02  动作值与参数校验
# 先处理开关量的默认值，再校验数值和 DS2 运动参数。
# 工程说明：当开关量命令未提供 value 时，根据 on/open 或 off/close/stop 推导默认 1/0。
# 只用于未提供 value 或 value 为 null 的消息；返回默认值，不修改设备状态。
def _default_value(action):
    # on/open 默认 1；off/close/stop 默认 0；其他动作保持 None。
    if action in ('on', 'open'):
        return 1
    if action in ('off', 'close', 'stop'):
        return 0
    return None



# 工程说明：校验开关量动作 value 为 0/1，并校验预留可变量动作的 value 为数字。
# 根据动作校验 value，不负责选择设备或计算实际控制量。
def _validate_value(action, value):
    if action in ('on', 'off', 'open', 'close', 'stop'):
        # 成员判断使用 Python 相等规则，因此 True/False 和 1.0/0.0 也可能通过；原代码没有在这里严格排除布尔值。
        if value not in (0, 1):
            raise ProtocolError('INVALID_VALUE', '开关量动作 value 必须是 0 或 1')
    # 预留可变量动作只检查数字类型，未检查范围，也没有单独排除 bool。
    elif action in ('set_frequency', 'set_temperature'):
        if not isinstance(value, (int, float)):
            raise ProtocolError('INVALID_VALUE', '可变量动作 value 必须是数字')



# 工程说明：按 DS2 动作类型校验 params 必需字段、字段白名单、数据类型和角度范围。
# params 是动作扩展参数字典，例如伺服的 pulse、speed、angleDeg；不同动作使用不同字段。
def _validate_params(action, params):
    # 非两种位置动作允许 params 缺失（None），存在时必须是字典；此分支不检查字典内的键。
    if action not in ('move_relative', 'move_to_angle'):
        if params is not None and not isinstance(params, dict):
            raise ProtocolError('INVALID_PARAMS', 'params 必须是对象')
        return
    # 位置动作必须有对象形式的 params，否则报 MISSING_PARAMS。
    if not isinstance(params, dict):
        raise ProtocolError('MISSING_PARAMS', f'{action} 必须提供 params 对象')
    # 三元表达式按动作选择白名单：相对运动允许 pulse/speed；角度运动允许 angleDeg/speed/openPct。
    allowed = {'pulse', 'speed'} if action == 'move_relative' else {'angleDeg', 'speed', 'openPct'}
    # set(params) 取字典键，集合差集找出多余字段；sorted 让错误列表顺序稳定。
    unknown = sorted(set(params) - allowed)
    if unknown:
        raise ProtocolError('UNKNOWN_PARAM', f'{action} 存在未知参数: ' + ', '.join(unknown))
    # required 指必填字段；openPct 是可选项，不在必填元组中。
    required = ('pulse', 'speed') if action == 'move_relative' else ('angleDeg', 'speed')
    # 逐个提取必填字段；缺失时 get 返回 None，随后类型检查失败。
    for name in required:
        value = params.get(name)
        # pulse 和 speed 要求整数；angleDeg 允许整数或浮点数。bool 是 int 的子类，所以下一行明确排除。
        expected = int if name in ('pulse', 'speed') else (int, float)
        if isinstance(value, bool) or not isinstance(value, expected):
            expected_name = '整数' if expected is int else '数字'
            raise ProtocolError('INVALID_PARAMS', f'{action}.params.{name} 必须是{expected_name}')
    # 角度限制为 0 至 90 度（含边界）；这里没有校验 pulse 或 speed 的数值范围。
    if action == 'move_to_angle' and not 0 <= params['angleDeg'] <= 90:
        raise ProtocolError('ANGLE_OUT_OF_RANGE', 'move_to_angle.params.angleDeg 必须在 0~90')
    # openPct 若提供，只要求数字且不是布尔值，未限制百分比范围，也未校验与 angleDeg 的一致性。
    if action == 'move_to_angle' and 'openPct' in params:
        open_pct = params['openPct']
        if isinstance(open_pct, bool) or not isinstance(open_pct, (int, float)):
            raise ProtocolError('INVALID_PARAMS', 'move_to_angle.params.openPct 必须是数字')



# 03  旧版控制消息的解析入口
# 输入为原始 MQTT payload；输出为统一的内部命令字典，不直接操作设备。
# 工程说明：解码 legacy MQTT JSON 消息，校验字段白名单、设备标识、动作和值，并兼容旧字段 device_id。
# 旧协议主解析入口：输入一般为 MQTT msg.payload 的 bytes，也接受其他对象的字符串化结果；返回标准化 command 字典。
def parse_control_message(raw_payload):
    # 尝试以 UTF-8 解码字节；错误转换为统一协议异常，from exc 保留原异常链。
    try:
        text = raw_payload.decode('utf-8') if isinstance(raw_payload, bytes) else str(raw_payload)
    except UnicodeDecodeError as exc:
        raise ProtocolError('PAYLOAD_DECODE_ERROR', 'MQTT payload 不是合法 UTF-8') from exc

    # JSON 文本解析为 Python 对象；格式错误与 UTF-8 错误使用不同错误码，便于定位。
    try:
        payload = json.loads(text)
    except json.JSONDecodeError as exc:
        raise ProtocolError('INVALID_JSON', '消息不是合法 JSON') from exc

    # JSON 也可能是数组、数字等；这里要求最外层必须为字典。
    if not isinstance(payload, dict):
        raise ProtocolError('INVALID_PAYLOAD', 'JSON 消息必须是对象')

    # 检查顶层未知字段；例如 V2 字段不能直接交给这套旧协议解析器。
    unknown_fields = sorted(set(payload) - ALLOWED_FIELDS)
    if unknown_fields:
        raise ProtocolError('UNKNOWN_FIELD', '存在未知字段: ' + ', '.join(unknown_fields))

    # msg_id 用于关联旧协议消息与回执；原代码没有要求其必填、唯一或进行去重。
    msg_id = payload.get('msg_id')
    # device 是当前设备字段；device_id 是历史字段，仅当 device 为假值且旧字段存在时回退。
    device = payload.get('device')
    legacy_device_id = payload.get('device_id')
    if not device and legacy_device_id:
        device = legacy_device_id

    # action 表示动作，value 表示动作值；None 时才推导默认值，显式 0 不会被覆盖。
    action = payload.get('action')
    value = payload.get('value')
    if value is None:
        value = _default_value(action)

    # 构建统一命令结构，使下游无需区分原消息是否使用旧设备字段；这里还没有执行硬件动作。
    command = {
        'msg_id': msg_id,
        'device': device,
        'action': action,
        'value': value,
        'unit': payload.get('unit'),
        'params': payload.get('params'),
        # legacy_device_id 此处是布尔标记，并不是旧设备编号本身；main.py 可据此记录兼容警告。
        'legacy_device_id': bool(legacy_device_id and not payload.get('device')),
    }

    # 缺少设备或动作时报错并附带 command，便于回执关联；这里仅检查真假值，不查设备映射。
    if not device:
        raise ProtocolError('MISSING_DEVICE', '缺少 device 字段', command)
    if not action:
        raise ProtocolError('MISSING_ACTION', '缺少 action 字段', command)
    # 动作名称必须属于识别集合；不代表已验证该设备能执行该动作。
    if action not in SUPPORTED_ACTIONS:
        raise ProtocolError('UNKNOWN_ACTION', f'未知 action: {action}', command)

    # 依次调用值校验与参数校验，只有两者未抛出异常才返回命令；这两个帮助函数抛出的异常未额外附加 command。
    _validate_value(action, value)
    _validate_params(action, command['params'])
    return command



# 04  执行状态的封装与回传
# 将执行器结果转换为旧版协议的状态字典；实际发布由 mqtt_client 负责。
# 工程说明：根据原始命令和执行结果生成 legacy 状态消息，附加时间戳、dry_run 和可选扩展字段。
# 状态回执：result 由调用者提供，例如 nak；error_code/message 可为空，dry_run 默认 True，extra 用于扩展字段。
def build_status(command, result, error_code=None, message=None, dry_run=True, extra=None):
    # 空命令统一为空字典，后续 get 不会因为 None 而失败。
    command = command or {}
    # 返回结构保留消息号、设备、动作及结果；timestamp 为 Unix 秒级时间戳，不是设备采样时间。
    status = {
        'msg_id': command.get('msg_id'),
        'device': command.get('device'),
        'action': command.get('action'),
        'result': result,
        'error_code': error_code,
        'message': message,
        'dry_run': dry_run,
        'timestamp': int(time.time()),
    }
    # 仅当 command 中存在 value 键才追加 value，即使其值是 None 也保留。
    if 'value' in command:
        status['value'] = command.get('value')
    # unit 不为 None 才追加，避免无单位的命令多出空字段。
    if command.get('unit') is not None:
        status['unit'] = command.get('unit')
    # extra 为真值时用 update 合并；若键名重复，扩展内容会覆盖原状态字段，原逻辑未限制覆盖。
    if extra:
        status.update(extra)
    # 返回 Python 字典；实际 JSON 序列化及 MQTT 发布在其他模块完成。
    return status
