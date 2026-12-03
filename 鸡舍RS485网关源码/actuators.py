
# ============================================================================
# 工程模块说明
# 模块定位：执行器统一调度层，接收已经解析为内部逻辑设备的命令。；本模块根据设备类型分派至 PWM、RS485 继电器或 DS2 控制器，并统一组织执行结果。；注意：真实输出受
# runtime.dry_run 与 runtime.allow_real_control 双重配置约束；本文件本身不负责 MQTT 收发。
# ============================================================================
# 调用链：上层 control_dispatcher / control_commands_v2 → 本文件 → fan_controller、relay_controller 或 ds2_controller。协议预留动作来自 protocol，互锁规划来自 safety。
from protocol import RESERVED_UNSUPPORTED_ACTIONS
from safety import plan_window_action, validate_device_action
from ds2_controller import build_ds2_controller



# 01  模拟输出与统一结果结构
# 上层通过统一的 result、error_code、message、extra 读取执行结果。
# 工程说明：输出模拟执行日志；该路径只记录目标设备、点位和动作，不打开 RS485 串口或写入继电器。
# 参数 point_name 是逻辑设备名，point 是 device_map 的点位字典，action/value 是内部目标；这里只输出日志，不返回硬件反馈。
def _dry_run_operation(point_name, point, action, value, logger):
    logger.info('========== DRY_RUN 继电器模拟 =========')
    logger.info('点位: %s', point_name)
    logger.info('描述: %s', point.get('description'))
    logger.info('设备类型: %s', point.get('type'))
    logger.info('总线: %s', point.get('bus'))
    logger.info('RS485 从站地址: %s', point.get('slave_id'))
    logger.info('继电器通道: %s', point.get('channel'))
    logger.info('active_level: %s', point.get('active_level'))
    logger.info('动作: %s', action)
    logger.info('值: %s', value)
    logger.info('说明: 当前 DRY_RUN=True，不访问真实 RS485，不写继电器')
    logger.info('======================================')



# 工程说明：统一构造执行结果字典，供上层协议适配器读取 result、error_code、message 和 extra。
# 统一返回字典是为了让旧协议 build_status 和 V2 _format_outcome 不必了解各驱动的内部实现。extra 用于携带点位及驱动数据。
def _result(result, error_code=None, message=None, extra=None):
    return {
        'result': result,
        'error_code': error_code,
        'message': message,
        'extra': extra or {},
    }



