# EdgeAlignInspect — Halcon (HDevelop) 独立运行流程

本目录包含从 C# (`TemplateEdgeInspectProcessor.cs`) 中提取并完整还原的 Halcon 视觉检测流程，可直接用 **MVTec HDevelop** 双击打开 `EdgeAlignInspect.hdev` 运行，无需任何外部 `.hdvp` 过程文件。

## 文件说明

- `EdgeAlignInspect.hdev`：标准 HDevelop 工程文件（XML `file_version="1.2"`，兼容 HALCON 18.11 及更高版本）。

## 快速运行步骤

1. 使用 **HDevelop** 打开 `EdgeAlignInspect.hdev`。
2. 修改程序顶部的两行图像路径：
   ```hdevelop
   RefImagePath := 'D:/images/ref.bmp'
   CurImagePath := 'D:/images/cur.bmp'
   ```
3. 根据工艺需求调整顶部开关参数（如模板模式、基准类型、卡尺参数、毛刺/凹陷及超边/漏铜公差）。
4. 按 `F5` 运行：
   - 默认 `UseInteractiveDraw := true`，程序会在示教图窗口中依次提示手画 **模板 ROI → 基准 ROI → 检测 ROI**（右键确认）。
   - 如需固定坐标批量复用，可将手画得到的 ROI 参数填入预设坐标区，并将 `UseInteractiveDraw` 设为 `false`。

## 核心流程与原 C# 方法对照

| 阶段 | 原 C# 方法 | 核心 Halcon 算子流水线 |
| :--- | :--- | :--- |
| 1. 图像读取与灰度化 | `BitmapToGrayHImage` | `read_image` → `rgb1_to_gray` |
| 2. 模板示教 | `Teach` / `ExtractOuterContourPoints` / `TeachFromOuterContourPoints` | **外轮廓模式**：`gen_rectangle2` → `reduce_domain` → `edges_sub_pix('canny')` → `select_shape_xld('contlength')` → `create_shape_model_xld` → `set_shape_model_origin`<br>**灰度模式**：`create_shape_model`<br>**基准回匹配**：`find_shape_model` |
| 3. 模板匹配与 ROI 跟随 | `TestTemplateMatch` / `Inspect` / `TransformRotRect` | （可选搜索区 `reduce_domain`）→ `find_shape_model` → `vector_angle_to_rigid` → `affine_trans_point_2d` |
| 4. 直线基准拟合 | `FitLineInRotRoi(..., false)` / `MergeLineFits` | `create_metrology_model` → `add_metrology_object_line_measure` → `apply_metrology_model` → `get_metrology_object_measures` →（可选双 ROI 合并）→ `fit_line_contour_xld('tukey')` |
| 5. 圆基准 / 圆点基准拟合 | `FitCircleInRoi` / `TryMeasureRadialCircleEdge` / `TryFitCircleStable` | 360° 径向 `gen_measure_rectangle2` → `measure_pos('all')` → 取最外侧边缘点 → `fit_circle_contour_xld('algebraic')` → 双圆心连线或单圆心点 |
| 6. 检测边鲁棒拟合 | `FitLineInRotRoi(..., true)` / `TryFitLineByNormalRatio` | Metrology 找边点 + 正常点比例截尾 TLS（Total Least Squares）正交回归拟合（4 轮迭代剔除毛刺/凹陷离群点） |
| 7. 缺陷与距离判定 | `EvaluateDetectItem` / `EvaluateOverallDistance` / `ComputeAngleReference` | 有向点线距离 + 连续异常点数判定**毛刺/凹陷**；中位点或圆心距离判定**超边/漏铜**；角差归一化计算 |

## 相对原 C# 代码的两处修正说明

1. **双基准 ROI 合并变换标志修正**：原 C# 代码在合并 `PairRole == 1` 的配对基准 ROI 时误用了 `flag`（外部公差开关）而非 `flag2`（模板匹配成功标志），本脚本已修正为使用 `HasMatchTransform`。
2. **角度正方向统一为 Halcon 原生约定**：本脚本统一采用 Halcon 原生逆时针 `Phi`（`dRow = -sin(Phi), dCol = cos(Phi)`），与 `draw_rectangle2`、`gen_rectangle2`、`gen_measure_rectangle2` 完全一致，避免倾斜 ROI 或径向找圆卡尺出现镜像偏差。
