
# ============================================================================
# 工程模块说明
# 模块定位：DS2 伺服驱动器的项目级业务控制封装。；负责逻辑角度与驱动器位置值换算、真实控制授权检查、故障检查、位置运动和状态读取。；底层 Modbus RTU 帧与寄存器访问由
# ds2_servo.py 实现；机械端点标定来自 device_map.yaml。
# ============================================================================
# 本文件属于业务控制层；下层 DS2Servo 负责具体寄存器访问，配置参数通过 DS2Config 传递。
from ds2_servo import DS2Config, DS2Servo



# 01  机械端点标定与角度换算
# 通过 0°、90° 的实测位置线性插值；位置可随开合角度增大而减小。
# 工程说明：按 device.calibration 的 0°/90°端点进行线性插值，将目标角度换算为驱动器位置值；缺少机械端点时拒绝真实换算。
# 输入为逻辑设备配置与机构目标角度；输出为驱动器位置指令单位，而非相对脉冲增量。
def angle_to_position(device, angle_deg):
    if isinstance(angle_deg, bool) or not isinstance(angle_deg, (int, float)):
        raise ValueError('angle_deg 必须是数字')

    # 标定来自 device_map；缺少有效角度范围或端点时禁止真实位置换算。
    calibration = device.get('calibration')
    if not isinstance(calibration, dict):
        raise ValueError('DS2 角度标定未配置，禁止真实运动')
    minimum = calibration.get('min_angle_deg')
    maximum = calibration.get('max_angle_deg')
    if minimum is None or maximum is None or not minimum <= angle_deg <= maximum:
        raise ValueError(f'angle_deg 必须在 {minimum}~{maximum} 度')

    position_0 = calibration.get('position_at_0_deg')
    position_90 = calibration.get('position_at_90_deg')
    if position_0 is None or position_90 is None:
        raise ValueError('DS2 机械端点标定未完成，禁止真实运动')

    # 用 (目标角-最小角)/(最大角-最小角) 得到比例，再在两个机械端点间线性插值；允许位置随角度增大而减小。
    ratio = (float(angle_deg) - minimum) / (maximum - minimum)
    # 基线挡板 0°=224234、90°=204234；小窗 0°=7500、90°=0。取整为驱动器可接受的位置指令单位。
    return int(round(position_0 + ratio * (position_90 - position_0)))



# 工程说明：兼容驱动接口返回原始数值或包含 value 字段的字典，统一提取数值。
# 模拟接口可能返回含 value 的字典，真实底层读接口直接返回整数，本函数统一提取。
def _value(result):
    return result.get('value') if isinstance(result, dict) else result



