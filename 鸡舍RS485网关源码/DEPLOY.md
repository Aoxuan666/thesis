# 2026-11-10 正式运行基线 · 部署说明

> 本文是上传的历史运行基线部署说明，批注解释原命令，不代表当前接线已经复核。唯一推荐入口 main.py 与兼容入口不能同时运行，否则可能争用串口、GPIO、MQTT Client ID。


本目录是 **2026-11-10 现场实际运行版本** 的完整运行代码，唯一推荐部署入口是：

```bash
python3 main.py
```

兼容旧入口：

```bash
python3 mqtt_rs485_gateway.py
```

## 1. 目标环境

> 树莓派为实际运行主机，电脑通常只是 SSH 操作终端；三个 USB 设备节点的序号不保证在换机/插拔后不变。先对照现场映射确认。


- Raspberry Pi 5 / Raspberry Pi OS（Debian 13，Python 3.13）
- 三条 USB-RS485：DS2 `/dev/ttyUSB0`、Y1900B `/dev/ttyUSB1`、继电器 `/dev/ttyUSB2`
- 现场 12V/24V 设备电源、继电器板、DS2、Y1900B 按原接线
- 用户 `pi`，或同步修改 systemd 中的 `User/Group/WorkingDirectory/ExecStart`

## 2. 系统依赖

> apt 安装系统包，pip 安装 Python 依赖。systemd 使用的解释器须能导入这些库；若改为 venv 则安装和启动均要使用该环境。以下命令沿用原运行基线。


```bash
sudo apt update
sudo apt install -y $(cat system-packages.txt)
```

说明：`system-packages.txt` 已列出 apt 包；也可以手动执行上面的等价命令。

- `pyserial` 由 `python3-serial` 提供；
- `lgpio` 由 `python3-lgpio` 提供（Raspberry Pi OS 包）；
- `paho-mqtt`、`PyYAML` 由 `requirements.txt` 安装。

安装 Python 包（与现场 systemd 的 `/usr/bin/python3` 保持一致）：

```bash
python3 -m pip install --break-system-packages -r requirements.txt
```

如果使用虚拟环境，需要把 `deploy/poultry-rs485-gateway.service` 的 `ExecStart` 改成该环境的 python；不要同时混用系统 python 与 venv。

## 3. 部署目录

> WorkingDirectory 决定相对配置及日志路径，ExecStart 指定实际运行解释器和入口。cp -a . 会复制当前目录内容，执行前先确认当前目录及目标，避免覆盖现场配置。


现场服务默认路径：

```text
/home/pi/poultry-rs485-gateway
```

复制本目录全部内容到该路径：

```bash
sudo mkdir -p /home/pi/poultry-rs485-gateway
sudo cp -a . /home/pi/poultry-rs485-gateway/
sudo chown -R pi:pi /home/pi/poultry-rs485-gateway
```

如果目标路径不同，必须同时修改：

- `deploy/poultry-rs485-gateway.service` 的 `WorkingDirectory` 与 `ExecStart`；
- 设备映射和配置中的串口设备名（当前为 `/dev/ttyUSB0/1/2`）。

## 4. 配置

> runtime 两个值允许真实控制。核对 Broker 与主题、三条串口及设备端点；本文原始记录的 Y1 物理负载与逻辑加热器名不同，且可能与最新接线不同，必须现场确认，不能凭名称通电。


运行前核对：

- `config.yaml`
  - `runtime.dry_run: false`
  - `runtime.allow_real_control: true`
  - MQTT host/port/topics
  - 三条 RS485 的 `port`、波特率、校验位
  - `cold_guard`：触发 13 ℃ / 释放 15 ℃ / 300 s / 掉线 5 s
- `device_map.yaml`
  - 继电器 Y1—Y3、风机 Y4—Y6
  - DS2 ID1 挡板、ID2 小窗
  - 当前 11-10 开合位标定：挡板 204234↔224234；小窗 0↔7500
  - Y1 当前为小泵（NO 对换后），不是真实加热器；过冷保护是模拟负载

不要直接改标定值；如需改，先记录原值并做往返验证。

## 5. 安装 systemd 服务

> systemd 是 Linux 服务管理器，daemon-reload 重新读取单元配置，enable --now 同时设置开机启动并立即运行。该命令可能触发真实输出，现场未确认安全前不要执行。SIGTERM 停止路径与手动 Ctrl+C 不完全相同，需另做停止验证。


```bash
sudo cp deploy/poultry-rs485-gateway.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now poultry-rs485-gateway.service
```

服务文件与现场一致：

```ini
[Service]
Type=simple
User=pi
Group=pi
WorkingDirectory=/home/pi/poultry-rs485-gateway
ExecStart=/usr/bin/python3 -u /home/pi/poultry-rs485-gateway/main.py
Restart=always
RestartSec=5
TimeoutStopSec=20
KillSignal=SIGTERM
```

## 6. 部署后检查

> py_compile 检查语法，不执行程序；import main 会执行模块顶层导入，须具备依赖；load_settings 校验配置而非物理设备；systemctl status 和 tail 查看服务及日志，不能单独证明硬件动作正确。


```bash
cd /home/pi/poultry-rs485-gateway
python3 -m py_compile *.py
python3 -c "import main; print('IMPORT_OK')"
python3 -c "from config_loader import load_settings; s=load_settings(); print('CONFIG_OK', len(s['actuators']), len(s['servos']), len(s['sensors']))"
systemctl status poultry-rs485-gateway.service --no-pager
tail -n 50 logs/gateway.log
```

真实硬件检查前必须确认：

- 设备电源、急停、保险、接线；
- 风机/泵/灯/DS2 周围无人；
- MQTT 下行指令来源可信；
- 首次上电先只读状态，不直接发大动作。

## 7. 入口与文件

> 主程序负责组装各模块，普通运行模块应由入口导入，不需要逐个启动。配置由加载器读取，systemd 服务负责进程生命周期管理。


- 唯一入口：`main.py`
- 兼容入口：`mqtt_rs485_gateway.py`（只 import main）
- 运行模块：`config_loader.py`、`mqtt_client.py`、`protocol.py`、`actuators.py`、`safety.py`、`relay_controller.py`、`ds2_servo.py`、`ds2_controller.py`、`fan_controller.py`、`temperature_guard.py`、`cold_heater_guard.py`、`y1900b_poller.py`、`control_commands_v2.py`、`control_dispatcher.py`
- 配置：`config.yaml`、`device_map.yaml`
- 依赖：`requirements.txt`
- 服务：`deploy/poultry-rs485-gateway.service`

## 8. 不包含的内容

> 历史日志、备份和测试不属于此基线的必需运行文件；requirements.txt 和 system-packages.txt 仍需从原项目目录取得。


本基线不包含：

- `logs/`、`backups/`、`__pycache__/`
- 测试、台架脚本、历史版本
- `AGENTS.md`、开发说明、临时 shell 输出文件
- V2 分层试验工程

这些不属于现场运行必需文件；需要测试工具时从历史归档目录取，不要覆盖本基线。

