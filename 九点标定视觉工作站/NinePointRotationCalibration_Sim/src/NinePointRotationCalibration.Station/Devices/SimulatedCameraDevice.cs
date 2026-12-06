using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NinePointRotationCalibration.Station.Models;
using NinePointRotationCalibration.Station.Services;

namespace NinePointRotationCalibration.Station.Devices
{
    /// <summary>
    /// 论文仿真联调专用「协议驱动模拟相机」驱动。
    /// 完全实现 ICameraDevice / ICameraParameterDevice / ICameraLivePreviewDevice 接口，
    /// 无需物理大华/海康相机硬件：每次由模拟程序通过 TCP 协议触发（标定 / 示教 / 检测 / 切图）时，
    /// 按协议报文携带的 simImageKey / simImagePath 精确读取 ResourcePack 中的模拟图像并送入真实 HALCON 引擎解析。
    /// </summary>
    public sealed class SimulatedCameraDevice : ICameraDevice, ICameraParameterDevice, ICameraLivePreviewDevice
    {
        public const string DefaultDeviceId = "SIM-CAM-01";
        public const string DefaultDisplayName = "SIM-CAM-01 | 协议驱动模拟相机 (ResourcePack)";

        private static readonly Dictionary<string, string> KnownAssetRelativePaths = BuildKnownAssetMap();

        private readonly object _sync = new object();
        private string _resourcePackRoot;
        private bool _connected;
        private string _connectedDeviceId;
        private double _exposureMicroseconds = 10000.0;
        private double _gain;
        private double _gamma = 1.0;
        private string _triggerMode = "Software";
        private long _sequence;
        private bool _disposed;

        // 当前虚拟相机实时画面（用于预览及未指定一次性触发图时的默认图源）
        private string _currentImageKey = "insp_ok_6";
        private string _currentImagePath = string.Empty;
        private string _currentImageLabel = "生产场景1 · 6板全OK正常来料";

        // 协议触发前挂载的一次性精确模拟图像指令（仅由 CaptureAsync 消费，绝不被后台预览抢走）
        private SimulationImageDirective _stagedDirective;
        private string _stagedSourceContext;
        private SimulatedCameraFrameMeta _lastCapturedMeta;

        public SimulatedCameraDevice(string initialResourcePackRoot = null)
        {
            _resourcePackRoot = ResolveResourcePackRoot(initialResourcePackRoot);
            string initialPath = TryResolveExistingImagePath(SimulationImageDirective.ForKey("insp_ok_6"), _resourcePackRoot);
            if (!string.IsNullOrWhiteSpace(initialPath))
            {
                _currentImagePath = initialPath;
            }
        }

        public string ProviderName { get { return "Simulated"; } }
        public bool IsConnected { get { lock (_sync) return _connected; } }
        public string ConnectedDeviceId { get { lock (_sync) return _connectedDeviceId; } }

        public string ResourcePackRoot
        {
            get { lock (_sync) return _resourcePackRoot; }
        }

        public SimulatedCameraFrameMeta LastCapturedMeta
        {
            get { lock (_sync) return _lastCapturedMeta; }
        }

        public string SetResourcePackRoot(string candidateRoot)
        {
            string resolved = ResolveResourcePackRoot(candidateRoot);
            lock (_sync)
            {
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    _resourcePackRoot = resolved;
                    if (string.IsNullOrWhiteSpace(_currentImagePath) || !File.Exists(_currentImagePath))
                    {
                        string fallback = TryResolveExistingImagePath(SimulationImageDirective.ForKey(_currentImageKey), _resourcePackRoot);
                        if (!string.IsNullOrWhiteSpace(fallback)) _currentImagePath = fallback;
                    }
                }
                return _resourcePackRoot;
            }
        }

