# EdgeAlignInspect — Halcon (HDevelop) 独立运行流程 (v2 防漂移优化版)

本目录包含从 C# (`TemplateEdgeInspectProcessor.cs`) 提取并经过 **MVTec HALCON 18.11 实测优化** 的 Halcon 视觉检测流程，可直接用 **HDevelop** 双击打开 `EdgeAlignInspect.hdev` 运行，无需任何外部 `.hdvp` 过程文件。

## 文件说明

- `EdgeAlignInspect.hdev`：标准 HDevelop 工程文件（XML `file_version="1.2"`，兼容 HALCON 18.11 及更高版本）。

## v2 核心修复与防“ROI 飞掉”优化

针对此前版本运行报错或多次运行后 ROI 位置“飞掉”的问题，已完成以下 6 项核心修复并通过本地 HALCON 18.11 实测验证：

1. **修复 `create_shape_model_xld` 传 `MatchNumLevels := 0` 报错（HALCON Error #1301）**
   - 默认改为 `MatchNumLevels := 'auto'`，并在示教前对 `<= 0` 的数值自动兜底转换为 `'auto'`。
2. **修复示教回匹配全图搜索导致重复特征跳变（根治基准位姿漂移）**
   - 原逻辑在整张示教图上回匹配，在多焊盘/重复特征场景下 `RefRow/RefCol` 可能跳到数百像素外的另一个焊盘。
   - 现改为**严格在 `TemplateRect` 外扩局部窗口 + `[-5°, +5°]` 窄角度内回匹配**，并校验回匹配基准偏差 `RefPosShiftPx`。
3. **取消 XLD 模板原点强行偏移，消除偏心杠杆与边缘出界丢点**
   - 保留 `create_shape_model_xld` 原生轮廓外接框中心作为模型原点，避免偏心放大角度误差或工件靠边时原点出界被 Halcon 丢弃，降低误匹配跳变风险；轮廓提取前可选向内收缩 2px（`TemplateBorderErodePx`）减少 ROI 切边伪边缘。
4. **增强模板匹配鲁棒性 + 多候选消歧 + 防飞安全拦截**
   - 升级亚像素精度至 `least_squares_high`，默认 `MatchMinScore := 0.65`、`MatchGreediness := 0.5`。
   - `find_shape_model` 取前 5 个候选（`MatchMaxCandidates := 5`），在分数接近最高分（`CandidateScoreMargin := 0.05`）的多个等价特征间优先选择**距示教基准最近**的候选，杜绝跨焊盘乱跳。
   - 新增平移超限（`MaxAllowedShiftPx`）、角差超限（`MaxAllowedAngleDiffDeg`）以及**变换后 ROI 越界检查**，异常匹配直接判 NG 拦截，绝不让飞掉的 ROI 进入找边阶段。
5. **支持示教缓存持久化 + 不可变基准 ROI + 多图连续循环**
   - 首次手画示教（`UseInteractiveDraw := true`）后自动保存模板与 ROI 到 `TeachCacheDir`（`./edge_align_teach_cache`）。
   - 下次关闭 `UseInteractiveDraw := false` 时自动加载上次示教结果，**不再跳回默认预设坐标 `(300, 400)`**。
   - 支持 `CurImagePaths := [...]` 单图/多图连续检测，每帧严格由不可变的 `Ref*` 示教坐标通过当前帧 `HomMat2D` 一次性变换，零累积漂移。
6. **修复异常分支穿透崩溃、单圆点符号判断 & 卡尺长度自适应 ROI**
   - 移除异常分支中会穿透导致 `select_range` 崩溃的裸 `stop ()`，改为结构化 `FrameOk` 分支保护。
   - 修复 `CirclePoint` 模式下判定线穿过检测 ROI 中心导致有符号标称距离符号反转的问题（改为按圆心所在侧 `OvSignedDistPx` 确定符号）。
   - 新增 `AutoMatchCaliperLenToRoi := true`，自动以用户画出的 `BaseLen2 / DetLen2` 作为卡尺垂直扫描半长，实现“所画即所测”。

## 快速运行步骤

1. 用 **HDevelop** 打开 `EdgeAlignInspect.hdev`。
2. 修改程序顶部的示教图与待检图路径：
   ```hdevelop
   RefImagePath := 'D:/images/ref.bmp'
   CurImagePaths := ['D:/images/cur1.bmp', 'D:/images/cur2.bmp']
   ```
3. **首次示教**：保持 `UseInteractiveDraw := true`、`SaveTeachToDisk := true`，按 `F5` 运行，在窗口中依次手画模板 ROI / 基准 ROI / 检测 ROI（右键确认），程序会自动保存示教数据到 `./edge_align_teach_cache/` 并完成检测。
4. **后续复用检测**：将 `UseInteractiveDraw := false`（保持 `LoadSavedTeach := true`），替换 `CurImagePaths` 为新图路径后按 `F5` 即可直接复检，无需重画 ROI。

## 核心流程与原 C# 方法对照

| 阶段 | 原 C# 方法 | 核心 Halcon 算子流水线 |
| :--- | :--- | :--- |
| 1. 图像读取与灰度化 | `BitmapToGrayHImage` | `read_image` → `rgb1_to_gray` |
| 2. 模板示教与局部回匹配 | `Teach` / `ExtractOuterContourPoints` | `gen_rectangle2` → `reduce_domain` →（`edges_sub_pix('canny')` + `select_shape_xld` + `create_shape_model_xld` 或 `create_shape_model`）→ 局部窗口 `find_shape_model` 锁定基准位姿 |
| 3. 模板匹配与防飞跟踪 | `TestTemplateMatch` / `Inspect` / `TransformRotRect` | `find_shape_model`（多候选消歧 + 越界/跳变拦截）→ `vector_angle_to_rigid` → `affine_trans_point_2d` |
| 4. 直线基准拟合 | `FitLineInRotRoi(..., false)` / `MergeLineFits` | `create_metrology_model` → `add_metrology_object_line_measure` → `apply_metrology_model` → `fit_line_contour_xld('tukey')` |
| 5. 圆基准 / 圆点基准拟合 | `FitCircleInRoi` / `TryFitCircleStable` | 360° 径向 `gen_measure_rectangle2` → `measure_pos('all')` → 最外侧边缘点 → `fit_circle_contour_xld('algebraic')` |
| 6. 检测边鲁棒拟合 | `FitLineInRotRoi(..., true)` / `TryFitLineByNormalRatio` | Metrology 找边点 + 正常点比例截尾 TLS 正交回归拟合（4 轮迭代剔除毛刺/凹陷离群点） |
| 7. 缺陷与距离判定 | `EvaluateDetectItem` / `EvaluateOverallDistance` | 有向点线距离 + 连续异常点数判**毛刺/凹陷**；中位点/圆心距判**超边/漏铜**；角差归一化计算 |
