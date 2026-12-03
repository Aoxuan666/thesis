
# ============================================================================
# 工程模块说明
# 模块定位：运行配置与设备映射加载、归一化和校验入口。；负责读取 config.yaml 与 device_map.yaml，检查 MQTT、RS485、保护参数、执行器和传感器字段，并拆分 DS2
# 与普通执行器配置。；配置校验通过不代表现场接线或设备动作已经通过验收。
# ============================================================================
# pathlib 处理文件路径；PyYAML 将 YAML 文本解析为 Python 对象，math 用于保护参数的有限数检查。
from pathlib import Path
import math

import yaml



# 01  配置加载基础工具
# 统一使用 ConfigError 报告配置缺失、解析失败或格式问题。
# 工程说明：项目配置加载和校验专用异常类型，用于区分配置问题与一般运行异常。
# 独立的异常类别，main.py 可捕获后终止启动；pass 表示无需额外实现即可继承 Exception 行为。
class ConfigError(Exception):
    pass



# 工程说明：以 UTF-8 读取 YAML 文件，检查文件存在、语法正确且顶层为映射对象。
# path 可为字符串或 Path；默认文件名相对于进程工作目录，不是本模块的固定目录。
def _load_yaml(path):
    path = Path(path)
    if not path.exists():
        raise ConfigError(f'配置文件不存在: {path}')
    try:
        with path.open('r', encoding='utf-8') as handle:
            # 安全加载普通 YAML 数据，不执行任意 Python 对象构造；语法合法不代表业务配置合法。
            data = yaml.safe_load(handle)
    except yaml.YAMLError as exc:
        raise ConfigError(f'YAML 格式错误: {path}: {exc}') from exc
    except OSError as exc:
        raise ConfigError(f'读取配置文件失败: {path}: {exc}') from exc
    # 空文件先转换为空字典，后续必需字段校验仍可能失败。
    if data is None:
        return {}
    if not isinstance(data, dict):
        raise ConfigError(f'配置文件顶层必须是字典: {path}')
    return data



# 工程说明：按键路径逐层读取必需配置字段；任一层缺失或类型不符时抛出 ConfigError。
# path 是键名列表，如 ['mqtt','host']；逐层定位，缺少键或中间不是字典时给出完整字段路径。
def _require(mapping, path):
    value = mapping
    for key in path:
        if not isinstance(value, dict) or key not in value:
            raise ConfigError('缺少必要配置字段: ' + '.'.join(path))
        value = value[key]
    return value



# 02  旧配置兼容与默认值补充
# 仅在内存中调整配置结构，不把归一化结果写回原 YAML 文件。
# 工程说明：为旧配置字段提供兼容归一化，并为 runtime、保护、日志和 MQTT host 补充代码定义的默认项。
# 原地补齐默认项并兼容旧名称；setdefault 仅当键不存在时才写入，不会覆盖现有值或递归合并子字典。
def _normalize_config(config):
    # 兼容旧配置里的 control.dry_run，最终统一为 runtime.dry_run。
    runtime = config.setdefault('runtime', {})
    # 老版本 control.dry_run 迁移为 runtime.dry_run；默认模拟、默认不授权真实控制。
    if 'dry_run' not in runtime:
        runtime['dry_run'] = bool(config.get('control', {}).get('dry_run', True))
    runtime.setdefault('allow_real_control', False)
    # 未提供整个高温配置块时才填默认阈值；已存在但缺字段仍可能在校验时报错。
    config.setdefault('temperature_guard', {
        'enabled': False,
        'critical_any_sensor_c': 65,
        'high_two_sensors_c': 50,
        'normal_release_c': 35,
        'release_confirm_samples': 2,
        'fan_speed_pct': 100,
    })
    # 缺少整个低温配置块时默认关闭保护，具体运行值以 YAML 为准。
    config.setdefault('cold_guard', {
        'enabled': False,
        'trigger_c': 13,
        'release_c': 15,
        'trigger_confirm_samples': 2,
        'release_confirm_samples': 3,
        'max_on_seconds': 300,
        'sensor_loss_grace_s': 5,
    })
    config.setdefault('log', {
        'dir': 'logs',
        'file': 'gateway.log',
        'level': 'INFO',
        'max_bytes': 2097152,
        'backup_count': 5,
    })
    config.setdefault('safety', {'window_max_run_time_s': 20})
    mqtt = config.setdefault('mqtt', {})
    # 兼容旧 broker 字段；不会在 host 已存在时覆盖它。
    if 'host' not in mqtt and 'broker' in mqtt:
        mqtt['host'] = mqtt['broker']
    return config



