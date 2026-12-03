# `fan_controller.py` 超详细零基础代码说明文档

> **原文件**：[fan_controller.py](fan_controller.py)（共 136 行）  
> **硬件对象**：树莓派 5 主板 `gpiochip0` 的 3 路 PWM 输出引脚（`fan_group_01` → GPIO 18、`fan_group_02` → GPIO 13、`fan_group_03` → GPIO 12），输出 **25 kHz 反相 PWM 调速方波**。

---

## 一、一句话定位与通俗类比

**一句话定位**：`fan_controller.py` 是树莓派的 **GPIO 风机 25 kHz 反相 PWM 调速驱动**，负责申请 GPIO 引脚、把目标风速 `0%~100%` 换算成反相占空比方波输出，并在进程正常退出时释放引脚资源。

**通俗类比**：你可以把本文件想象成三组风机的**电子油门踏板**：
- 它**只管踩油门（发 PWM 调速方波）**，**不管拧车钥匙通电（供电继电器 Y4/Y5/Y6 由 `actuators.py` + `relay_controller.py` 控制）**，也**不看车速表（虽然配置里写了 `tach_gpio` 测速脚，但当前代码没读它，是开环调速）**；
- 特别要注意的是，这套硬件电路的油门是**反相逻辑**：GPIO 电压拉高（占空比 100%）= 风机目标 0%（不转），GPIO 电压拉低（占空比 0%）= 风机目标 100%（满速）！

---

## 二、上下游调用关系

### 2.1 谁调用了 `fan_controller.py`？
1. **[main.py](main.py)**（L36、L307）：开机安全初始化 `initialize_real_fans()` 先把三组风机电源继电器全断开后，调用本文件 `initialize_fans(fan_points)`，把 GPIO 18/13/12 全部初始化为高电平（对应 0% 目标）。
2. **[actuators.py](actuators.py)**（L63、L82、L260、L269）：`execute_fan_plan()` Stage 1 和单组 `execute()` 真实控制路径延迟导入并调用 `set_fan_speed(point, speed_pct, fan_points)`。

### 2.2 `fan_controller.py` 调用了谁？
- `import atexit`（L10）：Python 标准库，注册退出钩子 `atexit.register(_controller.close)`（L119），在 Python 解释器正常退出时尝试释放 GPIO 句柄。
- `import lgpio`（L37 延迟导入）：来自树莓派系统包 `python3-lgpio`（`system-packages.txt`），专门适配 Raspberry Pi 5 的 Linux GPIO 字符设备驱动库。

---

## 三、核心常量与单例对象词典

| 名称（行号） | 取值 / 类型 | 含义与作用 |
| :--- | :--- | :--- |
| `PWM_FREQUENCY_HZ`（L14） | `25_000`（25,000 Hz = 25 kHz，下划线只是数字千分位便于阅读） | 工业 4 线调速风机最标准的 PWM 频率（超出人耳 20kHz 听觉范围，风机不啸叫）。 |
| `PWM_PERIOD_US`（L15） | `1_000_000 // 25_000 = 40`（单位：微秒 μs） | 每个 PWM 脉冲周期的总时长 = 40 微秒。`//` 是整数除法。 |
| `_controller`（L117） | `FanPWMController()` 模块全局唯一实例（单例） | 整个网关进程只开一次 `gpiochip0` 并长期持有已申请的引脚，避免每次调速都重新打开/关闭芯片导致波形中断！ |
| `self._lgpio`（L28） | `lgpio` 模块引用（初始 `None`） | 延迟导入后缓存下来。 |
| `self._chip`（L29） | 整数芯片句柄（初始 `None`） | `lgpio.gpiochip_open(0)` 返回的芯片句柄。 |
| `self._claimed`（L30） | `set()` 集合（如 `{18, 13, 12}`） | 记录已经申请为输出模式的 GPIO 编号，防止重复 `gpio_claim_output` 报错。 |

---

## 四、逐段代码超详细拆解（从第 1 行到第 136 行）

### 第 1 段：`FanPWMController` 的初始化与按需打开芯片（第 23~54 行）
1. **`__init__(self)`（L27~30）**：仅把 `_lgpio`、`_chip` 设为 `None`，`_claimed` 设为空集合，**构造对象时不碰真硬件**（所以电脑上不装 `lgpio` 也能 `import fan_controller`！）。
2. **`_ensure_open(self)`（L35~40）**：首次真正需要输出 PWM 时，导入 `lgpio` 并打开 `gpiochip0`（`lgpio.gpiochip_open(0)`），以后再调用就直接复用已打开的 `self._chip`。
3. **`initialize(self, fan_points)`（L45~53）**：
   - **参数 `fan_points`**：风机组配置字典列表（每个含 `pwm_gpio`，如 18、13、12）；
   - 遍历每个点位，如果该 `gpio` 还没申请过（`if gpio not in self._claimed:`）：
     - `gpio_claim_output(self._chip, gpio, 1)`：向系统申请该引脚为输出，并设初始电平 `1`（高电平）；
     - `gpio_write(self._chip, gpio, 1)`：再显式写一次 `1`（因为反相，高电平 = 0% 目标风速）；
     - `self._claimed.add(gpio)`：登记已申请。

---

### 第 2 段：反相 PWM 换算与波形输出 `set_speed(self, point, speed_pct, fan_points)`（第 60~95 行）
- **输入参数详解**：
  - `point`：当前要调速的那一组风机配置（读 `point['pwm_gpio']`）；
  - `speed_pct`：目标风速百分比（0 ~ 100 的数字，如 `60`）；
  - `fan_points`：所有风机组配置列表（确保调用时所有风机引脚都先初始化好）。
