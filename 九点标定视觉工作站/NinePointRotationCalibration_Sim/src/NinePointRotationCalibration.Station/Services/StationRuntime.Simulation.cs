using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NinePointRotationCalibration.Station.Devices;
using NinePointRotationCalibration.Station.Models;
using NinePointRotationCalibration.Station.Services.Calibration;
using NinePointRotationCalibration.Station.Services.Teaching;

namespace NinePointRotationCalibration.Station.Services
{
    /// <summary>
    /// StationRuntime 论文仿真联调协议扩展分支：
    /// 负责协议驱动模拟相机调度、sim.* 全链路远端触发（标定 / 示教 / 检测 / 虚拟相机推帧 / 模板初始化 / 开关切换）
    /// 与模拟图调用回显，全部经过真实 HALCON 引擎与真实业务服务。
    /// </summary>
    public sealed partial class StationRuntime
    {
        public bool IsSimulatedCameraActive
        {
            get { return _camera != null && _camera.CurrentDevice is SimulatedCameraDevice; }
        }

        public string SimulatedResourcePackRoot
        {
            get
            {
                SimulatedCameraDevice sim = GetSimulatedCameraDevice();
                if (sim != null) return sim.ResourcePackRoot;
                lock (_stateSync) return _options.SimulatedResourcePackDirectory;
            }
        }

        private SimulatedCameraDevice GetSimulatedCameraDevice()
        {
            return _camera == null ? null : _camera.CurrentDevice as SimulatedCameraDevice;
        }

        private void StageSimulatedImageDirective(SimulationImageDirective directive, string sourceContext)
        {
            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            if (sim == null || directive == null || !directive.HasAnyDirective) return;
            sim.StageTriggeredDirective(directive, sourceContext);
        }

        private void ClearStagedSimulatedImageDirective()
        {
            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            if (sim != null) sim.ClearStagedDirective();
        }

        private SimulatedCameraFrameMeta TryGetLastSimulatedFrameMeta()
        {
            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            return sim == null ? null : sim.LastCapturedMeta;
        }

        private void AttachSimulationTrace(IDictionary<string, object> data, bool includeImageMeta)
        {
            if (data == null) return;
            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            if (sim == null) return;

            data["simEngine"] = "HALCON-Real";
            if (!includeImageMeta) return;

            SimulatedCameraFrameMeta meta = sim.LastCapturedMeta;
            if (meta != null)
            {
                data["simImageKey"] = meta.ImageKey ?? string.Empty;
                data["simImageUsed"] = meta.DisplayPath ?? string.Empty;
            }
        }

        private void FillSimulationStatusFields(IDictionary<string, object> data)
        {
            if (data == null) return;
            bool leftTemplate;
            bool rightTemplate;
            bool posTemplate;
            bool leftCal;
            bool rightCal;
            string activeNozzle;
            string activeCalSession;
            lock (_stateSync)
            {
                leftTemplate = _leftCalibrationJob != null && _leftCalibrationJob.Template != null && _leftCalibrationJob.Template.HasUsableModel;
                rightTemplate = _rightCalibrationJob != null && _rightCalibrationJob.Template != null && _rightCalibrationJob.Template.HasUsableModel;
                posTemplate = _positioningJob != null && _positioningJob.Template != null && _positioningJob.Template.HasUsableModel;
                leftCal = IsCalibrationValid(_leftCalibrationResult);
                rightCal = IsCalibrationValid(_rightCalibrationResult);
            }
            TeachingData teach = _teaching.GetSnapshot();
            bool leftTeach = teach != null && teach.Left != null && teach.Left.IsValid;
            bool rightTeach = teach != null && teach.Right != null && teach.Right.IsValid;
            bool leftHasMach = teach != null && teach.Left != null && (teach.Left.HasMachinePose || teach.Left.IsValid);
            bool rightHasMach = teach != null && teach.Right != null && (teach.Right.HasMachinePose || teach.Right.IsValid);
            activeNozzle = ProtocolNozzle.GetNozzleName(ActiveCalibrationNozzle);
            activeCalSession = _calibration.ActiveSessionId ?? string.Empty;

            data["simulationMode"] = IsSimulatedCameraActive;
            data["cameraProvider"] = _camera.ProviderName ?? string.Empty;
            data["simResourcePackRoot"] = SimulatedResourcePackRoot ?? string.Empty;
            data["leftTemplateReady"] = leftTemplate;
            data["rightTemplateReady"] = rightTemplate;
            data["positioningTemplateReady"] = posTemplate;
            data["leftCalibrated"] = leftCal;
            data["rightCalibrated"] = rightCal;
            data["leftTeachingComplete"] = leftTeach;
            data["rightTeachingComplete"] = rightTeach;
            data["leftTeachingHasMachinePose"] = leftHasMach;
            data["rightTeachingHasMachinePose"] = rightHasMach;
            data["activeCalibrationNozzle"] = activeNozzle;
            data["activeCalibrationSessionId"] = activeCalSession;
        }

