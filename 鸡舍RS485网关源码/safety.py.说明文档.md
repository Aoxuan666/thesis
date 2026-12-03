# `safety.py` 超详细零基础代码说明文档

> **原文件**：[safety.py](safety.py)（共 113 行）  
> **重要提醒**：请不要把本文件与本地高低温自动保护混为一谈！高低温自动保护在 [temperature_guard.py](temperature_guard.py) 和 [cold_heater_guard.py](cold_heater_guard.py)；本文件负责**设备动作类型白名单校验**、**旧式双继电器小窗软件互锁规划**，以及一个**尚未实现的预留超时接口**。

---

## 一、一句话定位与通俗类比

**一句话定位**：`safety.py` 是执行器层的**动作合规检查员与旧式双继电器小窗互锁规划师**（纯逻辑判断，不直接碰硬件）。

**通俗类比**：
1. **动作合规检查员（`validate_device_action`）**：有人给继电器发了个 `set_speed`（调速），检查员立刻拦下：“继电器只能 `on/off`，不能调速！”；有人给 PWM 风机组发了个 `on`，检查员拦下：“PWM 风机组只能用 `set_speed`！”。
2. **双继电器小窗互锁规划师（`plan_window_action`）**：老式交流电机小窗有两路继电器——一路正转开窗（`open`）、一路反转关窗（`close`）。如果两路同时通电，电机会直接烧毁或短路！所以规划师每次都生成两步清单：“想开窗？**第一步先关 `close`，第二步再开 `open`**；想关窗？**第一步先关 `open`，第二步再开 `close`**；想停？两路全关”。
   *(注：本项目 2026-11-10 现场实际小窗 `window_01` 已升级为 **DS2 伺服电机**，走 `ds2_controller.py`，不再使用双继电器小窗；但本文件仍保留了这套老逻辑供兼容和扩展。)*

---

## 二、上下游调用关系

### 2.1 谁调用了 `safety.py`？
- **[actuators.py](actuators.py)**（L9、L242、L306、L309）：
  - L242：对普通执行器（非 DS2）调用 `validate_device_action(point.get('type'), action)`，检查动作是否与设备类型匹配；
  - L306、L309：当匹配到旧式 `type == 'window'` 小窗组时，调用 `validate_device_action('window', action)` 和 `plan_window_action(device, action, actuators)` 生成互锁步骤列表。
- **注意**：`check_timeout()`（L13）目前在整个项目里**没有被任何地方调用**，只是一个预留接口。

### 2.2 `safety.py` 调用了谁？
**零外部导入**！纯原生 Python 逻辑，不读写任何文件、不访问串口、不联网。

---

## 三、逐段代码超详细拆解（从第 1 行到第 113 行）

### 第 1 段：超时检查预留接口 `check_timeout(action_started_at=None, max_run_time_s=None)`（第 13~16 行）
- **输入参数**：
  - `action_started_at`：设计原意为“电机开始动作的时间戳”（当前未使用）；
  - `max_run_time_s`：设计原意为“允许最长运行秒数”，对应 `config.yaml` 里的 `safety.window_max_run_time_s: 20`（当前未使用）。
- **代码逻辑**：直接 `return True`！
- **答辩避坑重点**：**千万不要吹牛说本系统已经通过 `check_timeout` 实现了小窗 20 秒自动超时断电！** 源码第 14~16 行清清楚楚写着它是预留接口、固定返回 `True`。如果老师问起，直接如实回答：“`config.yaml` 中预留了 `window_max_run_time_s: 20` 和 `safety.check_timeout()` 接口用于未来接入老式电机限位超时保护，当前现场小窗已改为 DS2 伺服位置闭环，伺服自身的运行超时保护由 `ds2_servo.py` 的 `_estimate_timeout` 和 `wait_until_stopped` 完成。”——这会非常加分！

---

### 第 2 段：设备类型与动作合法性校验 `validate_device_action(device_type, action)`（第 24~49 行）
- **谁调用它**：`actuators.py` 第 242 行和第 306 行。
- **输入参数**：
  - `device_type`：来自 `device_map.yaml` 中该设备的 `type` 字段（字符串）；
  - `action`：命令中的动作名称（字符串）。
- **返回值**：二元组 `(ok, reason)` —— 允许时返回 `(True, None)`，禁止时返回 `(False, '中文错误原因')`。
- **完整规则对照表（L26~49）**：

| 优先级/行号 | 条件判断 | 允许的动作 | 不符合时返回的报错 |
| :--- | :--- | :--- | :--- |
| 1（L26~27） | `action in ('set_frequency', 'set_temperature')` | 直接返回 `(True, None)`（甚至不查 `device_type`，因为 `actuators.py` 在这之前 L234 就已经拦截返回 `unsupported` 了） | — |
| 2（L29~32） | `device_type == 'window'` | `'open'`, `'close'`, `'stop'` | `'小窗只支持 open/close/stop'` |
| 3（L34~37） | `device_type in ('fan', 'heater_water', 'wetpad')` | `'on'`, `'off'` | `'{device_type} 只支持 on/off'` |
| 4（L39~42） | `device_type == 'relay'` | `'on'`, `'off'` | `'relay 只支持 on/off'` |
| 5（L44~47） | `device_type == 'pwm_fan_group'` | `'set_speed'` | `'pwm_fan_group 只支持 set_speed'` |
| 6（L49） | 其他一切 `device_type`（包括 `'ds2'`） | 全部拒绝 | `'未知设备类型: {device_type}'` |

