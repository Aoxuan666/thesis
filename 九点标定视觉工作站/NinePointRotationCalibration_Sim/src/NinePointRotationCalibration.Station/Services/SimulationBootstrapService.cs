using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using NinePointRotationCalibration.Halcon;
using NinePointRotationCalibration.Station.Devices;
using NinePointRotationCalibration.Station.Models;

namespace NinePointRotationCalibration.Station.Services
{
    /// <summary>
    /// 论文仿真联调一键初始化服务：使用真实 HALCON 引擎 (NinePointRotationCalibrationSdk.BuildTemplate)
    /// 基于 ResourcePack 参考图自动构建左/右吸嘴标定模板、PCB 多板定位模板与随板检测 ROI，以及匹配的 Blob 检测参数。
    /// </summary>
    public static class SimulationBootstrapService
    {
        public sealed class BootstrapOutcome
        {
            public bool Success { get; set; }
            public string Message { get; set; }
            public string ResourcePackRoot { get; set; }
            public CalibrationJob LeftCalibrationJob { get; set; }
            public CalibrationJob RightCalibrationJob { get; set; }
            public CalibrationJob PositioningJob { get; set; }
            public DetectionProfile DetectionProfile { get; set; }
        }

        public static BootstrapOutcome BuildRealHalconSimulationJobs(
            NinePointRotationCalibrationSdk sdk,
            string preferredResourcePackRoot)
        {
            if (sdk == null) throw new ArgumentNullException(nameof(sdk));

            string packRoot = SimulatedCameraDevice.ResolveResourcePackRoot(preferredResourcePackRoot);
            if (string.IsNullOrWhiteSpace(packRoot) || !Directory.Exists(packRoot))
            {
                return new BootstrapOutcome
                {
                    Success = false,
                    Message = "未找到模拟图像资源包 ResourcePack 目录，请先在上位机模拟器中生成资源包或在握手时传入 simResourcePackRoot。"
                };
            }

            string leftRefPath = SimulatedCameraDevice.TryResolveExistingImagePath(SimulationImageDirective.ForKey("cal_L_ref"), packRoot);
            string rightRefPath = SimulatedCameraDevice.TryResolveExistingImagePath(SimulationImageDirective.ForKey("cal_R_ref"), packRoot);
            string posRefPath = SimulatedCameraDevice.TryResolveExistingImagePath(SimulationImageDirective.ForKey("teach_ref"), packRoot);

            if (string.IsNullOrWhiteSpace(leftRefPath) || !File.Exists(leftRefPath))
                return Fail("缺少左吸嘴标定参考图 (cal_L_00_template_ref.png)。", packRoot);
            if (string.IsNullOrWhiteSpace(rightRefPath) || !File.Exists(rightRefPath))
                return Fail("缺少右吸嘴标定参考图 (cal_R_00_template_ref.png)。", packRoot);
            if (string.IsNullOrWhiteSpace(posRefPath) || !File.Exists(posRefPath))
                return Fail("缺少 PCB 定位模板参考图 (teach_00_positioning_template_ref.png)。", packRoot);

            CalibrationJob leftJob = BuildCalibrationJob(sdk, "Calibration-Left-Sim", leftRefPath);
            CalibrationJob rightJob = BuildCalibrationJob(sdk, "Calibration-Right-Sim", rightRefPath);
            CalibrationJob positioningJob = BuildPositioningJob(sdk, "PCB-Positioning-Sim", posRefPath);

            // 针对 ResourcePack 合成 PCB 场景（暗底高亮白叉 + 白色矩形条码标签）优化的 Blob 参数
            // ClosingRadius=2 可保护白叉非矩形度不被过度填充，同时稳定桥接轻微断点；白矩形标签矩形度 >= 0.95 被自动排除。
            DetectionProfile profile = new DetectionProfile
            {
                TemplateMatchingEnabled = true,
                FollowTemplateTransform = true,
                AutoThreshold = true,
                DetectDarkForeground = false,
                BrightThreshold = 160,
                MinimumBlobArea = 80.0,
                MaximumBlobArea = 50000.0,
                RectangleFilterEnabled = true,
                RectangleFillThreshold = 0.88,
                FillHoles = false,
                FillDarkHoles = true,
                MorphologyRadius = 1,
                ClosingRadius = 2
            };

            LocalDebugLog.Write(
                "INFO",
                "sim.bootstrap",
                "Built real HALCON simulation templates from ResourcePack='" + packRoot + "'.");

            return new BootstrapOutcome
            {
                Success = true,
                ResourcePackRoot = packRoot,
                LeftCalibrationJob = leftJob,
                RightCalibrationJob = rightJob,
                PositioningJob = positioningJob,
                DetectionProfile = profile,
                Message = "已通过真实 HALCON 引擎完成左/右标定模板、PCB 定位模板与随板检测 ROI 构建。"
            };
        }