        /// <summary>
        /// 协议触发前挂载一次性模拟图像调用指令：下一次 CaptureAsync 将严格加载该图像，不受后台预览干扰。
        /// </summary>
        public SimulatedCameraFrameMeta StageTriggeredDirective(SimulationImageDirective directive, string sourceContext)
        {
            if (directive == null) return null;
            lock (_sync)
            {
                _stagedDirective = directive;
                _stagedSourceContext = sourceContext ?? "protocol";

                if (string.IsNullOrWhiteSpace(directive.InjectFault))
                {
                    string resolved = TryResolveExistingImagePath(directive, _resourcePackRoot);
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        _currentImagePath = resolved;
                        _currentImageKey = string.IsNullOrWhiteSpace(directive.ImageKey)
                            ? Path.GetFileNameWithoutExtension(resolved)
                            : directive.ImageKey;
                        _currentImageLabel = string.IsNullOrWhiteSpace(directive.Label)
                            ? Path.GetFileName(resolved)
                            : directive.Label;
                    }
                }

                return new SimulatedCameraFrameMeta
                {
                    ImageKey = directive.ImageKey ?? string.Empty,
                    RelativePath = MakeRelativeOrFileName(_currentImagePath, _resourcePackRoot),
                    FullPath = _currentImagePath ?? string.Empty,
                    Label = directive.Label ?? _currentImageLabel,
                    SourceContext = _stagedSourceContext
                };
            }
        }

        /// <summary>清除残留的一次性触发指令，防止异常提前返回污染下一次采图。</summary>
        public void ClearStagedDirective()
        {
            lock (_sync)
            {
                _stagedDirective = null;
                _stagedSourceContext = null;
            }
        }

        /// <summary>切换虚拟相机当前画面并返回加载好的副本（供 sim.camera.frame 主动刷新视觉工作站视口）。</summary>
        public CameraFrame SetCurrentImageAndRead(SimulationImageDirective directive, string sourceContext, out SimulatedCameraFrameMeta meta)
        {
            ThrowIfDisposed();
            string resolvedPath;
            string key;
            string label;
            string root;
            long seq;
            lock (_sync)
            {
                root = _resourcePackRoot;
                if (directive != null && string.Equals(directive.InjectFault, "BLANK_IMAGE", StringComparison.OrdinalIgnoreCase))
                {
                    seq = Interlocked.Increment(ref _sequence);
                    _currentImageKey = "blank_fault";
                    _currentImagePath = string.Empty;
                    _currentImageLabel = "故障注入：纯黑空白图";
                    meta = new SimulatedCameraFrameMeta
                    {
                        ImageKey = _currentImageKey,
                        RelativePath = "synthetic/blank_fault.png",
                        FullPath = string.Empty,
                        Label = _currentImageLabel,
                        SourceContext = sourceContext ?? "sim.camera.frame",
                        Sequence = seq,
                        CapturedAtUtc = DateTime.UtcNow
                    };
                    _lastCapturedMeta = meta;
                    return new CameraFrame(CreateBlankDarkBitmap(1280, 960), seq, meta.CapturedAtUtc);
                }

                resolvedPath = TryResolveExistingImagePath(directive, root);
                if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                {
                    throw new FileNotFoundException(
                        "未能定位模拟图像文件：" + (directive == null ? "<null>" : directive.ToString()) +
                        "（ResourcePackRoot=" + (root ?? "<null>") + "）");
                }

                key = (directive != null && !string.IsNullOrWhiteSpace(directive.ImageKey))
                    ? directive.ImageKey
                    : Path.GetFileNameWithoutExtension(resolvedPath);
                label = (directive != null && !string.IsNullOrWhiteSpace(directive.Label))
                    ? directive.Label
                    : Path.GetFileName(resolvedPath);

                _currentImagePath = resolvedPath;
                _currentImageKey = key;
                _currentImageLabel = label;
                seq = Interlocked.Increment(ref _sequence);

                meta = new SimulatedCameraFrameMeta
                {
                    ImageKey = key,
                    RelativePath = MakeRelativeOrFileName(resolvedPath, root),
                    FullPath = resolvedPath,
                    Label = label,
                    SourceContext = sourceContext ?? "sim.camera.frame",
                    Sequence = seq,
                    CapturedAtUtc = DateTime.UtcNow
                };
                _lastCapturedMeta = meta;
            }

            Bitmap bitmap = LoadBitmapUnlocked(resolvedPath);
            LocalDebugLog.Write("INFO", "sim.camera", "Switched active simulated image: key=" + key + ", path='" + resolvedPath + "'");
            return new CameraFrame(bitmap, seq, meta.CapturedAtUtc);
        }

        public Task<IReadOnlyList<CameraDescriptor>> EnumerateAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<CameraDescriptor> list = new List<CameraDescriptor>
            {
                new CameraDescriptor
                {
                    Id = DefaultDeviceId,
                    DisplayName = DefaultDisplayName
                }
            }.AsReadOnly();
            return Task.FromResult(list);
        }

        public Task ConnectAsync(string deviceId, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                _connected = true;
                _connectedDeviceId = string.IsNullOrWhiteSpace(deviceId) ? DefaultDeviceId : deviceId.Trim();
            }
            LocalDebugLog.Write(
                "INFO",
                "sim.camera",
                "Simulated camera connected: id=" + _connectedDeviceId + ", ResourcePackRoot='" + ResourcePackRoot + "'");
            return Task.CompletedTask;
        }

        public Task DisconnectAsync()
        {
            lock (_sync)
            {
                _connected = false;
                _connectedDeviceId = null;
                _stagedDirective = null;
                _stagedSourceContext = null;
            }
            return Task.CompletedTask;
        }

        public Task SetExposureAsync(double exposureMicroseconds, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (!_connected) throw new InvalidOperationException("Simulated camera is not connected.");
                _exposureMicroseconds = Math.Max(10.0, exposureMicroseconds);
            }
            return Task.CompletedTask;
        }

        public Task<CameraParameterSet> GetParametersAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (!_connected) throw new InvalidOperationException("Simulated camera is not connected.");
                CameraParameterSet set = new CameraParameterSet
                {
                    ExposureMicroseconds = _exposureMicroseconds,
                    Gain = _gain,
                    Gamma = _gamma,
                    Width = 1280,
                    Height = 960,
                    PixelFormat = "RGB24 (Simulated)",
                    TriggerMode = _triggerMode
                };
                set.Features.Add(new CameraFeatureValue
                {
                    Name = "SimActiveImage",
                    DisplayName = "当前模拟图像",
                    Kind = CameraFeatureKind.String,
                    Value = string.IsNullOrWhiteSpace(_currentImagePath) ? _currentImageKey : Path.GetFileName(_currentImagePath),
                    IsReadable = true,
                    IsWritable = false
                });
                set.Features.Add(new CameraFeatureValue
                {
                    Name = "SimResourcePack",
                    DisplayName = "模拟资源包目录",
                    Kind = CameraFeatureKind.String,
                    Value = _resourcePackRoot ?? string.Empty,
                    IsReadable = true,
                    IsWritable = false
                });
                return Task.FromResult(set);
            }
        }

        public Task SetParametersAsync(CameraParameterSet parameters, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            if (parameters == null) throw new ArgumentNullException(nameof(parameters));
            lock (_sync)
            {
                if (!_connected) throw new InvalidOperationException("Simulated camera is not connected.");
                _exposureMicroseconds = Math.Max(10.0, parameters.ExposureMicroseconds);
                _gain = parameters.Gain;
                _gamma = parameters.Gamma > 0.0 ? parameters.Gamma : 1.0;
                if (!string.IsNullOrWhiteSpace(parameters.TriggerMode)) _triggerMode = parameters.TriggerMode;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 业务高优先级软触发采图：优先消费协议触发前挂载的精确模拟图像指令，再交由真实 HALCON 引擎解析。
        /// </summary>
        public async Task<CameraFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            SimulationImageDirective directive;
            string sourceContext;
            string currentPath;
            string currentKey;
            string currentLabel;
            string root;

            lock (_sync)
            {
                if (!_connected) throw new InvalidOperationException("Simulated camera is not connected.");
                directive = _stagedDirective;
                sourceContext = _stagedSourceContext ?? "capture";
                _stagedDirective = null;
                _stagedSourceContext = null;
                currentPath = _currentImagePath;
                currentKey = _currentImageKey;
                currentLabel = _currentImageLabel;
                root = _resourcePackRoot;
            }

            if (directive != null && !string.IsNullOrWhiteSpace(directive.InjectFault))
            {
                string fault = directive.InjectFault.Trim().ToUpperInvariant();
                if (fault == "CAMERA_CAPTURE_FAILED")
                {
                    LocalDebugLog.Write("WARN", "sim.camera", "Injected simulated CAMERA_CAPTURE_FAILED fault (" + sourceContext + ").");
                    throw new IOException("模拟相机注入故障：软触发采图失败 (CAMERA_CAPTURE_FAILED)。");
                }
                if (fault == "CAMERA_TIMEOUT")
                {
                    LocalDebugLog.Write("WARN", "sim.camera", "Injected simulated CAMERA_TIMEOUT fault (" + sourceContext + ").");
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }
                if (fault == "BLANK_IMAGE")
                {
                    long blankSeq = Interlocked.Increment(ref _sequence);
                    DateTime blankTime = DateTime.UtcNow;
                    SimulatedCameraFrameMeta blankMeta = new SimulatedCameraFrameMeta
                    {
                        ImageKey = "blank_fault",
                        RelativePath = "synthetic/blank_fault.png",
                        FullPath = string.Empty,
                        Label = "故障注入：纯黑空白图",
                        SourceContext = sourceContext,
                        Sequence = blankSeq,
                        CapturedAtUtc = blankTime
                    };
                    lock (_sync) _lastCapturedMeta = blankMeta;
                    LocalDebugLog.Write("INFO", "sim.camera", "Captured synthetic BLANK_IMAGE frame (" + sourceContext + ").");
                    return new CameraFrame(CreateBlankDarkBitmap(1280, 960), blankSeq, blankTime);
                }
            }

            string resolvedPath = null;
            string resolvedKey = currentKey;
            string resolvedLabel = currentLabel;

            if (directive != null)
            {
                resolvedPath = TryResolveExistingImagePath(directive, root);
                if (!string.IsNullOrWhiteSpace(resolvedPath))
                {
                    resolvedKey = string.IsNullOrWhiteSpace(directive.ImageKey)
                        ? Path.GetFileNameWithoutExtension(resolvedPath)
                        : directive.ImageKey;
                    resolvedLabel = string.IsNullOrWhiteSpace(directive.Label)
                        ? Path.GetFileName(resolvedPath)
                        : directive.Label;
                }
                else
                {
                    throw new FileNotFoundException(
                        "模拟触发指定的图像文件不存在：" + directive.ToString() +
                        "（ResourcePackRoot=" + (root ?? "<null>") + "）");
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            {
                // 优先读取虚拟相机投图目录（若模拟器同步写入）再回退当前选中图
                string activePng = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, "ActiveCameraFeed", "current.png");
                if (!string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath))
                {
                    resolvedPath = currentPath;
                }
                else if (!string.IsNullOrWhiteSpace(activePng) && File.Exists(activePng))
                {
                    resolvedPath = activePng;
                    resolvedKey = "active_feed";
                    resolvedLabel = "ActiveCameraFeed/current.png";
                }
                else
                {
                    string fallback = TryResolveExistingImagePath(SimulationImageDirective.ForKey("insp_ok_6"), root);
                    if (!string.IsNullOrWhiteSpace(fallback) && File.Exists(fallback))
                    {
                        resolvedPath = fallback;
                        resolvedKey = "insp_ok_6";
                        resolvedLabel = "默认模拟图 (insp_01_all_ok_6boards.png)";
                    }
                }
            }

            long seq = Interlocked.Increment(ref _sequence);
            DateTime now = DateTime.UtcNow;
            Bitmap image = (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
                ? LoadBitmapUnlocked(resolvedPath)
                : CreateBlankDarkBitmap(1280, 960);

            SimulatedCameraFrameMeta meta = new SimulatedCameraFrameMeta
            {
                ImageKey = resolvedKey ?? string.Empty,
                RelativePath = MakeRelativeOrFileName(resolvedPath, root),
                FullPath = resolvedPath ?? string.Empty,
                Label = resolvedLabel ?? string.Empty,
                SourceContext = sourceContext,
                Sequence = seq,
                CapturedAtUtc = now
            };

            lock (_sync)
            {
                if (!string.IsNullOrWhiteSpace(resolvedPath))
                {
                    _currentImagePath = resolvedPath;
                    _currentImageKey = resolvedKey;
                    _currentImageLabel = resolvedLabel;
                }
                _lastCapturedMeta = meta;
            }

            LocalDebugLog.Write(
                "INFO",
                "sim.camera",
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Triggered capture [{0}]: seq={1}, key={2}, file='{3}', size={4}x{5}",
                    sourceContext,
                    seq,
                    meta.ImageKey,
                    meta.DisplayPath,
                    image.Width,
                    image.Height));

            return new CameraFrame(image, seq, now);
        }

        /// <summary>实时预览路径：仅返回当前模拟画面副本，绝不消费协议挂载的一次性触发帧。</summary>
        public Task<CameraFrame> CapturePreviewAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            string path;
            string root;
            lock (_sync)
            {
                if (!_connected) throw new InvalidOperationException("Simulated camera is not connected.");
                path = _currentImagePath;
                root = _resourcePackRoot;
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                path = TryResolveExistingImagePath(SimulationImageDirective.ForKey("insp_ok_6"), root);
            }

            long seq = Interlocked.Increment(ref _sequence);
            Bitmap bmp = (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                ? LoadBitmapUnlocked(path)
                : CreateBlankDarkBitmap(1280, 960);
            return Task.FromResult(new CameraFrame(bmp, seq, DateTime.UtcNow));
        }

        public static string ResolveResourcePackRoot(string preferredRoot)
        {
            List<string> candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(preferredRoot))
            {
                candidates.Add(preferredRoot.Trim());
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                candidates.Add(Path.Combine(baseDir, "ResourcePack"));
                string cur = baseDir;
                for (int depth = 0; depth < 7; depth++)
                {
                    candidates.Add(Path.Combine(cur, "ResourcePack"));
                    candidates.Add(Path.Combine(cur, "Zm910aHostSimulator", "ResourcePack"));
                    candidates.Add(Path.Combine(cur, "九点标定视觉工作站", "Zm910aHostSimulator", "ResourcePack"));
                    DirectoryInfo parent = Directory.GetParent(cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (parent == null) break;
                    cur = parent.FullName;
                }
            }

            foreach (string candidate in candidates)
            {
                try
                {
                    string full = Path.GetFullPath(candidate);
                    if (Directory.Exists(full) &&
                        Directory.Exists(Path.Combine(full, "01_Calibration_Left_R1")) &&
                        Directory.Exists(Path.Combine(full, "04_Inspection")))
                    {
                        return full;
                    }
                }
                catch
                {
                }
            }

            return string.IsNullOrWhiteSpace(preferredRoot) ? string.Empty : preferredRoot.Trim();
        }

        public static string TryResolveExistingImagePath(SimulationImageDirective directive, string resourcePackRoot)
        {
            if (directive == null) return null;

            // 1. 显式绝对路径优先
            if (!string.IsNullOrWhiteSpace(directive.FullPath) && File.Exists(directive.FullPath))
            {
                return Path.GetFullPath(directive.FullPath);
            }

            // 2. 相对路径（相对于 ResourcePackRoot）
            if (!string.IsNullOrWhiteSpace(directive.RelativePath))
            {
                string cleanedRel = directive.RelativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(cleanedRel) && File.Exists(cleanedRel))
                {
                    return Path.GetFullPath(cleanedRel);
                }
                if (!string.IsNullOrWhiteSpace(resourcePackRoot))
                {
                    string combined = Path.Combine(resourcePackRoot, cleanedRel);
                    if (File.Exists(combined)) return Path.GetFullPath(combined);
                }
            }

            // 3. 标准资源 Key 查表
            if (!string.IsNullOrWhiteSpace(directive.ImageKey) && !string.IsNullOrWhiteSpace(resourcePackRoot))
            {
                string mappedRel;
                if (KnownAssetRelativePaths.TryGetValue(directive.ImageKey.Trim(), out mappedRel))
                {
                    string combined = Path.Combine(resourcePackRoot, mappedRel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(combined)) return Path.GetFullPath(combined);
                }
            }

            return null;
        }

        public static string GetCalibrationPointKey(TeachingSide nozzle, int pointNumber)
        {
            string prefix = nozzle == TeachingSide.Right ? "cal_R_" : "cal_L_";
            if (pointNumber <= 0) return prefix + "ref";
            return prefix + pointNumber.ToString("00", CultureInfo.InvariantCulture);
        }

        public static string GetTeachingDefaultKey(TeachingSide nozzle, bool singleBoard = false)
        {
            if (nozzle == TeachingSide.Right) return singleBoard ? "teach_R_1" : "teach_R_6";
            return singleBoard ? "teach_L_1" : "teach_L_6";
        }

        private static Bitmap LoadBitmapUnlocked(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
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

        private static Bitmap CreateBlankDarkBitmap(int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(20, 22, 26));
            }
            return bmp;
        }

        private static string MakeRelativeOrFileName(string fullPath, string root)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return string.Empty;
            try
            {
                if (!string.IsNullOrWhiteSpace(root))
                {
                    string normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string normFull = Path.GetFullPath(fullPath);
                    if (normFull.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return normFull.Substring(normRoot.Length).Replace('\\', '/');
                    }
                }
                return Path.GetFileName(fullPath);
            }
            catch
            {
                return Path.GetFileName(fullPath);
            }
        }

        private static Dictionary<string, string> BuildKnownAssetMap()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            map["cal_L_ref"] = "01_Calibration_Left_R1/cal_L_00_template_ref.png";
            map["cal_R_ref"] = "02_Calibration_Right_R2/cal_R_00_template_ref.png";

            for (int i = 1; i <= 9; i++)
            {
                string num = i.ToString("00", CultureInfo.InvariantCulture);
                map["cal_L_" + num] = "01_Calibration_Left_R1/cal_L_" + num + "_T" + i + ".png";
                map["cal_R_" + num] = "02_Calibration_Right_R2/cal_R_" + num + "_T" + i + ".png";
            }
            for (int i = 10; i <= 14; i++)
            {
                string num = i.ToString("00", CultureInfo.InvariantCulture);
                int rIdx = i - 9;
                map["cal_L_" + num] = "01_Calibration_Left_R1/cal_L_" + num + "_R" + rIdx + ".png";
                map["cal_R_" + num] = "02_Calibration_Right_R2/cal_R_" + num + "_R" + rIdx + ".png";
            }

            map["teach_ref"] = "03_Teaching/teach_00_positioning_template_ref.png";
            map["teach_template_ref"] = "03_Teaching/teach_00_positioning_template_ref.png";
            map["teach_L_6"] = "03_Teaching/teach_01_left_R1_6boards.png";
            map["teach_left_6"] = "03_Teaching/teach_01_left_R1_6boards.png";
            map["teach_R_6"] = "03_Teaching/teach_02_right_R2_6boards.png";
            map["teach_right_6"] = "03_Teaching/teach_02_right_R2_6boards.png";
            map["teach_L_1"] = "03_Teaching/teach_03_left_R1_single_board.png";
            map["teach_left_1"] = "03_Teaching/teach_03_left_R1_single_board.png";
            map["teach_R_1"] = "03_Teaching/teach_04_right_R2_single_board.png";
            map["teach_right_1"] = "03_Teaching/teach_04_right_R2_single_board.png";

            map["insp_ok_6"] = "04_Inspection/insp_01_all_ok_6boards.png";
            map["insp_ng_mark"] = "04_Inspection/insp_02_manual_mark_ng_6boards.png";
            map["insp_mismatch_5"] = "04_Inspection/insp_03_missing_board_5boards.png";
            map["insp_empty_0"] = "04_Inspection/insp_04_empty_belt_0boards.png";
            map["insp_large_angle"] = "04_Inspection/insp_05_large_angle_6boards.png";

            return map;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SimulatedCameraDevice));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_sync)
            {
                _connected = false;
                _stagedDirective = null;
            }
        }
    }
}
