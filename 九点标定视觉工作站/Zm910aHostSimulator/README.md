# ZM910A 上位机全链路步进模拟器与模拟图像资源包（C# WinForms）

本工程面向 **ZM910A PCB 移栽龙门视觉工作站（`NinePointRotationCalibration.Station`）**，严格依据 **TCP 通讯协议规范 v1.1** 构建，采用 **C# WinForms（.NET Framework 4.7.2，零第三方 NuGet 依赖）** 实现，可与真实视觉工作站全链路联调，也支持本机一键自闭环演练。

---

## 一、核心功能与全链路按钮设计

所有协议触发与应答动作均设计为**独立按钮**，可严格**一步一步**推进全链路交互：

| 步骤页 | 覆盖报文与触发动作 | 特色能力 |
| --- | --- | --- |
| **① 建连与心跳** | `TCP Connect/Disconnect`、`system.hello`、`system.heartbeat`、`system.ack`、`system.status`、`system.error` | 手动单次心跳 + 2s 自动保活开关 + 6s 无活动断线看门狗 + 重复 `messageId` / 未知类型异常测试 |
| **② 14点标定交互** | `calibration.started` → `calibration.started.ack`、`calibration.move.request` → `motion.arrived` / `motion.failed`、`calibration.cancel`、`calibration.point.result`、`calibration.completed` | **14 点独立按钮矩阵**（1..9 蛇形平移 + 10..14 五点旋转），支持左(`R1`)/右(`R2`)双吸嘴，默认人工逐点确认（亦支持自动模式），点击点位自动切图 + 更新虚拟轴 + 发到位应答；含拒动/拒绝/中止旧标定保护测试 |
| **③ 左右示教交互** | **方式 A**：`teaching.pose.request` → `teaching.pose.response`（实时查轴）<br>**方式 B**：`teaching.submit` → `teaching.result`（仅记轴不拍照 / 一键切图拍照） | 完整支持 v1.1 两步防呆示教与远程示教，含左/右示教清晰图一键切换、`nozzle/axisR` 冲突边界测试 |
| **④ 生产检测触发** | `inspection.trigger` → `inspection.result` | **9 个全工况独立按钮**：6板全 OK (`NONE`)、6板含人工白叉坏板 (`MANUAL_MARK_FOUND`)、缺板 5 块 (`BOARD_COUNT_MISMATCH`)、空皮带 (`NO_MATERIAL`)、大角度偏转 + 跨 `±180°` 连续 R (`+175°/-176°`)、v1.0 兼容单 R、省略 R、单侧 R 非法、并发 `BUSY` 双发 |
| **⑤ 资源包与虚拟相机** | 全套资源浏览、预览、重生成与虚拟相机投图联动 | 内置资源包生成器，可将当前模拟照片原子同步输出至 `ActiveCameraFeed/current.bmp`（支持海康 MVS 虚拟相机 / 文件夹相机监控）；右侧实时展示当前照片与美化缩进 JSON 协议流 |

> **离线自闭环演示模式**：若在未连接物理相机或未安装 HALCON 的电脑上演示，可直接点击顶部栏 **「启动内置模拟视觉(9101)」**（或 Tab 1 的 **「一键启停模拟视觉并连接 9101」**），在单机内完成从握手、14点标定、左右示教到生产检测的全链路实弹交互。

---

## 二、模拟图像资源包（`ResourcePack/`）

全部图像均按统一物理固定相机模型（`1280 × 960`，`Stage → Pixel` 仿射矩阵 `M = [2.850, 0.120; -0.100, 2.840] px/mm`，理论当量 `≈ 0.351 mm/px`，左/右吸嘴各自带独立偏心旋转中心）精确合成，经真实 HALCON 引擎与 `NinePointRotationCalibration.Station` 9+5 求解器实测通过（平移 RMS `< 0.15 px`、评分 `优秀`）：

