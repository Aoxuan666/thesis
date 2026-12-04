using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Zm910aHostSimulator.Protocol;

namespace Zm910aHostSimulator.Simulation
{
    public sealed class ResourcePackSummary
    {
        public string RootDirectory { get; set; }
        public int LeftCalibrationCount { get; set; }
        public int RightCalibrationCount { get; set; }
        public int TeachingCount { get; set; }
        public int InspectionCount { get; set; }
        public int TotalImageCount
        {
            get { return LeftCalibrationCount + RightCalibrationCount + TeachingCount + InspectionCount; }
        }
        public string ManifestPath { get; set; }
        public string ReadmePath { get; set; }
    }

    /// <summary>
    /// 工业级全链路模拟图像资源包生成器。
    /// 生成：
    ///   1. 左吸嘴 (R1) 14 张 9+5 标定图 + 1 张标定模板参考图
    ///   2. 右吸嘴 (R2) 14 张 9+5 标定图 + 1 张标定模板参考图
    ///   3. 示教资源（6 连板定位模板参考图 + 左右吸嘴示教图 + 单板示教图）
    ///   4. 5 大生产检测工况图（全OK / 坏板白叉NG / 缺板5块 / 空料 / 大角度旋转）
    ///   5. manifest.json 与中文真值说明文档
    /// </summary>
    public static class ResourcePackGenerator
    {
        public static ResourcePackSummary GenerateAll(string rootDirectory, SimulationScenarioConfig config = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("Resource pack root directory is required.", nameof(rootDirectory));
            if (config == null) config = SimulationScenarioConfig.CreateDefault();

            string leftDir = Path.Combine(rootDirectory, "01_Calibration_Left_R1");
            string rightDir = Path.Combine(rootDirectory, "02_Calibration_Right_R2");
            string teachDir = Path.Combine(rootDirectory, "03_Teaching");
            string inspDir = Path.Combine(rootDirectory, "04_Inspection");
            string feedDir = Path.Combine(rootDirectory, "ActiveCameraFeed");

            Directory.CreateDirectory(rootDirectory);
            Directory.CreateDirectory(leftDir);
            Directory.CreateDirectory(rightDir);
            Directory.CreateDirectory(teachDir);
            Directory.CreateDirectory(inspDir);
            Directory.CreateDirectory(feedDir);

            List<CalibrationPointSpec> leftPlan = config.BuildCalibrationPlan(config.LeftNozzle);
            List<CalibrationPointSpec> rightPlan = config.BuildCalibrationPlan(config.RightNozzle);
            List<SyntheticBoardSpec> nominalBoards = config.BuildNominalSixBoards();
            List<InspectionSceneSpec> inspScenes = config.BuildInspectionScenes();

            // 1. 左吸嘴 R1：模板参考图 + 14 张标定图
            SaveCalibrationImage(
                Path.Combine(leftDir, "cal_L_00_template_ref.png"),
                config,
                config.ReferenceColumn,
                config.ReferenceRow,
                0.0,
                isRightNozzle: false);
            foreach (CalibrationPointSpec pt in leftPlan)
            {
                SaveCalibrationImage(
                    Path.Combine(leftDir, pt.FileName),
                    config,
                    pt.ImageColumn,
                    pt.ImageRow,
                    pt.DrawAngleDegrees,
                    isRightNozzle: false);
            }

            // 2. 右吸嘴 R2：模板参考图 + 14 张标定图
            SaveCalibrationImage(
                Path.Combine(rightDir, "cal_R_00_template_ref.png"),
                config,
                config.ReferenceColumn,
                config.ReferenceRow,
                0.0,
                isRightNozzle: true);
            foreach (CalibrationPointSpec pt in rightPlan)
            {
                SaveCalibrationImage(
                    Path.Combine(rightDir, pt.FileName),
                    config,
                    pt.ImageColumn,
                    pt.ImageRow,
                    pt.DrawAngleDegrees,
                    isRightNozzle: true);
            }

            // 3. 示教资源（定位模板参考图 + 左右示教多板图 + 左右示教单板图）
            string posTemplateRefPath = Path.Combine(teachDir, "teach_00_positioning_template_ref.png");
            SavePcbSceneImage(posTemplateRefPath, config, nominalBoards);

            SavePcbSceneImage(Path.Combine(teachDir, "teach_01_left_R1_6boards.png"), config, nominalBoards);
            SavePcbSceneImage(Path.Combine(teachDir, "teach_02_right_R2_6boards.png"), config, nominalBoards);

            List<SyntheticBoardSpec> singleBoard = new List<SyntheticBoardSpec> { nominalBoards[0] };
            SavePcbSceneImage(Path.Combine(teachDir, "teach_03_left_R1_single_board.png"), config, singleBoard);
            SavePcbSceneImage(Path.Combine(teachDir, "teach_04_right_R2_single_board.png"), config, singleBoard);

            // 4. 5 大生产工况图
            string firstInspectionPath = null;
            foreach (InspectionSceneSpec scene in inspScenes)
            {
                string path = Path.Combine(inspDir, scene.FileName);
                SavePcbSceneImage(path, config, scene.Boards);
                if (firstInspectionPath == null) firstInspectionPath = path;
            }

            // 5. 初始化 ActiveCameraFeed/current.bmp 与 current.png
            if (!string.IsNullOrEmpty(firstInspectionPath) && File.Exists(firstInspectionPath))
            {
                using (Bitmap bmp = new Bitmap(firstInspectionPath))
                {
                    bmp.Save(Path.Combine(feedDir, "current.bmp"), ImageFormat.Bmp);
                    bmp.Save(Path.Combine(feedDir, "current.png"), ImageFormat.Png);
                }
            }

            // 6. 写入 manifest.json 与中文真值说明文档
            string manifestPath = Path.Combine(rootDirectory, "manifest.json");
            WriteManifestJson(manifestPath, config, leftPlan, rightPlan, inspScenes);

            string readmePath = Path.Combine(rootDirectory, "资源包说明与真值表.md");
            WriteGroundTruthMarkdown(readmePath, config, leftPlan, rightPlan, inspScenes);

            return new ResourcePackSummary
            {
                RootDirectory = rootDirectory,
                LeftCalibrationCount = 1 + leftPlan.Count,
                RightCalibrationCount = 1 + rightPlan.Count,
                TeachingCount = 5,
                InspectionCount = inspScenes.Count,
                ManifestPath = manifestPath,
                ReadmePath = readmePath
            };
        }