# 02  风机组的两阶段执行
# 先建立各组 PWM 目标，再根据每组 PWM 成败和电源目标写对应继电器；不是硬件事务回滚。
# 工程说明：批量执行风机组计划：先逐组设置 PWM，再按 PWM 设置结果决定是否接通对应电源继电器，避免 PWM 初始化失败时仍给该组上电。
# commands 是已翻译的风机命令列表，每项含 device 和 params；批量执行采用两阶段，而非每组先上电再设速度。
def execute_fan_plan(commands, actuators, runtime, logger, rs485_buses):
    """Apply all PWM targets first, then switch each fan group's power relay."""
    # 双重授权：模拟模式或未明确授权时不进入 GPIO/继电器路径。这里直接返回失败，不像单设备 execute 的普通模拟路径。
    if runtime.get('dry_run', True) or not runtime.get('allow_real_control', False):
        return {
            command['device']: _result(
                'failed', 'REAL_CONTROL_NOT_ALLOWED',
                '真实风机控制需要 dry_run=false 且 allow_real_control=true',
            )
            for command in commands
        }

    # 延迟导入：只有进入真实风机路径才加载这些驱动接口，避免普通模拟控制提前调用硬件。
    from fan_controller import set_fan_speed
    from relay_controller import set_relay_state

    # 收集所有 PWM 风机组配置，供驱动初始化引脚；这里没有额外筛选 enabled。
    fan_points = [
        point for point in actuators.values()
        if point.get('type') == 'pwm_fan_group'
    ]
    # staged 保存第一阶段每组 PWM 成功/失败、驱动返回数据及期望电源状态，第二阶段据此判断。
    staged = {}

    # Stage 1: establish safe PWM levels for every group before changing power.
    # 遍历每条风机命令，device 为内部设备名，通过 actuators 映射找到对应 GPIO 或电源点位。
    for command in commands:
        device = command['device']
        point = actuators[device]
        speed_pct = command['params']['speed_pct']
        try:
            # 将目标百分比交给 PWM 层；驱动内部换算反相占空比，本层不直接操作 GPIO。
            pwm_data = set_fan_speed(point, speed_pct, fan_points)
            staged[device] = {
                'pwm_ok': True,
                'pwm': pwm_data,
                'power_enabled': bool(command['params']['power_enabled']),
            }
        except Exception as exc:
            logger.exception('风机PWM设置失败 device=%s: %s', device, exc)
            staged[device] = {
                # PWM 写入异常时把期望电源设为关闭，后续仍尝试断开该组电源；异常不代表已经实际断电。
                'pwm_ok': False,
                'pwm_error': str(exc),
                'power_enabled': False,
            }

    # Stage 2: power on only groups whose PWM preparation succeeded.
    # 第二阶段逐组处理继电器，outcomes 是按内部设备名索引的最终结果。
    outcomes = {}
    # 遍历每条风机命令，device 为内部设备名，通过 actuators 映射找到对应 GPIO 或电源点位。
    for command in commands:
        device = command['device']
        point = actuators[device]
        stage = staged[device]
        power_name = point['power_device']
        power_point = actuators[power_name]
        # 两个条件都成立才请求上电；PWM 失败时强制请求 OFF。电源控制与 PWM 给定是不同的硬件动作。
        desired_power = stage['power_enabled'] and stage['pwm_ok']
        try:
            # 通过 power_device 对应的继电器控制供电；单组路径以 speed_pct > 0 决定开关，
            # 和批量路径使用显式 power_enabled 有区别。
            power_data = set_relay_state(
                power_point,
                rs485_buses[power_point['bus']],
                desired_power,
            )
        except Exception as exc:
            logger.exception('风机电源继电器设置失败 device=%s: %s', power_name, exc)
            outcomes[device] = _result(
                'failed', 'FAN_POWER_RELAY_FAILED', str(exc),
                {'points': [device, power_name], 'data': stage},
            )
            continue

        # 即使继电器成功响应，只要 PWM 失败，整体设备结果仍是失败。
        if not stage['pwm_ok']:
            outcomes[device] = _result(
                'failed', 'FAN_PWM_FAILED', stage['pwm_error'],
                {'points': [device, power_name], 'data': {
                    **stage, 'power': power_data,
                }},
            )
            continue

        outcomes[device] = _result(
            'success', None, '风机PWM和电源执行成功',
            {'points': [device, power_name], 'data': {
                'pwm': stage['pwm'],
                'power': power_data,
            }},
        )
    return outcomes



