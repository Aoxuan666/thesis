using System;
using System.Collections.Generic;
using System.Globalization;

namespace Zm910aHostSimulator.Simulation
{
    /// <summary>单点 9+5 标定计划与物理真值定义。</summary>
    public sealed class CalibrationPointSpec
    {
        public int PointNumber { get; set; }
        public string Kind { get; set; } // "translation" | "rotation"
        public string Tag { get; set; }  // P1..P9, R1..R5
        public bool SharedOrigin { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double OffsetR { get; set; }
        public double MachineX { get; set; }
        public double MachineY { get; set; }
        public double MachineR { get; set; }
        public double ImageColumn { get; set; }
        public double ImageRow { get; set; }
        public double ImageAngleDegrees { get; set; }
        public double DrawAngleDegrees { get; set; }
        public string FileName { get; set; }
    }

    /// <summary>单块模拟 PCB 子板的像素位姿与坏板标记定义。</summary>
    public sealed class SyntheticBoardSpec
    {
        public int BoardIndex { get; set; }
        public double CenterColumn { get; set; }
        public double CenterRow { get; set; }
        /// <summary>HALCON 图像坐标系逆时针角（deg）。GDI+ 绘制时取负值。</summary>
        public double ImageAngleDegrees { get; set; }
        public bool HasManualMark { get; set; }
        public bool HasRectangularLabel { get; set; }
    }

    /// <summary>单个生产检测模拟场景定义。</summary>
    public sealed class InspectionSceneSpec
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public string FileName { get; set; }
        public string ExpectedErrorCode { get; set; }
        public bool ExpectedPass { get; set; }
        public int ExpectedBoardCount { get; set; }
        public double SuggestedCurrentRLeft { get; set; }
        public double SuggestedCurrentRRight { get; set; }
        public string Description { get; set; }
        public List<SyntheticBoardSpec> Boards { get; set; }
    }

    /// <summary>吸嘴物理标定与示教真值配置。</summary>
    public sealed class NozzlePhysicalModel
    {
        public string Nozzle { get; set; } // "Left" | "Right"
        public string AxisR { get; set; }  // "R1" | "R2"
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double OriginR { get; set; }
        public double StepX { get; set; }
        public double StepY { get; set; }
        public double StepR { get; set; }

        // 0° 共享中心原点时，标定特征中心相对于旋转中心的像素偏心向量 (localX, localY)
        public double LocalEccentricityColPx { get; set; }
        public double LocalEccentricityRowPx { get; set; }

        public double RotationCenterColPx { get; set; }
        public double RotationCenterRowPx { get; set; }

        // 示教基准机械坐标与对应第 1 号基准板图像位姿
        public double TeachMachineX { get; set; }
        public double TeachMachineY { get; set; }
        public double TeachMachineR { get; set; }
        public double TeachImageColumn { get; set; }
        public double TeachImageRow { get; set; }
        public double TeachImageAngleDegrees { get; set; }
    }

    /// <summary>
    /// ZM910A 全链路物理仿真模型：统一驱动 14 点标定图、示教图、生产检测图与内置虚拟视觉端数学计算。
    /// 保证生成的图像资源包经真实 HALCON 与 9+5 求解器求解后可达到极低残差（优秀级）与完全一致的物理坐标。
    /// </summary>
    public sealed class SimulationScenarioConfig
    {
        public int ImageWidth { get; set; } = 1280;
        public int ImageHeight { get; set; } = 960;

        // 固定顶部相机标定原点参考像素中心
        public double ReferenceColumn { get; set; } = 640.0;
        public double ReferenceRow { get; set; } = 480.0;

        // 真实固定相机仿射矩阵：deltaPixel = M * deltaStage（单位 px/mm，含约 2° 安装小倾角）
        // resolutionX ≈ 0.35066 mm/px, resolutionY ≈ 0.35179 mm/px
        public double M11 { get; set; } = 2.850;
        public double M12 { get; set; } = 0.120;
        public double M21 { get; set; } = -0.100;
        public double M22 { get; set; } = 2.840;

        // HALCON 图像角与机械 R 角方向系数（GDI+ 顺时针 RotateTransform(+r) => HALCON 逆时针 angle = -r）
        public int RotationDirectionMultiplier { get; set; } = -1;