        private void HandleHelloSimulationOptions(IDictionary<string, object> data)
        {
            if (data == null) return;
            string root = ProtocolValue.String(data, "simResourcePackRoot", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(root)) return;

            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            if (sim != null)
            {
                string resolved = sim.SetResourcePackRoot(root);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    StationOptions snapshot;
                    lock (_stateSync)
                    {
                        _options.SimulatedResourcePackDirectory = resolved;
                        snapshot = _options.DeepClone();
                    }
                    try { _jsonStore.Save(_optionsPath, snapshot); } catch { }
                    OnLog("INFO", "[仿真协议] 已同步模拟资源包目录：" + resolved);
                }
            }
        }

        /// <summary>在模拟相机模式首次启动时，若尚未构建模板且已发现 ResourcePack，自动用真实 HALCON 初始化模板。</summary>
        private void AutoBootstrapSimulationTemplatesIfNeeded()
        {
            if (!IsSimulatedCameraActive) return;
            if (HasUsableCalibrationTemplate(TeachingSide.Left) &&
                HasUsableCalibrationTemplate(TeachingSide.Right) &&
                HasUsablePositioningTemplate)
            {
                return;
            }

            try
            {
                string packRoot = SimulatedResourcePackRoot;
                if (string.IsNullOrWhiteSpace(packRoot) || !Directory.Exists(packRoot)) return;
                SimulationBootstrapService.BootstrapOutcome outcome =
                    SimulationBootstrapService.BuildRealHalconSimulationJobs(_sdk, packRoot);
                if (outcome != null && outcome.Success)
                {
                    ApplyBootstrappedSimulationJobs(outcome, preserveExistingSamples: true);
                    OnLog("INFO", "[仿真初始化] 已使用真实 HALCON 自动构建默认左/右标定模板与 PCB 定位模板（ResourcePack：" + outcome.ResourcePackRoot + "）。");
                }
            }
            catch (Exception ex)
            {
                LocalDebugLog.WriteException("WARN", "sim.bootstrap.auto", "Auto bootstrap failed", ex);
                OnLog("WARN", "[仿真初始化] 自动建模跳过：" + ex.Message);
            }
        }

        private void ApplyBootstrappedSimulationJobs(
            SimulationBootstrapService.BootstrapOutcome outcome,
            bool preserveExistingSamples)
        {
            if (outcome == null || !outcome.Success) return;

            CalibrationJob leftJob = outcome.LeftCalibrationJob.DeepClone();
            CalibrationJob rightJob = outcome.RightCalibrationJob.DeepClone();
            CalibrationJob posJob = outcome.PositioningJob.DeepClone();
            DetectionProfile profile = CloneDetectionProfile(outcome.DetectionProfile);

            bool keepLeft = false;
            bool keepRight = false;
            bool keepPos = false;
            string leftPath;
            string rightPath;
            string posPath;
            lock (_stateSync)
            {
                keepLeft = preserveExistingSamples && _leftCalibrationJob != null && _leftCalibrationJob.Template != null && _leftCalibrationJob.Template.HasUsableModel;
                keepRight = preserveExistingSamples && _rightCalibrationJob != null && _rightCalibrationJob.Template != null && _rightCalibrationJob.Template.HasUsableModel;
                keepPos = preserveExistingSamples && _positioningJob != null && _positioningJob.Template != null && _positioningJob.Template.HasUsableModel;
                leftPath = _options.CalibrationJobPath;
                rightPath = _options.RightCalibrationJobPath;
                posPath = _options.PositioningJobPath;
            }

            if (!keepLeft) SaveJob(leftJob, leftPath);
            if (!keepRight) SaveJob(rightJob, rightPath);
            if (!keepPos) SaveJob(posJob, posPath);
            SaveDetectionProfile(profile);

            CalibrationResult leftRes = null;
            CalibrationResult rightRes = null;
            lock (_stateSync)
            {
                if (!keepLeft)
                {
                    _leftCalibrationJob = leftJob.DeepClone();
                    _leftCalibrationResult = _sdk.Calculate(leftJob);
                }
                if (!keepRight)
                {
                    _rightCalibrationJob = rightJob.DeepClone();
                    _rightCalibrationResult = _sdk.Calculate(rightJob);
                }
                if (!keepPos)
                {
                    _positioningJob = posJob.DeepClone();
                }
                _detectionProfile = CloneDetectionProfile(profile);
                leftRes = _leftCalibrationResult == null ? null : _leftCalibrationResult.DeepClone();
                rightRes = _rightCalibrationResult == null ? null : _rightCalibrationResult.DeepClone();
            }

            if (!keepLeft) _calibration.SetJob(TeachingSide.Left, leftJob);
            if (!keepRight) _calibration.SetJob(TeachingSide.Right, rightJob);

            PublishCalibrationRecords(TeachingSide.Left);
            PublishCalibrationRecords(TeachingSide.Right);
            OnCalibrationCalculationCompleted(this, new CalibrationResultEventArgs(ActiveCalibrationNozzle, ActiveCalibrationNozzle == TeachingSide.Right ? rightRes : leftRes));
            OnStateChanged("templates", true, "Simulation HALCON templates initialized");
            PushSimulationStatusSnapshotNow();
        }