# 03  DS2 伺服动作分派
# 由 ds2_controller 创建业务控制器，具体寄存器通信在 ds2_servo 中完成。
# 工程说明：将单条 DS2 命令转交 DS2Controller；相对运动前读取故障码，支持相对运动、角度运动、停止和状态读取。
# 对 baffle_01 / window_01 等 DS2 逻辑点位构造业务控制器；具体串口报文由 ds2_servo 实现。
def _execute_ds2(command, servos, rs485_buses, runtime, logger):
    device = command['device']
    action = command['action']
    controller = build_ds2_controller(device, servos, rs485_buses, runtime, logger)
    # DS2 允许模拟执行，真实执行则要求授权；此属性不是物理急停或限位检测。
    if not controller.control_allowed:
        return _result(
            'failed',
            'REAL_CONTROL_NOT_ALLOWED',
            '真实 DS2 控制需要 dry_run=false 且 allow_real_control=true',
            {'points': [device]},
        )

    # 相对运动的 pulse 是增量位置指令，speed 是驱动器指令单位每秒；先读取故障值，再决定是否运动。
    if action == 'move_relative':
        fault = controller.read_fault()
        # 兼容模拟返回字典与真实读取返回整数；None 在此分支被视为可通过的模拟/未知值。
        fault_value = fault.get('value') if isinstance(fault, dict) else fault
        if fault_value not in (None, 0):
            # 请求停止和断使能；驱动内部可能捕获单项失败，不能将此调用等同于物理停机确认。
            controller.safe_stop_disable()
            return _result(
                'failed',
                'DS2_FAULT_ACTIVE',
                f'DS2 故障未清除，禁止运动: {fault_value}',
                {'points': [device], 'fault': fault_value},
            )
        params = command['params']
        data = controller.move_relative(params['pulse'], params['speed'])
    # 目标角度是机构开合角，不是直接电机旋转角；DS2Controller 按机械端点换算位置并校验反馈。
    elif action == 'move_to_angle':
        params = command['params']
        data = controller.move_to_angle(params['angleDeg'], params['speed'])
    elif action == 'stop':
        stop_result = controller.stop()
        disable_result = controller.safe_stop_disable()
        data = {'stop': stop_result, 'safe_stop_disable': disable_result}
    # 依次读速度、位置、故障；这些是不同读事务，并非严格同一时刻的原子快照。
    elif action == 'status':
        speed = controller.read_speed()
        position = controller.read_position()
        fault = controller.read_fault()
        data = {
            'speed': speed.get('value') if isinstance(speed, dict) else speed,
            'position': position.get('value') if isinstance(position, dict) else position,
            'fault': fault.get('value') if isinstance(fault, dict) else fault,
        }
    else:
        return _result('nak', 'UNSUPPORTED_DS2_ACTION', f'DS2 不支持动作: {action}')

    message = 'DS2 DRY_RUN 模拟执行成功' if runtime.get('dry_run', True) else 'DS2 执行成功'
    return _result('success', None, message, {
        'points': [device],
        'data': data,
    })