- **逐行核心原理拆解**：
  1. **输入合法性校验（L61~64）**：拒绝 `bool` 和非数字，拒绝 `< 0` 或 `> 100`。
  2. **确保引脚初始化（L66~67）**：调用 `self.initialize(fan_points)`，取出目标 `gpio`。
  3. **关键公式——反相占空比换算（L70）**：
     ```python
     gpio_duty = 100.0 - float(speed_pct)
     ```
     - **为什么反相？** 现场硬件在树莓派 GPIO 和风机 PWM 线之间接了三极管/光耦反相隔离驱动电路（GPIO 输出高 → 风机端被拉低；GPIO 输出低 → 风机端为高）。
     - 举例对照：
       - 目标风速 `0%` → `gpio_duty = 100.0%` → GPIO 输出恒高电平 `1`；
       - 目标风速 `60%` → `gpio_duty = 40.0%` → GPIO 每 40 μs 里高 16 μs、低 24 μs；
       - 目标风速 `100%` → `gpio_duty = 0.0%` → GPIO 输出恒低电平 `0`。
  4. **端点处理（0% 和 100%）与 `lgpio 0.2.2` 坑点规避（L72~82）**：
     - 当 `gpio_duty` 是 `0` 或 `100` 时，需要切换回静态恒低/恒高电平；
     - 如果引脚之前正在跑 PWM 脉冲，必须先发 `tx_pulse(chip, gpio, 0, 0)` 取消脉冲队列；但 **`lgpio 0.2.2` 有个怪脾气**：如果引脚当前根本没在跑 PWM，发 `tx_pulse(0, 0)` 反而会抛 `BAD_PWM_MICROS` 报错！
     - 所以作者在 L76 非常细致地先查 `if self._lgpio.tx_busy(self._chip, gpio, self._lgpio.TX_PWM) == 1:`，确认真有活动 PWM 才取消，然后用 `gpio_write` 写死 `0` 或 `1`！
  5. **中间调速段（L83~88）**：
     - `on_us = round(PWM_PERIOD_US * gpio_duty / 100.0)`：按 40 μs 总周期四舍五入算出高电平微秒数（范围 1~39 μs），低电平微秒数就是 `40 - on_us`；
     - 调用 `self._lgpio.tx_pulse(self._chip, gpio, on_us, PWM_PERIOD_US - on_us)` 持续发送方波。
     - **量化细节（答辩亮点）**：因为周期是 40 μs 且 `tx_pulse` 参数是整数微秒，所以实际最小占空比分辨率是 `1 / 40 = 2.5%`（例如 59% 和 60% 算出来的 `on_us` 都是 16 μs）。
  6. **返回驱动数据字典（L90~95）**：返回 `{'speed_pct': ..., 'gpio_duty': ..., 'pwm_gpio': ..., 'frequency_hz': 25000}` 给上层记日志与回执（注意：不是实测 RPM！）。

---

### 第 3 段：退出清理 `close(self)` 与模块级对外接口（第 102~136 行）
1. **`close(self)`（L102~113）**：进程正常退出时由 `atexit` 自动调用，把已申请的 GPIO 写 `0` 并调用 `gpio_free()` 释放，最后关闭 `gpiochip_close()`。
   - **重要工程注意（L101 注释）**：清理时写的是 `0`（低电平），而在本系统反相逻辑里低电平对应 100% 目标！所以**绝不能指望 `close()` 来停风机**，风机安全停机必须依赖供电继电器 `Y4~Y6` 断电。
2. **模块级便捷封装（L127~136）**：`set_fan_speed()` 和 `initialize_fans()` 直接委托给全局单例 `_controller`，让上层模块（`main.py`、`actuators.py`）不用自己管理控制器对象实例。

---

## 五、如果你想修改 `fan_controller.py`：常见修改点

1. **更换为正相（非反相）驱动电路**：
   - 把 L70 改为 `gpio_duty = float(speed_pct)`，并把 L51~52 初始化电平改为 `0`（低电平对应 0%）。
2. **更换树莓派主板型号导致芯片号不是 `gpiochip0`（例如某些树莓派 5 内核版本为 `gpiochip4`）**：
   - 修改 L40 `lgpio.gpiochip_open(0)` 中的芯片编号（现场可用 `gpiodetect` 命令核对）。
3. **增加 TACH 转速反馈读取**：
   - 需为 `point['tach_gpio']` 申请输入脚（`gpio_claim_alert`）统计脉冲频率并换算成 RPM。

---

## 六、答辩高频提问与标准回答

- **Q1：为什么 PWM 频率选 25 kHz？为什么代码里有 `gpio_duty = 100.0 - float(speed_pct)`？**
  - **答**：① 25 kHz 是标准四线直流调速风机的推荐调制频率，高于人耳 20 kHz 听觉上限，可消除电机高频啸叫；② `100 - speed_pct` 是因为树莓派 3.3V GPIO 经过硬件反相驱动电路后才接到风机 PWM 调速线，所以软件端需要做反相映射（0% 目标对应 GPIO 恒高，100% 目标对应 GPIO 恒低）。
- **Q2：`device_map.yaml` 里配了 `tach_gpio`（17/27/22），风机调速是闭环 PID 吗？**
  - **答**：不是。`tach_gpio` 目前仅保留在硬件映射配置里并经过了 `config_loader.py` 的非负整数校验，但 `fan_controller.py` 尚未读取测速引脚，当前是**开环目标百分比 PWM 输出**，靠 `actuators.py` 两阶段先设 PWM 再控供电继电器保障安全。
