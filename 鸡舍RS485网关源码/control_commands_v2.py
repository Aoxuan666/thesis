"""Adapter from model control.commands.v2 snapshots to frozen logical devices."""

# ============================================================================
# 工程模块说明
# 模块定位：control.commands.v2 云端策略快照协议适配层。；将云端设备名称与状态字段转换为本项目内部逻辑设备命令，再分别交给普通执行器分支和 DS2
# 分支执行。；本模块还负责过期时间校验、设备级结果格式化及策略快照结果汇总。
# ============================================================================

import json
import time
# 线程池负责同一策略内部普通执行器与 DS2 两分支并行；外层控制任务仍由 dispatcher 单队列串行。
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone

from actuators import execute, execute_fan_plan
from protocol import ProtocolError


# V2 协议标识，用于区分 legacy 单设备协议；IGNORED_FIELDS 是回执中声明未使用的字段，并非逐项验证白名单。
PROTOCOL = 'control.commands.v2'
IGNORED_FIELDS = (
    'mode', 'fans.small', 'curtains', 'inlets.sideCurtain',
    'availableCount', 'limited',
    'durationSeconds', 'waterAreaPct', 'oneSideOpenCount', 'openPct',
)



# 01  协议识别与过期时间处理
# V2 消息使用 control.commands.v2，过期时间以系统时间为基准。
# 工程说明：仅判断原始消息能否解析为 JSON 对象且 protocol 字段等于 control.commands.v2；不执行设备动作。
# 仅识别协议名，不代表消息已通过有效期、设备目标或动作校验。
def is_v2_message(raw_payload):
    try:
        text = raw_payload.decode('utf-8') if isinstance(raw_payload, bytes) else str(raw_payload)
        payload = json.loads(text)
    except (UnicodeDecodeError, json.JSONDecodeError):
        return False
    return isinstance(payload, dict) and payload.get('protocol') == PROTOCOL



# 工程说明：将 expiresAt 解析为 Unix 时间戳，兼容秒、毫秒数值和 ISO 8601 字符串。
# 将输入统一为 Unix 秒时间戳。大于 10^10 的数值按毫秒处理；ISO 字符串无时区时按 UTC 解释。
def _parse_expiry(value):
    if isinstance(value, bool):
        raise ProtocolError('INVALID_EXPIRES_AT', 'timing.expiresAt 格式无效')
    if isinstance(value, (int, float)):
        return float(value) / 1000.0 if value > 10_000_000_000 else float(value)
    if isinstance(value, str) and value:
        try:
            parsed = datetime.fromisoformat(value.replace('Z', '+00:00'))
        # 单设备字段错误转为失败条目；风机解析错误会为三个风机组分别生成错误。
        except ValueError as exc:
            raise ProtocolError('INVALID_EXPIRES_AT', 'timing.expiresAt 格式无效') from exc
        if parsed.tzinfo is None:
            parsed = parsed.replace(tzinfo=timezone.utc)
        return parsed.timestamp()
    raise ProtocolError('INVALID_EXPIRES_AT', 'timing.expiresAt 格式无效')



# 02  命令结构与字段校验工具
# 兼容若干设备数组形式，并将字段错误整理成内部无效条目。
# 工程说明：兼容从 command 数组、command.devices、单条 command.device 或顶层 devices 读取设备命令列表。
# 按顺序兼容多种消息容器，最终提供列表；并不保证每个列表元素均合法。
def _command_items(payload):
    command = payload.get('command')
    if isinstance(command, list):
        return command
    if isinstance(command, dict):
        if isinstance(command.get('devices'), list):
            return command['devices']
        if command.get('device'):
            return [command]
    if isinstance(payload.get('devices'), list):
        return payload['devices']
    raise ProtocolError('INVALID_COMMAND', 'command 必须包含设备命令数组')



# 工程说明：校验数值字段为 int/float，同时明确拒绝 bool（Python 中 bool 是 int 子类）。
# Python 的 bool 属于 int 子类，因此显式排除；此函数没有额外检查 NaN 或无穷值。
def _number(value, field):
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError(f'{field} 必须是数字')
    return value



