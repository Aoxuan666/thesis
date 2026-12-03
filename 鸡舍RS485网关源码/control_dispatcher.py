"""Single-queue coordinator for ordered control command execution."""

# ============================================================================
# 工程模块说明
# 模块定位：控制任务单队列与顺序调度层。；MQTT 回调将 V2 或 legacy 命令提交到队列，由独立工作线程执行，避免在 MQTT 回调线程中直接执行较长硬件操作。；V2
# 快照内部再按执行器分支和 DS2 分支并行处理；本调度器负责任务级排队、异常转换和状态回传。
# ============================================================================

# Queue 负责跨线程安全传递任务，threading 管理工作线程和停止事件，monotonic 计算执行耗时。
import queue
import threading
import time
from dataclasses import dataclass

from actuators import execute
from control_commands_v2 import PROTOCOL, execute_v2_snapshot
from mqtt_client import publish_status
from protocol import ProtocolError, build_status



# 01  控制任务的数据结构
# 记录协议类型、消息 ID、客户端、原始数据及入队时的风机保护上下文。
# 工程说明：控制队列中的任务数据结构，保存协议类型、MQTT 客户端、消息 ID、原始载荷或 legacy 命令，以及提交时捕获的风机保护上下文。
# 自动生成任务对象的初始化方法等，字段保留客户端引用、协议类型、消息ID及命令内容。
@dataclass
class _ControlTask:
    kind: str
    client: object
    message_id: str
    raw_payload: object = None
    command: dict = None
    # 保存入队时的高温保护 epoch/active 上下文，防止保护解除后积压的旧风机目标重新生效。
    fan_context: object = None



