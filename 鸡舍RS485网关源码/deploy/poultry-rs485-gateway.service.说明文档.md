# `deploy/poultry-rs485-gateway.service` 超详细零基础说明文档

> **原文件**：[deploy/poultry-rs485-gateway.service](poultry-rs485-gateway.service)（共 53 行）  
> **配套手册**：[../DEPLOY.md](../DEPLOY.md)（说明见 [../DEPLOY.md.说明文档.md](../DEPLOY.md.说明文档.md)）

---

## 一、一句话定位与通俗类比

**一句话定位**：`poultry-rs485-gateway.service` 是 Linux 系统服务管理器 **`systemd`** 的单元配置文件，负责让树莓派**开机自动在后台启动 `main.py`、程序意外崩溃 5 秒后自动复活重启**，并把运行日志接入系统日志 `journalctl`。

**通俗类比**：如果没有这个文件，你每次停电重启树莓派，都得自己拿电脑 SSH 连上去手动敲 `python3 main.py`，而且一关 SSH 窗口程序就停了。有了这个服务文件并安装启用后，Linux 操作系统就成了 24 小时值班的**“保姆”**——树莓派一通电自动帮你把网关拉起来，网关哪天报错退出了，保姆等 5 秒自动帮你重新拉起来！

---

## 二、逐段逐行参数超详细解读（从第 1 行到第 53 行）

`systemd` 服务文件固定分为 `[Unit]`、`[Service]`、`[Install]` 三个区块：

### 第 1 块：`[Unit]` 服务描述与启动先后依赖（第 4~13 行）

| 配置项（行号） | 当前值 | 含义与避坑提醒 |
| :--- | :--- | :--- |
| `Description`（L7） | `Poultry RS485 Gateway` | 给人看的服务名字（运行 `systemctl status poultry-rs485-gateway.service` 时显示在标题行，不是 Python 模块名）。 |
| `Wants`（L10） | `network-online.target` | **弱依赖**：启动本服务时顺便请求系统把网络初始化好；即使没插网线/网络失败，也**不会**阻止本服务启动（保证断网时本地高低温保护依然能正常运行！）。 |
| `After`（L13） | `network-online.target` | **启动顺序约束**：尽量等网络就绪后再启动本服务（注：仅代表树莓派本地网卡就绪，不保证公网或远端 MQTT Broker 一定连通）。 |

---

### 第 2 块：`[Service]` 进程运行身份、路径、崩溃重启与停止策略（第 18~45 行）

| 配置项（行号） | 当前值 | 含义与避坑提醒 |
| :--- | :--- | :--- |
| `Type`（L21） | `simple` | 最常见服务类型：`ExecStart` 启动的 Python 进程本身就是常驻前台主进程，不需要程序自己后台化（fork）。 |
| `User`（L24） | `pi` | 以 Linux 普通用户 `pi` 的身份运行（而非 `root`）。**权限提醒**：必须确保 `pi` 用户在 `dialout`（访问 `/dev/ttyUSB*` 串口）和 `gpio` 组中，且对项目及 `logs/` 目录有读写权限！ |
| `Group`（L27） | `pi` | 进程的主用户组为 `pi`。 |
| `WorkingDirectory`（L30） | `/home/pi/poultry-rs485-gateway` | **极其关键！** 程序启动时的当前工作目录。`config_loader.py` 默认的 `'config.yaml'`、`'device_map.yaml'` 以及 `main.py` 默认的 `'logs/gateway.log'` 全部都是相对这个目录寻找的！迁移安装路径时必须同步修改它。 |
| `ExecStart`（L33） | `/usr/bin/python3 -u /home/pi/poultry-rs485-gateway/main.py` | **实际启动命令**：<br>• `/usr/bin/python3`：树莓派系统 Python 解释器（若改用虚拟环境 `venv`，必须改成 `.../venv/bin/python`，且依赖必须装在该环境里）；<br>• **`-u` 参数**：强制 Python 标准输出/错误**无缓冲（unbuffered）**，这样用 `journalctl -u poultry-rs485-gateway -f` 看日志时立刻实时刷出来，不会卡在内存缓存里半天看不到！<br>• 入口脚本指向唯一推荐的 `main.py`。 |
| `Restart`（L36） | `always` | **自动复活策略**：无论程序正常退出还是异常崩溃，`systemd` 都会自动重新拉起它（只有运维主动执行 `systemctl stop` 时不会重启）。 |
| `RestartSec`（L39） | `5` | 每次崩溃后**等待 5 秒再重启**（防疯狂死循环刷爆 CPU 和日志；注意这不是 MQTT 重连间隔）。 |
| `TimeoutStopSec`（L42） | `20` | 执行 `systemctl stop` 时，`systemd` 最多耐心等 **20 秒**；如果 20 秒还没退出，就会发 `SIGKILL` 强行杀进程。*(对照：`ControlDispatcher.stop()` 默认 join 超时是 120 秒，如果停机时伺服正在慢速运行超过 20 秒，可能被强制中止。)* |
| `KillSignal`（L45） | `SIGTERM` | 执行停止服务时 `systemd` 发给 Python 进程的信号是 `SIGTERM`。<br>**答辩避坑重点**：手动在终端按 `Ctrl+C` 发的是 `SIGINT`（Python 会变成 `KeyboardInterrupt`，进入 `main.py` L468 优雅断开 MQTT 并跑 `finally` 关 `heater_01`）；而 `SIGTERM` 默认直接终止进程，不会触发 `KeyboardInterrupt`！原文件第 43~44 行注释也诚实提醒了这一差异，如需 `systemctl stop` 也完整执行 `finally` 清理，应在 `main.py` 中补充 `signal.SIGTERM` 处理函数。 |

---

### 第 3 块：`[Install]` 开机自启挂接目标（第 50~53 行）
- **`WantedBy=multi-user.target`**（L53）：运行 `sudo systemctl enable poultry-rs485-gateway.service` 时，把本服务挂到 Linux 标准多用户命令行启动阶段，从而实现通电开机自启（注：单独 `enable` 只设开机自启不立即启动，加上 `--now` 才会同时立刻启动）。

---

## 三、常用运维管理命令速查

```bash
# 1. 复制到系统目录并刷新配置
sudo cp deploy/poultry-rs485-gateway.service /etc/systemd/system/
sudo systemctl daemon-reload

# 2. 设置开机自启并立即启动（现场确认接线安全后再执行！）
sudo systemctl enable --now poultry-rs485-gateway.service

# 3. 查看运行状态 / 实时看系统日志 / 停止 / 重启
systemctl status poultry-rs485-gateway.service --no-pager
journalctl -u poultry-rs485-gateway.service -f
sudo systemctl stop poultry-rs485-gateway.service
sudo systemctl restart poultry-rs485-gateway.service
```