# 工程说明：校验字段为整数并拒绝 bool。
# groups 等离散量只接受整数，不接受浮点数或数字字符串。
def _integer(value, field):
    if isinstance(value, bool) or not isinstance(value, int):
        raise ValueError(f'{field} 必须是整数')
    return value



# 工程说明：读取并规范化设备 state，只接受 ON 或 OFF。
# 通过 str/upper 规范化大小写；只有 ON/OFF 是此适配层认可的开关状态。
def _state(item, field):
    state = str(item.get('state') or '').upper()
    if state not in ('ON', 'OFF'):
        raise ValueError(f'{field}.state 必须是 ON 或 OFF')
    return state



# 工程说明：构造从云端字段翻译出的内部命令条目；存在 error 时不生成可执行 command。
# target 是回执展示值，command 是下游内部命令；存在 error 时 command=None，避免无效目标进入驱动。
def _entry(device, target, action=None, value=None, params=None, error=None):
    return {
        'device': device,
        'target': target,
        'command': None if error else {
            'device': device,
            'action': action,
            'value': value,
            'params': params,
        },
        'error': error,
    }



# 工程说明：将字段校验异常转换为带设备目标信息的无效条目。
# 将 ValueError 等转换为单设备条目，使其他设备仍可继续解析执行。
def _invalid(device, target, exc):
    return _entry(device, target, error=str(exc))



