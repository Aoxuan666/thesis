
# ============================================================================
# 工程模块说明
# 模块定位：设备动作类型校验及小窗双方向互锁动作规划。；负责检查设备类型允许的动作，并将小窗 open/close/stop
# 转换为先关闭相反方向、再驱动目标方向的步骤序列。；check_timeout 当前为预留接口并直接返回 True，不能将其解释为已经实现的运行超时保护。
# ============================================================================

# 01  超时检查预留接口
# 当前始终返回 True，未形成实际运行超时保护。
# 模块导读：本模块负责动作合法性检查和小窗双方向软件互锁计划，不直接访问硬件；执行顺序、硬件互锁及异常处理仍由其他模块和现场电路保障。
# 工程说明：当前预留的超时检查接口；函数未实现时间判断，现阶段始终返回 True。
# action_started_at 原意为动作开始时间，max_run_time_s 为允许的最长运行秒数；当前没有使用这两个参数。
def check_timeout(action_started_at=None, max_run_time_s=None):
    # 预留接口：后续接入真实电机运行状态后，在这里做超时保护。
    # 固定返回 True，说明超时检查尚未实现；不能据此认为电机到时会自动停止。
    return True



# 02  设备类型与动作匹配
# 按设备类型检查允许的动作，不执行硬件写入。
# 工程说明：按设备类型检查动作是否在允许集合内；该函数只做动作类型校验，不执行设备控制。
# 输入设备类型 device_type 与动作 action；返回 (是否允许, 错误说明)，成功时错误说明为 None。
def validate_device_action(device_type, action):
    # 预留调频/设温动作先行返回 True，甚至不检查设备类型；这不是底层已经支持这两个功能的证明。
    if action in ('set_frequency', 'set_temperature'):
        return True, None
    # window 为继电器方向控制的小窗类别，仅允许 open/close/stop。
    if device_type == 'window':
        if action in ('open', 'close', 'stop'):
            return True, None
        return False, '小窗只支持 open/close/stop'
    # fan、heater_water、wetpad 这些类型在本函数内只接受 on/off；具体对应物理点位由配置决定。
    if device_type in ('fan', 'heater_water', 'wetpad'):
        if action in ('on', 'off'):
            return True, None
        return False, f'{device_type} 只支持 on/off'
    # 普通 relay 同样只接受开和关；此处分支独立保留，与上一分支行为一致。
    if device_type == 'relay':
        if action in ('on', 'off'):
            return True, None
        return False, 'relay 只支持 on/off'
    # PWM 风机组仅接受 set_speed；本函数只检查动作名，不检查速度百分比、GPIO 或电源状态。
    if device_type == 'pwm_fan_group':
        if action == 'set_speed':
            return True, None
        return False, 'pwm_fan_group 只支持 set_speed'
    # 所有其他类型返回失败；本函数不涵盖全部伺服协议动作，其他控制路径需查看对应实现。
    return False, f'未知设备类型: {device_type}'



# 03  双方向小窗点位校验
# 寻找成对的 open/close 点位，避免两个方向被映射至同一从站同一通道。
# 工程说明：从执行器映射中查找指定小窗组的 open 与 close 点位，并检查每个方向唯一且不占用同一输出通道。
# group 是小窗组名，actuators 是设备名到点位配置的映射；返回开向点、关向点及错误说明。
def _window_points(group, actuators):
    # 列表推导式遍历字典 items()，保留类型为 window 且 group 匹配的 (名称, 配置) 二元组。
    points = [item for item in actuators.items() if item[1].get('type') == 'window' and item[1].get('group') == group]
    # 再按 direction 分成 open 与 close 两个列表，分别代表两个方向的输出点位。
    open_points = [(name, point) for name, point in points if point.get('direction') == 'open']
    close_points = [(name, point) for name, point in points if point.get('direction') == 'close']
    # 每个方向必须恰好一个点位；缺失或配置重复都会阻止生成计划。
    if len(open_points) != 1 or len(close_points) != 1:
        return None, None, '小窗组必须且只能包含一个 open 点位和一个 close 点位'
    # 取两个唯一的点位元组；下标 0 是名称，下标 1 是配置字典。
    open_point = open_points[0]
    close_point = close_points[0]
    # 从站地址与通道同时相同就拒绝；这里没有比较 bus 字段，也不验证现场接线。
    if open_point[1].get('slave_id') == close_point[1].get('slave_id') and open_point[1].get('channel') == close_point[1].get('channel'):
        return None, None, '小窗 open 和 close 不能配置到同一输出通道'
    # 成功返回两个点位和 None；尚未发出任何继电器命令。
    return open_point, close_point, None



# 04  开关互锁步骤生成
# 输出动作顺序，而不是实际写继电器；本项目的 DS2 小窗另走伺服控制路径。
# 工程说明：生成小窗方向互锁步骤；open/close 先关闭相反方向再启动目标方向，stop 则关闭两个方向。
# 动作规划：输入组名、目标动作及执行器映射；输出 (步骤列表, 错误说明)，上层需实际执行步骤才能产生动作。
def plan_window_action(group, action, actuators):
    # 先调用 _window_points 验证点位配对；失败立即返回，不生成不完整计划。
    open_point, close_point, error = _window_points(group, actuators)
    if error:
        return None, error
    # 元组解包，分离设备名称与配置，便于检查启用状态并构造点位指令。
    open_name, open_cfg = open_point
    close_name, close_cfg = close_point

    # 任一方向被禁用即拒绝所有此处动作（包括 stop）；enabled 缺省为 True。此处只保留原逻辑，不能将它当作独立急停通道。
    if not open_cfg.get('enabled', True) or not close_cfg.get('enabled', True):
        return None, '小窗 open/close 任一方向 disabled 时禁止动作'

    # 打开计划：先关 close，再开 open；列表顺序体现软件互锁意图。无延时和触点反馈检查，也没有在本函数执行。
    if action == 'open':
        return [
            {'point': close_name, 'action': 'off', 'value': 0, 'reason': '互锁: 先关闭 close 方向'},
            {'point': open_name, 'action': 'on', 'value': 1, 'reason': '打开 open 方向'},
        ], None
    # 关闭计划：先关 open，再开 close；reason 是用于解释步骤的文字，不是执行指令本身。
    if action == 'close':
        return [
            {'point': open_name, 'action': 'off', 'value': 0, 'reason': '互锁: 先关闭 open 方向'},
            {'point': close_name, 'action': 'on', 'value': 1, 'reason': '打开 close 方向'},
        ], None
    # 停止计划：两方向都写 off，按列表顺序执行；本函数只是返回计划，不保证硬件已经停止。
    if action == 'stop':
        return [
            {'point': open_name, 'action': 'off', 'value': 0, 'reason': '停止: 关闭 open 方向'},
            {'point': close_name, 'action': 'off', 'value': 0, 'reason': '停止: 关闭 close 方向'},
        ], None
    # 未知动作返回错误；调用方应检查错误并决定是否执行计划。
    return None, '小窗未知动作'