*(注：DS2 伺服在 `actuators.py` L230 就直接走了 `_execute_ds2()`，根本不会进入本函数。)*

---

### 第 3 段：双方向小窗点位配对检查 `_window_points(group, actuators)`（第 57~73 行）
- **谁调用它**：仅由本文件第 83 行 `plan_window_action()` 内部调用（Python 惯例：函数名以单下划线 `_` 开头表示“模块内部私有辅助函数”）。
- **输入参数**：
  - `group`：小窗组名（字符串）；
  - `actuators`：`settings['actuators']` 字典。
- **返回值**：三元组 `(open_point, close_point, error)`，其中 `open_point` 和 `close_point` 是 `(设备名, 点位配置字典)` 二元组。
- **逐行校验逻辑**：
  1. **按组筛选（L59）**：从 `actuators.items()` 里找出所有 `type == 'window'` 且 `group == 指定组名` 的点位；
  2. **按方向拆两队（L61~62）**：分别找出 `direction == 'open'` 和 `direction == 'close'` 的列表；
  3. **唯一性检查（L64~65）**：必须**恰好 1 个 `open` 和 1 个 `close`**（缺一个或多配重复都拒绝）；
  4. **防通道冲突检查（L70~71）**：如果 `open` 和 `close` 的 `slave_id` 相同**并且** `channel` 也相同，直接报错 `'小窗 open 和 close 不能配置到同一输出通道'`，防止逻辑错误（注：未比对 `bus` 字段）。

---

### 第 4 段：小窗互锁步骤规划 `plan_window_action(group, action, actuators)`（第 81~113 行）
- **谁调用它**：`actuators.py` 第 309 行。
- **输入参数**：`group`（小窗组名）、`action`（`'open'`/`'close'`/`'stop'`）、`actuators`（执行器映射字典）。
- **返回值**：`(steps_list, error)`。成功时 `steps_list` 是包含 2 个字典的列表（**只是“行动计划清单”，本函数自己并不写继电器**）：
  - 若 `action == 'open'`（L95~99）：
    1. `{'point': close_name, 'action': 'off', 'value': 0, 'reason': '互锁: 先关闭 close 方向'}`
    2. `{'point': open_name, 'action': 'on', 'value': 1, 'reason': '打开 open 方向'}`
  - 若 `action == 'close'`（L101~105）：
    1. `{'point': open_name, 'action': 'off', 'value': 0, 'reason': '互锁: 先关闭 open 方向'}`
    2. `{'point': close_name, 'action': 'on', 'value': 1, 'reason': '打开 close 方向'}`
  - 若 `action == 'stop'`（L107~111）：
    1. `{'point': open_name, 'action': 'off', 'value': 0, 'reason': '停止: 关闭 open 方向'}`
    2. `{'point': close_name, 'action': 'off', 'value': 0, 'reason': '停止: 关闭 close 方向'}`
- **关键安全拦截（L91~92）**：只要 `open` 或 `close` 中**任意一个**点位被配了 `enabled: false`，所有动作（甚至包括 `stop`）都会被拒绝并返回错误。

---

## 四、如果你想修改 `safety.py`：常见修改点

1. **想真正实现 `check_timeout` 运行超时判断**：
   - 在 L13 引入 `time`，当 `action_started_at` 和 `max_run_time_s` 都不为 `None` 时返回 `(time.monotonic() - action_started_at) <= max_run_time_s`，并在电机执行循环中定期调用检查。
2. **新增了一种执行器类型（如 `vfd` 变频器支持 `set_frequency`）**：
   - 在 `validate_device_action()` 中添加对应的 `if device_type == 'vfd': ...` 分支。

---

## 五、答辩高频提问与标准回答

- **Q1：`safety.py` 负责高低温保护吗？**
  - **答**：不负责。高低温本地安全保护是由 `temperature_guard.py` 和 `cold_heater_guard.py` 两个独立状态机模块实现的。`safety.py` 只负责普通设备类型与动作名匹配校验，以及旧式双继电器小窗的“先关反向、再开正向”软件互锁计划生成。
- **Q2：软件互锁（`plan_window_action`）能完全替代硬件互锁吗？**
  - **答**：不能！软件互锁只是按顺序先发关断指令再发导通指令（中间没有硬件延时或触点回读确认），如果继电器触点粘连仍可能冲突；因此工程上硬件回路仍须配备独立接触器/机械互锁或急停开关。而且当前现场小窗 `window_01` 已改用 DS2 伺服位置控制，不走双继电器路径。