        private void PushSimulationStatusSnapshotNow()
        {
            if (Volatile.Read(ref _disposeRequested) != 0 || _disposed) return;
            string connectionId = _tcpServer.ActiveConnectionId;
            if (string.IsNullOrWhiteSpace(connectionId)) return;
            SystemStatusSnapshot snapshot = CaptureSystemStatusSnapshot();
            RecordSentSystemStatus(connectionId, snapshot);
            _ = PushSystemStatusAsync(connectionId, snapshot);
        }

        private async Task<bool> TryHandleSimulationMessageAsync(ProtocolEnvelope envelope, string connectionId)
        {
            if (envelope == null || string.IsNullOrWhiteSpace(envelope.Type)) return false;
            string type = envelope.Type.Trim().ToLowerInvariant();
            if (!type.StartsWith("sim.", StringComparison.Ordinal)) return false;

            switch (type)
            {
                case SimProtocolMessageTypes.SimConfig:
                    await HandleSimConfigAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimBootstrap:
                    await HandleSimBootstrapAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimCameraFrame:
                    await HandleSimCameraFrameAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimCalibrationStart:
                    await HandleSimCalibrationStartAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimCalibrationTriggerPoint:
                    await HandleSimCalibrationTriggerPointAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimCalibrationSolve:
                    await HandleSimCalibrationSolveAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimTeachingPoseQuery:
                    await HandleSimTeachingPoseQueryAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimTeachingLocate:
                    await HandleSimTeachingLocateAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                case SimProtocolMessageTypes.SimTeachingClear:
                    await HandleSimTeachingClearAsync(envelope, connectionId).ConfigureAwait(false);
                    return true;
                default:
                    return false;
            }
        }

        private async Task SendSimAckAsync(
            string connectionId,
            string correlationId,
            string action,
            bool success,
            string errorCode,
            string message,
            Action<IDictionary<string, object>> populateExtra = null)
        {
            SystemStatusSnapshot snapshot = CaptureSystemStatusSnapshot();
            ProtocolEnvelope ack = ProtocolEnvelope.Create(SimProtocolMessageTypes.SimAck);
            ack.CorrelationId = correlationId;
            ack.Data["action"] = action ?? string.Empty;
            ack.Data["success"] = success;
            ack.Data["errorCode"] = string.IsNullOrWhiteSpace(errorCode)
                ? (success ? ProtocolErrorCodes.None : ProtocolErrorCodes.InternalError)
                : errorCode.Trim().ToUpperInvariant();
            ack.Data["message"] = message ?? string.Empty;
            FillSystemStatusData(ack.Data, snapshot);
            if (populateExtra != null) populateExtra(ack.Data);
            await _tcpServer.SendAsync(connectionId, ack).ConfigureAwait(false);
            RecordSentSystemStatus(connectionId, snapshot);
            LocalDebugLog.Write("INFO", "tcp.sim.tx", "conn=" + connectionId + " " + StationLogFormatter.FormatEnvelope(ack, _logCodec));
        }

        private async Task HandleSimConfigAsync(ProtocolEnvelope request, string connectionId)
        {
            IDictionary<string, object> data = request.Data ?? new Dictionary<string, object>();

            string packRoot = ProtocolValue.String(data, "simResourcePackRoot", string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(packRoot))
            {
                SimulatedCameraDevice sim = GetSimulatedCameraDevice();
                if (sim != null)
                {
                    string resolved = sim.SetResourcePackRoot(packRoot);
                    StationOptions optSnap;
                    lock (_stateSync)
                    {
                        _options.SimulatedResourcePackDirectory = resolved;
                        optSnap = _options.DeepClone();
                    }
                    _jsonStore.Save(_optionsPath, optSnap);
                }
            }

            bool switchToSimulated;
            if (ProtocolValue.TryBool(data, "ensureSimulatedCamera", out switchToSimulated) && switchToSimulated)
            {
                if (!IsSimulatedCameraActive)
                {
                    await SwitchCameraProviderAsync("Simulated", CancellationToken.None).ConfigureAwait(false);
                }
            }

            bool camEn = IsCameraEnabled;
            bool calEn = IsCalibrationEnabled;
            bool inspEn = IsInspectionEnabled;
            bool parsedVal;
            bool enablementChanged = false;
            if (ProtocolValue.TryBool(data, "cameraEnabled", out parsedVal) && parsedVal != camEn)
            {
                camEn = parsedVal;
                enablementChanged = true;
            }
            if (ProtocolValue.TryBool(data, "calibrationEnabled", out parsedVal) && parsedVal != calEn)
            {
                calEn = parsedVal;
                enablementChanged = true;
            }
            if (ProtocolValue.TryBool(data, "inspectionEnabled", out parsedVal) && parsedVal != inspEn)
            {
                inspEn = parsedVal;
                enablementChanged = true;
            }
            if (enablementChanged)
            {
                await ApplyEnablementAsync(camEn, calEn, inspEn, CancellationToken.None).ConfigureAwait(false);
                OnStateChanged("switches", true, "Simulation remote switches updated");
            }

            bool wantConnected;
            if (ProtocolValue.TryBool(data, "cameraConnected", out wantConnected))
            {
                if (wantConnected && IsCameraEnabled && !IsCameraConnected)
                {
                    await ConnectConfiguredCameraAsync(CancellationToken.None).ConfigureAwait(false);
                }
                else if (!wantConnected && IsCameraConnected)
                {
                    await DisconnectCameraAsync().ConfigureAwait(false);
                }
            }

            double stepX, stepY, stepR;
            int expectedCount = ProtocolValue.Integer(data, "expectedCount", -1);
            bool optionsChanged = false;
            StationOptions nextOpts = GetOptionsSnapshot();
            if (ProtocolValue.TryDouble(data, "stepX", out stepX) && stepX > 0) { nextOpts.TranslationStepX = stepX; optionsChanged = true; }
            if (ProtocolValue.TryDouble(data, "stepY", out stepY) && stepY > 0) { nextOpts.TranslationStepY = stepY; optionsChanged = true; }
            if (ProtocolValue.TryDouble(data, "stepR", out stepR) && stepR > 0) { nextOpts.RotationStepDegrees = stepR; optionsChanged = true; }
            if (expectedCount > 0) { nextOpts.ExpectedBoardCount = expectedCount; optionsChanged = true; }
            if (optionsChanged)
            {
                UpdateOptions(nextOpts);
                OnStateChanged("options", true, "Simulation remote options updated");
            }

            await SendSimAckAsync(
                connectionId,
                request.MessageId,
                "sim.config",
                true,
                ProtocolErrorCodes.None,
                "仿真配置与运行开关已同步生效。").ConfigureAwait(false);
            NotifySystemStatusChangedIfNeeded();
        }