        private static CalibrationJob BuildCalibrationJob(
            NinePointRotationCalibrationSdk sdk,
            string jobName,
            string referenceImagePath)
        {
            byte[] pngBytes = File.ReadAllBytes(referenceImagePath);
            using (Bitmap refImage = LoadBitmapFromBytes(pngBytes))
            {
                // 标定模板 ROI：居中 (col=640, row=480)，半宽 76，半高 64；角度覆盖 [-60°, +60°] 兼容 9+5 ±30° 旋转
                TemplateDefinition def = new TemplateDefinition
                {
                    ModelType = TemplateModelType.Shape,
                    TemplateRoi = new RegionDefinition
                    {
                        Kind = RegionKind.Rectangle1,
                        CenterColumn = 640.0,
                        CenterRow = 480.0,
                        Length1 = 76.0,
                        Length2 = 64.0
                    },
                    ReferenceAnchor = new ImagePoint(480.0, 640.0),
                    IsReferenceAnchorLocked = true,
                    ReferenceImageWidth = refImage.Width,
                    ReferenceImageHeight = refImage.Height,
                    ShapeParameters = new ShapeModelParameters
                    {
                        NumLevels = 4,
                        AngleStartRad = -60.0 * Math.PI / 180.0,
                        AngleExtentRad = 120.0 * Math.PI / 180.0,
                        AngleStepRad = 0.0,
                        Optimization = "auto",
                        Metric = "ignore_local_polarity",
                        AutoThreshold = true,
                        FeatureExtraction = new ShapeFeatureExtractionSettings
                        {
                            Mode = ShapeFeatureExtractionMode.EdgeContours,
                            AutoThreshold = true,
                            EdgeSigma = 1.2,
                            MinimumContourLengthPixels = 9.0,
                            PointSpacingPixels = 4.0,
                            MaximumPointCount = 20000
                        }
                    },
                    MatchParameters = new MatchParameters
                    {
                        AngleStartRad = -60.0 * Math.PI / 180.0,
                        AngleExtentRad = 120.0 * Math.PI / 180.0,
                        MinScore = 0.60,
                        NumMatches = 1,
                        MaxOverlap = 0.3,
                        SubPixel = "least_squares",
                        NumLevels = 0,
                        Greediness = 0.8
                    }
                };
                def.SetReferenceImageData(pngBytes);

                TemplateBuildResult built = sdk.BuildTemplate(refImage, def);
                if (built == null || !built.Success || built.Template == null || !built.Template.HasUsableModel)
                {
                    throw new InvalidOperationException(
                        "构建标定模板失败 (" + jobName + "): " + (built == null ? "null result" : built.Message));
                }

                TemplateDefinition builtTemplate = built.Template.DeepClone();
                builtTemplate.SetReferenceImageData(pngBytes);

                return new CalibrationJob
                {
                    Name = jobName,
                    Template = builtTemplate,
                    SolverOptions = new CalibrationSolverOptions()
                };
            }
        }