# 02  伺服业务控制对象
# 保存逻辑设备映射、运行模式、串口参数及日志；模拟路径与真实路径分开。
# 工程说明：DS2 项目业务控制封装，统一处理 dry_run、真实控制授权、串口配置、运动、停止和状态读取。
class DS2Controller:

    # 工程说明：保存逻辑设备、设备映射、RS485 总线、运行模式和日志对象。
    # 保存单个设备的业务名、配置、总线和授权；不在构造函数打开串口。
    def __init__(self, device_name, device, bus, dry_run, allow_real_control, logger):
        self.device_name = device_name
        self.device = device
        self.bus = bus
        self.dry_run = bool(dry_run)
        self.allow_real_control = bool(allow_real_control)
        self.logger = logger


    # 工程说明：返回 dry_run 模式或已授权真实控制时是否允许进入 DS2 控制分支。
    @property
    # 模拟模式或真实授权任一成立即可进入业务分支；真实路径另行检查授权。
    def control_allowed(self):
        return self.dry_run or self.allow_real_control


    # 工程说明：在真实运动/读写路径前检查 allow_real_control 授权标志。
    # 仅检查 allow_real_control，不能代替机械限位、急停或现场断电保护。
    def _require_real_control(self):
        if not self.allow_real_control:
            raise RuntimeError('真实 DS2 控制未授权: allow_real_control 必须为 true')


    # 工程说明：校验 DS2 已验证串口格式为 8E1，并将 YAML 总线与设备参数转换为 DS2Config。
    # DS2 使用 8E1；baudrate、端口、从站号与 timeout 由 YAML 传入，其他参数沿用 DS2Config 默认值。
    def _driver_config(self):
        if self.bus['bytesize'] != 8 or self.bus['parity'].upper() != 'E' or self.bus['stopbits'] != 1:
            raise ValueError('当前 DS2 驱动仅支持已验证的 8E1 串口格式')
        return DS2Config(
            port=self.bus['port'],
            slave_id=self.device['slave_id'],
            baudrate=self.bus['baudrate'],
            timeout=float(self.bus['timeout']),
        )


    # 工程说明：构造并记录 DS2 模拟操作结果，不打开串口、不驱动伺服。
    # 模拟结果用于日志和上层回执，参数展开到 result，未读取真实速度、位置、故障。
    def _dry_run_result(self, operation, **parameters):
        result = {
            'dry_run': True,
            'device': self.device_name,
            'bus': self.device['bus'],
            'slave_id': self.device['slave_id'],
            'operation': operation,
        }
        result.update(parameters)
        self.logger.info('DS2 DRY_RUN: %s', result)
        return result


    # 03  相对运动与目标角度闭环修正
    # 角度路径先读取故障及位置，按目标差值安排有限次数相对移动，再检查反馈误差。
    # 工程说明：按 dry_run 或真实模式执行相对脉冲运动；真实执行后在 finally 中调用 safe_stop_disable。
    # pulse 是相对当前点位的有符号增量；with 管理串口，finally 在真实动作结束或异常时尝试停止断使能。
    def move_relative(self, pulse, speed):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('move_relative', pulse=int(pulse), speed=int(speed))
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            try:
                return servo.move_relative_pulse(int(pulse), speed=int(speed))
            finally:
                servo.safe_stop_disable()


    # 工程说明：检查角度范围；真实模式先读取故障码，再按标定位置计算目标并最多分段修正三次，最后检查位置误差和故障码。
    # 与底层角度转每转脉冲不同，本方法采用机构标定绝对位置，并通过若干相对运动逼近。
    def move_to_angle(self, angle_deg, speed):
        if isinstance(angle_deg, bool) or not isinstance(angle_deg, (int, float)):
            raise ValueError('angle_deg 必须是数字')
        calibration = self.device.get('calibration', {})
        minimum = calibration.get('min_angle_deg', 0)
        maximum = calibration.get('max_angle_deg', 90)
        if not minimum <= angle_deg <= maximum:
            raise ValueError(f'angle_deg 必须在 {minimum}~{maximum} 度')

        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            complete = (
                calibration.get('position_at_0_deg') is not None
                and calibration.get('position_at_90_deg') is not None
            )
            target = angle_to_position(self.device, angle_deg) if complete else None
            return self._dry_run_result(
                'move_to_angle',
                requested_angle_deg=angle_deg,
                speed=int(speed),
                calibration_complete=complete,
                target_position=target,
                final_position=None,
                fault=None,
            )

        self._require_real_control()
        try:
            # 真实角度运动前读取故障码；非0时尝试停止断使能并拒绝运动。
            fault = _value(self.read_fault())
            if fault != 0:
                self.safe_stop_disable()
                raise RuntimeError(f'DS2 故障未清除，禁止角度运动: {fault}')

            # 将机构角度转成绝对目标位置，再与当前反馈位置比较。
            target_position = angle_to_position(self.device, angle_deg)
            moved = False
            # 最多三次修正，每次重新读取位置，避免重复用旧位置计算增量。
            for _ in range(3):
                current_position = int(_value(self.read_position()))
                # 正负值决定运动方向；例如端点位置下降时，开窗目标可能为负增量。
                delta = target_position - current_position
                # 误差不超过50个位置单位则不再修正；不是50度，也不是机械限位信号。
                if abs(delta) <= 50:
                    break
                moved = True
                self.move_relative(delta, int(speed))
            # 完成后重新读取位置与故障码，检查最终状态而不是仅凭停止速度判定。
            final_position = int(_value(self.read_position()))
            final_fault = int(_value(self.read_fault()))
            if final_fault != 0:
                self.safe_stop_disable()
                raise RuntimeError(f'DS2 角度运动后故障: {final_fault}')
            # 最终允许误差100个位置单位；超出则报告未到目标，50和100是不同阶段的软件阈值。
            if abs(final_position - target_position) > 100:
                raise RuntimeError(
                    f'DS2 未到目标位置: target={target_position}, final={final_position}'
                )
            return {
                'requested_angle_deg': angle_deg,
                'target_position': target_position,
                'final_position': final_position,
                'fault': final_fault,
                # 表示本次是否发过相对运动，非机械位置传感器独立认证。
                'already_at_target': not moved,
            }
        # 异常时尽量执行停止断使能，若清理也失败则记录日志，原异常继续向上传递。
        except Exception:
            try:
                self.safe_stop_disable()
            # 异常时尽量执行停止断使能，若清理也失败则记录日志，原异常继续向上传递。
            except Exception:
                self.logger.exception('DS2 角度运动异常后的安全停止/断使能失败')
            raise


    # 04  停止、断使能及状态读取
    # 真实操作通过 DS2Servo 上下文管理串口；软件停止不替代独立急停。
    # 工程说明：执行 DS2 停止命令并读取驱动器状态；dry_run 时只返回模拟结果。
    # 停止控制字与状态读回；不保证已断使能，组合停止由 safe_stop_disable 完成。
    def stop(self):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('stop')
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            servo.stop()
            return servo.read_status()


    # 工程说明：执行停止并断使能组合动作；dry_run 时只记录模拟结果。
    # 底层分别尝试停机和断使能，然后读取状态；注意底层可能吞掉单项异常。
    def safe_stop_disable(self):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('safe_stop_disable')
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            servo.safe_stop_disable()
            return servo.read_status()


    # 工程说明：读取伺服转速；dry_run 模式不访问硬件并返回模拟信息。
    # 真实读取单位为 rpm；模拟返回 value=None，不能当作实际0转速。
    def read_speed(self):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('read_speed', value=None)
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            return servo.read_speed_rpm()


    # 工程说明：读取伺服位置脉冲；dry_run 模式不访问硬件。
    # 真实读取驱动器位置指令单位；标定端点与该反馈必须采用一致的单位。
    def read_position(self):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('read_position', value=None)
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            return servo.read_position_pulse()


    # 工程说明：读取驱动器故障码；dry_run 模式不访问硬件。
    # 真实读取驱动器故障寄存器；模拟返回 None 而非无故障的实测证明。
    def read_fault(self):
        # 模拟分支不访问硬件；角度运动仅在标定完整时计算目标位置，final_position/fault 保持未知。
        if self.dry_run:
            return self._dry_run_result('read_fault', value=None)
        self._require_real_control()
        with DS2Servo(self._driver_config()) as servo:
            return servo.read_fault_code()



# 05  按设备名构造控制器
# 从 servos 查找启用点位，并从 rs485_buses 获取对应总线。
# 工程说明：根据设备名查找已启用 DS2 点位及其总线，构造 DS2Controller 实例。
# 逻辑设备名解析为 DS2 配置，拒绝不存在/禁用设备与不存在总线，再构造业务控制器。
def build_ds2_controller(device_name, servos, rs485_buses, runtime, logger):
    if device_name not in servos:
        raise KeyError(f'配置中找不到 DS2: {device_name}')
    device = servos[device_name]
    if not device.get('enabled', True):
        raise ValueError(f'DS2 已禁用: {device_name}')
    bus_name = device['bus']
    if bus_name not in rs485_buses:
        raise KeyError(f'配置中找不到 DS2 总线: {bus_name}')
    return DS2Controller(
        device_name=device_name,
        device=device,
        bus=rs485_buses[bus_name],
        dry_run=runtime.get('dry_run', True),
        allow_real_control=runtime.get('allow_real_control', False),
        logger=logger,
    )