# 03  MQTT 主题模板展开
# 用 house_id 和 target_imei 替换占位符，生成实际下行及遥测主题。
# 工程说明：根据 device_identity 中的 house_id 和 target_imei 展开控制主题与环境遥测主题模板。
# 将 topics 中的花括号占位符展开为具体鸡舍和终端主题，再写入 config['mqtt']，供 MQTT 模块使用。
def _resolve_topics(config):
    identity = _require(config, ['device_identity'])
    for config_key, mqtt_key in (
        ('control_command', 'control_topic'),
        ('environment_telemetry', 'environment_telemetry_topic'),
    ):
        template = _require(config, ['topics', config_key])
        if not isinstance(template, str) or not template:
            raise ConfigError(f'topics.{config_key} 必须是非空字符串')
        try:
            topic = template.format(
                house_id=identity['house_id'],
                target_imei=identity['target_imei'],
            )
        except (KeyError, ValueError) as exc:
            raise ConfigError(f'topics.{config_key} 模板无效: {exc}') from exc
        # 展开后不允许残留括号；这里只检查模板，不验证 Broker 上的主题权限。
        if '{' in topic or '}' in topic:
            raise ConfigError(f'topics.{config_key} 包含未解析占位符')
        config['mqtt'][mqtt_key] = topic



# 04  系统参数及保护阈值校验
# 检查运行开关、通信字段、总线结构以及高低温保护参数；不探测实际硬件。
# 工程说明：校验运行开关、MQTT 身份、采集周期、三条 RS485 总线、保护阈值和运行模式字段及其取值范围。
# 启动前检查配置数据结构、必需键及部分数值范围；不会打开真实串口、连接 Broker 或验证接线。
def _validate_system_config(config):
    _require(config, ['runtime', 'dry_run'])
    _require(config, ['runtime', 'allow_real_control'])
    _require(config, ['mqtt', 'host'])
    _require(config, ['mqtt', 'port'])
    _require(config, ['mqtt', 'status_topic'])
    _require(config, ['mqtt', 'client_id'])
    house_id = _require(config, ['device_identity', 'house_id'])
    target_imei = _require(config, ['device_identity', 'target_imei'])
    if not isinstance(house_id, str) or not house_id:
        raise ConfigError('device_identity.house_id 必须是非空字符串')
    if not isinstance(target_imei, str) or not target_imei:
        raise ConfigError('device_identity.target_imei 必须是非空字符串')
    _resolve_topics(config)
    # 传感器轮询周期要求正数并排除 bool；这一条件本身没有额外 math.isfinite 检查。
    interval_s = _require(config, ['sensor_polling', 'interval_s'])
    if isinstance(interval_s, bool) or not isinstance(interval_s, (int, float)) or interval_s <= 0:
        raise ConfigError('sensor_polling.interval_s 必须是正数')
    buses = _require(config, ['rs485_buses'])
    if not isinstance(buses, dict):
        raise ConfigError('rs485_buses 必须是字典')
    # 三条总线都必须有配置；这里检查串口格式字段，具体设备要求的 8E1/38400 8N1 在驱动层另行检查。
    for bus_name in ('ds2', 'sensors', 'relay'):
        bus = _require(buses, [bus_name])
        if not isinstance(bus, dict):
            raise ConfigError(f'RS485 总线 {bus_name} 配置必须是字典')
        for key in ('port', 'baudrate', 'bytesize', 'parity', 'stopbits', 'timeout'):
            _require(bus, [key])
        if not isinstance(bus['port'], str) or not bus['port']:
            raise ConfigError(f'RS485 总线 {bus_name}.port 必须是非空字符串')
        if bus['bytesize'] not in (5, 6, 7, 8):
            raise ConfigError(f'RS485 总线 {bus_name}.bytesize 无效')
        if str(bus['parity']).upper() not in ('N', 'E', 'O'):
            raise ConfigError(f'RS485 总线 {bus_name}.parity 无效')
        if bus['stopbits'] not in (1, 2):
            raise ConfigError(f'RS485 总线 {bus_name}.stopbits 无效')
    _require(config, ['safety', 'window_max_run_time_s'])

    # 高温保护要求 enabled 为布尔值，阈值为有限数字，释放阈值低于双点阈值且不超过单点危急阈值。
    guard = _require(config, ['temperature_guard'])
    if not isinstance(guard, dict) or not isinstance(guard.get('enabled'), bool):
        raise ConfigError('temperature_guard.enabled 必须是布尔值')
    for key in ('critical_any_sensor_c', 'high_two_sensors_c', 'normal_release_c', 'fan_speed_pct'):
        value = _require(guard, [key])
        if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
            raise ConfigError(f'temperature_guard.{key} 必须是有限数字')
    if not guard['normal_release_c'] < guard['high_two_sensors_c'] <= guard['critical_any_sensor_c']:
        raise ConfigError('超温阈值必须满足 normal_release_c < high_two_sensors_c <= critical_any_sensor_c')
    samples = _require(guard, ['release_confirm_samples'])
    if isinstance(samples, bool) or not isinstance(samples, int) or samples < 1:
        raise ConfigError('temperature_guard.release_confirm_samples 必须是正整数')
    # 当前基线只接受高温保护目标 100%，不是任意调速配置。
    if guard['fan_speed_pct'] != 100:
        raise ConfigError('temperature_guard.fan_speed_pct 必须为100')

    # 低温保护要求触发阈值低于释放阈值，形成温度回差，减少临界点附近频繁开关。
    cold = _require(config, ['cold_guard'])
    if not isinstance(cold, dict) or not isinstance(cold.get('enabled'), bool):
        raise ConfigError('cold_guard.enabled 必须是布尔值')
    for key in ('trigger_c', 'release_c', 'max_on_seconds', 'sensor_loss_grace_s'):
        value = _require(cold, [key])
        if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
            raise ConfigError(f'cold_guard.{key} 必须是有限数字')
    if not cold['trigger_c'] < cold['release_c']:
        raise ConfigError('cold_guard 必须满足 trigger_c < release_c')
    if cold['max_on_seconds'] <= 0:
        raise ConfigError('cold_guard.max_on_seconds 必须大于0')
    if cold['sensor_loss_grace_s'] < 0:
        raise ConfigError('cold_guard.sensor_loss_grace_s 不能为负')
    # 采样确认次数必须为正整数，单位是轮次而非秒。
    for key in ('trigger_confirm_samples', 'release_confirm_samples'):
        value = _require(cold, [key])
        if isinstance(value, bool) or not isinstance(value, int) or value < 1:
            raise ConfigError(f'cold_guard.{key} 必须是正整数')

    # 拒绝字符串 'true'/'false' 等非布尔类型，避免真值转换带来误判。
    for key in ('dry_run', 'allow_real_control'):
        if not isinstance(config['runtime'][key], bool):
            raise ConfigError(f'runtime.{key} 必须是布尔值')