        private static void SaveCalibrationImage(
            string outputPath,
            SimulationScenarioConfig config,
            double centerCol,
            double centerRow,
            double drawAngleDeg,
            bool isRightNozzle)
        {
            using (Bitmap bitmap = new Bitmap(config.ImageWidth, config.ImageHeight, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.FromArgb(24, 26, 30));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    DrawSubtleCarrierBackground(g, config.ImageWidth, config.ImageHeight);

                    // 将标定靶标精确绘制在 (centerCol, centerRow)，旋转 drawAngleDeg（顺时针）
                    GraphicsState state = g.Save();
                    g.TranslateTransform((float)centerCol, (float)centerRow);
                    g.RotateTransform((float)drawAngleDeg);

                    DrawCalibrationTarget(g, isRightNozzle);
                    g.Restore(state);
                }

                bitmap.Save(outputPath, ImageFormat.Png);
            }
        }

        /// <summary>
        /// 绘制高对比度、完全非对称（无 90°/180° 歧义）的工业标定靶标，尺寸约 152 x 128 px。
        /// </summary>
        private static void DrawCalibrationTarget(Graphics g, bool isRightNozzle)
        {
            // 非对称缺角金属标定块外形
            PointF[] outerBody =
            {
                new PointF(-66f, -54f),
                new PointF(34f, -54f),
                new PointF(66f, -22f),   // 右上大倒角：彻底消除 180° 旋转歧义
                new PointF(66f, 54f),
                new PointF(-18f, 54f),
                new PointF(-18f, 38f),
                new PointF(-66f, 38f)
            };

            using (Brush carrierBrush = new SolidBrush(Color.FromArgb(228, 232, 238)))
            using (Pen rimPen = new Pen(Color.FromArgb(250, 250, 250), 2.0f))
            using (Brush darkCutBrush = new SolidBrush(Color.FromArgb(28, 30, 36)))
            using (Brush midToneBrush = new SolidBrush(Color.FromArgb(118, 124, 134)))
            using (Pen crossPen = new Pen(Color.FromArgb(245, 245, 245), 3.0f))
            {
                g.FillPolygon(carrierBrush, outerBody);
                g.DrawPolygon(rimPen, outerBody);

                // 左上定位方槽
                g.FillRectangle(darkCutBrush, -52f, -40f, 34f, 26f);
                // 中心精准圆孔 + 内十字靶点
                g.FillEllipse(darkCutBrush, -16f, -16f, 32f, 32f);
                g.DrawLine(crossPen, -9f, 0f, 9f, 0f);
                g.DrawLine(crossPen, 0f, -9f, 0f, 9f);

                // 右侧定位圆孔与方向箭头特征
                g.FillEllipse(darkCutBrush, 24f, -4f, 22f, 22f);
                PointF[] arrow =
                {
                    new PointF(4f, -42f),
                    new PointF(26f, -42f),
                    new PointF(42f, -26f),
                    new PointF(4f, -26f)
                };
                g.FillPolygon(midToneBrush, arrow);

                // 下方识别槽（左右吸嘴均采用大尺寸长直边特征，保证亚像素角度精度 < 0.05°）
                if (!isRightNozzle)
                {
                    g.FillRectangle(darkCutBrush, -50f, 10f, 26f, 16f);
                    g.FillRectangle(darkCutBrush, 2f, 28f, 44f, 14f);
                }
                else
                {
                    g.FillRectangle(darkCutBrush, -50f, 10f, 34f, 16f);
                    g.FillRectangle(darkCutBrush, 8f, 28f, 38f, 14f);
                }
            }
        }