        // 单块 PCB 子板几何尺寸（像素）及内部检测 ROI 相对偏移
        public double BoardWidthPx { get; set; } = 250.0;
        public double BoardHeightPx { get; set; } = 190.0;
        public double DetectionRoiOffsetColPx { get; set; } = 0.0;
        public double DetectionRoiOffsetRowPx { get; set; } = 6.0;
        public double DetectionRoiHalfWidthPx { get; set; } = 74.0;
        public double DetectionRoiHalfHeightPx { get; set; } = 46.0;

        public NozzlePhysicalModel LeftNozzle { get; set; }
        public NozzlePhysicalModel RightNozzle { get; set; }

        public double ResolutionXMmPerPx
        {
            get { return 1.0 / Math.Sqrt(M11 * M11 + M21 * M21); }
        }

        public double ResolutionYMmPerPx
        {
            get { return 1.0 / Math.Sqrt(M12 * M12 + M22 * M22); }
        }

        public static SimulationScenarioConfig CreateDefault()
        {
            SimulationScenarioConfig cfg = new SimulationScenarioConfig();

            cfg.LeftNozzle = new NozzlePhysicalModel
            {
                Nozzle = "Left",
                AxisR = "R1",
                OriginX = 650.000,
                OriginY = 210.000,
                OriginR = 0.000,
                StepX = 70.000,
                StepY = 70.000,
                StepR = 15.000,
                LocalEccentricityColPx = 36.0,
                LocalEccentricityRowPx = -22.0,
                RotationCenterColPx = cfg.ReferenceColumn - 36.0,
                RotationCenterRowPx = cfg.ReferenceRow + 22.0,
                TeachImageColumn = 310.0,
                TeachImageRow = 290.0,
                TeachImageAngleDegrees = 0.0
            };

            cfg.RightNozzle = new NozzlePhysicalModel
            {
                Nozzle = "Right",
                AxisR = "R2",
                OriginX = 581.500,
                OriginY = 210.400,
                OriginR = 0.000,
                StepX = 70.000,
                StepY = 70.000,
                StepR = 15.000,
                LocalEccentricityColPx = -28.0,
                LocalEccentricityRowPx = 24.0,
                RotationCenterColPx = cfg.ReferenceColumn + 28.0,
                RotationCenterRowPx = cfg.ReferenceRow - 24.0,
                TeachImageColumn = 310.0,
                TeachImageRow = 290.0,
                TeachImageAngleDegrees = 0.0
            };

            // 由标定真值矩阵反算基准 1 号板对应的示教机械坐标（外加物理吸嘴取料偏置，便于核对）
            double lx, ly;
            cfg.ImageToStage(cfg.LeftNozzle, cfg.LeftNozzle.TeachImageColumn, cfg.LeftNozzle.TeachImageRow, out lx, out ly);
            cfg.LeftNozzle.TeachMachineX = Math.Round(lx + 5.0, 3);
            cfg.LeftNozzle.TeachMachineY = Math.Round(ly - 3.0, 3);
            cfg.LeftNozzle.TeachMachineR = 0.000;

            double rx, ry;
            cfg.ImageToStage(cfg.RightNozzle, cfg.RightNozzle.TeachImageColumn, cfg.RightNozzle.TeachImageRow, out rx, out ry);
            cfg.RightNozzle.TeachMachineX = Math.Round(rx + 5.0, 3);
            cfg.RightNozzle.TeachMachineY = Math.Round(ry - 3.0, 3);
            cfg.RightNozzle.TeachMachineR = 0.000;

            return cfg;
        }

        public NozzlePhysicalModel GetNozzle(string nozzle)
        {
            return string.Equals(nozzle, "Right", StringComparison.OrdinalIgnoreCase)
                ? RightNozzle
                : LeftNozzle;
        }

        public void StageDeltaToImage(double deltaX, double deltaY, out double col, out double row)
        {
            col = ReferenceColumn + M11 * deltaX + M12 * deltaY;
            row = ReferenceRow + M21 * deltaX + M22 * deltaY;
        }

        public void ImageToStage(NozzlePhysicalModel nozzle, double col, double row, out double stageX, out double stageY)
        {
            double det = M11 * M22 - M12 * M21;
            double dc = col - ReferenceColumn;
            double dr = row - ReferenceRow;
            double dx = (M22 * dc - M12 * dr) / det;
            double dy = (-M21 * dc + M11 * dr) / det;
            stageX = nozzle.OriginX + dx;
            stageY = nozzle.OriginY + dy;
        }