# 05  点位及硬件映射校验
# 核对设备总线、从站编号、执行器类型和 DS2 标定字段，检查风机电源引用。
# 工程说明：校验传感器或执行器点位的必需字段、总线引用和 Modbus 从站地址范围。
# 通用 RS485 点位检查：字段齐全、总线名称可解析、从站地址在 1～247；不验证从站实际在线。
def _validate_point(section, name, point, required, buses):
    if not isinstance(point, dict):
        raise ConfigError(f'{section} {name} 配置必须是字典')
    for key in required:
        if key not in point:
            raise ConfigError(f'{section} {name} 缺少字段: {key}')
    if point['bus'] not in buses:
        raise ConfigError(f'{section} {name} 引用了不存在的总线: {point["bus"]}')
    slave_id = point['slave_id']
    if not isinstance(slave_id, int) or not 1 <= slave_id <= 247:
        raise ConfigError(f'{section} {name}.slave_id 必须在 1~247')



# 工程说明：按 pwm_fan_group、relay、ds2 三种类型分别校验硬件映射、继电器通道或 DS2 机械标定字段。
# 按 type 分流：PWM 组需要 GPIO 与电源引用；relay 需要通道；ds2 需要机械标定和速度。
def _validate_actuator(name, point, buses):
    if not isinstance(point, dict):
        raise ConfigError(f'执行器 {name} 配置必须是字典')
    device_type = point.get('type')
    # PWM 使用 BCM/GPIO 编号配置，不是排针物理编号；本处只验证非负整数，不验证引脚冲突。
    if device_type == 'pwm_fan_group':
        for key in ('pwm_gpio', 'tach_gpio', 'power_device', 'enabled'):
            if key not in point:
                raise ConfigError(f'执行器 {name} 缺少字段: {key}')
        for key in ('pwm_gpio', 'tach_gpio'):
            if not isinstance(point[key], int) or point[key] < 0:
                raise ConfigError(f'执行器 {name}.{key} 必须是非负整数')
    # Y1～Y16 是板卡通道标识，实际寄存器地址由 relay_controller 减 1 计算。
    elif device_type == 'relay':
        _validate_point(
            '执行器', name, point,
            ('type', 'bus', 'slave_id', 'channel', 'physical_device', 'enabled'),
            buses,
        )
        channel = point['channel']
        if not isinstance(channel, str) or not channel.startswith('Y') or not channel[1:].isdigit():
            raise ConfigError(f'执行器 {name}.channel 必须使用 Y1~Y16 格式')
        if not 1 <= int(channel[1:]) <= 16:
            raise ConfigError(f'执行器 {name}.channel 必须使用 Y1~Y16 格式')
    # DS2 要求 0°/90°端点配置键存在，端点值可暂为 null；真实角度运动会另行拒绝未完成标定的设备。
    elif device_type == 'ds2':
        _validate_point(
            '执行器', name, point,
            ('type', 'bus', 'slave_id', 'enabled', 'calibration'),
            buses,
        )
        calibration = point['calibration']
        if not isinstance(calibration, dict):
            raise ConfigError(f'执行器 {name}.calibration 必须是字典')
        required = (
            'min_angle_deg', 'max_angle_deg',
            'position_at_0_deg', 'position_at_90_deg',
        )
        for key in required:
            if key not in calibration:
                raise ConfigError(f'执行器 {name}.calibration 缺少字段: {key}')
        minimum = calibration['min_angle_deg']
        maximum = calibration['max_angle_deg']
        if isinstance(minimum, bool) or not isinstance(minimum, (int, float)):
            raise ConfigError(f'执行器 {name}.calibration.min_angle_deg 必须是数字')
        if isinstance(maximum, bool) or not isinstance(maximum, (int, float)):
            raise ConfigError(f'执行器 {name}.calibration.max_angle_deg 必须是数字')
        # 当前项目将机构角度范围固定为 0～90 度，不允许用此字段任意扩展行程。
        if minimum != 0 or maximum != 90:
            raise ConfigError(f'执行器 {name} 角度范围必须固定为 0~90 度')
        for key in ('position_at_0_deg', 'position_at_90_deg'):
            value = calibration[key]
            if value is not None and (isinstance(value, bool) or not isinstance(value, int)):
                raise ConfigError(f'执行器 {name}.calibration.{key} 必须是整数或 null')
        # 位置速度给定必须为正整数；更严格的最大速度由 DS2 底层检查。
        move_speed = point.get('move_speed')
        if isinstance(move_speed, bool) or not isinstance(move_speed, int) or move_speed <= 0:
            raise ConfigError(f'执行器 {name}.move_speed 必须是正整数')
    else:
        raise ConfigError(f'执行器 {name}.type 不支持: {device_type}')