# 03  策略快照解析与逻辑设备翻译
# 先验证消息封套，再按设备类型翻译目标。未下发的设备通常不生成相应动作。
# 工程说明：校验 V2 消息封套、messageId、messageType 和 expiresAt，并将风机、加热、照明、水泵、进风口命令翻译为内部逻辑设备命令。
# MQTT 回调预校验及真正执行时均可调用；返回原始 payload 和翻译条目列表，不直接写硬件。
def parse_v2_snapshot(raw_payload, settings, now=None):
    try:
        text = raw_payload.decode('utf-8') if isinstance(raw_payload, bytes) else str(raw_payload)
        payload = json.loads(text)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise ProtocolError('INVALID_JSON', '消息不是合法 JSON') from exc
    if not isinstance(payload, dict):
        raise ProtocolError('INVALID_PAYLOAD', 'V2消息必须是对象')
    if payload.get('protocol') != PROTOCOL:
        raise ProtocolError('UNSUPPORTED_PROTOCOL', f'protocol 必须是 {PROTOCOL}')
    if payload.get('messageType') != 'strategy_snapshot':
        raise ProtocolError('UNSUPPORTED_MESSAGE_TYPE', 'messageType 必须是 strategy_snapshot')
    # messageId 用于关联结果；重复拦截由 main.py 实现，这里只要求真值非空。
    if not payload.get('messageId'):
        raise ProtocolError('MISSING_MESSAGE_ID', 'messageId 不能为空')

    # 有 timing.expiresAt 才执行过期判断；没有该字段不会在本函数中被拒绝。
    timing = payload.get('timing')
    if isinstance(timing, dict) and timing.get('expiresAt') is not None:
        expires_at = _parse_expiry(timing['expiresAt'])
        # now 可由测试指定；正常使用系统时间，排队期间可能由有效变为过期。
        if (time.time() if now is None else now) > expires_at:
            raise ProtocolError('COMMAND_EXPIRED', '控制指令已超过 timing.expiresAt')

    items = _command_items(payload)
    # 字典按云端 device 名索引，重复设备后项覆盖前项；非字典或无 device 的条目被略过。
    by_device = {
        str(item.get('device')): item
        for item in items
        if isinstance(item, dict) and item.get('device')
    }
    translated = []

    # 大风机云端模型映射为三个实际风机组，缺少 fans.large 时不生成该组控制计划。
    fan = by_device.get('fans.large')
    if fan is not None:
        try:
            state = _state(fan, 'fans.large')
            # OFF 优先于旧数量、组数、速度字段；直接生成三组目标 0 和关闭电源。
            if state == 'OFF':
                # OFF is authoritative. Ignore stale count/groups/speed values.
                groups, speed_pct = 0, 0
            else:
                # 显式组数优先，0～3；否则按数量字段映射，而不是直接将数量作为 PWM 百分比。
                if fan.get('groups') is not None:
                    groups = _integer(fan['groups'], 'fans.large.groups')
                    if not 0 <= groups <= 3:
                        raise ValueError('fans.large.groups 必须在 0~3')
                else:
                    # 按 targetCount、requestedCount、count 顺序选首个非 None 值；
                    # next 的默认 None 避免空迭代抛出异常。
                    count_field = next(
                        (
                            field for field in (
                                'targetCount', 'requestedCount', 'count'
                            )
                            if fan.get(field) is not None
                        ),
                        None,
                    )
                    if count_field is None:
                        raise ValueError(
                            'fans.large.state=ON 时必须提供 groups '
                            '或 targetCount/requestedCount/count'
                        )
                    requested_count = _number(
                        fan[count_field], f'fans.large.{count_field}'
                    )
                    # 数量映射规则：非正为0组，1～4（大于0且不超过4）为1组，超过4到8为2组，超过8为3组。
                    if requested_count <= 0:
                        groups = 0
                    elif requested_count <= 4:
                        groups = 1
                    elif requested_count <= 8:
                        groups = 2
                    else:
                        groups = 3

                # ON 时若无速度字段默认100%；提供时钳制到 0～100，而不是对超界值报错。
                if fan.get('speed_pct') is None:
                    speed_pct = 100
                else:
                    speed_pct = _number(
                        fan['speed_pct'], 'fans.large.speed_pct'
                    )
                    speed_pct = max(0, min(100, speed_pct))

            # 三组都生成命令，未选中的组速度0、电源关；已选组 power_enabled 取决于 ON 与组数，即使 speed_pct 为0也可能为真。
            for index in range(1, 4):
                device = f'fan_group_{index:02d}'
                target = speed_pct if index <= groups else 0
                power_enabled = state == 'ON' and index <= groups
                translated.append(_entry(
                    device, target, 'set_speed', params={
                        'speed_pct': target,
                        'power_enabled': power_enabled,
                    }
                ))
        # 单设备字段错误转为失败条目；风机解析错误会为三个风机组分别生成错误。
        except ValueError as exc:
            # 三组都生成命令，未选中的组速度0、电源关；已选组 power_enabled 取决于 ON 与组数，即使 speed_pct 为0也可能为真。
            for index in range(1, 4):
                translated.append(_invalid(f'fan_group_{index:02d}', None, exc))

    for model_device, logical_device in (
        # 云端 heating → heater_01（Y1），light → light_01（Y3）；实际物理负载由映射与接线决定。
        ('heating', 'heater_01'),
        ('light', 'light_01'),
    ):
        try:
            item = by_device.get(model_device)
            if item is None:
                continue
            state = _state(item, model_device)
            translated.append(_entry(
                logical_device, state, state.lower(), value=1 if state == 'ON' else 0
            ))
        # 单设备字段错误转为失败条目；风机解析错误会为三个风机组分别生成错误。
        except ValueError as exc:
            translated.append(_invalid(logical_device, None, exc))

    # 两个云端水泵共用一个湿帘物理继电器 Y2，不能独立控制两个输出。
    gable = by_device.get('waterPumps.gable')
    side = by_device.get('waterPumps.side')
    if gable is not None or side is not None:
        try:
            present_states = [
                _state(item, name)
                for name, item in (
                    ('waterPumps.gable', gable),
                    ('waterPumps.side', side),
                )
                if item is not None
            ]
            # The two logical pumps share Y2. Any explicit ON is sufficient to
            # turn it on. Turning it off requires both logical states so a
            # missing device is never silently interpreted as OFF.
            # 任一明确 ON 则开；只有两个条目均存在且均 OFF 才关；单个 OFF 加另一项缺失时保持不发命令。
            if 'ON' in present_states:
                wetpad_on = True
            elif gable is not None and side is not None:
                wetpad_on = False
            else:
                wetpad_on = None
            if wetpad_on is not None:
                target = 'ON' if wetpad_on else 'OFF'
                translated.append(_entry(
                    'wetpad_01', target, target.lower(),
                    value=1 if wetpad_on else 0,
                ))
        # 单设备字段错误转为失败条目；风机解析错误会为三个风机组分别生成错误。
        except ValueError as exc:
            translated.append(_invalid('wetpad_01', None, exc))

    for model_device, logical_device in (
        # 进风口 gableCurtain 对应 DS2 挡板，smallWindows 对应 DS2 小窗；不是旧式双继电器小窗。
        ('inlets.gableCurtain', 'baffle_01'),
        ('inlets.smallWindows', 'window_01'),
    ):
        try:
            item = by_device.get(model_device)
            if item is None:
                continue
            state = _state(item, model_device)
            # Inlet protocol is open/close only: ON -> 90 (open), OFF -> 0 (closed).
            # 当前 V2 只支持开/关映射为 90°/0°，忽略 openPct；实际脉冲方向由标定端点决定。
            angle = 90 if state == 'ON' else 0
            # 速度从 device_map 读取，云端不在此处直接指定 DS2 速度。
            speed = settings['servos'][logical_device]['move_speed']
            target = 'OPEN' if state == 'ON' else 'CLOSED'
            translated.append(_entry(
                logical_device, target, 'move_to_angle',
                params={'angleDeg': angle, 'speed': speed},
            ))
        except (KeyError, ValueError) as exc:
            translated.append(_invalid(logical_device, None, exc))

    return payload, translated



