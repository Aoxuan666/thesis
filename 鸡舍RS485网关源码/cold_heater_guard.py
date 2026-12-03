"""Local cold-temperature heater guard.

Only owns heater_01 (Y1). It is independent from TemperatureFanGuard.
"""

# ============================================================================
# 工程模块说明
# 模块定位：本地低温保护状态机，独立管理 heater_01（配置映射为 Y1）。；模块通过遥测温度判断触发、释放、传感器失联和最长通电时间，并在独立工作线程中执行加热器开关。；注意：代码中的
# heater_01 是逻辑设备名；实际负载由 device_map.yaml 的 physical_device 配置决定。
# ============================================================================

# math.isfinite 排除 NaN/无穷值；threading 用于状态同步与后台执行；time.monotonic 用于计算持续时间，不受系统时钟校准直接影响。
import math
import threading
import time

from actuators import execute



# 01  低温保护对象与内部状态
# 逻辑设备 heater_01 由本类接管；_active 表示保护启动，_latched 表示异常后禁止重新开启。
# 工程说明：低温保护控制器。状态字段由 Condition 保护，实际 Y1 开关操作由独立工作线程执行；云端 heater_01 命令通过同一把 heater_lock 仲裁。
class ColdHeaterGuard:

    # 工程说明：保存配置、日志、执行器和单调时钟；建立启用传感器集合、线程同步对象及低温保护状态变量。
    # settings 来自主程序配置加载；executor、clock 可注入测试替代函数，默认通过 actuators.execute 及单调时钟执行。
    def __init__(self, settings, logger, executor=None, clock=time.monotonic):
        self._settings = settings
        self._logger = logger
        self._executor = executor
        self._clock = clock
        self._config = settings['config']['cold_guard']
        # 只有配置中启用的传感器可参与低温判定，遥测中的其他设备会被过滤。
        self._expected_sensors = {
            name for name, point in settings['sensors'].items()
            if point.get('enabled', True)
        }
        # Condition 用于保护状态字段并通知后台线程；heater_lock 串行化本地与经仲裁入口进入的云端加热命令。
        self._condition = threading.Condition()
        self._heater_lock = threading.RLock()
        self._thread = None
        self._stopping = False
        self._pending = False
        # active 表示本地低温接管；latched 表示失联或超时后的锁存禁止重新开启，二者不是继电器触点的实测值。
        self._active = False
        self._latched = False
        self._reason = None
        # applied 是最近目标是否被执行层报告成功；revision 是状态版本，用来识别执行过程中发生的状态变化。
        self._applied = True
        self._revision = 0
        # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，on_since 记录本地触发时刻而非物理通电反馈。
        self._trigger_count = 0
        self._release_count = 0
        self._no_sensor_since = None
        self._on_since = None


    # 02  状态查询及工作线程管理
    # 线程等待保护状态变化；退出时还会尝试关闭逻辑加热器。
    # 工程说明：线程安全地读取当前低温保护是否处于 active 状态。
    @property
    def active(self):
        with self._condition:
            return self._active


    # 工程说明：仅在 cold_guard.enabled 为 true 时启动低温保护工作线程，并记录触发、释放、确认次数和时间限制参数。
    # main.py 调用本方法；配置关闭则不启动线程，后台工作线程只在 pending 时执行目标。
    def start(self):
        if not self._config['enabled']:
            return
        self._thread = threading.Thread(
            target=self._run, name='cold-heater-guard', daemon=True
        )
        self._thread.start()
        self._logger.info(
            'COLD_GUARD_STARTED trigger_c=%s release_c=%s '
            'trigger_samples=%s release_samples=%s max_on_s=%s sensor_loss_grace_s=%s',
            self._config['trigger_c'],
            self._config['release_c'],
            self._config['trigger_confirm_samples'],
            self._config['release_confirm_samples'],
            self._config['max_on_seconds'],
            self._config['sensor_loss_grace_s'],
        )


    # 工程说明：通知工作线程退出并等待；配置启用时还会调用 _execute(False)，主动请求 heater_01 关闭。
    # 请求线程停止并等待，随后尝试关闭 Y1。join(timeout) 不保证线程已经退出；这里未验证物理触点。
    def stop(self, timeout=10):
        with self._condition:
            self._stopping = True
            self._condition.notify_all()
        if self._thread:
            self._thread.join(timeout)
        if self._config['enabled']:
            try:
                outcome = self._execute(False)
                self._logger.warning('COLD_GUARD_STOP_HEATER_OFF outcome=%s', outcome)
            except Exception:
                self._logger.exception('COLD_GUARD_STOP_HEATER_OFF_FAILED')


    # 工程说明：将一次待执行的加热器状态变更标记为 pending，并唤醒工作线程。
    # pending 是布尔标志，不是保存每条历史动作的队列；此方法预期在持有 Condition 时调用。
    def _schedule(self):
        self._pending = True
        self._condition.notify_all()


    # 03  有效测点筛选与保护判断
    # 基线阈值为任一有效测点不高于 13 ℃连续两轮触发，有效测点均不低于 15 ℃连续三轮释放；具体值由配置决定。
    # 工程说明：从遥测中筛选已配置、启用、在线且温度为有限数值的传感器，生成设备名到温度值的映射。
    # payload 为 Y1900BPoller 生成的遥测字典；只选在线、已启用且有限的数值温度，不使用 aggregate 平均值。
    def _temperatures(self, payload):
        temperatures = {}
        for item in payload.get('sensors', []):
            name = item.get('device')
            value = item.get('temperatureC')
            if (
                name in self._expected_sensors and item.get('online')
                and not isinstance(value, bool)
                and isinstance(value, (int, float)) and math.isfinite(value)
            ):
                temperatures[name] = float(value)
        return temperatures


    # 工程说明：处理一轮温度数据并更新状态机：判断低温连续触发、温度释放确认、传感器失联宽限和最长通电时间；这里只更新状态并调度，不在 MQTT/采集回调中直接写继电器。
    # 每轮采集经 main.on_telemetry 调用；这里判定状态，不直接发串口写请求。当前配置阈值 13/15℃、触发2轮、释放3轮、最长300秒、失联宽限5秒。
    def process_telemetry(self, payload):
        if not self._config['enabled']:
            return
        temperatures = self._temperatures(payload)
        now = self._clock()
        with self._condition:
            # 上一目标未被报告成功时重新安排工作；依赖后续采集触发，不是独立定时重试。
            if not self._applied:
                self._schedule()

            # 已接管时优先处理无有效测点、最长通电时限和正常升温释放；正常状态才评估新的低温触发。
            if self._active:
                # 只有所有有效测点都消失才进入本段；首次缺失记录时间，之后的遥测轮次判断宽限是否到期。
                if not temperatures:
                    if self._no_sensor_since is None:
                        self._no_sensor_since = now
                    elif now - self._no_sensor_since >= self._config['sensor_loss_grace_s']:
                        # active 表示本地低温接管；latched 表示失联或超时后的锁存禁止重新开启，二者不是继电器触点的实测值。
                        self._active = False
                        self._latched = True
                        # 失联达到宽限后解除 active 并锁存，安排 OFF；本段提前返回，因此无数据时不同时计算 max_on。
                        self._reason = 'SENSOR_LOST'
                        self._on_since = None
                        # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，
                        # on_since 记录本地触发时刻而非物理通电反馈。
                        self._trigger_count = 0
                        self._release_count = 0
                        self._applied = False
                        self._revision += 1
                        self._logger.warning(
                            'COLD_GUARD_SENSOR_LOST grace_s=%s temperatures=%s',
                            self._config['sensor_loss_grace_s'], temperatures,
                        )
                        self._schedule()
                    return

                self._no_sensor_since = None
                # 最大持续时间只在 active 且有有效温度的遥测处理中检查，并非硬件独立计时器或精确断电时限。
                if self._on_since is not None and now - self._on_since >= self._config['max_on_seconds']:
                    # active 表示本地低温接管；latched 表示失联或超时后的锁存禁止重新开启，二者不是继电器触点的实测值。
                    self._active = False
                    self._latched = True
                    # 达到最长保护时间后锁存 OFF，避免温度仍低时马上再次启动。
                    self._reason = 'MAX_ON'
                    self._on_since = None
                    # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，on_since 记录本地触发时刻而非物理通电反馈。
                    self._trigger_count = 0
                    self._release_count = 0
                    self._applied = False
                    self._revision += 1
                    self._logger.warning(
                        'COLD_GUARD_MAX_ON max_on_s=%s temperatures=%s',
                        self._config['max_on_seconds'], temperatures,
                    )
                    self._schedule()
                    return

                # 所有当前有效测点达到释放阈值才累计释放轮次；不要求全部预期测点在线，这与高温保护释放条件不同。
                if all(value >= self._config['release_c'] for value in temperatures.values()):
                    self._release_count += 1
                    if self._release_count >= self._config['release_confirm_samples']:
                        # active 表示本地低温接管；latched 表示失联或超时后的锁存禁止重新开启，二者不是继电器触点的实测值。
                        self._active = False
                        self._latched = False
                        self._reason = None
                        self._on_since = None
                        # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，
                        # on_since 记录本地触发时刻而非物理通电反馈。
                        self._trigger_count = 0
                        self._release_count = 0
                        self._applied = False
                        self._revision += 1
                        self._logger.warning(
                            'COLD_GUARD_RELEASED temperatures=%s', temperatures
                        )
                        self._schedule()
                    return
                self._release_count = 0
                return

            # 锁存期禁止低温重新触发；有效温度连续满足释放条件后仅清除锁存，再等后续轮次判断。
            if self._latched:
                if temperatures and all(
                    value >= self._config['release_c'] for value in temperatures.values()
                ):
                    self._release_count += 1
                    if self._release_count >= self._config['release_confirm_samples']:
                        self._latched = False
                        self._reason = None
                        self._release_count = 0
                        # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，
                        # on_since 记录本地触发时刻而非物理通电反馈。
                        self._trigger_count = 0
                        self._logger.warning(
                            'COLD_GUARD_LATCH_CLEARED temperatures=%s', temperatures
                        )
                else:
                    self._release_count = 0
                return

            if temperatures and any(
                value <= self._config['trigger_c'] for value in temperatures.values()
            ):
                # 任一有效测点低于或等于触发阈值即累计一轮；不要求每轮是同一测点。
                self._trigger_count += 1
                if self._trigger_count >= self._config['trigger_confirm_samples']:
                    self._active = True
                    self._latched = False
                    self._reason = 'ANY_SENSOR_LOW'
                    # 记录软件状态切换时间，实际继电器动作稍后由工作线程执行。
                    self._on_since = now
                    # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，on_since 记录本地触发时刻而非物理通电反馈。
                    self._trigger_count = 0
                    self._release_count = 0
                    self._no_sensor_since = None
                    self._applied = False
                    self._revision += 1
                    self._logger.warning(
                        'COLD_GUARD_TRIGGER reason=ANY_SENSOR_LOW temperatures=%s',
                        temperatures,
                    )
                    self._schedule()
                return
            # 触发和释放计数按采样轮次累计；no_sensor_since 记录无有效温度的起点，on_since 记录本地触发时刻而非物理通电反馈。
            self._trigger_count = 0


    # 04  保护目标的异步执行
    # 使用 revision 防止旧结果覆盖新状态；执行失败后依赖后续遥测等调度机会重试。
    # 工程说明：等待 pending 事件，在 heater_lock 下读取当前目标并执行 ON/OFF；通过 revision 检查避免旧执行结果覆盖较新的状态变化。
    # Condition 等待不会占用 CPU 持续轮询；实际执行使用 heater_lock，同时避免长时间持有状态锁阻碍采集回调。
    def _run(self):
        while True:
            with self._condition:
                # wait_for 在条件不满足时等待通知，并自动重新判断；停止请求与 pending 都会唤醒。
                self._condition.wait_for(lambda: self._pending or self._stopping)
                if self._stopping:
                    return
                self._pending = False
            with self._heater_lock:
                with self._condition:
                    if self._stopping:
                        return
                    # 根据最新状态决定目标，active 且未锁存才 ON；其他状态请求 OFF。
                    desired_on = self._active and not self._latched
                    revision = self._revision
                try:
                    outcome = self._execute(desired_on)
                    success = outcome.get('result') == 'success'
                    self._logger.warning(
                        'COLD_GUARD_HEATER_APPLY target=%s success=%s outcome=%s',
                        'ON' if desired_on else 'OFF', success, outcome,
                    )
                except Exception:
                    success = False
                    self._logger.exception(
                        'COLD_GUARD_HEATER_APPLY_FAILED target=%s',
                        'ON' if desired_on else 'OFF',
                    )
                with self._condition:
                    # 如果写入期间状态已更新，不把旧结果覆盖新状态；重新调度最新目标，不能撤销刚才已发送的物理动作。
                    if revision != self._revision:
                        self._schedule()
                        continue
                    self._applied = success


    # 05  加热器命令封装
    # 通过 actuators.execute 进入统一执行链；逻辑加热器对应实际 Y1 负载，接线需另核对。
    # 工程说明：构造 heater_01 的 on/off 内部命令；若注入了 executor 则调用注入函数，否则进入统一 actuators.execute 执行链。
    # 固定内部设备名 heater_01，映射至 Y1；物理负载依现场接线，上传基线 device_map 的 physical_device 为 big_pump_01。
    def _execute(self, on):
        command = {
            'device': 'heater_01',
            'action': 'on' if on else 'off',
            'value': 1 if on else 0,
            'params': {},
        }
        # 注入 executor 时交给替代执行函数，便于不接硬件测试；正常路径经过统一设备执行层。
        if self._executor is not None:
            return self._executor(command)
        return execute(
            command,
            self._settings['actuators'],
            self._settings['config']['runtime'],
            self._settings['config'].get('safety', {}),
            self._logger,
            servos=self._settings['servos'],
            rs485_buses=self._settings['config']['rs485_buses'],
        )


    # 06  云端请求的结果与优先级
    # 本地 active 时保持 ON，异常锁存时保持 OFF；不把逻辑目标等同于实际触点反馈。
    # 工程说明：构造云端请求被本地低温保护状态拒绝时的失败结果，并附带请求目标、有效目标和覆盖来源。
    # failed 表示云端目标被本地保护覆盖，extra.data 便于云端识别请求值、有效目标和覆盖来源。
    def _blocked_result(self, requested, effective, code='OVERRIDDEN_BY_LOCAL_COLD'):
        return {
            'result': 'failed',
            'error_code': code,
            'message': 'LOCAL_COLD_GUARD is controlling heater_01; retry after release',
            'extra': {'data': {
                'requested_target': requested,
                'effective_target': effective,
                'override_source': 'LOCAL_COLD_GUARD',
            }},
        }


    # 工程说明：构造云端请求与本地低温保护当前目标一致时的成功结果，表示本地保护已维持该目标。
    # 这里的 success 只表示云端请求与当前本地目标一致，没有检查 _applied 或读取继电器实际状态。
    def _success_override(self, requested, effective):
        return {
            'result': 'success',
            'error_code': None,
            'message': 'LOCAL_COLD_GUARD already controls heater_01',
            'extra': {'data': {
                'requested_target': requested,
                'effective_target': effective,
                'override_source': 'LOCAL_COLD_GUARD',
            }},
        }


    # 工程说明：在 heater_lock 下仲裁云端 heater_01 命令：保护 active 时维持 ON 并拒绝 OFF；保护锁存时拒绝重新 ON 并允许
    # OFF；无保护接管时执行云端操作。
    # 云端经本入口仲裁：active 时保留 ON，latched 时保留 OFF，无接管时放行；operation 是延迟执行的回调。
    def execute_cloud_heater(self, command, operation=None):
        action = str(command.get('action', '')).lower()
        with self._heater_lock:
            with self._condition:
                active = self._active
                latched = self._latched
            if active:
                if action == 'on':
                    return self._success_override('ON', 'ON')
                return self._blocked_result('OFF', 'ON')
            if latched:
                if action == 'on':
                    return self._blocked_result('ON', 'OFF')
                return self._success_override('OFF', 'OFF')
            # legacy 调度传入 operation，V2 通常不传，后者由 _execute 构造标准开关命令。
            if operation is not None:
                outcome = operation()
            else:
                outcome = self._execute(action == 'on')
            with self._condition:
                self._applied = outcome.get('result') == 'success'
            return outcome
