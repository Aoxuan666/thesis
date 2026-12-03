# `requirements.txt` 超详细零基础说明文档

> **原文件**：[requirements.txt](requirements.txt)（共 4 行）

---

## 一、一句话定位与通俗类比

**一句话定位**：`requirements.txt` 是 Python 的**应用层第三方软件安装清单**，告诉 `pip` 包管理器：“在跑 `main.py` 之前，必须额外下载安装哪些 Python 扩展库”。

**通俗类比**：就像买组装家具时附带的“额外配件清单”——Python 自带的工具（标准库如 `json`、`threading`、`logging`、`queue`）不用写进这里，只写 Python 没自带、需要上网下载的第三方库。

---

## 二、逐行内容详解（第 1 行到第 4 行）

| 行号 | 内容 | 它是什么？在哪个代码文件里被用到？不装会报什么错？ |
| :---: | :--- | :--- |
| L1~2 | `# ...` 注释 | 提示这些包通过 `pip` 安装，且当前基线没有写死版本号（例如未写 `==2.1.0`）。 |
| L3 | **`paho-mqtt`** | **MQTT 客户端通信库**（Eclipse Paho 官方 Python 客户端）。<br>• **被谁导入**：[mqtt_client.py](mqtt_client.py) 第 13 行 `import paho.mqtt.client as mqtt`。<br>• **作用**：负责连接远程 MQTT Broker（`203.176.92.165:1883`）、订阅控制主题、接收下发指令、发布状态回执和环境遥测。<br>• **不装的后果**：启动 `main.py` 立刻报错 `ModuleNotFoundError: No module named 'paho'`。<br>• **版本兼容提示**：因为未锁死版本，装 1.x 或 2.x 都可以——`mqtt_client.py` 已经专门写了兼容新旧 Callback API 的代码。 |
| L4 | **`PyYAML`** | **YAML 配置文件解析库**。<br>• **被谁导入**：[config_loader.py](config_loader.py) 第 11 行 `import yaml`（注意：安装包名是 `PyYAML`，但 Python 代码里导入名是 `yaml`！）。<br>• **作用**：通过 `yaml.safe_load()` 把 `config.yaml` 和 `device_map.yaml` 解析成 Python 字典。<br>• **不装的后果**：启动立刻报错 `ModuleNotFoundError: No module named 'yaml'`。 |

---

## 三、安装方式与避坑提醒

- **安装命令**（见 [DEPLOY.md](DEPLOY.md) 第 47 行）：
  ```bash
  python3 -m pip install --break-system-packages -r requirements.txt
  ```
- **为什么要加 `--break-system-packages`？**
  - 树莓派新系统（Debian 12 / 13，Python 3.11+）默认禁止 `pip` 直接往系统 `/usr/bin/python3` 里装包（PEP 668 保护）。而本项目的 `systemd` 服务直接用 `/usr/bin/python3` 启动，所以需要加这个参数允许安装到系统 Python；如果你改用 `venv` 虚拟环境安装，则**不要**加该参数，但必须同步把 `deploy/poultry-rs485-gateway.service` 里的 `ExecStart` 改成虚拟环境的 Python 路径！
- **答辩常见问题：为什么 `pyserial` 和 `lgpio` 不在 `requirements.txt` 里？**
  - **答**：它们放在 [system-packages.txt](system-packages.txt) 里通过树莓派系统的 `apt` 安装（`python3-serial` 和 `python3-lgpio`），因为 `lgpio` 依赖树莓派底层 C 语言库和内核 GPIO 接口，用系统官方 `apt` 包最稳定、不用现场编译。
