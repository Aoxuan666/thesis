"""Process-lifetime 25 kHz PWM control for mapped fan groups."""

# ============================================================================
# 工程模块说明
# 模块定位：树莓派 GPIO 风机 PWM 输出控制器。；通过 lgpio 打开 gpiochip0，按设备映射申请 GPIO，并以 25 kHz 周期输出反相占空比。；本模块只生成 PWM
# 给定；风机电源继电器由 actuators.py 与 relay_controller.py 协同控制。
# ============================================================================

# 注册正常解释器退出时的资源清理函数；强制终止或未处理 SIGTERM 不一定执行 atexit。
import atexit


# 25kHz 是项目给定频率，周期 1,000,000/25,000=40 微秒；整数除法 // 得到整数微秒。
PWM_FREQUENCY_HZ = 25_000
PWM_PERIOD_US = 1_000_000 // PWM_FREQUENCY_HZ



# 01  进程级 GPIO 管理
# 按需打开 gpiochip0，重复使用已申请的 PWM 引脚；TACH 配置不在本模块读取。
# 工程说明：维护进程生命周期内的 lgpio 句柄和已申请 GPIO 集合，统一管理风机 PWM 输出。
# 负责 GPIO 波形，不负责电源继电器或 TACH 转速反馈；speed_pct 是目标百分比而非实测转速。
class FanPWMController:

    # 工程说明：初始化 GPIO 库句柄、gpiochip 句柄和已申请引脚集合；此时尚未打开 GPIO 芯片。
    # 初始仅保存空句柄和集合，构造对象不直接打开 GPIO 设备。
    def __init__(self):
        self._lgpio = None
        self._chip = None
        self._claimed = set()


    # 工程说明：首次需要 GPIO 时导入 lgpio 并打开 gpiochip0，后续复用同一句柄。
    # 第一次调用时导入 lgpio 并打开 gpiochip0，后续复用；实际芯片编号需要现场核对。
    def _ensure_open(self):
        if self._chip is None:
            import lgpio

            self._lgpio = lgpio
            self._chip = lgpio.gpiochip_open(0)


    # 工程说明：逐个申请配置中的 PWM GPIO 为输出，并先写入高电平初始状态；已申请引脚不重复 claim。
    # fan_points 是风机组点位集合，pwm_gpio 为 GPIO 编号；逐个申请输出并记录已申请集合。
    def initialize(self, fan_points):
        self._ensure_open()
        for point in fan_points:
            gpio = int(point['pwm_gpio'])
            if gpio not in self._claimed:
                # 初始输出高电平，与下文反相逻辑的0%目标对应；不表示风机电源继电器已断开。
                self._lgpio.gpio_claim_output(self._chip, gpio, 1)
                self._lgpio.gpio_write(self._chip, gpio, 1)
                self._claimed.add(gpio)


    # 02  反相 PWM 输出与百分比换算
    # 25 kHz 对应 40 μs 周期；目标速度百分比与 GPIO 高电平占空比反向变化。
    # 工程说明：检查 0~100% 速度输入，按反相占空比换算 25 kHz PWM；0/100% 使用静态电平，非端点使用 tx_pulse。
    # 先校验数值类型及范围，再初始化并设置波形；没有在此读取 tach_gpio 或闭环控制 rpm。
    def set_speed(self, point, speed_pct, fan_points):
        if isinstance(speed_pct, bool) or not isinstance(speed_pct, (int, float)):
            raise ValueError('speed_pct 必须是数字')
        if not 0 <= speed_pct <= 100:
            raise ValueError('speed_pct 必须在 0~100')

        self.initialize(fan_points)
        gpio = int(point['pwm_gpio'])

        # 反相换算：目标60%对应 GPIO 高电平占空比40%；以项目既有接口逻辑为准。
        gpio_duty = 100.0 - float(speed_pct)
        # 两个端点采用静态电平；若存在活动 PWM，先取消波形再写静态值。
        if gpio_duty in (0, 100):
            # lgpio 0.2.2 only treats tx_pulse(0, 0) as a cancel when a PWM
            # record is already active; otherwise it raises BAD_PWM_MICROS.
            # 只有发现活动 PWM 才发取消请求，避免原注释所述 lgpio 版本错误。
            if self._lgpio.tx_busy(self._chip, gpio, self._lgpio.TX_PWM) == 1:
                self._lgpio.tx_pulse(self._chip, gpio, 0, 0)
        # GPIO 恒低对应100%风机目标，恒高对应0%；实际转速仍受外部驱动、电源和风机特性影响。
        if gpio_duty == 0:
            self._lgpio.gpio_write(self._chip, gpio, 0)
        elif gpio_duty == 100:
            self._lgpio.gpio_write(self._chip, gpio, 1)
        else:
            # 40微秒周期按占空比换算整数高电平时长，低电平为剩余时间；存在微秒量化，不保证每个百分比都对应不同波形。
            on_us = round(PWM_PERIOD_US * gpio_duty / 100.0)
            self._lgpio.tx_pulse(
                self._chip, gpio, on_us, PWM_PERIOD_US - on_us
            )
        # 返回目标速度、GPIO占空比、引脚和频率，用于上层记录；不是转速传感器反馈。
        return {
            'speed_pct': float(speed_pct),
            'gpio_duty': gpio_duty,
            'pwm_gpio': gpio,
            'frequency_hz': PWM_FREQUENCY_HZ,
        }


    # 03  GPIO 资源释放
    # 释放已申请引脚并关闭句柄；不在此处写风机电源继电器。
    # 工程说明：释放已申请 GPIO 并关闭 gpiochip；在释放过程中忽略 lgpio 定义的设备错误。
    # 尝试释放 GPIO 并关闭芯片句柄；清理写低电平在本反相逻辑中不是0%目标，不能把它解释为可靠停机，电源状态需另查。
    def close(self):
        if self._chip is None:
            return
        for gpio in self._claimed:
            try:
                self._lgpio.gpio_write(self._chip, gpio, 0)
                self._lgpio.gpio_free(self._chip, gpio)
            except self._lgpio.error:
                pass
        self._lgpio.gpiochip_close(self._chip)
        self._claimed.clear()
        self._chip = None


# 模块全局单例保存已申请的引脚，避免每次命令重新打开/关闭芯片。
_controller = FanPWMController()
# 正常解释器退出时调用 close；不替代现场急停或主程序停止流程。
atexit.register(_controller.close)



# 04  对上层提供的模块接口
# 通过同一全局控制器设置速度或初始化 GPIO，电源动作由其他模块协调。
# 工程说明：模块级接口，复用全局控制器对象设置单组风机速度。
# 上层通过模块级函数访问全局实例，actuators 另外负责供电继电器。
def set_fan_speed(point, speed_pct, fan_points):
    return _controller.set_speed(point, speed_pct, fan_points)



# 工程说明：模块级接口，复用全局控制器对象完成风机 PWM 引脚初始化。
# fan_points 是风机组点位集合，pwm_gpio 为 GPIO 编号；逐个申请输出并记录已申请集合。
# main 启动阶段调用，初始化 PWM 输出状态，但本接口不控制继电器。
def initialize_fans(fan_points):
    _controller.initialize(fan_points)
