# 鸡舍数字孪生系统（PoultryTwin）Unity 客户端 · 1.3.1–1.3.7 成果归档文档包

> **编写依据**：全量逐行核实 GitHub 仓库 [`Aoxuan666/thesis/鸡舍数字孪生Unity源码`](https://github.com/Aoxuan666/thesis/tree/main/%E9%B8%A1%E8%88%8D%E6%95%B0%E5%AD%97%E5%AD%AA%E7%94%9FUnity%E6%BA%90%E7%A0%81) 下的全部 **65 个文件**（58 个 `.cs` 脚本 + 2 个 `.jslib` 插件 + 4 个 `Resources/*.json` 运行时配置 + 1 份 `WebGL导入Vue使用教程.md`，合计 **28,054 行**、**952,829 字节**）。  
> **归档范围**：严格对应软件交付/成果归集目录规范 **1.3.1 ~ 1.3.7** 共 7 大类材料。

---

## 一、目录结构总览

| 编号与目录 | 归档文件 | 核心内容摘要 |
|---|---|---|
| **`1.3.1-开发文档/`** | [`1.3.1-开发文档.md`](./1.3.1-开发文档/1.3.1-开发文档.md) | 系统定位与分层架构图、全量 58 个 C# 脚本按 8 大功能域的模块设计、6 项核心算法与数学公式（参数化笼舍、最小二乘仿射标定、七段 HMAC-SHA256 签名、增量游标与清库检测、字符串级 JSON 规范化、同笼黄金角防重叠）、全部 HTTP/Slamware/WebBridge 协议契约、代码审计与已知技术债 |
| **`1.3.2-使用文档/`** | [`1.3.2-使用文档.md`](./1.3.2-使用文档/1.3.2-使用文档.md) | 运行环境与前置条件、1920×1080 HUD 6 大面板与 3 个弹窗/抽屉逐项操作指南、中英文一键切换、视角/相机控制与快捷键、多机器人切换/8 态监控/手动遥控与 6 态回充、巡检异常筛选/三维定位/详情弹窗/Excel 矩阵导出、固定监测点与 30 分钟趋势图、笼号翻转、Unity 编辑器菜单与 `ContextMenu` 调试命令、FPS 压测实验与 FAQ |
| **`1.3.3-部署文档/`** | [`1.3.3-部署文档.md`](./1.3.3-部署文档/1.3.3-部署文档.md) | 系统部署拓扑图、软硬件及网络端口清单、4 个运行时 JSON 与 3 个 C# 硬编码凭据的生产化改造表、缺失 WebGL 桥接 `.jslib` 补齐方案、Unity WebGL 构建配置、Vue 3 + Vite 两种接入模式（iframe vs Direct Loader）、Nginx 静态托管/MIME/Brotli/反代配置、10 步上线验收清单与典型故障排查 |
| **`1.3.4-源代码/`** | [`1.3.4-源代码说明.md`](./1.3.4-源代码/1.3.4-源代码说明.md)<br>[`1.3.4-源代码文件清单.csv`](./1.3.4-源代码/1.3.4-源代码文件清单.csv) | 65 个文件按扩展名/目录/功能域的精确统计（28,054 行 / 136 个声明类型）、全量 65 文件精确 CSV 清单、系统启动与核心数据流阅读路线、5 个 GB18030 非 UTF-8 编码文件提示、安全脱敏清单与源码目录边界说明 |
| **`1.3.5-项目编译文件/`** | [`1.3.5-项目编译文件与构建说明.md`](./1.3.5-项目编译文件/1.3.5-项目编译文件与构建说明.md) | 源码目录不含编译二进制产物的客观说明、基于 `Editor/WebGLBuildTool.cs`（577 行）逐行核实的 7 项构建预检与 8 项固化 `PlayerSettings`（含开发期 `Disabled` 与生产期 `Brotli` 策略）、原子备份/回滚流程、标准 WebGL 四件套目录映射、缺失外部美术/场景/模板资产清单与复现构建步骤 |
| **`1.3.6-数据库/`** | [`1.3.6-数据库设计说明.md`](./1.3.6-数据库/1.3.6-数据库设计说明.md)<br>[`schema.sql`](./1.3.6-数据库/schema.sql)<br>[`seed_demo_data.sql`](./1.3.6-数据库/seed_demo_data.sql) | 明确说明 Unity 源码包不含原生 SQL 导出文件；严格依据 `DatabaseQueryConfig.json`、`DatabaseTableClient.cs`、`RobotBackendMotionClient.cs` 及全部 API DTO 梳理数据库 ER 图与表结构（严格区分「源码直接引用表」与「由 API DTO 逆向推断表」），提供可直接导入 MySQL 8.x 的建表脚本与联调演示数据 SQL |
| **`1.3.7-支持文件/`** | [`1.3.7-支持文件清单与依赖说明.md`](./1.3.7-支持文件/1.3.7-支持文件清单与依赖说明.md)<br>[`PoultryTwinWebBridge.reference.jslib`](./1.3.7-支持文件/PoultryTwinWebBridge.reference.jslib) | 全量梳理 Unity 内置模块与 Package（uGUI、TextMeshPro、UnityWebRequest 等）、.NET BCL、无第三方 C# NuGet 依赖验证、现有 2 个 `.jslib` 与缺失的 WebGL 桥接 `.jslib` 契约及参考补丁、字体/Shader/预制体/模板依赖、外部前端（Vue 3/Vite/Nginx）与后端/硬件协议（RuoYi-Vue-Plus、Slamware REST API）及开源许可清单 |

---

## 二、全量源码核实关键发现（必读）

1. **精确文件与规模核实**：
   - `鸡舍数字孪生Unity源码` 实际包含 **58 个 `.cs`（27,296 行）+ 2 个 `.jslib`（36 行）+ 4 个 `.json`（158 行）+ 1 个 `.md`（564 行）= 65 个文件、28,054 行、952,829 字节**。
2. **缺失 1 个 WebGL 桥接插件（编译阻断项）**：
   - `Script/WebGl/PoultryTwinWebBridge.cs`（L90–96）在 `UNITY_WEBGL && !UNITY_EDITOR` 条件下通过 `[DllImport("__Internal")]` 声明了 `PT_NotifyWeb` 与 `PT_IsEmbedded`，但源码目录中仅有 `Script/WebGLLoadTimePlugin.jslib` 与 `Script/yichangweizhi/ExcelFileDownload.jslib`，**缺少实现上述两个函数的 `.jslib` 文件**。已在 `1.3.7-支持文件/PoultryTwinWebBridge.reference.jslib` 提供按源码契约补齐的参考实现。
3. **5 个 C# 文件为 GB18030 编码**：
   - `CageColumnAnchorAutoSetup.cs`、`CageHouseEditorGenerator.cs`、`CharacterMove.cs`、`shiyanshi/WebGLCameraController.cs`、`yichangweizhi/PhotoPreviewLoader.cs` 为 GB18030 编码（其余 60 个文件为 UTF-8/UTF-8-BOM），跨平台编译或 UTF-8 编辑器打开前建议统一转为 UTF-8。
4. **安全脱敏预警**：
   - 源目录中 `shiyanshi/RobotOpenApiClient.cs`（L27/30）、`shiyanshi/RobotBackendMotionClient.cs`（L51/52）与 `yichangweizhi/AbnormalChickenApiClient.cs`（L57/62/293/294）存在非空硬编码默认 `appKey` / `appSecret`，且 `RobotBackendMotionClient.cs`（L614）在 `logRequests = true` 时会打印包含明文 `password` 的登录 JSON。**本套归档文档已全部使用 `{APP_KEY}` / `{APP_SECRET}` 占位符脱敏**，强烈建议作者立即轮换密钥并从公开仓库清理明文凭据。
5. **与既有源码一致的几项重要事实纠正**：
   - `Editor/WebGLBuildTool.cs`（L360）一键构建默认将 `compressionFormat` 设为 **`WebGLCompressionFormat.Disabled`**（开发便捷模式，开启 `decompressionFallback = true`），注释说明生产部署再切换为 `Brotli` + Nginx 压缩头；
   - 异常鸡只详情弹窗（`AbnormalEventActions.cs` L10–19、L453–467）当前展示的设备号、图片号与 8 项环境数据为静态演示常量，尚待接入实时快照；
   - HUD 机器人控制抽屉中的「停止」与「紧急停止」按钮在 `PoultryTwinHUDActions.ExecuteRobotMotionCommand`（L901–943）中尚未映射到后端接口，而 WebBridge 的 `{"action":"stop"}` 已对接 `RobotBackendMotionClient.SendStopAll()`。