# 02  调度器对象与任务入队
# MQTT 回调提交任务，独立工作线程从单队列依次取出任务。
# 工程说明：控制任务队列管理器；负责排队、单工作线程执行、异常转状态消息及结果发布。
class ControlDispatcher:

    # 工程说明：初始化线程安全队列、停止哨兵、停止事件和工作线程引用。
    # settings 共享主程序配置与保护对象；Queue() 未指定 maxsize，默认不限制队列长度。
    def __init__(self, settings, logger):
        self._settings = settings
        self._logger = logger
        self._queue = queue.Queue()
        # 唯一对象作为停止标记，以 is 比较身份，不会与普通任务内容混淆。
        self._stop_sentinel = object()
        self._stopping = threading.Event()
        self._thread = None


    # 工程说明：启动唯一的 control-command-worker 线程；若线程已经运行则不重复创建。
    # main.py 创建调度器后启动唯一 daemon 工作线程；重复调用且线程存活时直接返回。
    def start(self):
        if self._thread and self._thread.is_alive():
            return
        self._thread = threading.Thread(
            target=self._run,
            name='control-command-worker',
            daemon=True,
        )
        self._thread.start()


    # 工程说明：将 V2 原始消息和 messageId 封装为任务并提交队列。
    # 只封装原始消息并入队，实际解析/硬件控制在工作线程，避免 MQTT 网络回调长时间阻塞。
    def submit_v2(self, client, raw_payload, message_id):
        self._submit(_ControlTask(
            kind='v2',
            client=client,
            message_id=message_id,
            raw_payload=raw_payload,
        ))


    # 工程说明：将 legacy 命令封装为任务；缺少 msg_id 时使用固定占位标识。
    # 旧协议已在 main 回调中解析为内部字典，这里保存字典而不是原始字节。
    def submit_legacy(self, client, command):
        self._submit(_ControlTask(
            kind='legacy',
            client=client,
            message_id=command.get('msg_id') or 'legacy-no-message-id',
            command=command,
        ))


    # 工程说明：检查调度器是否已启动，捕获提交时的温度保护上下文，再将任务放入队列。
    # 未启动或正在停止时拒绝任务；捕获保护状态后再 put，队列等待期间该状态可能改变。
    def _submit(self, task):
        if self._stopping.is_set() or not self._thread or not self._thread.is_alive():
            raise RuntimeError('ControlDispatcher尚未启动')
        guard = self._settings.get('temperature_guard')
        if guard is not None:
            task.fan_context = guard.cloud_context()
        # FIFO 排队，当前任务执行完后再取下一任务；并非实时优先级队列。
        self._queue.put(task)
        self._logger.info('CONTROL_QUEUED messageId=%s', task.message_id)


    # 03  调度线程停止与状态上报
    # 停止事件和哨兵用于通知线程；停止不承诺执行完全部排队任务。
    # 工程说明：设置停止标志、投递停止哨兵并等待工作线程退出；超时未退出时返回 False。
    # 设置事件并放入哨兵；工作线程完成当前任务后也检查停止标志，未保证清空所有积压任务。
    def stop(self, timeout=120):
        if not self._thread or not self._thread.is_alive():
            return True
        self._stopping.set()
        self._queue.put(self._stop_sentinel)
        # 等待最多指定秒数，若仍存活则记录失败，不强制杀线程或硬件动作。
        self._thread.join(timeout=timeout)
        if self._thread.is_alive():
            self._logger.warning('ControlDispatcher未能在%ss内停止', timeout)
            return False
        return True


    # 工程说明：通过 MQTT 状态主题发布执行结果，并记录发布异常。
    # 统一向 mqtt.status_topic 发布回执；捕获发布异常以保持调度线程运行，不等价于云端已确认收到。
    def _publish(self, client, status):
        try:
            publish_status(
                client,
                self._settings['config']['mqtt']['status_topic'],
                status,
                self._logger,
            )
        except Exception:
            self._logger.exception('控制结果MQTT发布失败')


    # 工程说明：构造 V2 命令在队列等待期间过期时的标准失败响应。
    # V2 封套错误响应保留 messageId 与错误码；虽名称为 expired，外层也将其他 ProtocolError 传入。
    def _expired_status(self, task, exc):
        return {
            'protocol': PROTOCOL,
            'messageId': task.message_id,
            'messageType': 'strategy_snapshot_result',
            'dryRun': self._settings['config']['runtime'].get('dry_run', True),
            'success': False,
            'errorCode': exc.error_code,
            'errorMessage': exc.message,
            'results': [],
        }


    # 04  V2 快照执行与等待期间过期检查
    # 任务真正开始执行时再次校验 expiresAt；已过期则不进入正常快照控制。
    # 工程说明：调用 V2 快照执行器；对 COMMAND_EXPIRED 转换为过期状态，其余协议异常交由外层统一处理。
    # 转交 V2 执行器；二次校验可发现排队等待时过期的命令。
    def _execute_v2(self, task):
        try:
            return execute_v2_snapshot(
                task.raw_payload, self._settings, self._logger,
                fan_context=task.fan_context,
            )
        # 协议错误按任务版本组织回执，避免单条无效消息结束工作线程。
        except ProtocolError as exc:
            if exc.error_code == 'COMMAND_EXPIRED':
                self._logger.warning(
                    'CONTROL_EXPIRED messageId=%s while_waiting=True',
                    task.message_id,
                )
                return self._expired_status(task, exc)
            raise


    # 05  旧协议执行与本地保护仲裁
    # 通过闭包延迟普通操作，先由对应保护对象判断是否允许执行。
    # 工程说明：执行 legacy 命令；针对 heater_01 和风机相关设备分别接入低温/高温保护仲裁，再封装 legacy 状态消息。
    # legacy 命令先按设备识别保护归属，再执行并生成旧协议状态。
    def _execute_legacy(self, task):
        config = self._settings['config']
        command = task.command

        # 工程说明：延迟执行 legacy 普通设备命令的闭包，使保护仲裁器可以在决定放行后再调用真实执行操作。
        # 闭包保存 command/config 引用，只有被调用时才执行设备操作，让保护仲裁可先决定是否放行。
        def operation():
            return execute(
                command, self._settings['actuators'], config['runtime'],
                config.get('safety', {}), self._logger,
                servos=self._settings['servos'], rs485_buses=config['rs485_buses'],
            )
        # 将 PWM 风机组名及其电源继电器名均纳入保护范围，防止直接下发电源开关绕过保护。
        fan_names = {
            name for name, point in self._settings['actuators'].items()
            if point.get('type') == 'pwm_fan_group'
        }
        fan_names.update(
            self._settings['actuators'][name]['power_device']
            for name in list(fan_names)
        )
        guard = self._settings.get('temperature_guard')
        cold_guard = self._settings.get('cold_guard')
        # 加热器走低温仲裁；风机走高温仲裁；其他设备调用普通执行闭包。
        if cold_guard is not None and command['device'] == 'heater_01':
            result = cold_guard.execute_cloud_heater(command, operation)
        elif guard is not None and command['device'] in fan_names:
            result = guard.execute_cloud_call(command, operation, task.fan_context)
        else:
            result = operation()
        # 将统一执行结果转换为 legacy 回执，包括模拟标志、错误与扩展驱动数据。
        return build_status(
            command,
            result['result'],
            error_code=result.get('error_code'),
            message=result.get('message'),
            dry_run=bool(config['runtime'].get('dry_run', True)),
            extra=result.get('extra'),
        )


    # 06  任务路由与工作线程主循环
    # 根据协议选择执行函数，汇总异常、发布结果并记录任务耗时。
    # 工程说明：根据 task.kind 选择 V2 快照路径或 legacy 单命令路径。
    # V2 和 legacy 的消息结构不同，但共享同一个任务队列。
    def _execute_task(self, task):
        if task.kind == 'v2':
            return self._execute_v2(task)
        return self._execute_legacy(task)


    # 工程说明：从队列取任务并串行执行；捕获协议/运行异常，发布状态，记录耗时，并在停止标志生效后退出。
    # 工作线程循环阻塞取任务，串行执行并发布状态；V2 内部两个分支的并行不破坏任务级顺序。
    def _run(self):
        while True:
            # 无任务时阻塞等待，不需要反复空转；哨兵也会唤醒 get。
            task = self._queue.get()
            try:
                if task is self._stop_sentinel:
                    return
                # 记录出队后执行开始时刻，elapsed_ms 不包含之前排队等待时间。
                started = time.monotonic()
                self._logger.info('CONTROL_START messageId=%s', task.message_id)
                try:
                    status = self._execute_task(task)
                # 协议错误按任务版本组织回执，避免单条无效消息结束工作线程。
                except ProtocolError as exc:
                    self._logger.warning(
                        '控制协议错误 messageId=%s code=%s message=%s',
                        task.message_id, exc.error_code, exc.message,
                    )
                    status = self._expired_status(task, exc) if task.kind == 'v2' else build_status(
                        task.command,
                        'nak',
                        error_code=exc.error_code,
                        message=exc.message,
                        dry_run=bool(self._settings['config']['runtime'].get('dry_run', True)),
                    )
                # 驱动或未知异常归为 INTERNAL_ERROR；这里不新增任何紧急停机操作。
                except Exception as exc:
                    self._logger.exception(
                        '控制任务异常 messageId=%s: %s', task.message_id, exc
                    )
                    if task.kind == 'v2':
                        status = {
                            'protocol': PROTOCOL,
                            'messageId': task.message_id,
                            'messageType': 'strategy_snapshot_result',
                            'dryRun': self._settings['config']['runtime'].get('dry_run', True),
                            'success': False,
                            'errorCode': 'INTERNAL_ERROR',
                            'errorMessage': str(exc),
                            'results': [],
                        }
                    else:
                        status = build_status(
                            task.command,
                            'nak',
                            error_code='INTERNAL_ERROR',
                            message=str(exc),
                            dry_run=bool(self._settings['config']['runtime'].get('dry_run', True)),
                        )
                # 回传后记录执行耗时，发布函数内部异常不会使任务重试。
                self._publish(task.client, status)
                elapsed_ms = round((time.monotonic() - started) * 1000, 1)
                self._logger.info(
                    'CONTROL_DONE messageId=%s elapsed_ms=%s',
                    task.message_id, elapsed_ms,
                )
            finally:
                # 每次 get 对应一次 task_done，即使异常或哨兵也执行；队列完成计数不代表实际硬件已到位。
                self._queue.task_done()
            if self._stopping.is_set():
                return
