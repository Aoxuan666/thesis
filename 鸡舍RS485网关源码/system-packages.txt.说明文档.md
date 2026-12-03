# `system-packages.txt` 超详细零基础说明文档

> **原文件**：[system-packages.txt](system-packages.txt)（共 5 行）

---

## 一、一句话定位与通俗类比

**一句话定位**：`system-packages.txt` 是树莓派 Linux 操作系统（Debian / Raspberry Pi OS）的 **`apt` 系统级软件包安装清单**，负责提供 `pip` 安装器、USB 串口通信驱动（`pyserial`）以及树莓派 5 GPIO 引脚控制驱动（`lgpio`）。

**通俗类比**：如果说 `requirements.txt` 是手机应用商店里下载的 App，那 `system-packages.txt` 就是手机操作系统的**底层硬件驱动和基础组件**，必须由操作系统自带的 `apt` 管理员来安装。

---

## 二、逐行内容详解（第 1 行到第 5 行）

| 行号 | 内容 | 它提供什么能力？被本项目哪些代码使用？ |
| :---: | :--- | :--- |
| L1~2 | `# ...` 注释 | 说明这些包由 Debian / Raspberry Pi OS 的 `apt` 安装。 |
| L3 | **`python3-pip`** | 提供 `python3 -m pip` 命令工具，用来接着安装 [requirements.txt](requirements.txt) 里的 `paho-mqtt` 和 `PyYAML`。 |
| L4 | **`python3-serial`** | 提供 Python 的 **`serial` 模块（即 `pyserial` 库）**，负责打开并读写 Linux 串口设备节点 `/dev/ttyUSB0`、`/dev/ttyUSB1`、`/dev/ttyUSB2`。<br>• **被谁导入**：<br>&nbsp;&nbsp;① [ds2_servo.py](ds2_servo.py) L13（操作 DS2 伺服串口 `/dev/ttyUSB0`）；<br>&nbsp;&nbsp;② [y1900b_poller.py](y1900b_poller.py) L146（操作 Y1900B 温湿度串口 `/dev/ttyUSB1`）；<br>&nbsp;&nbsp;③ [relay_controller.py](relay_controller.py) L89（操作继电器板串口 `/dev/ttyUSB2`）。 |
| L5 | **`python3-lgpio`** | 提供 Python 的 **`lgpio` 模块**，通过 Linux 字符设备 `gpiochip0` 控制树莓派 5 主板的 GPIO 引脚电平与微秒级 25 kHz PWM 方波。<br>• **被谁导入**：[fan_controller.py](fan_controller.py) L37。<br>• **为什么不用老教程里常见的 `RPi.GPIO`？** 因为树莓派 5 更换了 RP1 I/O 芯片，老的 `RPi.GPIO` 在 Raspberry Pi 5 上不兼容，官方推荐改用 `lgpio`！ |

---

## 三、安装方式与排错提醒

- **一键安装命令**（见 [DEPLOY.md](DEPLOY.md) 第 34~35 行）：
  ```bash
  sudo apt update
  sudo apt install -y $(cat system-packages.txt)
  ```
  *(小提醒：`$(cat system-packages.txt)` 在遇到以 `#` 开头的注释行时，如果系统 shell 把注释当参数传给 `apt` 报错，可改用 `grep -v '^#' system-packages.txt | xargs sudo apt install -y`，或直接手动执行 `sudo apt install -y python3-pip python3-serial python3-lgpio`。)*