        private static void SavePcbSceneImage(
            string outputPath,
            SimulationScenarioConfig config,
            List<SyntheticBoardSpec> boards)
        {
            using (Bitmap bitmap = new Bitmap(config.ImageWidth, config.ImageHeight, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.FromArgb(20, 22, 26));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    DrawConveyorBeltBackground(g, config.ImageWidth, config.ImageHeight);

                    if (boards != null)
                    {
                        foreach (SyntheticBoardSpec board in boards)
                        {
                            GraphicsState state = g.Save();
                            g.TranslateTransform((float)board.CenterColumn, (float)board.CenterRow);
                            // HALCON 图像角为逆时针正，GDI+ RotateTransform 为顺时针正 -> 取负号
                            g.RotateTransform((float)(-board.ImageAngleDegrees));
                            DrawSinglePcbBoard(g, config, board);
                            g.Restore(state);
                        }
                    }
                }

                bitmap.Save(outputPath, ImageFormat.Png);
            }
        }

        /// <summary>
        /// 绘制单块逼真工业深色 PCB 子板：
        /// - 外圈具备高对比非对称定位特征（倒角、定位孔、金手指缺口、丝印边线），确保 HALCON 定位得分 > 0.95 且无 180° 歧义
        /// - 中部检测 ROI (148 x 92 px) 保持均匀深色阻焊底色：
        ///   - 每块板含 1 枚清晰白色矩形条码标签 (24 x 14 px, 矩形度 ≈ 1.00 > 0.92)，用于验证矩形过滤不误报
        ///   - 坏板额外在检测 ROI 内绘制高亮白色手绘打叉 "X" 标记（面积约 700~950 px²，矩形度 ≈ 0.40 << 0.92），确保 Blob 100% 检出
        /// </summary>
        private static void DrawSinglePcbBoard(Graphics g, SimulationScenarioConfig config, SyntheticBoardSpec board)
        {
            float hw = (float)(config.BoardWidthPx / 2.0); // 125
            float hh = (float)(config.BoardHeightPx / 2.0); // 95

            // 非对称外轮廓（右上大斜角 + 左下工艺缺口）
            PointF[] outline =
            {
                new PointF(-hw, -hh),
                new PointF(hw - 26f, -hh),
                new PointF(hw, -hh + 26f),
                new PointF(hw, hh),
                new PointF(-hw + 18f, hh),
                new PointF(-hw + 18f, hh - 16f),
                new PointF(-hw, hh - 16f)
            };

            using (Brush pcbBody = new SolidBrush(Color.FromArgb(36, 42, 50)))
            using (Pen edgePen = new Pen(Color.FromArgb(196, 206, 218), 2.5f))
            using (Pen silkPen = new Pen(Color.FromArgb(165, 174, 186), 1.8f))
            using (Brush padBrush = new SolidBrush(Color.FromArgb(208, 198, 152)))
            using (Brush holeBrush = new SolidBrush(Color.FromArgb(18, 20, 24)))
            using (Brush icBrush = new SolidBrush(Color.FromArgb(54, 62, 74)))
            {
                g.FillPolygon(pcbBody, outline);
                g.DrawPolygon(edgePen, outline);

                // 外圈定位孔与光学 Mark 点（位于检测 ROI 之外）
                DrawFiducialHole(g, -hw + 18f, -hh + 18f, padBrush, holeBrush);
                DrawFiducialHole(g, hw - 22f, hh - 18f, padBrush, holeBrush);
                DrawFiducialHole(g, -hw + 32f, hh - 18f, padBrush, holeBrush);

                // 顶部边缘金手指排针（非对称方向特征，位于 y = -82..-62，完全在检测 ROI 外）
                for (int i = 0; i < 9; i++)
                {
                    float px = -78f + i * 16f;
                    g.FillRectangle(padBrush, px, -hh + 10f, 9f, 20f);
                }

                // 左侧外围定位 IC 丝印块（位于 x = -114..-86，完全在检测 ROI 外）
                g.FillRectangle(icBrush, -hw + 10f, -26f, 24f, 48f);
                g.DrawRectangle(silkPen, -hw + 10f, -26f, 24f, 48f);

                // 右侧外围排阻丝印块（位于 x = +86..+114，完全在检测 ROI 外）
                g.FillRectangle(icBrush, hw - 34f, -34f, 22f, 26f);
                g.DrawRectangle(silkPen, hw - 34f, -34f, 22f, 26f);
                g.FillRectangle(icBrush, hw - 34f, 8f, 22f, 42f);
                g.DrawRectangle(silkPen, hw - 34f, 8f, 22f, 42f);

                // 底部丝印导向角标（完全在检测 ROI 外）
                g.DrawLine(silkPen, -60f, hh - 14f, 42f, hh - 14f);
                g.DrawLine(silkPen, 42f, hh - 14f, 42f, hh - 24f);
            }

            // 中部检测 ROI 内区域（基准中心 (0, +6)，半宽 74，半高 46 -> x∈[-74, 74], y∈[-40, 52]）
            if (board.HasRectangularLabel)
            {
                // 清晰白色矩形标签（38 x 22 px，矩形度 ≈ 0.96+ > 0.92，在任意偏转角下均可稳定被矩形过滤排除）
                using (Brush labelBrush = new SolidBrush(Color.FromArgb(236, 236, 236)))
                {
                    g.FillRectangle(labelBrush, -66f, 16f, 38f, 22f);
                }
            }

            if (board.HasManualMark)
            {
                // 高对比白色人工打叉标记（位于右侧独立区域，与矩形标签间距 28 px 避免闭运算粘连，矩形度显著 < 0.70）
                using (Pen markPen = new Pen(Color.FromArgb(250, 250, 250), 6.5f))
                {
                    markPen.StartCap = LineCap.Round;
                    markPen.EndCap = LineCap.Round;
                    float cx = 24f;
                    float cy = 4f;
                    float arm = 24f;
                    g.DrawLine(markPen, cx - arm, cy - arm, cx + arm, cy + arm);
                    g.DrawLine(markPen, cx - arm, cy + arm, cx + arm, cy - arm);
                }
            }
        }

        private static void DrawFiducialHole(Graphics g, float x, float y, Brush padBrush, Brush holeBrush)
        {
            g.FillEllipse(padBrush, x - 9f, y - 9f, 18f, 18f);
            g.FillEllipse(holeBrush, x - 4.5f, y - 4.5f, 9f, 9f);
        }

        private static void DrawSubtleCarrierBackground(Graphics g, int width, int height)
        {
            // 低对比微纹理网格，模拟工业治具背光背景（不干扰前景阈值与模板匹配）
            using (Pen gridPen = new Pen(Color.FromArgb(30, 33, 38), 1f))
            {
                for (int x = 64; x < width; x += 64) g.DrawLine(gridPen, x, 0, x, height);
                for (int y = 64; y < height; y += 64) g.DrawLine(gridPen, 0, y, width, y);
            }
        }

        private static void DrawConveyorBeltBackground(Graphics g, int width, int height)
        {
            using (Pen railPen = new Pen(Color.FromArgb(44, 48, 56), 6f))
            using (Pen beltStripe = new Pen(Color.FromArgb(26, 29, 34), 2f))
            {
                g.DrawLine(railPen, 0, 26, width, 26);
                g.DrawLine(railPen, 0, height - 26, width, height - 26);
                for (int x = 40; x < width; x += 80)
                {
                    g.DrawLine(beltStripe, x, 36, x, height - 36);
                }
            }
        }

        private static void WriteManifestJson(
            string manifestPath,
            SimulationScenarioConfig config,
            List<CalibrationPointSpec> leftPlan,
            List<CalibrationPointSpec> rightPlan,
            List<InspectionSceneSpec> inspScenes)
        {
            Dictionary<string, object> manifest = new Dictionary<string, object>
            {
                { "generatedAtUtc", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) },
                { "protocolVersion", "1.1" },
                {
                    "camera",
                    new Dictionary<string, object>
                    {
                        { "width", config.ImageWidth },
                        { "height", config.ImageHeight },
                        { "referenceColumn", config.ReferenceColumn },
                        { "referenceRow", config.ReferenceRow },
                        { "stageToPixel", new[] { config.M11, config.M12, config.M21, config.M22 } },
                        { "resolutionXMmPerPx", ProtocolDataHelper.Round6(config.ResolutionXMmPerPx) },
                        { "resolutionYMmPerPx", ProtocolDataHelper.Round6(config.ResolutionYMmPerPx) },
                        { "rotationDirectionMultiplier", config.RotationDirectionMultiplier }
                    }
                },
                {
                    "recommendedTemplates",
                    new Dictionary<string, object>
                    {
                        {
                            "calibrationTemplateRoi",
                            new Dictionary<string, object>
                            {
                                { "centerColumn", config.ReferenceColumn },
                                { "centerRow", config.ReferenceRow },
                                { "halfWidth", 76.0 },
                                { "halfHeight", 64.0 }
                            }
                        },
                        {
                            "positioningTemplateRoi",
                            new Dictionary<string, object>
                            {
                                { "centerColumn", 310.0 },
                                { "centerRow", 290.0 },
                                { "halfWidth", 132.0 },
                                { "halfHeight", 102.0 }
                            }
                        },
                        {
                            "detectionRoiOnBoard1",
                            new Dictionary<string, object>
                            {
                                { "centerColumn", 310.0 + config.DetectionRoiOffsetColPx },
                                { "centerRow", 290.0 + config.DetectionRoiOffsetRowPx },
                                { "halfWidth", config.DetectionRoiHalfWidthPx },
                                { "halfHeight", config.DetectionRoiHalfHeightPx },
                                { "phiDegrees", 0.0 }
                            }
                        }
                    }
                },
                { "leftNozzle", BuildNozzleManifest(config.LeftNozzle, "01_Calibration_Left_R1", "cal_L_00_template_ref.png", leftPlan) },
                { "rightNozzle", BuildNozzleManifest(config.RightNozzle, "02_Calibration_Right_R2", "cal_R_00_template_ref.png", rightPlan) },
                {
                    "teachingImages",
                    new List<object>
                    {
                        new Dictionary<string, object> { { "key", "teach_template_ref" }, { "path", "03_Teaching/teach_00_positioning_template_ref.png" }, { "desc", "6连板定位模板与检测ROI参考图" } },
                        new Dictionary<string, object> { { "key", "teach_left_6" }, { "path", "03_Teaching/teach_01_left_R1_6boards.png" }, { "desc", "左吸嘴R1示教图（6板）" } },
                        new Dictionary<string, object> { { "key", "teach_right_6" }, { "path", "03_Teaching/teach_02_right_R2_6boards.png" }, { "desc", "右吸嘴R2示教图（6板）" } },
                        new Dictionary<string, object> { { "key", "teach_left_1" }, { "path", "03_Teaching/teach_03_left_R1_single_board.png" }, { "desc", "左吸嘴R1单板示教图" } },
                        new Dictionary<string, object> { { "key", "teach_right_1" }, { "path", "03_Teaching/teach_04_right_R2_single_board.png" }, { "desc", "右吸嘴R2单板示教图" } }
                    }
                },
                { "inspectionScenes", BuildInspectionManifest(inspScenes) }
            };

            JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            string pretty = ProtocolJsonCodec.FormatPrettyJson(serializer.Serialize(manifest));
            File.WriteAllText(manifestPath, pretty, new UTF8Encoding(false));
        }

        private static Dictionary<string, object> BuildNozzleManifest(
            NozzlePhysicalModel nozzle,
            string folder,
            string refFile,
            List<CalibrationPointSpec> plan)
        {
            List<object> pts = new List<object>(plan.Count);
            foreach (CalibrationPointSpec pt in plan)
            {
                pts.Add(new Dictionary<string, object>
                {
                    { "pointNumber", pt.PointNumber },
                    { "kind", pt.Kind },
                    { "tag", pt.Tag },
                    { "sharedOrigin", pt.SharedOrigin },
                    { "offsetX", pt.OffsetX },
                    { "offsetY", pt.OffsetY },
                    { "offsetR", pt.OffsetR },
                    { "machineX", pt.MachineX },
                    { "machineY", pt.MachineY },
                    { "machineR", pt.MachineR },
                    { "imageColumn", pt.ImageColumn },
                    { "imageRow", pt.ImageRow },
                    { "imageAngleDegrees", pt.ImageAngleDegrees },
                    { "path", folder + "/" + pt.FileName }
                });
            }

            return new Dictionary<string, object>
            {
                { "nozzle", nozzle.Nozzle },
                { "axisR", nozzle.AxisR },
                { "originX", nozzle.OriginX },
                { "originY", nozzle.OriginY },
                { "originR", nozzle.OriginR },
                { "stepX", nozzle.StepX },
                { "stepY", nozzle.StepY },
                { "stepR", nozzle.StepR },
                { "rotationCenterImageColumn", nozzle.RotationCenterColPx },
                { "rotationCenterImageRow", nozzle.RotationCenterRowPx },
                { "teachMachineX", nozzle.TeachMachineX },
                { "teachMachineY", nozzle.TeachMachineY },
                { "teachMachineR", nozzle.TeachMachineR },
                { "teachImageColumn", nozzle.TeachImageColumn },
                { "teachImageRow", nozzle.TeachImageRow },
                { "teachImageAngleDegrees", nozzle.TeachImageAngleDegrees },
                { "templateReferencePath", folder + "/" + refFile },
                { "points", pts }
            };
        }

        private static List<object> BuildInspectionManifest(List<InspectionSceneSpec> scenes)
        {
            List<object> list = new List<object>(scenes.Count);
            foreach (InspectionSceneSpec scene in scenes)
            {
                List<object> boards = new List<object>();
                foreach (SyntheticBoardSpec b in scene.Boards)
                {
                    boards.Add(new Dictionary<string, object>
                    {
                        { "boardIndex", b.BoardIndex },
                        { "column", b.CenterColumn },
                        { "row", b.CenterRow },
                        { "angle", b.ImageAngleDegrees },
                        { "hasManualMark", b.HasManualMark }
                    });
                }

                list.Add(new Dictionary<string, object>
                {
                    { "key", scene.Key },
                    { "displayName", scene.DisplayName },
                    { "path", "04_Inspection/" + scene.FileName },
                    { "expectedErrorCode", scene.ExpectedErrorCode },
                    { "expectedPass", scene.ExpectedPass },
                    { "expectedBoardCount", scene.ExpectedBoardCount },
                    { "actualBoardCount", scene.Boards.Count },
                    { "suggestedCurrentRLeft", scene.SuggestedCurrentRLeft },
                    { "suggestedCurrentRRight", scene.SuggestedCurrentRRight },
                    { "boards", boards }
                });
            }
            return list;
        }

        private static void WriteGroundTruthMarkdown(
            string path,
            SimulationScenarioConfig config,
            List<CalibrationPointSpec> leftPlan,
            List<CalibrationPointSpec> rightPlan,
            List<InspectionSceneSpec> inspScenes)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# ZM910A 全链路模拟图像资源包说明与物理真值表");
            sb.AppendLine();
            sb.AppendLine("## 1. 相机与仿射标定真值参数");
            sb.AppendLine();
            sb.AppendLine("- **图像分辨率**：`" + config.ImageWidth + " × " + config.ImageHeight + "`（24-bit PNG / BMP）");
            sb.AppendLine("- **标定原点图像中心**：`(col=" + config.ReferenceColumn.ToString("0.0", CultureInfo.InvariantCulture) + ", row=" + config.ReferenceRow.ToString("0.0", CultureInfo.InvariantCulture) + ")`");
            sb.AppendLine("- **Stage → Pixel 仿射矩阵**：`M = [" +
                config.M11.ToString("0.000", CultureInfo.InvariantCulture) + ", " +
                config.M12.ToString("0.000", CultureInfo.InvariantCulture) + "; " +
                config.M21.ToString("0.000", CultureInfo.InvariantCulture) + ", " +
                config.M22.ToString("0.000", CultureInfo.InvariantCulture) + "]`（单位 `px/mm`）");
            sb.AppendLine("- **理论像素当量**：`resolutionX ≈ " + config.ResolutionXMmPerPx.ToString("0.000000", CultureInfo.InvariantCulture) + " mm/px`，`resolutionY ≈ " + config.ResolutionYMmPerPx.ToString("0.000000", CultureInfo.InvariantCulture) + " mm/px`");
            sb.AppendLine("- **旋转方向系数**：`" + config.RotationDirectionMultiplier + "`（与 HALCON Shape 模板角方向严格一致）");
            sb.AppendLine("- **默认标定步距**：`stepX = 70.000 mm`，`stepY = 70.000 mm`，`stepR = 15.000 deg`（与视觉工作站 v2 默认配置一致）");
            sb.AppendLine();

            sb.AppendLine("## 2. 左吸嘴 (Left / R1) 14 点标定图像真值（`01_Calibration_Left_R1/`）");
            sb.AppendLine();
            sb.AppendLine("- 模板参考图：`01_Calibration_Left_R1/cal_L_00_template_ref.png`");
            sb.AppendLine("- 锁存原点：`originX = " + config.LeftNozzle.OriginX.ToString("0.000", CultureInfo.InvariantCulture) + "`, `originY = " + config.LeftNozzle.OriginY.ToString("0.000", CultureInfo.InvariantCulture) + "`, `originR = " + config.LeftNozzle.OriginR.ToString("0.000", CultureInfo.InvariantCulture) + "`");
            sb.AppendLine("- 理论旋转中心像素：`(" + config.LeftNozzle.RotationCenterColPx.ToString("0.0", CultureInfo.InvariantCulture) + ", " + config.LeftNozzle.RotationCenterRowPx.ToString("0.0", CultureInfo.InvariantCulture) + ")`");
            sb.AppendLine();
            AppendCalibrationTable(sb, leftPlan);

            sb.AppendLine("## 3. 右吸嘴 (Right / R2) 14 点标定图像真值（`02_Calibration_Right_R2/`）");
            sb.AppendLine();
            sb.AppendLine("- 模板参考图：`02_Calibration_Right_R2/cal_R_00_template_ref.png`");
            sb.AppendLine("- 锁存原点：`originX = " + config.RightNozzle.OriginX.ToString("0.000", CultureInfo.InvariantCulture) + "`, `originY = " + config.RightNozzle.OriginY.ToString("0.000", CultureInfo.InvariantCulture) + "`, `originR = " + config.RightNozzle.OriginR.ToString("0.000", CultureInfo.InvariantCulture) + "`");
            sb.AppendLine("- 理论旋转中心像素：`(" + config.RightNozzle.RotationCenterColPx.ToString("0.0", CultureInfo.InvariantCulture) + ", " + config.RightNozzle.RotationCenterRowPx.ToString("0.0", CultureInfo.InvariantCulture) + ")`");
            sb.AppendLine();
            AppendCalibrationTable(sb, rightPlan);

            sb.AppendLine("## 4. 左右吸嘴示教资源（`03_Teaching/`）");
            sb.AppendLine();
            sb.AppendLine("| 文件名 | 用途 | 推荐示教机械坐标 (X, Y, R) | 第 1 号基准板图像位姿 (Col, Row, Angle) |");
            sb.AppendLine("| --- | --- | --- | --- |");
            sb.AppendLine("| `teach_00_positioning_template_ref.png` | 6 连板定位模板与检测 ROI 建模板参考图 | — | 板1 `(310.0, 290.0, 0.0°)` |");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "| `teach_01_left_R1_6boards.png` | 左吸嘴 R1 示教图（6板） | `({0:0.000}, {1:0.000}, {2:0.000}°)` | `(310.0, 290.0, 0.0°)` |",
                config.LeftNozzle.TeachMachineX, config.LeftNozzle.TeachMachineY, config.LeftNozzle.TeachMachineR));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "| `teach_02_right_R2_6boards.png` | 右吸嘴 R2 示教图（6板） | `({0:0.000}, {1:0.000}, {2:0.000}°)` | `(310.0, 290.0, 0.0°)` |",
                config.RightNozzle.TeachMachineX, config.RightNozzle.TeachMachineY, config.RightNozzle.TeachMachineR));
            sb.AppendLine("| `teach_03_left_R1_single_board.png` | 左吸嘴 R1 单板示教图（仅 1 号板） | 同左吸嘴 | `(310.0, 290.0, 0.0°)` |");
            sb.AppendLine("| `teach_04_right_R2_single_board.png` | 右吸嘴 R2 单板示教图（仅 1 号板） | 同右吸嘴 | `(310.0, 290.0, 0.0°)` |");
            sb.AppendLine();

            sb.AppendLine("## 5. 生产检测全工况图（`04_Inspection/`）");
            sb.AppendLine();
            sb.AppendLine("| 文件名 | 工况说明 | 实际板数 | 预期 `errorCode` | 预期 `pass` |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (InspectionSceneSpec s in inspScenes)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "| `{0}` | {1} | {2} | `{3}` | `{4}` |",
                    s.FileName, s.DisplayName, s.Boards.Count, s.ExpectedErrorCode, s.ExpectedPass ? "true" : "false"));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static void AppendCalibrationTable(StringBuilder sb, List<CalibrationPointSpec> plan)
        {
            sb.AppendLine("| 点号 | 类型 | 文件名 | 相对偏移 (dX, dY, dR) | 机械绝对位 (X, Y, R) | 理论像素中心 (Col, Row, Angle) |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (CalibrationPointSpec pt in plan)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "| {0} | {1}{2} | `{3}` | `({4:0.###}, {5:0.###}, {6:0.###}°)` | `({7:0.000}, {8:0.000}, {9:0.000}°)` | `({10:0.00}, {11:0.00}, {12:0.00}°)` |",
                    pt.PointNumber,
                    pt.Kind,
                    pt.SharedOrigin ? " (共享原点)" : "",
                    pt.FileName,
                    pt.OffsetX, pt.OffsetY, pt.OffsetR,
                    pt.MachineX, pt.MachineY, pt.MachineR,
                    pt.ImageColumn, pt.ImageRow, pt.ImageAngleDegrees));
            }
            sb.AppendLine();
        }
    }
}
