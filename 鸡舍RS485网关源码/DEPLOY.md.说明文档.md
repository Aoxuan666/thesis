# `DEPLOY.md` 超详细零基础导读与命令拆解说明文档

> **原文件**：[DEPLOY.md](DEPLOY.md)（共 169 行）

---

## 一、一句话定位与通俗类比

**一句话定位**：`DEPLOY.md` 是本套源码（2026-11-10 现场实际运行基线）的**树莓派上线部署操作手册与安全检查清单**，记录了从一台全新树莓派 5 开始安装依赖、拷贝代码、核对配置、注册开机自启服务、到上线前做 5 项健康自检的完整步骤。

**通俗类比**：它就像新买一台工业设备的**《现场安装调试与上电前安全确认说明书》**——把“电脑 SSH 操作终端”与“真正插着 485 线的树莓派主机”分清楚，并一条条告诉你哪一步能直接跑、哪一步通电前必须先看现场安全！

---

## 二、逐章节核心要点与每一条命令的零基础翻译（覆盖第 1~169 行）

### 开头与第 1 节：入口原则与目标硬件环境（第 1~27 行）
- **唯一推荐入口**：`python3 main.py`（兼容旧入口 `python3 mqtt_rs485_gateway.py` 内部只调用 `main`，**严禁两者同时运行**）。
- **主机环境**：树莓派 5 + Raspberry Pi OS（Debian 13，Python 3.13），运行用户 `pi`。
- **三条物理 USB-RS485 总线对应关系**：
  - `/dev/ttyUSB0` → DS2 伺服总线（挡板 ID=1、小窗 ID=2）；
  - `/dev/ttyUSB1` → Y1900B 温湿度总线（测点 ID=1,2,3）；
  - `/dev/ttyUSB2` → 16 路继电器板总线（ID=1，Y1~Y6）。
  - *(重要提醒：换 USB 口或重启后 `ttyUSB0/1/2` 序号可能飘移，部署前必须实地确认！)*

### 第 2 节：安装系统依赖与 Python 包（第 28~51 行）
- `sudo apt update` → 刷新 Debian 软件源目录；
- `sudo apt install -y $(cat system-packages.txt)` → 装 `python3-pip`、`python3-serial`（提供 `serial`）、`python3-lgpio`（提供 `lgpio`）；
- `python3 -m pip install --break-system-packages -r requirements.txt` → 给系统 `/usr/bin/python3` 装 `paho-mqtt` 和 `PyYAML`（注意与 `systemd` 服务文件里的 Python 解释器路径保持一致，切忌混用系统 Python 和 `venv`）。

### 第 3 节：部署目录与文件归属（第 52~75 行）
- 默认现场部署路径：`/home/pi/poultry-rs485-gateway`；
- 3 条 Linux 命令解释：
  - `sudo mkdir -p /home/pi/poultry-rs485-gateway`：创建目标目录（已存在不报错）；
  - `sudo cp -a . /home/pi/poultry-rs485-gateway/`：把当前目录全部文件保留权限属性完整复制过去；
  - `sudo chown -R pi:pi /home/pi/poultry-rs485-gateway`：把目录里所有文件的拥有者改成 `pi:pi`，防止 `pi` 用户启动服务时没权限建 `logs/gateway.log`。

### 第 4 节：上线前配置与现场接线核对（第 76~96 行）
- 重点核对 `config.yaml` 里的 `dry_run: false` + `allow_real_control: true`、MQTT 服务器与主题、三条串口、低温保护（13℃/15℃/300s/5s）；
- 重点核对 `device_map.yaml` 里的继电器 `Y1~Y6`、挡板/小窗 11-10 标定值（挡板 `204234↔224234`、小窗 `0↔7500`）；
- **极其关键的现场基线说明（L93）**：在 2026-11-10 现场基线中，**`Y1`（逻辑名 `heater_01`）经 NO 触点对换后物理上接的是一个小水泵作为过冷保护模拟负载，并不是真实大功率加热器**！任何时候都不能光看代码里的名字就盲目通电，必须看实际接线。

### 第 5 节：注册并启用 `systemd` 后台服务（第 97~122 行）
- `sudo cp deploy/poultry-rs485-gateway.service /etc/systemd/system/`：把服务单元文件装进 Linux 系统目录；
- `sudo systemctl daemon-reload`：通知 `systemd` 重新扫描服务配置；
- `sudo systemctl enable --now poultry-rs485-gateway.service`：设为开机自启**并立刻启动**（**警告**：因为当前配置是真实控制模式，执行这一步会立刻上电初始化风机/继电器，未确认现场设备周围无人和安全前切勿执行！）。

### 第 6 节：部署后 5 步递进式健康检查（第 123~143 行）
这 5 条命令设计得非常科学，按“不碰硬件 → 只查代码 → 只查配置 → 看服务与日志”层层递进：

| 命令（行号） | 零基础翻译：这条命令在测什么？ | 能证明什么 / **不能**证明什么？ |
| :--- | :--- | :--- |
| `python3 -m py_compile *.py`（L130） | 把目录下所有 `.py` 文件做一次语法编译检查 | 能证明没有低级 Python 语法拼写错误；**不会**运行程序也不碰硬件。 |
| `python3 -c "import main; print('IMPORT_OK')"`（L131） | 试着导入 `main.py` 及其引用的全部模块 | 能证明所有第三方依赖（`paho-mqtt`/`PyYAML` 等）已装齐且无循环导入错误；**不会**执行 `main()` 启动网关。 |
| `python3 -c "from config_loader import load_settings; ..."`（L132） | 调用配置加载器读取并校验两份 YAML，打印执行器/伺服/传感器数量（基线应为 `9 2 3`） | 能证明 YAML 语法、字段、范围和交叉引用完全合法；**不会**探测真串口或真接线。 |
| `systemctl status poultry-rs485-gateway.service --no-pager`（L133） | 查看系统服务当前是不是 `active (running)` 绿色运行态 | 能证明进程活着；不能单独证明硬件动作到位。 |
| `tail -n 50 logs/gateway.log`（L134） | 打印日志文件最后 50 行 | 查看启动摘要、传感器每 5 秒读数、MQTT 连接及控制执行记录。 |

### 第 7~8 节：正式基线文件边界（第 144~169 行）
- 列明了本运行目录应包含的正式源码、配置、依赖与服务文件；
- 明确剔除了运行期产生的 `logs/`、`__pycache__/` 以及历史备份、台架测试脚本、开发草稿和 V2 试验工程，保证现场部署包干净纯粹。