# 04  设备结果格式化
# 区分解析错误、执行异常和执行器返回的结果，保留本地保护覆盖信息及 DS2 反馈。
# 工程说明：将解析阶段发现的单设备错误转换为 V2 结果结构。
# 将 ValueError 等转换为单设备条目，使其他设备仍可继续解析执行。
# 解析失败时返回 INVALID_DEVICE_COMMAND，保留设备及目标供定位。
def _invalid_result(item):
    return {
        'device': item['device'],
        'success': False,
        'target': item['target'],
        'errorCode': 'INVALID_DEVICE_COMMAND',
        'errorMessage': item['error'],
    }



# 工程说明：将单设备执行过程中的异常转换为标准失败结果。
# 执行异常收敛为单设备失败，不把异常直接变成整条成功消息。
def _exception_result(item, exc):
    return {
        'device': item['device'],
        'success': False,
        'target': item['target'],
        'errorCode': 'EXECUTION_EXCEPTION',
        'errorMessage': str(exc),
    }



# 工程说明：把 actuators 层执行结果映射为云端结果字段，并提取本地保护覆盖信息及 DS2 位置反馈字段。
# 将内部 snake_case 错误字段转换成云端 V2 camelCase，并将保护覆盖和伺服反馈放入回执。
def _format_outcome(item, outcome):
    success = outcome['result'] == 'success'
    result = {
        'device': item['device'],
        'success': success,
        'target': item['target'],
    }
    if not success:
        result['errorCode'] = outcome.get('error_code') or 'EXECUTION_FAILED'
        result['errorMessage'] = outcome.get('message') or '执行失败'
    data = outcome.get('extra', {}).get('data')
    # 当本地保护仲裁返回覆盖来源时，同时报告请求目标和当前有效目标；并非直接测量的物理状态。
    if isinstance(data, dict) and 'override_source' in data:
        result.update({key: data[key] for key in (
            'requested_target', 'effective_target', 'override_source'
        )})
    if isinstance(data, dict) and item['device'] in ('baffle_01', 'window_01'):
        for key in (
            'requested_angle_deg', 'target_position',
            'final_position', 'fault', 'already_at_target',
        ):
            result[key] = data.get(key)
    return result, data



