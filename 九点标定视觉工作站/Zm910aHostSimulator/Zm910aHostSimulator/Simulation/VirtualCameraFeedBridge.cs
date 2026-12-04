using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Zm910aHostSimulator.Simulation
{
    public sealed class ResourceImageAsset
    {
        public string Key { get; set; }
        public string Category { get; set; }
        public string DisplayName { get; set; }
        public string RelativePath { get; set; }
        public string FullPath { get; set; }
        public string Description { get; set; }
        public string Nozzle { get; set; }
        public int PointNumber { get; set; }
        public double ExpectedColumn { get; set; }
        public double ExpectedRow { get; set; }
        public double ExpectedAngle { get; set; }
    }

    /// <summary>
    /// 管理资源包全部模拟图像，并负责将当前选中的模拟图像原子同步到虚拟相机投图目录（ActiveCameraFeed/current.bmp）。
    /// 支持配合 MVS 虚拟相机、文件夹模拟相机或测试驱动无缝联调。
    /// </summary>
    public sealed class VirtualCameraFeedBridge
    {
        private readonly object _sync = new object();
        private readonly List<ResourceImageAsset> _assets = new List<ResourceImageAsset>();

        public VirtualCameraFeedBridge(SimulationScenarioConfig config, string resourcePackRoot = null)
        {
            Config = config ?? SimulationScenarioConfig.CreateDefault();
            ResourcePackRoot = string.IsNullOrWhiteSpace(resourcePackRoot)
                ? ResolveDefaultResourcePackDirectory()
                : Path.GetFullPath(resourcePackRoot);
            ActiveFeedDirectory = Path.Combine(ResourcePackRoot, "ActiveCameraFeed");
            RebuildAssetCatalog();
        }

        public SimulationScenarioConfig Config { get; private set; }
        public string ResourcePackRoot { get; private set; }
        public string ActiveFeedDirectory { get; set; }
        public bool AutoSyncToVirtualCameraFeed { get; set; } = true;
        public ResourceImageAsset CurrentAsset { get; private set; }

        public event EventHandler<ResourceImageAsset> ActiveImageChanged;

        public IReadOnlyList<ResourceImageAsset> Assets
        {
            get
            {
                lock (_sync) return _assets.ToList().AsReadOnly();
            }
        }

        public static string ResolveDefaultResourcePackDirectory()
        {
            string assemblyDir = Path.GetDirectoryName(typeof(VirtualCameraFeedBridge).Assembly.Location);
            string baseDir = !string.IsNullOrWhiteSpace(assemblyDir) ? assemblyDir : AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "ResourcePack"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "ResourcePack")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "ResourcePack")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "ResourcePack"))
            };

            foreach (string candidate in candidates)
            {
                if (Directory.Exists(candidate) &&
                    Directory.Exists(Path.Combine(candidate, "01_Calibration_Left_R1")))
                {
                    return candidate;
                }
            }

            // 开发目录优先落盘到解决方案同级 ResourcePack
            string slnAdjacent = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "ResourcePack"));
            string slnParent = Path.GetDirectoryName(slnAdjacent);
            if (!string.IsNullOrEmpty(slnParent) &&
                File.Exists(Path.Combine(slnParent, "Zm910aHostSimulator.sln")))
            {
                return slnAdjacent;
            }

            return Path.Combine(baseDir, "ResourcePack");
        }

        public void SetResourcePackRoot(string newRoot)
        {
            if (string.IsNullOrWhiteSpace(newRoot)) return;
            ResourcePackRoot = Path.GetFullPath(newRoot);
            ActiveFeedDirectory = Path.Combine(ResourcePackRoot, "ActiveCameraFeed");
            RebuildAssetCatalog();
        }

        public ResourcePackSummary EnsureOrRegeneratePack(bool forceRegenerate)
        {
            string manifest = Path.Combine(ResourcePackRoot, "manifest.json");
            if (!forceRegenerate && File.Exists(manifest) &&
                Directory.Exists(Path.Combine(ResourcePackRoot, "01_Calibration_Left_R1")) &&
                Directory.Exists(Path.Combine(ResourcePackRoot, "04_Inspection")))
            {
                RebuildAssetCatalog();
                return null;
            }

            ResourcePackSummary summary = ResourcePackGenerator.GenerateAll(ResourcePackRoot, Config);
            RebuildAssetCatalog();
            return summary;
        }

        public void RebuildAssetCatalog()
        {
            List<ResourceImageAsset> catalog = new List<ResourceImageAsset>();

            // 左吸嘴 R1
            catalog.Add(MakeAsset(
                "cal_L_ref",
                "左标定 (R1)",
                "左标定模板参考图 (cal_L_00)",
                Path.Combine("01_Calibration_Left_R1", "cal_L_00_template_ref.png"),
                "用于视觉工作站创建左吸嘴 R1 标定模板",
                "Left", 0, Config.ReferenceColumn, Config.ReferenceRow, 0.0));

            foreach (CalibrationPointSpec pt in Config.BuildCalibrationPlan(Config.LeftNozzle))
            {
                catalog.Add(MakeAsset(
                    "cal_L_" + pt.PointNumber.ToString("00"),
                    "左标定 (R1)",
                    string.Format("左标定 点{0:00} [{1}] ({2:+0;-0;0}, {3:+0;-0;0}, {4:+0;-0;0}°)",
                        pt.PointNumber, pt.Tag, pt.OffsetX, pt.OffsetY, pt.OffsetR),
                    Path.Combine("01_Calibration_Left_R1", pt.FileName),
                    string.Format("机械位 ({0:0.000}, {1:0.000}, {2:0.000}°) -> 像素 ({3:0.00}, {4:0.00}, {5:0.00}°)",
                        pt.MachineX, pt.MachineY, pt.MachineR, pt.ImageColumn, pt.ImageRow, pt.ImageAngleDegrees),
                    "Left", pt.PointNumber, pt.ImageColumn, pt.ImageRow, pt.ImageAngleDegrees));
            }

            // 右吸嘴 R2
            catalog.Add(MakeAsset(
                "cal_R_ref",
                "右标定 (R2)",
                "右标定模板参考图 (cal_R_00)",
                Path.Combine("02_Calibration_Right_R2", "cal_R_00_template_ref.png"),
                "用于视觉工作站创建右吸嘴 R2 标定模板",
                "Right", 0, Config.ReferenceColumn, Config.ReferenceRow, 0.0));

            foreach (CalibrationPointSpec pt in Config.BuildCalibrationPlan(Config.RightNozzle))
            {
                catalog.Add(MakeAsset(
                    "cal_R_" + pt.PointNumber.ToString("00"),
                    "右标定 (R2)",
                    string.Format("右标定 点{0:00} [{1}] ({2:+0;-0;0}, {3:+0;-0;0}, {4:+0;-0;0}°)",
                        pt.PointNumber, pt.Tag, pt.OffsetX, pt.OffsetY, pt.OffsetR),
                    Path.Combine("02_Calibration_Right_R2", pt.FileName),
                    string.Format("机械位 ({0:0.000}, {1:0.000}, {2:0.000}°) -> 像素 ({3:0.00}, {4:0.00}, {5:0.00}°)",
                        pt.MachineX, pt.MachineY, pt.MachineR, pt.ImageColumn, pt.ImageRow, pt.ImageAngleDegrees),
                    "Right", pt.PointNumber, pt.ImageColumn, pt.ImageRow, pt.ImageAngleDegrees));
            }

            // 示教
            catalog.Add(MakeAsset(
                "teach_ref",
                "示教资源",
                "定位模板与检测ROI参考图 (6板)",
                Path.Combine("03_Teaching", "teach_00_positioning_template_ref.png"),
                "用于在视觉工作站创建 PCB 多板定位模板与随板检测 ROI",
                "", 0, 310.0, 290.0, 0.0));
            catalog.Add(MakeAsset(
                "teach_L_6",
                "示教资源",
                "左吸嘴 R1 示教清晰图 (6板)",
                Path.Combine("03_Teaching", "teach_01_left_R1_6boards.png"),
                "左吸嘴移出视野后的清晰拍照图，基准1号板位于 (310, 290, 0°)",
                "Left", 0, 310.0, 290.0, 0.0));
            catalog.Add(MakeAsset(
                "teach_R_6",
                "示教资源",
                "右吸嘴 R2 示教清晰图 (6板)",
                Path.Combine("03_Teaching", "teach_02_right_R2_6boards.png"),
                "右吸嘴移出视野后的清晰拍照图，基准1号板位于 (310, 290, 0°)",
                "Right", 0, 310.0, 290.0, 0.0));
            catalog.Add(MakeAsset(
                "teach_L_1",
                "示教资源",
                "左吸嘴 R1 单板示教清晰图 (1板)",
                Path.Combine("03_Teaching", "teach_03_left_R1_single_board.png"),
                "仅放第 1 号基准板的左示教图，零歧义",
                "Left", 0, 310.0, 290.0, 0.0));
            catalog.Add(MakeAsset(
                "teach_R_1",
                "示教资源",
                "右吸嘴 R2 单板示教清晰图 (1板)",
                Path.Combine("03_Teaching", "teach_04_right_R2_single_board.png"),
                "仅放第 1 号基准板的右示教图，零歧义",
                "Right", 0, 310.0, 290.0, 0.0));

            // 生产工况
            foreach (InspectionSceneSpec scene in Config.BuildInspectionScenes())
            {
                catalog.Add(MakeAsset(
                    scene.Key,
                    "生产检测",
                    scene.DisplayName,
                    Path.Combine("04_Inspection", scene.FileName),
                    scene.Description,
                    "", 0, 0, 0, 0));
            }

            lock (_sync)
            {
                _assets.Clear();
                _assets.AddRange(catalog);
            }
        }

        public ResourceImageAsset FindByKey(string key)
        {
            lock (_sync)
            {
                return _assets.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
            }
        }

        public ResourceImageAsset FindCalibrationAsset(string nozzle, int pointNumber)
        {
            string prefix = string.Equals(nozzle, "Right", StringComparison.OrdinalIgnoreCase) ? "cal_R_" : "cal_L_";
            string key = pointNumber <= 0 ? prefix + "ref" : prefix + pointNumber.ToString("00");
            return FindByKey(key);
        }

        /// <summary>选中并切换当前模拟图像；若开启虚拟相机投图联动，则原子更新 ActiveFeedDirectory/current.bmp 与 current.png。</summary>
        public ResourceImageAsset SelectAsset(string key, bool forceSyncToFeed = false)
        {
            ResourceImageAsset asset = FindByKey(key);
            if (asset == null) return null;
            return SelectAsset(asset, forceSyncToFeed);
        }

        public ResourceImageAsset SelectAsset(ResourceImageAsset asset, bool forceSyncToFeed = false)
        {
            if (asset == null) return null;
            CurrentAsset = asset;

            if ((AutoSyncToVirtualCameraFeed || forceSyncToFeed) &&
                !string.IsNullOrWhiteSpace(ActiveFeedDirectory) &&
                File.Exists(asset.FullPath))
            {
                SyncFileToActiveFeed(asset.FullPath, ActiveFeedDirectory);
            }

            EventHandler<ResourceImageAsset> handler = ActiveImageChanged;
            if (handler != null) handler(this, asset);
            return asset;
        }

        public static void SyncFileToActiveFeed(string sourceImagePath, string targetDirectory)
        {
            if (string.IsNullOrWhiteSpace(sourceImagePath) || !File.Exists(sourceImagePath)) return;
            if (string.IsNullOrWhiteSpace(targetDirectory)) return;

            Directory.CreateDirectory(targetDirectory);
            string targetPng = Path.Combine(targetDirectory, "current.png");
            string targetBmp = Path.Combine(targetDirectory, "current.bmp");
            string tempPng = targetPng + ".tmp";
            string tempBmp = targetBmp + ".tmp";

            // 先写 PNG 副本
            File.Copy(sourceImagePath, tempPng, true);
            ReplaceFileSafely(tempPng, targetPng);

            // 再写 BMP 副本（海康 MVS 虚拟相机对未压缩 BMP 兼容性最佳）
            using (Bitmap bmp = new Bitmap(sourceImagePath))
            {
                bmp.Save(tempBmp, ImageFormat.Bmp);
            }
            ReplaceFileSafely(tempBmp, targetBmp);
        }

        private static void ReplaceFileSafely(string tempPath, string destPath)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(destPath)) File.Delete(destPath);
                    File.Move(tempPath, destPath);
                    return;
                }
                catch (IOException)
                {
                    System.Threading.Thread.Sleep(20);
                }
            }

            File.Copy(tempPath, destPath, true);
            try { File.Delete(tempPath); } catch { }
        }

        private ResourceImageAsset MakeAsset(
            string key,
            string category,
            string displayName,
            string relativePath,
            string description,
            string nozzle,
            int pointNumber,
            double expectedCol,
            double expectedRow,
            double expectedAngle)
        {
            return new ResourceImageAsset
            {
                Key = key,
                Category = category,
                DisplayName = displayName,
                RelativePath = relativePath,
                FullPath = Path.Combine(ResourcePackRoot, relativePath),
                Description = description,
                Nozzle = nozzle,
                PointNumber = pointNumber,
                ExpectedColumn = expectedCol,
                ExpectedRow = expectedRow,
                ExpectedAngle = expectedAngle
            };
        }
    }
}