# 04  统一设备执行入口
# 依据内部逻辑设备名选择 DS2、普通执行器或旧小窗互锁路径；设备名和实际硬件地址来自 device_map。
# 工程说明：执行器总分派入口：识别 DS2、保留动作、普通执行器和小窗组，执行设备启用状态、动作类型及真实控制授权检查，并返回统一结果。
# 统一执行入口。command 通常含 device/action/value/params；runtime 决定模式，
# servos 与 actuators 是 config_loader 拆分后的两个设备字典。
def execute(
    command,
    actuators,
    runtime,
    safety_config,
    logger,
    servos=None,
    rs485_buses=None,
):
    device = command.get('device')
    action = command.get('action')
    value = command.get('value')
    dry_run = bool(runtime.get('dry_run', True))

    servos = servos or {}
    rs485_buses = rs485_buses or {}
    # 优先走 DS2 分支，因此普通继电器动作校验不适用于该类设备。
    if device in servos:
        return _execute_ds2(command, servos, rs485_buses, runtime, logger)

    # set_frequency / set_temperature 虽在协议中预留，但当前没有对应闭环驱动，不能据此宣称已实现。
    if action in RESERVED_UNSUPPORTED_ACTIONS:
        return _result('unsupported', 'UNSUPPORTED_ACTION', f'动作 {action} 已预留，当前没有变频器/温控闭环')

    # 普通逻辑设备先判断启用状态，再检查设备类型允许的动作。
    if device in actuators:
        point = actuators[device]
        if not point.get('enabled', True):
            return _result('disabled', 'DEVICE_DISABLED', f'设备已禁用: {device}')
        ok, reason = validate_device_action(point.get('type'), action)
        if not ok:
            return _result('nak', 'INVALID_ACTION_FOR_DEVICE', reason)
        if point.get('type') == 'pwm_fan_group':
            speed_pct = command.get('params', {}).get('speed_pct')
            # bool 在 Python 中是 int 子类，显式排除；目标百分比必须落在 0～100。
            if isinstance(speed_pct, bool) or not isinstance(speed_pct, (int, float)) or not 0 <= speed_pct <= 100:
                return _result('nak', 'INVALID_FAN_SPEED', 'speed_pct 必须在 0~100')
            value = speed_pct
        # 真实普通设备路径还必须检查 allow_real_control；仅设置 dry_run=False 不够。
        if not dry_run:
            if not runtime.get('allow_real_control', False):
                return _result(
                    'failed', 'REAL_CONTROL_NOT_ALLOWED',
                    '真实控制需要 dry_run=false 且 allow_real_control=true',
                )
            if point.get('type') == 'pwm_fan_group':
                # 延迟导入：只有进入真实风机路径才加载这些驱动接口，避免普通模拟控制提前调用硬件。
                from fan_controller import set_fan_speed
                from relay_controller import set_relay_state

                # 收集所有 PWM 风机组配置，供驱动初始化引脚；这里没有额外筛选 enabled。
                fan_points = [
                    candidate for candidate in actuators.values()
                    if candidate.get('type') == 'pwm_fan_group'
                ]
                # 将目标百分比交给 PWM 层；驱动内部换算反相占空比，本层不直接操作 GPIO。
                pwm_data = set_fan_speed(point, speed_pct, fan_points)
                power_point = actuators[point['power_device']]
                # 通过 power_device 对应的继电器控制供电；单组路径以 speed_pct > 0 决定开关，
                # 和批量路径使用显式 power_enabled 有区别。
                power_data = set_relay_state(
                    power_point,
                    rs485_buses[power_point['bus']],
                    speed_pct > 0,
                )
                data = {'pwm': pwm_data, 'power': power_data}
                message = '风机PWM和电源执行成功'
            # 普通继电器用 action 是否为 on 转成布尔值，底层根据点位的 bus、slave_id 和 channel 发送 Modbus 写请求。
            elif point.get('type') == 'relay':
                from relay_controller import set_relay_state

                bus = rs485_buses[point['bus']]
                data = set_relay_state(point, bus, action == 'on')
                message = '继电器执行成功'
            else:
                return _result(
                    'failed', 'REAL_DRIVER_NOT_IMPLEMENTED',
                    f'{point.get("type")} 真实驱动尚未接入',
                )
            return _result(
                'success', None, message,
                {'points': [device], 'data': data},
            )
        # 模拟路径只记录目标，返回 success 表示软件模拟完成，不表示设备动作。
        _dry_run_operation(device, point, action, value, logger)
        return _result(
            'success', None, 'DRY_RUN 模拟执行成功',
            {'points': [device], 'data': {'target': value}},
        )

    # 旧式双继电器小窗组分支，与当前 DS2 window_01 不是同一种控制；这一段只做互锁模拟，不能驱动实际小窗。
    window_points = [p for p in actuators.values() if p.get('type') == 'window' and p.get('group') == device]
    if window_points:
        ok, reason = validate_device_action('window', action)
        if not ok:
            return _result('nak', 'INVALID_ACTION_FOR_DEVICE', reason)
        plan, error = plan_window_action(device, action, actuators)
        if error:
            return _result('nak', 'WINDOW_INTERLOCK_ERROR', error)
        # plan_window_action 已按先关反向、再开目标方向生成步骤，本处仅打印每一步而未写继电器。
        for step in plan:
            point = actuators[step['point']]
            logger.info('小窗互锁步骤: %s', step['reason'])
            _dry_run_operation(step['point'], point, step['action'], step['value'], logger)
        return _result('success', None, 'DRY_RUN 小窗互锁模拟执行成功', {'points': [step['point'] for step in plan]})

    # 所有设备匹配路径都不成立才返回未知设备错误，供上层形成回执。
    return _result('nak', 'UNKNOWN_DEVICE', f'配置中找不到设备: {device}')