# 05  单个设备执行与低温仲裁
# 普通设备通过 actuators.execute，heater_01 有保护对象时经过低温仲裁。
# 工程说明：执行一条普通设备或 DS2 内部命令，记录目标和驱动结果，并将异常收敛为单设备失败结果。
# 普通设备或 DS2 通过 actuators.execute 调用，单设备异常独立捕获。
def _execute_item(item, settings, logger, message_id):
    logger.info('V2目标 messageId=%s device=%s target=%s', message_id, item['device'], item['target'])
    if item['error']:
        result = _invalid_result(item)
        logger.warning('V2结果 messageId=%s result=%s', message_id, result)
        return result
    try:
        outcome = execute(
            item['command'],
            settings['actuators'],
            settings['config']['runtime'],
            settings['config'].get('safety', {}),
            logger,
            servos=settings['servos'],
            rs485_buses=settings['config']['rs485_buses'],
        )
        result, data = _format_outcome(item, outcome)
        logger.info('V2结果 messageId=%s result=%s driver_data=%s', message_id, result, data)
        return result
    except Exception as exc:
        result = _exception_result(item, exc)
        logger.exception('V2结果 messageId=%s result=%s', message_id, result)
        return result



# 工程说明：通过 cold_guard 的仲裁入口执行 heater_01 命令，避免绕过本地低温保护。
# heater_01 通过 cold_guard 仲裁入口，不直接绕过本地低温控制。
def _execute_heater_item(item, settings, logger, message_id):
    logger.info('V2目标 messageId=%s device=%s target=%s', message_id, item['device'], item['target'])
    if item['error']:
        result = _invalid_result(item)
        logger.warning('V2结果 messageId=%s result=%s', message_id, result)
        return result
    try:
        outcome = settings['cold_guard'].execute_cloud_heater(item['command'])
        result, data = _format_outcome(item, outcome)
        logger.info('V2结果 messageId=%s result=%s driver_data=%s', message_id, result, data)
        return result
    except Exception as exc:
        result = _exception_result(item, exc)
        logger.exception('V2结果 messageId=%s result=%s', message_id, result)
        return result



# 06  普通执行器分支
# 先批量处理风机，再处理加热、湿帘、灯带；单组目标仍受本地保护约束。
# 工程说明：执行风机、加热器、湿帘泵和灯带分支；风机组按批次执行，heater_01 通过低温保护仲裁。
# 同一分支先批量风机，再按 heater/wetpad/light 顺序处理；与另一个 DS2 分支可并行。
def _run_actuator_branch(items, settings, logger, message_id, fan_context=None):
    logger.info('ACTUATOR_BRANCH_START messageId=%s', message_id)
    results = {}
    try:
        fan_items = [item for item in items if item['device'].startswith('fan_group_')]
        # 仅将无解析错误的风机条目交给批量执行器；错误条目仍需生成失败回执。
        valid_fans = [item for item in fan_items if not item['error']]
        fan_outcomes = {}
        if valid_fans:
            guard = settings.get('temperature_guard')
            commands = [item['command'] for item in valid_fans]
            # 高温保护存在时由 guard 按提交时的上下文决定是否放行，否则直接调用风机计划。
            if guard is not None:
                fan_outcomes = guard.execute_cloud_fan_plan(commands, fan_context)
            else:
                fan_outcomes = execute_fan_plan(
                    commands, settings['actuators'],
                    settings['config']['runtime'], logger,
                    settings['config']['rs485_buses'],
                )
        for item in fan_items:
            logger.info('V2目标 messageId=%s device=%s target=%s', message_id, item['device'], item['target'])
            if item['error']:
                result = _invalid_result(item)
            else:
                try:
                    result, data = _format_outcome(item, fan_outcomes[item['device']])
                    logger.info('V2结果 messageId=%s result=%s driver_data=%s', message_id, result, data)
                except Exception as exc:
                    result = _exception_result(item, exc)
                    logger.exception('V2结果 messageId=%s result=%s', message_id, result)
            results[item['device']] = result

        # 字典按云端 device 名索引，重复设备后项覆盖前项；非字典或无 device 的条目被略过。
        by_device = {item['device']: item for item in items}
        for device in ('heater_01', 'wetpad_01', 'light_01'):
            item = by_device.get(device)
            if item is not None:
                if device == 'heater_01' and settings.get('cold_guard') is not None:
                    results[device] = _execute_heater_item(item, settings, logger, message_id)
                else:
                    results[device] = _execute_item(item, settings, logger, message_id)
    finally:
        logger.info('ACTUATOR_BRANCH_DONE messageId=%s', message_id)
    return results