        /// <summary>
        /// 计算标定刚体旋转在图像坐标系中的精确位置（与 RotationCalibrationSolver.FitRigidCenter 完全一致）。
        /// 图像坐标系（Column 向右、Row 向下）中逆时针角 phi = direction * machineR：
        ///   col = C_col + cos(phi)*localX + sin(phi)*localY
        ///   row = C_row - sin(phi)*localX + cos(phi)*localY
        /// </summary>
        public void ComputeRotationPointImagePose(
            NozzlePhysicalModel nozzle,
            double machineR,
            out double col,
            out double row,
            out double halconImageAngleDeg,
            out double gdiDrawAngleDeg)
        {
            double phiRad = (RotationDirectionMultiplier * machineR) * Math.PI / 180.0;
            double cos = Math.Cos(phiRad);
            double sin = Math.Sin(phiRad);

            col = nozzle.RotationCenterColPx + cos * nozzle.LocalEccentricityColPx + sin * nozzle.LocalEccentricityRowPx;
            row = nozzle.RotationCenterRowPx - sin * nozzle.LocalEccentricityColPx + cos * nozzle.LocalEccentricityRowPx;

            halconImageAngleDeg = RotationDirectionMultiplier * machineR;
            gdiDrawAngleDeg = -halconImageAngleDeg;
        }

        /// <summary>生成指定吸嘴标准 9+5（14点）标定计划及每一帧图像的真值坐标。</summary>
        public List<CalibrationPointSpec> BuildCalibrationPlan(NozzlePhysicalModel nozzle)
        {
            List<CalibrationPointSpec> list = new List<CalibrationPointSpec>(14);
            string sidePrefix = string.Equals(nozzle.Nozzle, "Right", StringComparison.OrdinalIgnoreCase) ? "R" : "L";

            // 1..9 蛇形 3x3 平移路径（与 Station CalibrationPlan.Create 完全一致）
            double[,] xy =
            {
                { -nozzle.StepX, -nozzle.StepY }, { 0.0, -nozzle.StepY }, { nozzle.StepX, -nozzle.StepY },
                { nozzle.StepX, 0.0 },            { 0.0, 0.0 },           { -nozzle.StepX, 0.0 },
                { -nozzle.StepX, nozzle.StepY },  { 0.0, nozzle.StepY },  { nozzle.StepX, nozzle.StepY }
            };

            for (int i = 0; i < 9; i++)
            {
                double ox = xy[i, 0];
                double oy = xy[i, 1];
                double col, row;
                StageDeltaToImage(ox, oy, out col, out row);
                int pt = i + 1;
                list.Add(new CalibrationPointSpec
                {
                    PointNumber = pt,
                    Kind = "translation",
                    Tag = "P" + pt,
                    SharedOrigin = pt == 5,
                    OffsetX = ox,
                    OffsetY = oy,
                    OffsetR = 0.0,
                    MachineX = Math.Round(nozzle.OriginX + ox, 3),
                    MachineY = Math.Round(nozzle.OriginY + oy, 3),
                    MachineR = Math.Round(nozzle.OriginR, 3),
                    ImageColumn = Math.Round(col, 3),
                    ImageRow = Math.Round(row, 3),
                    ImageAngleDegrees = 0.0,
                    DrawAngleDegrees = 0.0,
                    FileName = string.Format(CultureInfo.InvariantCulture, "cal_{0}_{1:00}_T{2}.png", sidePrefix, pt, pt)
                });
            }

            // 10..14 五点旋转路径（点 12 与点 5 共享 0° 中心原点）
            double[] rotations = { -2.0 * nozzle.StepR, -nozzle.StepR, 0.0, nozzle.StepR, 2.0 * nozzle.StepR };
            for (int i = 0; i < 5; i++)
            {
                double or = rotations[i];
                double machineR = Math.Round(nozzle.OriginR + or, 3);
                double col, row, imageAngle, drawAngle;
                ComputeRotationPointImagePose(nozzle, machineR, out col, out row, out imageAngle, out drawAngle);
                int pt = 10 + i;
                list.Add(new CalibrationPointSpec
                {
                    PointNumber = pt,
                    Kind = "rotation",
                    Tag = "R" + (i + 1),
                    SharedOrigin = pt == 12,
                    OffsetX = 0.0,
                    OffsetY = 0.0,
                    OffsetR = or,
                    MachineX = Math.Round(nozzle.OriginX, 3),
                    MachineY = Math.Round(nozzle.OriginY, 3),
                    MachineR = machineR,
                    ImageColumn = Math.Round(col, 3),
                    ImageRow = Math.Round(row, 3),
                    ImageAngleDegrees = Math.Round(imageAngle, 3),
                    DrawAngleDegrees = Math.Round(drawAngle, 3),
                    FileName = string.Format(CultureInfo.InvariantCulture, "cal_{0}_{1:00}_R{2}.png", sidePrefix, pt, i + 1)
                });
            }

            return list;
        }

