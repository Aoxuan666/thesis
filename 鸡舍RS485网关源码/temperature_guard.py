"""Local temperature state machine and shared fan command arbitration."""

# ============================================================================
# 工程模块说明
# 模块定位：本地高温保护状态机与风机命令仲裁层。；根据传感器新一轮温度数据判断高温触发和释放，并通过独立线程应用风机保护目标。；该模块与云端风机命令共享风机锁，保护期间接管风机；保护解除后，保护前的旧云端风机命令会被识别为过期上下文。
# ============================================================================

# 模块导读：本地高温风机保护：传感器轮询器经 main.py 将每轮遥测交给 process_telemetry；独立线程 _run 执行风机计划；云端风机命令可通过本类的仲裁接口。
# 状态机的核心是未接管 → 高温接管 → 连续正常确认 → 0% 目标成功 → 解除接管。阈值全部来自配置，不在此处推测具体数值。
# math 是标准库，用于检查浮点数是否有限。
import math
# threading 提供线程、条件变量和锁；math.isfinite 用于排除 NaN 和正负无穷。
import threading

# 实际风机执行由 actuators.execute_fan_plan 提供，具体 PWM/继电器写入顺序需查看该模块。
from actuators import execute_fan_plan



# 01  高温保护对象与共享状态
# 由 main.py 创建；温度判断和后台输出通过 Condition 协调，风机写入由独立锁仲裁。
# 工程说明：本地高温风机保护控制器；通过状态机和工作线程执行保护风机计划，并仲裁云端风机命令。
class TemperatureFanGuard:

    # 工程说明：读取超温保护配置和启用传感器集合，初始化 Condition、风机互斥锁、状态版本号及释放确认计数。
    # 构造函数接收完整 settings、日志对象和可替换的风机执行函数；注入替身可以测试状态机而不接真实硬件。
    def __init__(self, settings, logger, fan_executor=execute_fan_plan):
        # 保留配置引用与执行函数，供后台线程和云端调用共用。
        self._settings = settings
        self._logger = logger
        self._fan_executor = fan_executor
        # 读取 temperature_guard 子配置；包含启用开关、单点临界温度、双点高温、释放阈值、连续确认次数及保护风速等。
        self._config = settings['config']['temperature_guard']
        # 集合推导式：只把 enabled 为真（缺省 True）的传感器名纳入预期测点集合；释放时要求它们全部有效。
        self._expected_sensors = {
            name for name, point in settings['sensors'].items()
            if point.get('enabled', True)
        }
        # Condition 保护共享状态并允许工作线程等待/被唤醒；它与风机硬件计划锁用途不同。
        self._condition = threading.Condition()
        # RLock 串行化本类的本地和云端风机执行；不能保证其他进程或绕过本类的控制也遵守该锁。
        self._fan_lock = threading.RLock()
        # _thread 保存工作线程对象；_stopping 表示请求退出，_pending 表示有保护计划需要执行。
        self._thread = None
        self._stopping = False
        self._pending = False
        # _active 表示本地逻辑接管，不等同于硬件已经应用保护目标；_reason 保存触发原因。
        self._active = False
        self._reason = None
        # epoch 表示命令所属的保护周期，触发/释放时递增，用于识别旧云端命令。
        self._epoch = 0
        # revision 表示保护计划的版本，触发或释放意向变化时递增，用于发现执行期间状态变化。
        self._revision = 0
        # _release_count 记录连续正常采样轮数；_release_pending 代表已满足释放条件但尚未完成释放；
        # _applied 表示当前版本计划已成功执行。
        self._release_count = 0
        self._release_pending = False
        self._applied = False


    # 02  保护状态及云端命令上下文
    # epoch 区分保护周期，active 表示是否接管；调度器在入队时保存快照。
    # 工程说明：线程安全地读取高温保护是否处于接管状态。
    # @property 允许调用者使用 guard.active 而不必加括号；只读查询在条件锁内执行。
    @property
    def active(self):
        with self._condition:
            return self._active


    # 工程说明：返回当前保护 epoch 与 active 状态快照，供云端命令入队时记录上下文。
    # 返回 (epoch, active) 二元组的快照；上层若在入队时保存，可在执行时识别保护前或保护期间的旧指令。
    def cloud_context(self):
        with self._condition:
            return self._epoch, self._active


    # 03  线程启动、停止与任务通知
    # 本地保护线程等待状态变化，不直接占用 MQTT 网络循环。
    # 工程说明：仅在 temperature_guard.enabled 为 true 时启动高温保护工作线程并输出关键阈值。
    # 仅当配置启用才启动；本函数没有重复 start 检查，通常由 main.py 调用一次。
    def start(self):
        if not self._config['enabled']:
            return
        # target 是线程入口函数而非执行结果；daemon=True 表示不会阻止 Python 进程退出，并不代表线程具有实时调度优先级。
        self._thread = threading.Thread(
            target=self._run, name='temperature-fan-guard', daemon=True
        )
        self._thread.start()
        # 启动日志打印实际配置阈值，便于验证当前保护策略；日志不代表已触发高温保护。
        self._logger.info(
            'TEMP_GUARD_STARTED any_sensor_c=%s two_sensors_c=%s '
            'release_c=%s release_samples=%s',
            self._config['critical_any_sensor_c'],
            self._config['high_two_sensors_c'],
            self._config['normal_release_c'],
            self._config['release_confirm_samples'],
        )


    # 工程说明：设置停止标志并唤醒工作线程，等待线程退出。
    # 停止接口默认等待最多 10 秒；设置停止标志并通知等待线程退出，join 不会强制终止尚在运行的线程。
    def stop(self, timeout=10):
        with self._condition:
            self._stopping = True
            self._condition.notify_all()
        if self._thread:
            self._thread.join(timeout)


    # 工程说明：将保护输出标记为待执行并唤醒工作线程。
    # 本内部函数由持有 _condition 的调用方使用；notify_all 唤醒等待者，_pending 合并待执行请求而不是逐条保存队列。
    def _schedule(self):
        self._pending = True
        self._condition.notify_all()


    # 04  高温触发与释放条件
    # 基线配置为任一有效测点达到 65 ℃，或至少两个达到 50 ℃；全部预期测点连续两轮不高于 35 ℃才安排释放。实际阈值以运行配置为准。
    # 工程说明：筛选本轮有效传感器温度；任一测点达到 critical 阈值或至少两个测点达到 high 阈值时触发保护，所有预期测点满足释放条件并连续确认后进入释放流程。
    # 输入端：payload 是本轮环境遥测字典，通常包含 sensors 列表；本方法做判断，不直接写风机。
    # 未启用保护时直接返回；没有按 timestamp 检验是否真正是新一轮，依赖调用者每轮传入一次。
    def process_telemetry(self, payload):
        """Consume one fresh round; the dedicated worker performs fan writes."""
        if not self._config['enabled']:
            return
        # 收集有效温度到字典，以设备名为键，摄氏温度为值；同一设备重复出现会被后续记录覆盖。
        temperatures = {}
        for item in payload.get('sensors', []):
            name = item.get('device')
            value = item.get('temperatureC')
            # 同时要求测点在预期集合、online 为真、温度为数字且非 bool、数值有限；缺失或离线测点不会参与本轮阈值判断。
            if (
                name in self._expected_sensors and item.get('online')
                and not isinstance(value, bool)
                and isinstance(value, (int, float)) and math.isfinite(value)
            ):
                temperatures[name] = float(value)

        # any() 只要一个有效测点达到或超过 critical 阈值就返回 True；空集合结果为 False。
        critical = any(
            value >= self._config['critical_any_sensor_c']
            for value in temperatures.values()
        )
        # Python 布尔值可参与求和，True 算 1；统计达到 high 阈值的不同有效测点数。
        high_count = sum(
            value >= self._config['high_two_sensors_c']
            for value in temperatures.values()
        )
        # 进入条件锁，下面的触发、计数及计划版本修改属于共享状态操作。
        with self._condition:
            # 未接管：未达到单点临界且高温测点不足两个时保持原状，否则进入保护。
            if not self._active:
                if not critical and high_count < 2:
                    return
                # 先设置接管标记，使随后经过仲裁的云端命令被拦截；注意这一步尚未写硬件。
                self._active = True
                # 递增 epoch 与 revision，分别废弃旧命令上下文和旧执行版本。
                self._epoch += 1
                self._revision += 1
                # 两个条件同时满足时优先记录 ANY_SENSOR_CRITICAL，否则记录 TWO_SENSORS_HIGH。
                self._reason = (
                    'ANY_SENSOR_CRITICAL' if critical else 'TWO_SENSORS_HIGH'
                )
                # 清空历史释放计数和意向，标记当前目标尚未应用。
                self._release_count = 0
                self._release_pending = False
                self._applied = False
                # 告警日志记录触发原因与有效温度字典，供诊断具体测点。
                self._logger.warning(
                    'TEMP_GUARD_TRIGGER reason=%s temperatures=%s',
                    self._reason, temperatures,
                )
                # 通知后台工作线程执行保护目标并结束本次处理，不在触发这一轮继续计算释放条件。
                self._schedule()
                return

            # 接管期间：释放必须满足三项：预期集合非空、有效测点名称与预期集合完全相同、所有有效温度不高于释放阈值。缺失任何预期测点都会阻止本轮正常确认。
            normal = (
                bool(self._expected_sensors)
                and set(temperatures) == self._expected_sensors
                and all(
                    value <= self._config['normal_release_c']
                    for value in temperatures.values()
                )
            )
            # 正常轮计数加一；任何不正常轮立即归零，因此要求连续正常，而非累计正常次数。
            self._release_count = self._release_count + 1 if normal else 0
            # 达到 release_confirm_samples 才产生释放意向；这是采样轮数，不是固定秒数。
            release = self._release_count >= self._config['release_confirm_samples']
            # 释放意向改变（包括从 True 退回 False）时更新版本并标记需要重新应用目标。
            if release != self._release_pending:
                self._release_pending = release
                self._revision += 1
                self._applied = False
            # 当前计划未成功应用则调度工作线程；失败后的再次尝试可由后续遥测触发。
            if not self._applied:
                self._schedule()


    # 05  生成保护风机目标与后台执行
    # 保护目标为配置的速度；释放时先成功执行 0% 目标，随后撤销接管。
    # 工程说明：为 fan_group_01 至 fan_group_03 生成同一目标速度的批量风机命令，速度为 0 时同时关闭电源目标。
    # 计划生成：speed 是目标百分比，返回三个风机组的命令字典；不在此处验证速度范围。
    def _commands(self, speed):
        return [
            {
                # f-string 的 :02d 将整数补足两位，如 1 → 01；range(1,4) 生成 1、2、3。
                'device': f'fan_group_{index:02d}',
                'action': 'set_speed',
                # speed_pct 是目标速度；power_enabled 在 speed>0 时为 True，0 时请求关闭电源；具体动作由执行器实现。
                'params': {'speed_pct': speed, 'power_enabled': speed > 0},
            }
            for index in range(1, 4)
        ]


    # 工程说明：在风机锁内异步应用保护风机计划；按 revision 防止过期执行结果覆盖新状态，释放时先成功下发 0% 再解除 active。
    # 后台执行：在独立线程持续运行，等待保护任务或退出请求；串口/PWM 执行不在遥测回调内同步等待。
    def _run(self):
        while True:
            with self._condition:
                # wait_for 反复判断 lambda 条件，等待时释放条件锁，唤醒后重新获取；避免无任务时忙循环。
                self._condition.wait_for(lambda: self._pending or self._stopping)
                # 停止优先于待执行任务；此处退出不额外发出关断命令。
                if self._stopping:
                    return
                # 取走当前待执行标记；后续新请求仍可重新将其置 True。
                self._pending = False
            # Cloud and local fan plans share a lock, separate from DS2.
            # 本地保护与云端风机计划共用 _fan_lock；固定的锁获取顺序在本类为风机锁之后再取条件锁。
            with self._fan_lock:
                with self._condition:
                    # 获得风机锁后再检查接管/停止状态，防止等待锁时状态已经变化。
                    if not self._active or self._stopping:
                        continue
                    # 保存当前计划版本及释放意向快照；后续慢速执行期间不长时间持有条件锁。
                    revision = self._revision
                    release = self._release_pending
                # 释放意向为真时目标 0%，否则使用配置 fan_speed_pct；实际执行仍受下层运行配置约束。
                speed = 0 if release else self._config['fan_speed_pct']
                commands = self._commands(speed)
                try:
                    # 调用执行器，传入命令列表、设备点位、runtime、logger 和 RS485 总线；本类不直接拼 Modbus 帧。
                    outcomes = self._fan_executor(
                        commands, self._settings['actuators'],
                        self._settings['config']['runtime'], self._logger,
                        self._settings['config']['rs485_buses'],
                    )
                    # 要求每个命令对应的 result 都为 success；缺少某组结果也视为失败。成功表示执行器报告成功，不等于有独立物理反馈。
                    success = all(
                        outcomes.get(item['device'], {}).get('result') == 'success'
                        for item in commands
                    )
                    # 记录请求的目标、总结果及各组返回值，便于区分保护触发与实际计划应用结果。
                    self._logger.warning(
                        'TEMP_GUARD_FAN_APPLY target_pct=%s success=%s outcomes=%s',
                        speed, success, outcomes,
                    )
                # 执行器抛异常时记录堆栈并置失败，不在这里终止整个保护线程。
                except Exception:
                    success = False
                    self._logger.exception('TEMP_GUARD_FAN_APPLY_FAILED target_pct=%s', speed)
                # 重新获取条件锁，将执行结果与当前状态版本对照。
                with self._condition:
                    # 如果执行期间 revision 改变，旧结果不用于更新状态，重新调度最新计划；已发出的旧硬件动作不会因此被撤销。
                    if revision != self._revision:
                        self._schedule()
                        continue
                    # 版本一致时记录本次是否成功；失败保持未应用，等待后续遥测等再次调度。
                    self._applied = success
                    # 只有释放计划且执行器返回成功才真正解除 active；即使温度已正常，0% 计划失败也不解除接管。
                    if release and success:
                        self._active = False
                        # 释放时再次递增 epoch，使保护前及保护期间记录的上下文失效；清除释放计数、原因及意向。
                        self._epoch += 1
                        self._release_pending = False
                        self._release_count = 0
                        self._reason = None
                        # 释放日志明确提示需要云端重新下发风机目标，原代码不会自动恢复保护前速度。
                        self._logger.warning(
                            'TEMP_GUARD_RELEASED fan_target_pct=0 cloud_requires_new_command=True'
                        )


    # 06  本地优先级与云端命令仲裁
    # 保护期间阻止相关云端风机命令；释放后旧上下文也不能直接恢复此前目标。
    # 工程说明：判断本地高温保护是否正在接管，或云端命令是否基于保护前的旧 epoch 上下文。
    # 云端仲裁：返回 (错误码, 有效目标)；两者为 None 表示本函数允许继续。
    def _block_reason(self, context):
        with self._condition:
            # 接管期间优先返回本地安全覆盖错误及配置保护速度；该速度是逻辑目标，不是实测值。
            if self._active:
                return 'OVERRIDDEN_BY_LOCAL_SAFETY', self._config['fan_speed_pct']
            # 已解除保护时，若上下文 epoch 不一致或入队时 active 为真，则拒绝旧指令；context=None 时不进行旧版本判断。
            if context is not None and (context[0] != self._epoch or context[1]):
                return 'STALE_FAN_COMMAND', 0
            return None, None


    # 工程说明：构造云端风机命令被本地高温保护接管或旧上下文拦截时的失败结果。
    # 构造供上层使用的失败结果；requested 为云端请求目标，effective 为仲裁所返回的目标，override_source 标记本地高温保护。
    def _blocked_result(self, requested, code, effective):
        return {
            'result': 'failed', 'error_code': code,
            'message': '本地超温接管或保护前旧指令：请在保护解除后重新下发风机目标',
            'extra': {'data': {
                'requested_target': requested,
                'effective_target': effective,
                'override_source': 'LOCAL_HIGH_TEMPERATURE',
            }},
        }


    # 工程说明：在风机互斥锁内检查保护状态和命令上下文；允许时执行整组风机计划，否则为每条命令返回拦截结果。
    # 批量风机命令入口；context 通常由上层在命令入队时保存；不直接解析 MQTT 文本。
    def execute_cloud_fan_plan(self, commands, context=None):
        # 锁覆盖仲裁及后续执行，防止本类本地与云端计划同时写风机；已开始的云端计划不被此锁抢占。
        with self._fan_lock:
            code, effective = self._block_reason(context)
            # 有拦截原因时为各设备分别构造失败结果，不调用风机执行器。
            if code:
                return {
                    command['device']: self._blocked_result(
                        command['params']['speed_pct'], code, effective
                    )
                    for command in commands
                }
            # 没有拦截原因则把原命令列表交给下层执行，并返回下层结果；本方法不再检查速度范围。
            return self._fan_executor(
                commands, self._settings['actuators'],
                self._settings['config']['runtime'], self._logger,
                self._settings['config']['rs485_buses'],
            )


    # 工程说明：对 legacy 单条风机/风机电源命令执行同样的保护仲裁，通过后才调用传入的 operation。
    # legacy 单条命令仲裁入口；operation 是无参数可调用对象（通常由上层封装具体动作）。
    def execute_cloud_call(self, command, operation, context=None):
        """Apply ownership checks to legacy fan and fan power commands."""
        # 与批量入口共享风机锁和拦截逻辑；被拒绝时优先提取 params.speed_pct，否则使用 value 作为请求目标。
        with self._fan_lock:
            code, effective = self._block_reason(context)
            if code:
                return self._blocked_result(
                    command.get('params', {}).get('speed_pct', command.get('value')),
                    code, effective,
                )
            # 仅在通过仲裁时执行 operation() 并返回其结果；函数本身不负责消息发布。
            return operation()