# 07  DS2 伺服分支
# 两台伺服在同一分支中依次处理，不是两台驱动器同时抢占同一串口。
# 工程说明：按设备名顺序处理 baffle_01 与 window_01 两个 DS2 逻辑点位。
# 两个伺服共用 DS2 总线，此分支按挡板再小窗的固定顺序执行，不在此处并发写两个伺服。
def _run_ds2_branch(items, settings, logger, message_id):
    logger.info('DS2_BRANCH_START messageId=%s', message_id)
    results = {}
    try:
        # 字典按云端 device 名索引，重复设备后项覆盖前项；非字典或无 device 的条目被略过。
        by_device = {item['device']: item for item in items}
        for device in ('baffle_01', 'window_01'):
            item = by_device.get(device)
            if item is not None:
                results[device] = _execute_item(item, settings, logger, message_id)
    finally:
        logger.info('DS2_BRANCH_DONE messageId=%s', message_id)
    return results



# 08  分支并行与结果汇总
# 同一快照的普通执行器和 DS2 分支可并行，最终等两个分支结果后返回上层。
# 工程说明：完成 V2 快照解析，将普通执行器和 DS2 分支放入两个工作线程并行执行，最后按翻译条目顺序汇总策略快照结果。
# 队列出队后再次解析及检查有效期，然后拆分硬件分支并汇总各设备结果。
def execute_v2_snapshot(raw_payload, settings, logger, now=None, fan_context=None):
    payload, translated = parse_v2_snapshot(raw_payload, settings, now=now)
    message_id = payload['messageId']
    # 若没有入队时的上下文才现取高温保护快照；正常调度会传入原快照以识别过期控制。
    if fan_context is None and settings.get('temperature_guard') is not None:
        fan_context = settings['temperature_guard'].cloud_context()
    actuator_devices = {
        'fan_group_01', 'fan_group_02', 'fan_group_03',
        'heater_01', 'wetpad_01', 'light_01',
    }
    ds2_devices = {'baffle_01', 'window_01'}
    actuator_items = [item for item in translated if item['device'] in actuator_devices]
    ds2_items = [item for item in translated if item['device'] in ds2_devices]

    branch_results = {}
    # 两个工作线程并行处理不同设备分支；with 退出等待线程池任务完成，不是发出后立即返回。
    with ThreadPoolExecutor(max_workers=2, thread_name_prefix='control-branch') as executor:
        futures = {
            'actuator': executor.submit(
                _run_actuator_branch, actuator_items, settings, logger, message_id, fan_context
            ),
            'ds2': executor.submit(
                _run_ds2_branch, ds2_items, settings, logger, message_id
            ),
        }
        for branch_name, future in futures.items():
            branch_items = actuator_items if branch_name == 'actuator' else ds2_items
            try:
                # future.result 等待相应分支结果并传播异常；分支失败时为缺失设备补充错误结果。
                branch_results.update(future.result())
            except Exception as exc:
                logger.exception('%s branch异常 messageId=%s: %s', branch_name, message_id, exc)
                for item in branch_items:
                    branch_results.setdefault(item['device'], _exception_result(item, exc))

    # 回执顺序还原为翻译条目顺序，而不是线程完成顺序；整条 success 由 all 汇总，空列表也会得到 True。
    results = [branch_results[item['device']] for item in translated]
    return {
        'protocol': PROTOCOL,
        'messageId': message_id,
        'messageType': 'strategy_snapshot_result',
        'dryRun': settings['config']['runtime'].get('dry_run', True),
        'success': all(result['success'] for result in results),
        'results': results,
        'ignoredFields': list(IGNORED_FIELDS),
    }