        /// <summary>构建 6 连板标准参考网格（用于定位模板与示教基准）。</summary>
        public List<SyntheticBoardSpec> BuildNominalSixBoards()
        {
            double[] cols = { 310.0, 640.0, 970.0 };
            double[] rows = { 290.0, 670.0 };
            List<SyntheticBoardSpec> boards = new List<SyntheticBoardSpec>(6);
            int idx = 1;
            for (int r = 0; r < rows.Length; r++)
            {
                for (int c = 0; c < cols.Length; c++)
                {
                    boards.Add(new SyntheticBoardSpec
                    {
                        BoardIndex = idx++,
                        CenterColumn = cols[c],
                        CenterRow = rows[r],
                        ImageAngleDegrees = 0.0,
                        HasManualMark = false,
                        HasRectangularLabel = true
                    });
                }
            }
            return boards;
        }

        /// <summary>构建 5 大生产检测模拟场景。</summary>
        public List<InspectionSceneSpec> BuildInspectionScenes()
        {
            List<InspectionSceneSpec> scenes = new List<InspectionSceneSpec>();

            // 场景 1：6 板全 OK（微偏转 + 矩形白标签被自动过滤）
            scenes.Add(new InspectionSceneSpec
            {
                Key = "insp_ok_6",
                DisplayName = "生产场景1 · 6板全OK正常来料 (NONE)",
                FileName = "insp_01_all_ok_6boards.png",
                ExpectedErrorCode = "NONE",
                ExpectedPass = true,
                ExpectedBoardCount = 6,
                SuggestedCurrentRLeft = 12.500,
                SuggestedCurrentRRight = -3.200,
                Description = "6 块 PCB 均完整无人工坏板标记（每板带矩形白条码标签用于验证矩形过滤不误报），略有真实来料位姿抖动。",
                Boards = new List<SyntheticBoardSpec>
                {
                    new SyntheticBoardSpec { BoardIndex = 1, CenterColumn = 314.0, CenterRow = 286.0, ImageAngleDegrees = -2.4, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 2, CenterColumn = 636.0, CenterRow = 294.0, ImageAngleDegrees = 3.1, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 3, CenterColumn = 975.0, CenterRow = 288.0, ImageAngleDegrees = -1.8, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 4, CenterColumn = 305.0, CenterRow = 674.0, ImageAngleDegrees = 4.2, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 5, CenterColumn = 644.0, CenterRow = 666.0, ImageAngleDegrees = -3.5, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 6, CenterColumn = 966.0, CenterRow = 673.0, ImageAngleDegrees = 1.9, HasManualMark = false, HasRectangularLabel = true }
                }
            });

            // 场景 2：6 板含人工坏板白叉（第 2、5 号板 NG）
            scenes.Add(new InspectionSceneSpec
            {
                Key = "insp_ng_mark",
                DisplayName = "生产场景2 · 6板含人工坏板白叉 (MANUAL_MARK_FOUND)",
                FileName = "insp_02_manual_mark_ng_6boards.png",
                ExpectedErrorCode = "MANUAL_MARK_FOUND",
                ExpectedPass = false,
                ExpectedBoardCount = 6,
                SuggestedCurrentRLeft = 12.500,
                SuggestedCurrentRRight = -3.200,
                Description = "第 2 号板与第 5 号板检测 ROI 内绘有高对比白色人工打叉标记（应检出 NG），其余 4 块正常板含矩形标签（应为 OK）。",
                Boards = new List<SyntheticBoardSpec>
                {
                    new SyntheticBoardSpec { BoardIndex = 1, CenterColumn = 312.0, CenterRow = 291.0, ImageAngleDegrees = 1.5, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 2, CenterColumn = 642.0, CenterRow = 287.0, ImageAngleDegrees = -2.8, HasManualMark = true, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 3, CenterColumn = 968.0, CenterRow = 293.0, ImageAngleDegrees = 2.2, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 4, CenterColumn = 308.0, CenterRow = 668.0, ImageAngleDegrees = -1.6, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 5, CenterColumn = 638.0, CenterRow = 674.0, ImageAngleDegrees = 3.6, HasManualMark = true, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 6, CenterColumn = 974.0, CenterRow = 669.0, ImageAngleDegrees = -2.1, HasManualMark = false, HasRectangularLabel = true }
                }
            });

            // 场景 3：缺 1 块板（实际 5 块 vs 期望 6 块 -> BOARD_COUNT_MISMATCH）
            scenes.Add(new InspectionSceneSpec
            {
                Key = "insp_mismatch_5",
                DisplayName = "生产场景3 · 缺板5块数量不符 (BOARD_COUNT_MISMATCH)",
                FileName = "insp_03_missing_board_5boards.png",
                ExpectedErrorCode = "BOARD_COUNT_MISMATCH",
                ExpectedPass = false,
                ExpectedBoardCount = 6,
                SuggestedCurrentRLeft = 12.500,
                SuggestedCurrentRRight = -3.200,
                Description = "仅放 5 块 PCB（左下角缺料），用于验证 BOARD_COUNT_MISMATCH 且视觉仍完整返回剩余 5 块板有效坐标。",
                Boards = new List<SyntheticBoardSpec>
                {
                    new SyntheticBoardSpec { BoardIndex = 1, CenterColumn = 310.0, CenterRow = 290.0, ImageAngleDegrees = -1.2, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 2, CenterColumn = 640.0, CenterRow = 292.0, ImageAngleDegrees = 2.0, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 3, CenterColumn = 970.0, CenterRow = 289.0, ImageAngleDegrees = -0.8, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 4, CenterColumn = 642.0, CenterRow = 670.0, ImageAngleDegrees = 1.6, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 5, CenterColumn = 969.0, CenterRow = 672.0, ImageAngleDegrees = -2.5, HasManualMark = false, HasRectangularLabel = true }
                }
            });

            // 场景 4：空皮带（0 块板 -> NO_MATERIAL, pass=true）
            scenes.Add(new InspectionSceneSpec
            {
                Key = "insp_empty_0",
                DisplayName = "生产场景4 · 空皮带无来料 (NO_MATERIAL)",
                FileName = "insp_04_empty_belt_0boards.png",
                ExpectedErrorCode = "NO_MATERIAL",
                ExpectedPass = true,
                ExpectedBoardCount = 6,
                SuggestedCurrentRLeft = 12.500,
                SuggestedCurrentRRight = -3.200,
                Description = "视野内无 PCB 来料，仅深色输送皮带背景，用于验证空料返回 NO_MATERIAL 且 pass=true 自动放行。",
                Boards = new List<SyntheticBoardSpec>()
            });

            // 场景 5：大角度偏转 + 跨 ±180° 连续 R 轴验证
            scenes.Add(new InspectionSceneSpec
            {
                Key = "insp_large_angle",
                DisplayName = "生产场景5 · 6板大角度偏转 + 跨±180°连续R角验证",
                FileName = "insp_05_large_angle_6boards.png",
                ExpectedErrorCode = "NONE",
                ExpectedPass = true,
                ExpectedBoardCount = 6,
                SuggestedCurrentRLeft = 175.000,
                SuggestedCurrentRRight = -176.000,
                Description = "6 块 PCB 含 -22°~+24° 较大旋转偏角，配合 currentRLeft=+175° / currentRRight=-176° 验证双 R 连续坐标系与旋转中心偏心补偿。",
                Boards = new List<SyntheticBoardSpec>
                {
                    new SyntheticBoardSpec { BoardIndex = 1, CenterColumn = 318.0, CenterRow = 296.0, ImageAngleDegrees = -18.5, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 2, CenterColumn = 632.0, CenterRow = 284.0, ImageAngleDegrees = 16.0, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 3, CenterColumn = 964.0, CenterRow = 295.0, ImageAngleDegrees = -12.5, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 4, CenterColumn = 315.0, CenterRow = 665.0, ImageAngleDegrees = 21.0, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 5, CenterColumn = 648.0, CenterRow = 676.0, ImageAngleDegrees = -22.0, HasManualMark = false, HasRectangularLabel = true },
                    new SyntheticBoardSpec { BoardIndex = 6, CenterColumn = 962.0, CenterRow = 664.0, ImageAngleDegrees = 14.5, HasManualMark = false, HasRectangularLabel = true }
                }
            });

            return scenes;
        }
    }
}