- `01_Calibration_Left_R1/`：左吸嘴 (`R1`) 标定模板参考图 `cal_L_00_template_ref.png` + **14 张 9+5 标定图**（`cal_L_01_T1.png` ~ `cal_L_14_R5.png`）
- `02_Calibration_Right_R2/`：右吸嘴 (`R2`) 标定模板参考图 `cal_R_00_template_ref.png` + **14 张 9+5 标定图**（`cal_R_01_T1.png` ~ `cal_R_14_R5.png`）
- `03_Teaching/`：6 连板定位模板与检测 ROI 参考图（`teach_00_positioning_template_ref.png`）+ 左/右吸嘴示教清晰图（6 板与单板版本）
- `04_Inspection/`：5 大生产工况图
  - `insp_01_all_ok_6boards.png`（6 板全 OK，含白色矩形条码标签用于验证矩形过滤不误报）
  - `insp_02_manual_mark_ng_6boards.png`（第 2、5 号板含高对比白色人工打叉标记 `X`）
  - `insp_03_missing_board_5boards.png`（缺 1 块板）
  - `insp_04_empty_belt_0boards.png`（空皮带无来料）
  - `insp_05_large_angle_6boards.png`（大角度旋转偏转）
- `ActiveCameraFeed/`：虚拟相机当前实时输出帧（`current.bmp` / `current.png`），随模拟器步骤按钮自动同步切换
- `manifest.json` 与 `资源包说明与真值表.md`：完整物理真值坐标、像素中心、推荐模板/ROI 参数速查表

---

## 三、编译与运行

### 方式 1：Visual Studio 打开
直接用 Visual Studio 2019 / 2022 / 2026 打开 `Zm910aHostSimulator.sln`，生成并运行即可。

### 方式 2：命令行编译（MSBuild）
```powershell
msbuild Zm910aHostSimulator.sln /t:Build /p:Configuration=Release
```

### 方式 3：命令行静默重新生成资源包
```powershell
.\Zm910aHostSimulator\bin\Release\Zm910aHostSimulator.exe --generate-pack .\ResourcePack
```

---

## 四、与论文仿真版视觉工作站 (`NinePointRotationCalibration_Sim`) 全链路联调步骤

> 完整仿真协议规范与实测数据详见上级目录 [`论文仿真联调协议与操作说明.md`](../论文仿真联调协议与操作说明.md)。

1. 启动 `Zm910aHostSimulator.exe`，点击顶部栏 **「启动仿真视觉(9100)」**（或直接启动 `..\NinePointRotationCalibration_Sim\src\NinePointRotationCalibration.Station\bin\Release\NinePointRotationCalibration.Station.exe`）。视觉工作站默认启用 **「模拟相机 (Sim / 协议驱动)」** 并自动用真实 HALCON 初始化左/右标定与定位模板。
2. 按界面页签依次操作（每次触发均随 TCP 报文携带精确模拟图指令，视觉工作站自动调用对应模拟图并经真实 HALCON 引擎解析）：
   - **① 建连与心跳**：点 `1.1 建立 TCP 连接` → `1.2 发送握手 system.hello`（自动同步 `ResourcePack` 路径）→ `1.4 开启 2s 自动心跳`；可用 `1.7` ~ `1.9` 及开关区远端控制视觉工作站。
   - **② 14点标定交互**：支持点 `2.0A 触发视觉发起14点标定` 走标准双向握手，或直接依次点 `点01` ~ `点14`（`sim.calibration.trigger.point`）+ `2.6 触发视觉求解并保存`（或 `2.0B 一键逐点触发14点+求解`），含故障注入与旧标定保护测试。
   - **③ 左右示教交互**：支持方式 A（`3.A0 触发视觉查轴` → `3.A1 回复轴坐标` → `3.A3/3.A4 触发视觉图定位`）与方式 B（`3.B1~3.B4` 远程示教、`3.B5` 冲突测试、`3.B6` 清除示教）。
   - **④ 生产检测触发**：依次点击 `4.1` ~ `4.12`，观察视觉工作站实时切换对应模拟图并完成真实 HALCON 多板定位、白叉 Blob 检出与左(`R1`)/右(`R2`)双吸嘴精确取料坐标映射。
   - **⑤ 资源包与虚拟相机**：支持一键通过 `sim.camera.frame` 将任意资源图或本地外部图推送到视觉工作站主视口预览。