# 工程说明：校验执行器和传感器集合，并检查 PWM 风机引用的 power_device 是否为继电器点位。
# 执行器和传感器都必须是非空映射；先检查各设备，再检查 PWM 电源点位引用关系。
def _validate_device_map(device_map, buses):
    actuators = _require(device_map, ['actuators'])
    sensors = _require(device_map, ['sensors'])
    if not isinstance(actuators, dict) or not actuators:
        raise ConfigError('actuators 必须是非空字典')
    if not isinstance(sensors, dict) or not sensors:
        raise ConfigError('sensors 必须是非空字典')
    for name, point in actuators.items():
        _validate_actuator(name, point, buses)
    for name, point in actuators.items():
        if point.get('type') != 'pwm_fan_group':
            continue
        power_name = point['power_device']
        power_point = actuators.get(power_name)
        # power_device 必须指向实际存在且 type=relay 的点位；没有在此检查共享通道或物理连线。
        if not isinstance(power_point, dict) or power_point.get('type') != 'relay':
            raise ConfigError(f'执行器 {name}.power_device 必须引用继电器执行器')
    sensor_required = ['type', 'enabled', 'bus', 'slave_id']
    for name, point in sensors.items():
        _validate_point('传感器', name, point, sensor_required, buses)



# 06  项目配置加载总入口
# 将两份 YAML 组织为 config、actuators、sensors、servos，供 main.py 和其他模块共享。
# 工程说明：加载并校验两份 YAML 配置，将 DS2 点位单独放入 servos，其余执行器放入 actuators，并返回统一 settings 对象。
# main.py 首先调用本入口；两份 YAML 完成归一化、校验后才返回 settings，供所有后续模块共享。
def load_settings(config_path='config.yaml', device_map_path='device_map.yaml'):
    config = _normalize_config(_load_yaml(config_path))
    device_map = _load_yaml(device_map_path)
    _validate_system_config(config)
    _validate_device_map(device_map, config['rs485_buses'])
    all_actuators = device_map['actuators']
    # 将 type=ds2 的设备分到独立字典，普通 actuators 不再包含这些设备。
    servos = {
        name: point for name, point in all_actuators.items()
        if point.get('type') == 'ds2'
    }
    actuators = {
        name: point for name, point in all_actuators.items()
        if point.get('type') != 'ds2'
    }
    return {
        'config': config,
        'actuators': actuators,
        'sensors': device_map.get('sensors', {}),
        'servos': servos,
    }