        private static CalibrationJob BuildPositioningJob(
            NinePointRotationCalibrationSdk sdk,
            string jobName,
            string referenceImagePath)
        {
            byte[] pngBytes = File.ReadAllBytes(referenceImagePath);
            using (Bitmap refImage = LoadBitmapFromBytes(pngBytes))
            {
                // 定位模板：覆盖第 1 号基准 PCB（中心 col=310, row=290，半宽 132，半高 102）；
                // 随板检测 ROI：中心 (col=310, row=296)，半宽 74，半高 46（与 ResourcePackGenerator 严格一致）；
                // 角度覆盖 [-60°, +60°] 完全涵盖大角度偏转工况 (±22°)。
                TemplateDefinition def = new TemplateDefinition
                {
                    ModelType = TemplateModelType.Shape,
                    TemplateRoi = new RegionDefinition
                    {
                        Kind = RegionKind.Rectangle1,
                        CenterColumn = 310.0,
                        CenterRow = 290.0,
                        Length1 = 132.0,
                        Length2 = 102.0
                    },
                    DetectionRoi = new RegionDefinition
                    {
                        Kind = RegionKind.Rectangle2,
                        CenterColumn = 310.0,
                        CenterRow = 296.0,
                        PhiRadians = 0.0,
                        Length1 = 74.0,
                        Length2 = 46.0
                    },
                    ReferenceAnchor = new ImagePoint(290.0, 310.0),
                    IsReferenceAnchorLocked = true,
                    ReferenceImageWidth = refImage.Width,
                    ReferenceImageHeight = refImage.Height,
                    ShapeParameters = new ShapeModelParameters
                    {
                        NumLevels = 4,
                        AngleStartRad = -60.0 * Math.PI / 180.0,
                        AngleExtentRad = 120.0 * Math.PI / 180.0,
                        AngleStepRad = 0.0,
                        Optimization = "auto",
                        Metric = "ignore_local_polarity",
                        AutoThreshold = true,
                        FeatureExtraction = new ShapeFeatureExtractionSettings
                        {
                            Mode = ShapeFeatureExtractionMode.EdgeContours,
                            AutoThreshold = true,
                            EdgeSigma = 1.2,
                            MinimumContourLengthPixels = 9.0,
                            PointSpacingPixels = 4.0,
                            MaximumPointCount = 20000
                        }
                    },
                    MatchParameters = new MatchParameters
                    {
                        AngleStartRad = -60.0 * Math.PI / 180.0,
                        AngleExtentRad = 120.0 * Math.PI / 180.0,
                        MinScore = 0.60,
                        NumMatches = 0,
                        MaxOverlap = 0.3,
                        SubPixel = "least_squares",
                        NumLevels = 0,
                        Greediness = 0.8
                    }
                };
                def.SetReferenceImageData(pngBytes);

                TemplateBuildResult built = sdk.BuildTemplate(refImage, def);
                if (built == null || !built.Success || built.Template == null || !built.Template.HasUsableModel)
                {
                    throw new InvalidOperationException(
                        "构建定位模板失败 (" + jobName + "): " + (built == null ? "null result" : built.Message));
                }

                TemplateDefinition builtTemplate = built.Template.DeepClone();
                builtTemplate.SetReferenceImageData(pngBytes);
                if (builtTemplate.DetectionRoi == null)
                {
                    builtTemplate.DetectionRoi = def.DetectionRoi.DeepClone();
                }

                return new CalibrationJob
                {
                    Name = jobName,
                    Template = builtTemplate,
                    SolverOptions = new CalibrationSolverOptions()
                };
            }
        }

        private static Bitmap LoadBitmapFromBytes(byte[] bytes)
        {
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image img = Image.FromStream(ms))
            {
                Bitmap copy = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(copy))
                {
                    g.DrawImage(img, 0, 0, img.Width, img.Height);
                }
                return copy;
            }
        }

        private static BootstrapOutcome Fail(string message, string packRoot)
        {
            return new BootstrapOutcome
            {
                Success = false,
                ResourcePackRoot = packRoot,
                Message = message
            };
        }
    }
}