        private async Task HandleSimBootstrapAsync(ProtocolEnvelope request, string connectionId)
        {
            string action = ProtocolValue.String(request.Data, "action", "init_templates").Trim().ToLowerInvariant();
            string packRoot = ProtocolValue.String(request.Data, "simResourcePackRoot", string.Empty).Trim();

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true)
                    .ConfigureAwait(false);
                return;
            }

            bool gateHeld = true;
            Action releaseGateOnce = () =>
            {
                if (gateHeld)
                {
                    gateHeld = false;
                    _workflowGate.Release();
                    EndWorkflowBusy();
                }
            };

            BeginWorkflowBusy("仿真环境初始化 (" + action + ")");
            try
            {
                if (!IsSimulatedCameraActive)
                {
                    await SwitchCameraProviderAsync("Simulated", CancellationToken.None).ConfigureAwait(false);
                }

                SimulatedCameraDevice sim = GetSimulatedCameraDevice();
                if (sim != null && !string.IsNullOrWhiteSpace(packRoot))
                {
                    sim.SetResourcePackRoot(packRoot);
                }

                if (IsCameraEnabled && !IsCameraConnected)
                {
                    await ConnectCameraAsync(SimulatedCameraDevice.DefaultDeviceId, CancellationToken.None).ConfigureAwait(false);
                }

                if (action == "init_templates" || action == "rebuild_templates")
                {
                    string effectiveRoot = !string.IsNullOrWhiteSpace(packRoot) ? packRoot : SimulatedResourcePackRoot;
                    SimulationBootstrapService.BootstrapOutcome outcome = await Task.Run(() =>
                        SimulationBootstrapService.BuildRealHalconSimulationJobs(_sdk, effectiveRoot)).ConfigureAwait(false);
                    if (outcome == null || !outcome.Success)
                    {
                        releaseGateOnce();
                        await SendSimAckAsync(
                            connectionId,
                            request.MessageId,
                            action,
                            false,
                            ProtocolErrorCodes.InternalError,
                            outcome == null ? "模板初始化失败。" : outcome.Message).ConfigureAwait(false);
                        return;
                    }

                    ApplyBootstrappedSimulationJobs(outcome, preserveExistingSamples: false);
                    OnLog("INFO", "[仿真协议] " + outcome.Message);
                    releaseGateOnce();
                    await SendSimAckAsync(
                        connectionId,
                        request.MessageId,
                        action,
                        true,
                        ProtocolErrorCodes.None,
                        outcome.Message).ConfigureAwait(false);
                    return;
                }

                if (action == "clear_templates")
                {
                    await _calibration.CancelCalibrationAsync("Cleared templates for simulation test.").ConfigureAwait(false);
                    CalibrationJob emptyLeft = new CalibrationJob { Name = "Calibration-Left" };
                    CalibrationJob emptyRight = new CalibrationJob { Name = "Calibration-Right" };
                    CalibrationJob emptyPos = new CalibrationJob { Name = "PCB positioning" };
                    string lp, rp, pp;
                    lock (_stateSync)
                    {
                        lp = _options.CalibrationJobPath;
                        rp = _options.RightCalibrationJobPath;
                        pp = _options.PositioningJobPath;
                    }
                    SaveJob(emptyLeft, lp);
                    SaveJob(emptyRight, rp);
                    SaveJob(emptyPos, pp);
                    lock (_stateSync)
                    {
                        _leftCalibrationJob = emptyLeft.DeepClone();
                        _rightCalibrationJob = emptyRight.DeepClone();
                        _positioningJob = emptyPos.DeepClone();
                        _leftCalibrationResult = _sdk.Calculate(emptyLeft);
                        _rightCalibrationResult = _sdk.Calculate(emptyRight);
                    }
                    _calibration.SetJob(TeachingSide.Left, emptyLeft);
                    _calibration.SetJob(TeachingSide.Right, emptyRight);
                    PublishCalibrationRecords(TeachingSide.Left);
                    PublishCalibrationRecords(TeachingSide.Right);
                    OnStateChanged("templates", false, "Templates cleared by simulator");
                    NotifySystemStatusChangedIfNeeded();
                    releaseGateOnce();
                    await SendSimAckAsync(connectionId, request.MessageId, action, true, ProtocolErrorCodes.None, "已清空左/右标定模板与定位模板（可用于测试 TEMPLATE_MISSING）。").ConfigureAwait(false);
                    return;
                }

                if (action == "reset_calibration" || action == "reset_all")
                {
                    await _calibration.CancelCalibrationAsync("Reset calibration by simulator.").ConfigureAwait(false);
                    CalibrationJob clearedLeft;
                    CalibrationJob clearedRight;
                    string lp, rp;
                    lock (_stateSync)
                    {
                        clearedLeft = _sdk.ClearSamples(_leftCalibrationJob.DeepClone());
                        clearedRight = _sdk.ClearSamples(_rightCalibrationJob.DeepClone());
                        lp = _options.CalibrationJobPath;
                        rp = _options.RightCalibrationJobPath;
                    }
                    SaveJob(clearedLeft, lp);
                    SaveJob(clearedRight, rp);
                    CalibrationResult lRes = _sdk.Calculate(clearedLeft);
                    CalibrationResult rRes = _sdk.Calculate(clearedRight);
                    lock (_stateSync)
                    {
                        _leftCalibrationJob = clearedLeft.DeepClone();
                        _rightCalibrationJob = clearedRight.DeepClone();
                        _leftCalibrationResult = lRes;
                        _rightCalibrationResult = rRes;
                    }
                    _calibration.SetJob(TeachingSide.Left, clearedLeft);
                    _calibration.SetJob(TeachingSide.Right, clearedRight);
                    PublishCalibrationRecords(TeachingSide.Left);
                    PublishCalibrationRecords(TeachingSide.Right);
                    OnCalibrationCalculationCompleted(this, new CalibrationResultEventArgs(ActiveCalibrationNozzle, ActiveCalibrationNozzle == TeachingSide.Right ? rRes : lRes));
                }

                if (action == "reset_teaching" || action == "reset_all")
                {
                    await _teaching.ClearAsync(TeachingSide.Left, CancellationToken.None).ConfigureAwait(false);
                    await _teaching.ClearAsync(TeachingSide.Right, CancellationToken.None).ConfigureAwait(false);
                }

                NotifySystemStatusChangedIfNeeded();
                releaseGateOnce();
                await SendSimAckAsync(connectionId, request.MessageId, action, true, ProtocolErrorCodes.None, "仿真状态重置完成 (" + action + ")。").ConfigureAwait(false);
            }
            finally
            {
                releaseGateOnce();
            }
        }

        private async Task HandleSimCameraFrameAsync(ProtocolEnvelope request, string connectionId)
        {
            SimulatedCameraDevice sim = GetSimulatedCameraDevice();
            if (sim == null)
            {
                await SendSimAckAsync(
                    connectionId,
                    request.MessageId,
                    "sim.camera.frame",
                    false,
                    ProtocolErrorCodes.CameraNotConnected,
                    "当前视觉工作站未切换到「模拟相机 (Simulated)」驱动。").ConfigureAwait(false);
                return;
            }

            SimulationImageDirective directive = SimulationImageDirective.FromProtocolData(request.Data);
            if (directive == null || !directive.HasAnyDirective)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.ProtocolInvalid, "sim.camera.frame requires simImageKey or simImagePath.", false)
                    .ConfigureAwait(false);
                return;
            }

            SimulatedCameraFrameMeta meta;
            using (CameraFrame frame = sim.SetCurrentImageAndRead(directive, "sim.camera.frame", out meta))
            {
                PublishFrame(frame.Image, "sim-preview");
            }

            OnLog("INFO", "[仿真推图] 已切换模拟相机画面：" + (meta == null ? directive.ToString() : meta.DisplayPath));
            await SendSimAckAsync(
                connectionId,
                request.MessageId,
                "sim.camera.frame",
                true,
                ProtocolErrorCodes.None,
                "模拟相机画面已切换并同步至视觉视口。",
                extra =>
                {
                    if (meta != null)
                    {
                        extra["simImageKey"] = meta.ImageKey ?? string.Empty;
                        extra["simImageUsed"] = meta.DisplayPath ?? string.Empty;
                    }
                }).ConfigureAwait(false);
        }

        private async Task HandleSimCalibrationStartAsync(ProtocolEnvelope request, string connectionId)
        {
            if (!IsCameraEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraDisabled, "Camera is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!IsCameraConnected)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraNotConnected, "Camera is not connected.", true).ConfigureAwait(false);
                return;
            }
            if (!IsCalibrationEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Calibration is disabled.", false).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", string.Empty).Trim();
            string rawAxis = ProtocolValue.String(request.Data, "axisR", string.Empty).Trim();
            TeachingSide nozzle = TeachingSide.Left;
            if (!string.IsNullOrWhiteSpace(rawNozzle) && ProtocolNozzle.TryParse(rawNozzle, out nozzle)) { }
            else if (!string.IsNullOrWhiteSpace(rawAxis) && ProtocolNozzle.TryParse(rawAxis, out nozzle)) { }

            string mode = ProtocolValue.String(request.Data, "mode", "auto").Trim().ToLowerInvariant();
            double stepX, stepY, stepR;
            bool stepChanged = false;
            StationOptions nextOpts = GetOptionsSnapshot();
            if (ProtocolValue.TryDouble(request.Data, "stepX", out stepX) && stepX > 0) { nextOpts.TranslationStepX = stepX; stepChanged = true; }
            if (ProtocolValue.TryDouble(request.Data, "stepY", out stepY) && stepY > 0) { nextOpts.TranslationStepY = stepY; stepChanged = true; }
            if (ProtocolValue.TryDouble(request.Data, "stepR", out stepR) && stepR > 0) { nextOpts.RotationStepDegrees = stepR; stepChanged = true; }
            if (stepChanged) UpdateOptions(nextOpts);

            if (!HasUsableCalibrationTemplate(nozzle))
            {
                await SendSimAckAsync(
                    connectionId,
                    request.MessageId,
                    "sim.calibration.start",
                    false,
                    ProtocolErrorCodes.TemplateMissing,
                    ProtocolNozzle.GetDisplayName(nozzle) + " 标定模板尚未配置或模型不可用。").ConfigureAwait(false);
                return;
            }

            if (IsWorkflowBusy)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true).ConfigureAwait(false);
                return;
            }

            ActiveCalibrationNozzle = nozzle;
            OnStateChanged("nozzle", true, ProtocolNozzle.GetNozzleName(nozzle));

            await SendSimAckAsync(
                connectionId,
                request.MessageId,
                "sim.calibration.start",
                true,
                ProtocolErrorCodes.None,
                "已受理模拟发起 " + ProtocolNozzle.GetDisplayName(nozzle) + " " + (mode == "manual" ? "手动" : "自动14点") + "标定，即将下发 calibration.started。").ConfigureAwait(false);

            // 异步启动真实标定流程，避免阻塞接收循环（后续需要接收 calibration.started.ack / motion.arrived）
            _ = Task.Run(async () =>
            {
                try
                {
                    if (mode == "manual")
                    {
                        await StartManualCalibrationSessionAsync(nozzle, CancellationToken.None).ConfigureAwait(false);
                    }
                    else
                    {
                        await RunAutomaticCalibrationAsync(nozzle, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    LocalDebugLog.WriteException("WARN", "sim.calibration.start", "Simulated remote calibration flow ended with exception", ex);
                    OnLog("WARN", "[仿真标定] 会话结束：" + ex.Message);
                }
            });
        }

        private async Task HandleSimCalibrationTriggerPointAsync(ProtocolEnvelope request, string connectionId)
        {
            if (!IsCameraEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraDisabled, "Camera is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!IsCameraConnected)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraNotConnected, "Camera is not connected.", true).ConfigureAwait(false);
                return;
            }
            if (!IsCalibrationEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Calibration is disabled.", false).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", string.Empty).Trim();
            string rawAxis = ProtocolValue.String(request.Data, "axisR", string.Empty).Trim();
            TeachingSide nozzle = ActiveCalibrationNozzle;
            if (!string.IsNullOrWhiteSpace(rawNozzle) && ProtocolNozzle.TryParse(rawNozzle, out nozzle)) { }
            else if (!string.IsNullOrWhiteSpace(rawAxis) && ProtocolNozzle.TryParse(rawAxis, out nozzle)) { }

            int pointNumber = ProtocolValue.Integer(request.Data, "pointNumber", -1);
            double x, y, r;
            if (pointNumber < 1 || pointNumber > 14 ||
                !ProtocolValue.TryDouble(request.Data, "x", out x) ||
                !ProtocolValue.TryDouble(request.Data, "y", out y) ||
                !ProtocolValue.TryDouble(request.Data, "r", out r) ||
                double.IsNaN(x) || double.IsInfinity(x) ||
                double.IsNaN(y) || double.IsInfinity(y) ||
                double.IsNaN(r) || double.IsInfinity(r))
            {
                await SendErrorAsync(
                    connectionId,
                    request.MessageId,
                    ProtocolErrorCodes.ProtocolInvalid,
                    "sim.calibration.trigger.point requires pointNumber (1..14) and finite x, y, r.",
                    false).ConfigureAwait(false);
                return;
            }

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true).ConfigureAwait(false);
                return;
            }

            SimulationImageDirective simImage = SimulationImageDirective.FromProtocolData(request.Data);
            bool gateHeld = true;
            Action releaseGateOnce = () =>
            {
                if (gateHeld)
                {
                    gateHeld = false;
                    ClearStagedSimulatedImageDirective();
                    _workflowGate.Release();
                    EndWorkflowBusy();
                }
            };
            BeginWorkflowBusy("模拟触发标定点 " + ProtocolNozzle.GetAxisR(nozzle) + " P" + pointNumber);
            try
            {
                ActiveCalibrationNozzle = nozzle;
                OnStateChanged("nozzle", true, ProtocolNozzle.GetNozzleName(nozzle));

                // 注册请求关联连接，使 CalibrationCoordinator.SendPointResultAsync 精准路由回包
                _calibrationRequestConnections[request.MessageId] = connectionId;
                lock (_stateSync) _calibrationCompletionConnectionId = connectionId;

                await _calibration.TriggerSimulatedPointAsync(
                    nozzle,
                    pointNumber,
                    x,
                    y,
                    r,
                    simImage,
                    request.MessageId,
                    CancellationToken.None,
                    releaseGateOnce).ConfigureAwait(false);
            }
            catch (CalibrationWorkflowException ex)
            {
                releaseGateOnce();
                string ignored;
                if (_calibrationRequestConnections.TryRemove(request.MessageId, out ignored))
                {
                    await SendErrorAsync(connectionId, request.MessageId, ex.ErrorCode, ex.Message, false).ConfigureAwait(false);
                }
            }
            finally
            {
                string leftover;
                _calibrationRequestConnections.TryRemove(request.MessageId, out leftover);
                releaseGateOnce();
            }
        }

        private async Task HandleSimCalibrationSolveAsync(ProtocolEnvelope request, string connectionId)
        {
            if (!IsCalibrationEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Calibration is disabled.", false).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", string.Empty).Trim();
            string rawAxis = ProtocolValue.String(request.Data, "axisR", string.Empty).Trim();
            TeachingSide nozzle = ActiveCalibrationNozzle;
            if (!string.IsNullOrWhiteSpace(rawNozzle) && ProtocolNozzle.TryParse(rawNozzle, out nozzle)) { }
            else if (!string.IsNullOrWhiteSpace(rawAxis) && ProtocolNozzle.TryParse(rawAxis, out nozzle)) { }

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true).ConfigureAwait(false);
                return;
            }

            bool gateHeld = true;
            Action releaseGateOnce = () =>
            {
                if (gateHeld)
                {
                    gateHeld = false;
                    _workflowGate.Release();
                    EndWorkflowBusy();
                }
            };
            BeginWorkflowBusy("模拟触发标定求解 (" + ProtocolNozzle.GetAxisR(nozzle) + ")");
            try
            {
                ActiveCalibrationNozzle = nozzle;
                OnStateChanged("nozzle", true, ProtocolNozzle.GetNozzleName(nozzle));
                lock (_stateSync) _calibrationCompletionConnectionId = connectionId;

                await _calibration.SolveSimulatedCalibrationAsync(
                    nozzle,
                    request.MessageId,
                    CancellationToken.None,
                    releaseGateOnce).ConfigureAwait(false);
            }
            finally
            {
                releaseGateOnce();
            }
        }

        private async Task HandleSimTeachingPoseQueryAsync(ProtocolEnvelope request, string connectionId)
        {
            if (!IsCalibrationEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Calibration is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (_calibration.HasActiveSession)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Calibration session is active.", true).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", "Left").Trim();
            string rawAxis = ProtocolValue.String(request.Data, "axisR", string.Empty).Trim();
            TeachingSide side = TeachingSide.Left;
            if (!string.IsNullOrWhiteSpace(rawNozzle) && ProtocolNozzle.TryParse(rawNozzle, out side)) { }
            else if (!string.IsNullOrWhiteSpace(rawAxis) && ProtocolNozzle.TryParse(rawAxis, out side)) { }

            await SendSimAckAsync(
                connectionId,
                request.MessageId,
                "sim.teaching.pose.query",
                true,
                ProtocolErrorCodes.None,
                "已触发视觉发起 " + ProtocolNozzle.GetDisplayName(side) + " 实时查轴请求 (teaching.pose.request)。").ConfigureAwait(false);

            _ = Task.Run(async () =>
            {
                try
                {
                    await RequestAndRecordTeachingMachinePoseFromHostAsync(side, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LocalDebugLog.WriteException("WARN", "sim.teaching.pose.query", "Remote teaching pose query failed", ex);
                    OnLog("WARN", "[仿真示教] 实时查轴失败：" + ex.Message);
                }
            });
        }

        private async Task HandleSimTeachingLocateAsync(ProtocolEnvelope request, string connectionId)
        {
            if (!IsCalibrationEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Teaching is unavailable because calibration is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!IsCameraEnabled)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraDisabled, "Teaching is unavailable because camera is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!IsCameraConnected)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.CameraNotConnected, "Teaching is unavailable because camera is not connected.", true).ConfigureAwait(false);
                return;
            }
            if (_calibration.HasActiveSession)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Calibration session is active.", true).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", "Left").Trim();
            string rawAxis = ProtocolValue.String(request.Data, "axisR", string.Empty).Trim();
            TeachingSide side = TeachingSide.Left;
            if (!string.IsNullOrWhiteSpace(rawNozzle) && ProtocolNozzle.TryParse(rawNozzle, out side)) { }
            else if (!string.IsNullOrWhiteSpace(rawAxis) && ProtocolNozzle.TryParse(rawAxis, out side)) { }

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true).ConfigureAwait(false);
                return;
            }

            bool workflowGateHeld = true;
            BeginWorkflowBusy("模拟触发示教定位 (" + ProtocolNozzle.GetAxisR(side) + ")");
            bool succeeded = false;
            bool responseSent = false;
            ProtocolEnvelope response = null;
            SimulationImageDirective simImage = SimulationImageDirective.FromProtocolData(request.Data);
            try
            {
                int captureTimeoutMs;
                lock (_stateSync) captureTimeoutMs = Math.Max(200, Math.Min(_options.CameraTimeoutMilliseconds <= 0 ? 2000 : _options.CameraTimeoutMilliseconds, 2000));

                StageSimulatedImageDirective(
                    simImage ?? SimulationImageDirective.ForKey(SimulatedCameraDevice.GetTeachingDefaultKey(side)),
                    "sim.teaching.locate");

                lock (_statusPushSync) _deferTeachingStatusPush = true;
                try
                {
                    TeachingPose saved = await _teaching.LocateImagePoseAsync(side, captureTimeoutMs, CancellationToken.None).ConfigureAwait(false);
                    succeeded = true;
                    response = BuildTeachingResultEnvelope(
                        request.MessageId,
                        side,
                        true,
                        ProtocolErrorCodes.None,
                        "Teaching image located and merged.",
                        saved,
                        null);
                    AttachSimulationTrace(response.Data, true);
                }
                catch (TeachingWorkflowException ex)
                {
                    response = BuildTeachingResultEnvelope(
                        request.MessageId,
                        side,
                        false,
                        ex.ErrorCode,
                        ex.Message,
                        null,
                        null);
                    AttachSimulationTrace(response.Data, true);
                }
                catch (Exception ex)
                {
                    response = BuildTeachingResultEnvelope(
                        request.MessageId,
                        side,
                        false,
                        ProtocolErrorCodes.InternalError,
                        ex.Message,
                        null,
                        null);
                    AttachSimulationTrace(response.Data, true);
                }

                if (workflowGateHeld)
                {
                    workflowGateHeld = false;
                    _workflowGate.Release();
                    EndWorkflowBusy();
                }

                if (response != null)
                {
                    await _tcpServer.SendAsync(connectionId, response).ConfigureAwait(false);
                    responseSent = true;
                    LocalDebugLog.Write(succeeded ? "INFO" : "WARN", "tcp.tx", "conn=" + connectionId + " " + StationLogFormatter.FormatEnvelope(response, _logCodec));
                }
            }
            finally
            {
                ClearStagedSimulatedImageDirective();
                lock (_statusPushSync) _deferTeachingStatusPush = false;
                if (workflowGateHeld)
                {
                    workflowGateHeld = false;
                    _workflowGate.Release();
                    EndWorkflowBusy();
                }
                if (responseSent && succeeded)
                {
                    NotifySystemStatusChangedIfNeeded();
                }
            }
        }

        private async Task HandleSimTeachingClearAsync(ProtocolEnvelope request, string connectionId)
        {
            if (_calibration.HasActiveSession)
            {
                await SendErrorAsync(connectionId, request.MessageId, ProtocolErrorCodes.Busy, "Calibration session is active.", true).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolValue.String(request.Data, "nozzle", "Both").Trim();
            if (string.Equals(rawNozzle, "Both", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawNozzle, "All", StringComparison.OrdinalIgnoreCase))
            {
                await ClearTeachingAsync(TeachingSide.Left, CancellationToken.None).ConfigureAwait(false);
                await ClearTeachingAsync(TeachingSide.Right, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                TeachingSide side;
                if (!ProtocolNozzle.TryParse(rawNozzle, out side)) side = TeachingSide.Left;
                await ClearTeachingAsync(side, CancellationToken.None).ConfigureAwait(false);
            }

            NotifySystemStatusChangedIfNeeded();
            await SendSimAckAsync(
                connectionId,
                request.MessageId,
                "sim.teaching.clear",
                true,
                ProtocolErrorCodes.None,
                "已清除指定侧示教数据 (" + rawNozzle + ")。").ConfigureAwait(false);
        }
    }
}
