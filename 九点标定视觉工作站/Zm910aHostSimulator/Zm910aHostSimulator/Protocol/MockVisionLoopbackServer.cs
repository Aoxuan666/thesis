using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Zm910aHostSimulator.Simulation;

namespace Zm910aHostSimulator.Protocol
{
    /// <summary>
    /// 可选的内置模拟视觉工作站 TCP v1.1 Server（用于无物理相机或未启动真实视觉工作站时进行本机全链路自闭环演练）。
    /// 完整遵循 ZM910A TCP 通讯协议规范 v1.1，支持：
    /// - system.hello / system.heartbeat / system.ack / system.status / system.error
    /// - 左右吸嘴独立 14 点标定会话（calibration.started -> started.ack -> 14x move.request -> point.result -> completed）
    /// - 两步示教（teaching.pose.request/response）与远程示教（teaching.submit/result）
    /// - 生产检测（inspection.trigger/result，结合当前资源包场景返回 OK / 坏板 / 缺板 / 空料 / 大角度双 R 映射）
    /// </summary>
    public sealed class MockVisionLoopbackServer : IDisposable
    {
        private readonly SimulationScenarioConfig _config;
        private readonly VirtualCameraFeedBridge _feedBridge;
        private readonly SemaphoreSlim _sendGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _workflowGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, byte> _seenMessages = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private readonly object _sync = new object();
        private TcpListener _listener;
        private TcpClient _activeClient;
        private NetworkStream _activeStream;
        private CancellationTokenSource _serverCts;
        private bool _disposed;

        // 模拟视觉工作站内部运行开关与标定/示教状态
        public bool CameraEnabled { get; private set; } = true;
        public bool CameraConnected { get; private set; } = true;
        public bool CalibrationEnabled { get; private set; } = true;
        public bool InspectionEnabled { get; private set; } = true;
        public bool LeftCalibrated { get; private set; }
        public bool RightCalibrated { get; private set; }
        public bool LeftTeachMachine { get; private set; }
        public bool LeftTeachImage { get; private set; }
        public bool RightTeachMachine { get; private set; }
        public bool RightTeachImage { get; private set; }

        private double _leftTeachX, _leftTeachY, _leftTeachR;
        private double _rightTeachX, _rightTeachY, _rightTeachR;

        // 挂起等待中的标定/示教请求
        private string _activeCalSessionId;
        private string _activeCalNozzle;
        private string _activeCalStartMsgId;
        private TaskCompletionSource<ProtocolEnvelope> _pendingStartAck;
        private TaskCompletionSource<ProtocolEnvelope> _pendingMoveReply;
        private string _pendingMoveMsgId;
        private CancellationTokenSource _calSessionCts;
        private string _calCancelCorrelationId;

        private TaskCompletionSource<ProtocolEnvelope> _pendingTeachPoseReply;
        private string _pendingTeachPoseMsgId;

        public event EventHandler<string> ServerLog;

        public MockVisionLoopbackServer(SimulationScenarioConfig config, VirtualCameraFeedBridge feedBridge)
        {
            _config = config ?? SimulationScenarioConfig.CreateDefault();
            _feedBridge = feedBridge;
            _leftTeachX = _config.LeftNozzle.TeachMachineX;
            _leftTeachY = _config.LeftNozzle.TeachMachineY;
            _leftTeachR = _config.LeftNozzle.TeachMachineR;
            _rightTeachX = _config.RightNozzle.TeachMachineX;
            _rightTeachY = _config.RightNozzle.TeachMachineY;
            _rightTeachR = _config.RightNozzle.TeachMachineR;
        }

        public bool IsRunning { get; private set; }
        public int ListenPort { get; private set; }

        public bool CalibrationReady
        {
            get
            {
                bool anyCal = LeftCalibrated || RightCalibrated;
                bool anyTeach = (LeftTeachMachine && LeftTeachImage) || (RightTeachMachine && RightTeachImage);
                return anyCal && anyTeach;
            }
        }

        public bool Ready
        {
            get { return CameraEnabled && CameraConnected && (InspectionEnabled || CalibrationEnabled); }
        }

        public void Start(int port)
        {
            Stop();
            ListenPort = port;
            _serverCts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            IsRunning = true;
            Log("内置模拟视觉工作站已启动监听 127.0.0.1:" + port);
            _ = Task.Run(() => AcceptLoopAsync(_listener, _serverCts.Token));
        }

        public void Stop()
        {
            IsRunning = false;
            if (_serverCts != null)
            {
                try { _serverCts.Cancel(); } catch { }
                try { _serverCts.Dispose(); } catch { }
                _serverCts = null;
            }
            if (_listener != null)
            {
                try { _listener.Stop(); } catch { }
                _listener = null;
            }
            CloseActiveClient();
        }

        public async Task UpdateSwitchesAsync(bool cameraEnabled, bool cameraConnected, bool calibrationEnabled, bool inspectionEnabled)
        {
            CameraEnabled = cameraEnabled;
            CameraConnected = cameraConnected;
            CalibrationEnabled = calibrationEnabled;
            InspectionEnabled = inspectionEnabled;
            await PushSystemStatusAsync().ConfigureAwait(false);
        }

        /// <summary>模拟视觉界面点击“自动标定（左/右吸嘴）”发起完整 14 点交互。</summary>
        public async Task StartCalibrationSessionAsync(string nozzle)
        {
            if (_activeStream == null) throw new InvalidOperationException("尚未有上位机连接到内置模拟视觉端。");
            if (!CalibrationEnabled) throw new InvalidOperationException("模拟视觉端已关闭「启用标定」开关。");

            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            string axisR = NozzleAxisHelper.GetAxisR(normalized);
            NozzlePhysicalModel model = _config.GetNozzle(normalized);
            List<CalibrationPointSpec> plan = _config.BuildCalibrationPlan(model);

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
                throw new InvalidOperationException("模拟视觉端正在执行其他任务。");

            string sessionId = "cal-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            _activeCalSessionId = sessionId;
            _activeCalNozzle = normalized;
            _calCancelCorrelationId = null;
            _calSessionCts = new CancellationTokenSource();
            CancellationToken sessionToken = _calSessionCts.Token;

            try
            {
                // 1. 发送 calibration.started 并等待 calibration.started.ack
                ProtocolEnvelope started = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationStarted);
                started.Data["sessionId"] = sessionId;
                started.Data["nozzle"] = normalized;
                started.Data["axisR"] = axisR;
                started.Data["totalPoints"] = 14;
                started.Data["stepX"] = ProtocolDataHelper.Round3(model.StepX);
                started.Data["stepY"] = ProtocolDataHelper.Round3(model.StepY);
                started.Data["stepR"] = ProtocolDataHelper.Round3(model.StepR);

                _activeCalStartMsgId = started.MessageId;
                _pendingStartAck = new TaskCompletionSource<ProtocolEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
                await SendEnvelopeAsync(started).ConfigureAwait(false);

                ProtocolEnvelope ack = await WaitWithTimeoutAsync(_pendingStartAck.Task, 30000, sessionToken).ConfigureAwait(false);
                if (ack == null || !ProtocolDataHelper.GetBool(ack.Data, "accepted", false))
                {
                    string reason = ack == null ? "calibration.started.ack timeout" : ProtocolDataHelper.GetString(ack.Data, "reason", "Rejected by host");
                    await SendCalibrationCompletedAsync(sessionId, normalized, axisR, false, ProtocolErrorCodes.SessionRejected, reason, ack == null ? null : ack.MessageId, false).ConfigureAwait(false);
                    return;
                }

                // 2. 逐点 1..14 下发 calibration.move.request -> 等待 motion.arrived / motion.failed / cancel
                foreach (CalibrationPointSpec pt in plan)
                {
                    sessionToken.ThrowIfCancellationRequested();

                    ProtocolEnvelope moveReq = ProtocolEnvelope.Create(ProtocolMessageTypes.MoveRequest);
                    moveReq.Data["sessionId"] = sessionId;
                    moveReq.Data["axisR"] = axisR;
                    moveReq.Data["pointNumber"] = pt.PointNumber;
                    moveReq.Data["kind"] = pt.Kind;
                    moveReq.Data["coordinateMode"] = "calibration-origin-relative";
                    moveReq.Data["offsetX"] = ProtocolDataHelper.Round3(pt.OffsetX);
                    moveReq.Data["offsetY"] = ProtocolDataHelper.Round3(pt.OffsetY);
                    moveReq.Data["offsetR"] = ProtocolDataHelper.Round3(pt.OffsetR);
                    moveReq.Data["sharedOrigin"] = pt.SharedOrigin;
                    moveReq.Data["replyType"] = ProtocolMessageTypes.MotionArrived;

                    _pendingMoveMsgId = moveReq.MessageId;
                    _pendingMoveReply = new TaskCompletionSource<ProtocolEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await SendEnvelopeAsync(moveReq).ConfigureAwait(false);

                    ProtocolEnvelope reply = await WaitWithTimeoutAsync(_pendingMoveReply.Task, 60000, sessionToken).ConfigureAwait(false);
                    if (reply == null)
                    {
                        await SendCalibrationCompletedAsync(sessionId, normalized, axisR, false, ProtocolErrorCodes.MotionTimeout, "Point " + pt.PointNumber + " timeout.", null, false).ConfigureAwait(false);
                        return;
                    }

                    if (string.Equals(reply.Type, ProtocolMessageTypes.MotionFailed, StringComparison.OrdinalIgnoreCase))
                    {
                        string code = ProtocolDataHelper.GetString(reply.Data, "code", ProtocolErrorCodes.ServoAlarm);
                        string msg = ProtocolDataHelper.GetString(reply.Data, "message", "Motion failed");
                        await SendCalibrationCompletedAsync(sessionId, normalized, axisR, false, ProtocolErrorCodes.MotionFailed, "[" + code + "] " + msg, reply.MessageId, false).ConfigureAwait(false);
                        return;
                    }

                    // 收到 motion.arrived，回复 calibration.point.result
                    double mx = ProtocolDataHelper.GetDouble(reply.Data, "x", pt.MachineX);
                    double my = ProtocolDataHelper.GetDouble(reply.Data, "y", pt.MachineY);
                    double mr = ProtocolDataHelper.GetDouble(reply.Data, "r", pt.MachineR);

                    ProtocolEnvelope ptRes = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationPointResult, moveReq.MessageId);
                    ptRes.Data["sessionId"] = sessionId;
                    ptRes.Data["axisR"] = axisR;
                    ptRes.Data["pointNumber"] = pt.PointNumber;
                    ptRes.Data["success"] = true;
                    ptRes.Data["status"] = "Completed";
                    ptRes.Data["machineX"] = ProtocolDataHelper.Round3(mx);
                    ptRes.Data["machineY"] = ProtocolDataHelper.Round3(my);
                    ptRes.Data["machineR"] = ProtocolDataHelper.Round3(mr);
                    ptRes.Data["imageRow"] = ProtocolDataHelper.Round2(pt.ImageRow);
                    ptRes.Data["imageColumn"] = ProtocolDataHelper.Round2(pt.ImageColumn);
                    ptRes.Data["imageAngle"] = ProtocolDataHelper.Round2(pt.ImageAngleDegrees);
                    ptRes.Data["score"] = 0.985;
                    ptRes.Data["message"] = "Captured";
                    await SendEnvelopeAsync(ptRes).ConfigureAwait(false);
                }

                // 3. 14 点全部完成，提交标定并回传 calibration.completed
                if (normalized == "Right") RightCalibrated = true;
                else LeftCalibrated = true;

                await SendCalibrationCompletedAsync(sessionId, normalized, axisR, true, ProtocolErrorCodes.None, "Calibration succeeded.", null, true).ConfigureAwait(false);
                await PushSystemStatusAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await SendCalibrationCompletedAsync(sessionId, normalized, axisR, false, ProtocolErrorCodes.Cancelled, "Calibration cancelled.", _calCancelCorrelationId, false).ConfigureAwait(false);
            }
            finally
            {
                _activeCalSessionId = null;
                _pendingStartAck = null;
                _pendingMoveReply = null;
                if (_calSessionCts != null)
                {
                    try { _calSessionCts.Dispose(); } catch { }
                    _calSessionCts = null;
                }
                _workflowGate.Release();
            }
        }

        /// <summary>模拟视觉工作站点击「记录轴坐标」发起 teaching.pose.request。</summary>
        public async Task RequestTeachingPoseAsync(string nozzle)
        {
            if (_activeStream == null) throw new InvalidOperationException("尚未有上位机连接到内置模拟视觉端。");
            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            string axisR = NozzleAxisHelper.GetAxisR(normalized);

            ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.TeachingPoseRequest);
            req.Data["nozzle"] = normalized;
            req.Data["axisR"] = axisR;
            req.Data["replyType"] = ProtocolMessageTypes.TeachingPoseResponse;

            _pendingTeachPoseMsgId = req.MessageId;
            _pendingTeachPoseReply = new TaskCompletionSource<ProtocolEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            await SendEnvelopeAsync(req).ConfigureAwait(false);

            ProtocolEnvelope resp = await WaitWithTimeoutAsync(_pendingTeachPoseReply.Task, 30000, CancellationToken.None).ConfigureAwait(false);
            if (resp != null && ProtocolDataHelper.GetBool(resp.Data, "success", true))
            {
                double x = ProtocolDataHelper.GetDouble(resp.Data, "x", 0);
                double y = ProtocolDataHelper.GetDouble(resp.Data, "y", 0);
                double r = ProtocolDataHelper.GetDouble(resp.Data, "r", 0);
                if (normalized == "Right")
                {
                    _rightTeachX = x; _rightTeachY = y; _rightTeachR = r;
                    RightTeachMachine = true;
                }
                else
                {
                    _leftTeachX = x; _leftTeachY = y; _leftTeachR = r;
                    LeftTeachMachine = true;
                }
                Log(string.Format(CultureInfo.InvariantCulture, "模拟视觉端已收到 {0} 实时轴坐标 ({1:0.000}, {2:0.000}, {3:0.000}°)，等待步骤2图像定位。", normalized, x, y, r));
            }
        }

        /// <summary>模拟视觉工作站点击步骤2「模板匹配定位」，完成该侧示教并推送 system.status。</summary>
        public async Task CompleteTeachingImageLocateAsync(string nozzle)
        {
            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            if (normalized == "Right") RightTeachImage = true;
            else LeftTeachImage = true;
            Log("模拟视觉端已完成 " + normalized + " 模板匹配定位，CalibrationReady=" + CalibrationReady);
            await PushSystemStatusAsync().ConfigureAwait(false);
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    client.NoDelay = true;
                    CloseActiveClient();
                    lock (_sync)
                    {
                        _activeClient = client;
                        _activeStream = client.GetStream();
                    }
                    _seenMessages.Clear();
                    Log("内置模拟视觉端已接受上位机连接。");
                    _ = Task.Run(() => ClientReadLoopAsync(client, client.GetStream(), token));
                }
                catch
                {
                    if (token.IsCancellationRequested) break;
                }
            }
        }

        private async Task ClientReadLoopAsync(TcpClient client, NetworkStream stream, CancellationToken token)
        {
            byte[] header = new byte[4];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, 4, token).ConfigureAwait(false)) break;
                    uint len = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
                    if (len == 0 || len > HostTcpClient.DefaultMaxMessageBytes) break;
                    byte[] payload = new byte[len];
                    if (!await ReadExactAsync(stream, payload, (int)len, token).ConfigureAwait(false)) break;

                    ProtocolEnvelope env = ProtocolJsonCodec.Deserialize(payload);
                    await HandleIncomingAsync(env).ConfigureAwait(false);
                }
            }
            catch
            {
            }
            finally
            {
                if (ReferenceEquals(_activeClient, client))
                {
                    CloseActiveClient();
                    Log("上位机已从内置模拟视觉端断开。");
                }
            }
        }

        private async Task HandleIncomingAsync(ProtocolEnvelope env)
        {
            if (!_seenMessages.TryAdd(env.MessageId, 0))
            {
                await SendErrorAsync(env.MessageId, ProtocolErrorCodes.DuplicateMessage, "Duplicate messageId.", false).ConfigureAwait(false);
                return;
            }

            string type = (env.Type ?? string.Empty).ToLowerInvariant();
            if (type == ProtocolMessageTypes.Hello || type == ProtocolMessageTypes.Heartbeat)
            {
                ProtocolEnvelope ack = ProtocolEnvelope.Create(ProtocolMessageTypes.Acknowledge, env.MessageId);
                FillStatus(ack.Data);
                await SendEnvelopeAsync(ack).ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.CalibrationStartedAck)
            {
                if (_pendingStartAck != null && string.Equals(env.CorrelationId, _activeCalStartMsgId, StringComparison.OrdinalIgnoreCase))
                    _pendingStartAck.TrySetResult(env);
                return;
            }

            if (type == ProtocolMessageTypes.MotionArrived || type == ProtocolMessageTypes.MotionFailed)
            {
                if (_pendingMoveReply != null && string.Equals(env.CorrelationId, _pendingMoveMsgId, StringComparison.OrdinalIgnoreCase))
                    _pendingMoveReply.TrySetResult(env);
                return;
            }

            if (type == ProtocolMessageTypes.CalibrationCancel)
            {
                _calCancelCorrelationId = env.MessageId;
                if (_calSessionCts != null)
                {
                    try { _calSessionCts.Cancel(); } catch { }
                }
                if (_pendingMoveReply != null) _pendingMoveReply.TrySetCanceled();
                if (_pendingStartAck != null) _pendingStartAck.TrySetCanceled();
                return;
            }

            if (type == ProtocolMessageTypes.TeachingPoseResponse)
            {
                if (_pendingTeachPoseReply != null && string.Equals(env.CorrelationId, _pendingTeachPoseMsgId, StringComparison.OrdinalIgnoreCase))
                    _pendingTeachPoseReply.TrySetResult(env);
                return;
            }

            if (type == ProtocolMessageTypes.TeachingSubmit)
            {
                await HandleTeachingSubmitAsync(env).ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.InspectionTrigger)
            {
                await HandleInspectionTriggerAsync(env).ConfigureAwait(false);
                return;
            }
            if (type.StartsWith("sim.", StringComparison.Ordinal))
            {
                await HandleSimMessageAsync(env, type).ConfigureAwait(false);
                return;
            }

            await SendErrorAsync(env.MessageId, ProtocolErrorCodes.MessageTypeUnsupported, "Unsupported message type: " + env.Type, false).ConfigureAwait(false);
        }

        private async Task HandleSimMessageAsync(ProtocolEnvelope req, string type)
        {
            if (type == ProtocolMessageTypes.SimCalibrationStart)
            {
                string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(req.Data, "nozzle", "Left"));
                await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "内置模拟视觉即将发起 " + nozzle + " 14点标定").ConfigureAwait(false);
                _ = Task.Run(async () =>
                {
                    try { await StartCalibrationSessionAsync(nozzle).ConfigureAwait(false); }
                    catch (Exception ex) { Log("Mock StartCalibrationSessionAsync error: " + ex.Message); }
                });
                return;
            }

            if (type == ProtocolMessageTypes.SimCalibrationTriggerPoint)
            {
                string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(req.Data, "nozzle", "Left"));
                string axisR = NozzleAxisHelper.GetAxisR(nozzle);
                int ptNum = ProtocolDataHelper.GetInt(req.Data, "pointNumber", 1);
                NozzlePhysicalModel model = _config.GetNozzle(nozzle);
                List<CalibrationPointSpec> plan = _config.BuildCalibrationPlan(model);
                CalibrationPointSpec spec = plan.FirstOrDefault(p => p.PointNumber == ptNum) ?? plan[0];
                ProtocolEnvelope ptRes = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationPointResult, req.MessageId);
                ptRes.Data["sessionId"] = "mock-sim-" + nozzle.ToLowerInvariant();
                ptRes.Data["axisR"] = axisR;
                ptRes.Data["pointNumber"] = ptNum;
                ptRes.Data["success"] = true;
                ptRes.Data["status"] = "Completed";
                ptRes.Data["machineX"] = ProtocolDataHelper.Round3(ProtocolDataHelper.GetDouble(req.Data, "x", spec.MachineX));
                ptRes.Data["machineY"] = ProtocolDataHelper.Round3(ProtocolDataHelper.GetDouble(req.Data, "y", spec.MachineY));
                ptRes.Data["machineR"] = ProtocolDataHelper.Round3(ProtocolDataHelper.GetDouble(req.Data, "r", spec.MachineR));
                ptRes.Data["imageRow"] = ProtocolDataHelper.Round2(spec.ImageRow);
                ptRes.Data["imageColumn"] = ProtocolDataHelper.Round2(spec.ImageColumn);
                ptRes.Data["imageAngle"] = ProtocolDataHelper.Round2(spec.ImageAngleDegrees);
                ptRes.Data["score"] = 0.985;
                ptRes.Data["message"] = "Mock captured";
                ptRes.Data["simImageKey"] = ProtocolDataHelper.GetString(req.Data, "simImageKey", "");
                ptRes.Data["simImageUsed"] = ProtocolDataHelper.GetString(req.Data, "simImagePath", "");
                ptRes.Data["simEngine"] = "Mock-Loopback";
                await SendEnvelopeAsync(ptRes).ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.SimCalibrationSolve)
            {
                string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(req.Data, "nozzle", "Left"));
                string axisR = NozzleAxisHelper.GetAxisR(nozzle);
                if (nozzle == "Right") RightCalibrated = true;
                else LeftCalibrated = true;
                await SendCalibrationCompletedAsync("mock-sim-" + nozzle.ToLowerInvariant(), nozzle, axisR, true, ProtocolErrorCodes.None, "Mock calibration solved.", req.MessageId, true).ConfigureAwait(false);
                await PushSystemStatusAsync().ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.SimTeachingPoseQuery)
            {
                string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(req.Data, "nozzle", "Left"));
                await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "内置模拟视觉即将发起 " + nozzle + " 实时查轴").ConfigureAwait(false);
                _ = Task.Run(async () =>
                {
                    try { await RequestTeachingPoseAsync(nozzle).ConfigureAwait(false); }
                    catch (Exception ex) { Log("Mock RequestTeachingPoseAsync error: " + ex.Message); }
                });
                return;
            }

            if (type == ProtocolMessageTypes.SimTeachingLocate)
            {
                string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(req.Data, "nozzle", "Left"));
                await CompleteTeachingImageLocateAsync(nozzle).ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.SimTeachingClear)
            {
                string raw = ProtocolDataHelper.GetString(req.Data, "nozzle", "Both");
                if (!raw.Equals("Right", StringComparison.OrdinalIgnoreCase)) { LeftTeachMachine = false; LeftTeachImage = false; }
                if (!raw.Equals("Left", StringComparison.OrdinalIgnoreCase)) { RightTeachMachine = false; RightTeachImage = false; }
                await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "Mock teaching cleared: " + raw).ConfigureAwait(false);
                await PushSystemStatusAsync().ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.SimConfig)
            {
                bool camEn = ProtocolDataHelper.GetBool(req.Data, "cameraEnabled", CameraEnabled);
                bool camConn = ProtocolDataHelper.GetBool(req.Data, "cameraConnected", CameraConnected);
                bool calEn = ProtocolDataHelper.GetBool(req.Data, "calibrationEnabled", CalibrationEnabled);
                bool inspEn = ProtocolDataHelper.GetBool(req.Data, "inspectionEnabled", InspectionEnabled);
                await UpdateSwitchesAsync(camEn, camConn, calEn, inspEn).ConfigureAwait(false);
                await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "Mock switches updated.").ConfigureAwait(false);
                return;
            }

            if (type == ProtocolMessageTypes.SimBootstrap)
            {
                string act = ProtocolDataHelper.GetString(req.Data, "action", "init_templates");
                if (act == "reset_calibration" || act == "reset_all") { LeftCalibrated = false; RightCalibrated = false; }
                if (act == "reset_teaching" || act == "reset_all") { LeftTeachMachine = false; LeftTeachImage = false; RightTeachMachine = false; RightTeachImage = false; }
                await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "Mock bootstrap completed: " + act).ConfigureAwait(false);
                await PushSystemStatusAsync().ConfigureAwait(false);
                return;
            }

            await SendSimAckAsync(req.MessageId, type, true, ProtocolErrorCodes.None, "Mock handled " + type).ConfigureAwait(false);
        }

        private async Task SendSimAckAsync(string correlationId, string action, bool success, string errorCode, string message)
        {
            ProtocolEnvelope ack = ProtocolEnvelope.Create(ProtocolMessageTypes.SimAck, correlationId);
            ack.Data["action"] = action;
            ack.Data["success"] = success;
            ack.Data["errorCode"] = errorCode;
            ack.Data["message"] = message;
            ack.Data["role"] = "vision";
            ack.Data["ready"] = Ready;
            ack.Data["cameraEnabled"] = CameraEnabled;
            ack.Data["cameraConnected"] = CameraConnected;
            ack.Data["calibrationEnabled"] = CalibrationEnabled;
            ack.Data["calibrationReady"] = CalibrationReady;
            ack.Data["inspectionEnabled"] = InspectionEnabled;
            ack.Data["protocolVersion"] = "1.1";
            ack.Data["simulationMode"] = true;
            ack.Data["cameraProvider"] = "MockLoopback";
            ack.Data["leftTemplateReady"] = true;
            ack.Data["rightTemplateReady"] = true;
            ack.Data["positioningTemplateReady"] = true;
            ack.Data["leftCalibrated"] = LeftCalibrated;
            ack.Data["rightCalibrated"] = RightCalibrated;
            ack.Data["leftTeachingComplete"] = LeftTeachMachine && LeftTeachImage;
            ack.Data["rightTeachingComplete"] = RightTeachMachine && RightTeachImage;
            await SendEnvelopeAsync(ack).ConfigureAwait(false);
        }

        private async Task HandleTeachingSubmitAsync(ProtocolEnvelope req)
        {
            if (!CalibrationEnabled)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.CalibrationDisabled, "Calibration is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!CameraEnabled)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.CameraDisabled, "Camera is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!CameraConnected)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.CameraNotConnected, "Camera is not connected.", true).ConfigureAwait(false);
                return;
            }

            string rawNozzle = ProtocolDataHelper.GetString(req.Data, "nozzle", "");
            string rawAxis = ProtocolDataHelper.GetString(req.Data, "axisR", "");
            if (!string.IsNullOrEmpty(rawNozzle) && !string.IsNullOrEmpty(rawAxis))
            {
                if ((rawNozzle.Equals("Left", StringComparison.OrdinalIgnoreCase) && !rawAxis.Equals("R1", StringComparison.OrdinalIgnoreCase)) ||
                    (rawNozzle.Equals("Right", StringComparison.OrdinalIgnoreCase) && !rawAxis.Equals("R2", StringComparison.OrdinalIgnoreCase)))
                {
                    await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "nozzle conflicts with axisR.", false).ConfigureAwait(false);
                    return;
                }
            }

            double x, y, r;
            if (!ProtocolDataHelper.TryDouble(req.Data, "x", out x) ||
                !ProtocolDataHelper.TryDouble(req.Data, "y", out y) ||
                !ProtocolDataHelper.TryDouble(req.Data, "r", out r))
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "teaching.submit requires finite x, y, r.", false).ConfigureAwait(false);
                return;
            }

            string nozzle = NozzleAxisHelper.NormalizeNozzle(string.IsNullOrEmpty(rawNozzle) ? rawAxis : rawNozzle);
            string axisR = NozzleAxisHelper.GetAxisR(nozzle);
            bool captureImage = ProtocolDataHelper.GetBool(req.Data, "captureImage", false);
            bool prevReady = CalibrationReady;

            if (nozzle == "Right")
            {
                _rightTeachX = x; _rightTeachY = y; _rightTeachR = r;
                RightTeachMachine = true;
                if (captureImage) RightTeachImage = true;
            }
            else
            {
                _leftTeachX = x; _leftTeachY = y; _leftTeachR = r;
                LeftTeachMachine = true;
                if (captureImage) LeftTeachImage = true;
            }

            bool hasImg = nozzle == "Right" ? RightTeachImage : LeftTeachImage;
            bool complete = hasImg;

            ProtocolEnvelope res = ProtocolEnvelope.Create(ProtocolMessageTypes.TeachingResult, req.MessageId);
            res.Data["nozzle"] = nozzle;
            res.Data["axisR"] = axisR;
            res.Data["success"] = true;
            res.Data["errorCode"] = ProtocolErrorCodes.None;
            res.Data["message"] = complete ? "Teaching saved." : "Teaching machine pose recorded; move axis clear and run template locate.";
            res.Data["machineX"] = ProtocolDataHelper.Round3(x);
            res.Data["machineY"] = ProtocolDataHelper.Round3(y);
            res.Data["machineR"] = ProtocolDataHelper.Round3(r);
            res.Data["imageRow"] = hasImg ? 290.0 : 0.0;
            res.Data["imageColumn"] = hasImg ? 310.0 : 0.0;
            res.Data["imageAngle"] = 0.0;
            res.Data["score"] = hasImg ? 0.986 : 0.0;
            res.Data["hasMachinePose"] = true;
            res.Data["hasImagePose"] = hasImg;
            res.Data["teachingComplete"] = complete;

            await SendEnvelopeAsync(res).ConfigureAwait(false);
            if (CalibrationReady != prevReady)
            {
                await PushSystemStatusAsync().ConfigureAwait(false);
            }
        }

        private async Task HandleInspectionTriggerAsync(ProtocolEnvelope req)
        {
            if (!InspectionEnabled)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.InspectionDisabled, "Inspection is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!CameraEnabled)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.CameraDisabled, "Camera is disabled.", false).ConfigureAwait(false);
                return;
            }
            if (!CameraConnected)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.CameraNotConnected, "Camera is not connected.", true).ConfigureAwait(false);
                return;
            }

            bool hasLeft = req.Data.ContainsKey("currentRLeft") && req.Data["currentRLeft"] != null;
            bool hasRight = req.Data.ContainsKey("currentRRight") && req.Data["currentRRight"] != null;
            bool hasSingle = req.Data.ContainsKey("currentR") && req.Data["currentR"] != null;

            if (hasLeft != hasRight)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "currentRLeft and currentRRight must be provided as a pair.", false).ConfigureAwait(false);
                return;
            }

            bool mapTargets = CalibrationEnabled && CalibrationReady;
            if (mapTargets && !hasLeft && !hasSingle)
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "Calibration is ready; currentRLeft and currentRRight are required.", false).ConfigureAwait(false);
                return;
            }

            double rLeft = 0.0, rRight = 0.0;
            if (hasLeft && hasRight)
            {
                if (!ProtocolDataHelper.TryDouble(req.Data, "currentRLeft", out rLeft) ||
                    !ProtocolDataHelper.TryDouble(req.Data, "currentRRight", out rRight))
                {
                    await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "Invalid R angle value.", false).ConfigureAwait(false);
                    return;
                }
            }
            else if (hasSingle)
            {
                if (!ProtocolDataHelper.TryDouble(req.Data, "currentR", out rLeft))
                {
                    await SendErrorAsync(req.MessageId, ProtocolErrorCodes.ProtocolInvalid, "Invalid currentR value.", false).ConfigureAwait(false);
                    return;
                }
                rRight = rLeft;
            }

            if (!await _workflowGate.WaitAsync(0).ConfigureAwait(false))
            {
                await SendErrorAsync(req.MessageId, ProtocolErrorCodes.Busy, "Another vision workflow is already running.", true).ConfigureAwait(false);
                return;
            }

            try
            {
                await Task.Delay(65).ConfigureAwait(false); // 模拟真实视觉 65ms 节拍

                int expectedCount = ProtocolDataHelper.GetInt(req.Data, "expectedCount", 6);
                if (expectedCount <= 0) expectedCount = 6;

                InspectionSceneSpec scene = ResolveCurrentInspectionScene();
                List<SyntheticBoardSpec> boards = scene.Boards ?? new List<SyntheticBoardSpec>();
                int actualCount = boards.Count;
                bool hasMarks = boards.Any(b => b.HasManualMark);

                string errorCode;
                bool success;
                bool pass;
                bool coordMapped = mapTargets && actualCount > 0;
                string message;

                if (actualCount == 0)
                {
                    errorCode = ProtocolErrorCodes.NoMaterial;
                    success = true;
                    pass = true;
                    coordMapped = false;
                    message = "视野内未检测到 PCB 来料（空料）";
                }
                else if (actualCount != expectedCount)
                {
                    errorCode = ProtocolErrorCodes.BoardCountMismatch;
                    success = false;
                    pass = false;
                    message = string.Format(CultureInfo.InvariantCulture, "板数不符（目标 {0} / 实际 {1}）", expectedCount, actualCount);
                }
                else if (!coordMapped)
                {
                    errorCode = ProtocolErrorCodes.CoordinateNotMapped;
                    success = false;
                    pass = false;
                    message = "检测已完成，但标定或示教未就绪，未生成取料坐标";
                }
                else if (hasMarks)
                {
                    errorCode = ProtocolErrorCodes.ManualMarkFound;
                    success = true;
                    pass = false;
                    message = "检出人工坏板标记";
                }
                else
                {
                    errorCode = ProtocolErrorCodes.None;
                    success = true;
                    pass = true;
                    message = "OK";
                }

                List<object> items = new List<object>();
                foreach (SyntheticBoardSpec b in boards)
                {
                    List<object> targets = new List<object>();
                    if (coordMapped)
                    {
                        if (LeftTeachMachine && LeftTeachImage)
                            targets.Add(BuildTargetDict(_config.LeftNozzle, _leftTeachX, _leftTeachY, _leftTeachR, b, rLeft));
                        if (RightTeachMachine && RightTeachImage)
                            targets.Add(BuildTargetDict(_config.RightNozzle, _rightTeachX, _rightTeachY, _rightTeachR, b, rRight));
                    }

                    items.Add(new Dictionary<string, object>
                    {
                        { "boardIndex", b.BoardIndex },
                        { "valid", coordMapped && targets.Count > 0 },
                        { "row", ProtocolDataHelper.Round2(b.CenterRow) },
                        { "column", ProtocolDataHelper.Round2(b.CenterColumn) },
                        { "angle", ProtocolDataHelper.Round2(b.ImageAngleDegrees) },
                        { "score", 0.978 },
                        { "hasManualMark", b.HasManualMark },
                        { "targets", targets }
                    });
                }

                ProtocolEnvelope res = ProtocolEnvelope.Create(ProtocolMessageTypes.InspectionResult, req.MessageId);
                res.Data["executed"] = true;
                res.Data["success"] = success;
                res.Data["pass"] = pass;
                res.Data["coordinateMapped"] = coordMapped;
                res.Data["errorCode"] = errorCode;
                res.Data["message"] = message;
                res.Data["expectedCount"] = expectedCount;
                res.Data["actualCount"] = actualCount;
                res.Data["hasManualMarks"] = hasMarks;
                res.Data["currentRLeft"] = ProtocolDataHelper.Round3(rLeft);
                res.Data["currentRRight"] = ProtocolDataHelper.Round3(rRight);
                res.Data["currentR"] = ProtocolDataHelper.Round3(rLeft);
                res.Data["elapsedMilliseconds"] = 68.4;
                res.Data["matchElapsedMilliseconds"] = 45.2;
                res.Data["blobElapsedMilliseconds"] = 16.8;
                res.Data["items"] = items;

                await SendEnvelopeAsync(res).ConfigureAwait(false);
            }
            finally
            {
                _workflowGate.Release();
            }
        }

        private Dictionary<string, object> BuildTargetDict(
            NozzlePhysicalModel nozzle,
            double teachX,
            double teachY,
            double teachR,
            SyntheticBoardSpec board,
            double currentR)
        {
            double bx, by, tx, ty;
            _config.ImageToStage(nozzle, board.CenterColumn, board.CenterRow, out bx, out by);
            _config.ImageToStage(nozzle, nozzle.TeachImageColumn, nozzle.TeachImageRow, out tx, out ty);

            double deltaImageAngle = NormalizeDegrees(board.ImageAngleDegrees - nozzle.TeachImageAngleDegrees);
            double pickR = teachR + _config.RotationDirectionMultiplier * deltaImageAngle;
            double rOffset = NormalizeDegrees(pickR - currentR);
            double targetR = currentR + rOffset;

            double armX = teachX - tx;
            double armY = teachY - ty;
            double rad = -deltaImageAngle * Math.PI / 180.0;
            double targetX = bx + armX * Math.Cos(rad) - armY * Math.Sin(rad);
            double targetY = by + armX * Math.Sin(rad) + armY * Math.Cos(rad);

            return new Dictionary<string, object>
            {
                { "side", nozzle.Nozzle },
                { "axis", nozzle.AxisR },
                { "x", ProtocolDataHelper.Round3(targetX) },
                { "y", ProtocolDataHelper.Round3(targetY) },
                { "rOffset", ProtocolDataHelper.Round3(rOffset) },
                { "targetR", ProtocolDataHelper.Round3(targetR) },
                { "pickR", ProtocolDataHelper.Round3(targetR) },
                { "blindPlaceR", ProtocolDataHelper.Round3(teachR) }
            };
        }

        private InspectionSceneSpec ResolveCurrentInspectionScene()
        {
            List<InspectionSceneSpec> scenes = _config.BuildInspectionScenes();
            string activeKey = _feedBridge != null && _feedBridge.CurrentAsset != null ? _feedBridge.CurrentAsset.Key : "";
            InspectionSceneSpec found = scenes.FirstOrDefault(s => string.Equals(s.Key, activeKey, StringComparison.OrdinalIgnoreCase));
            return found ?? scenes[0];
        }

        private async Task SendCalibrationCompletedAsync(
            string sessionId,
            string nozzle,
            string axisR,
            bool success,
            string errorCode,
            string message,
            string correlationId,
            bool includeMetrics)
        {
            ProtocolEnvelope done = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationCompleted, correlationId);
            done.Data["sessionId"] = sessionId;
            done.Data["nozzle"] = nozzle;
            done.Data["axisR"] = axisR;
            done.Data["success"] = success;
            done.Data["errorCode"] = errorCode;
            done.Data["message"] = message;
            done.Data["resolutionX"] = includeMetrics ? ProtocolDataHelper.Round6(_config.ResolutionXMmPerPx) : 0.0;
            done.Data["resolutionY"] = includeMetrics ? ProtocolDataHelper.Round6(_config.ResolutionYMmPerPx) : 0.0;
            done.Data["rmsResidualPixels"] = includeMetrics ? 0.042 : 0.0;
            done.Data["rmsResidualStage"] = includeMetrics ? 0.015 : 0.0;
            done.Data["maxResidualPixels"] = includeMetrics ? 0.088 : 0.0;
            done.Data["rotationCenterRmsPixels"] = includeMetrics ? 0.065 : 0.0;
            done.Data["rotationAngleRmsDegrees"] = includeMetrics ? 0.018 : 0.0;
            done.Data["rmsScore"] = includeMetrics ? 99 : 0;
            done.Data["rmsGrade"] = includeMetrics ? "优秀" : "不合格";
            done.Data["rmsReasonable"] = includeMetrics;
            done.Data["rmsSummary"] = includeMetrics ? "平移与旋转残差均满足验收标准" : message;
            await SendEnvelopeAsync(done).ConfigureAwait(false);
        }

        private async Task PushSystemStatusAsync()
        {
            if (_activeStream == null) return;
            ProtocolEnvelope status = ProtocolEnvelope.Create(ProtocolMessageTypes.SystemStatus);
            FillStatus(status.Data);
            await SendEnvelopeAsync(status).ConfigureAwait(false);
        }

        private void FillStatus(IDictionary<string, object> data)
        {
            data["role"] = "vision";
            data["ready"] = Ready;
            data["cameraEnabled"] = CameraEnabled;
            data["cameraConnected"] = CameraConnected;
            data["calibrationEnabled"] = CalibrationEnabled;
            data["calibrationReady"] = CalibrationReady;
            data["inspectionEnabled"] = InspectionEnabled;
            data["protocolVersion"] = "1.1";
        }

        private async Task SendErrorAsync(string correlationId, string code, string message, bool retryable)
        {
            ProtocolEnvelope err = ProtocolEnvelope.Create(ProtocolMessageTypes.Error, correlationId);
            err.Data["code"] = code;
            err.Data["message"] = message;
            err.Data["retryable"] = retryable;
            await SendEnvelopeAsync(err).ConfigureAwait(false);
        }

        private async Task SendEnvelopeAsync(ProtocolEnvelope envelope)
        {
            byte[] payload = ProtocolJsonCodec.Serialize(envelope);
            byte[] frame = new byte[4 + payload.Length];
            uint len = (uint)payload.Length;
            frame[0] = (byte)((len >> 24) & 0xFF);
            frame[1] = (byte)((len >> 16) & 0xFF);
            frame[2] = (byte)((len >> 8) & 0xFF);
            frame[3] = (byte)(len & 0xFF);
            Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);

            await _sendGate.WaitAsync().ConfigureAwait(false);
            try
            {
                NetworkStream stream;
                lock (_sync) stream = _activeStream;
                if (stream == null) return;
                await stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }

        private static async Task<ProtocolEnvelope> WaitWithTimeoutAsync(Task<ProtocolEnvelope> task, int timeoutMs, CancellationToken token)
        {
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                linked.CancelAfter(timeoutMs);
                Task delay = Task.Delay(Timeout.Infinite, linked.Token);
                Task winner = await Task.WhenAny(task, delay).ConfigureAwait(false);
                if (ReferenceEquals(winner, task)) return await task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken token)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = await stream.ReadAsync(buffer, offset, count - offset, token).ConfigureAwait(false);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }

        private static double NormalizeDegrees(double deg)
        {
            double v = deg % 360.0;
            if (v <= -180.0) v += 360.0;
            if (v > 180.0) v -= 360.0;
            return v;
        }

        private void CloseActiveClient()
        {
            TcpClient c;
            NetworkStream s;
            lock (_sync)
            {
                c = _activeClient;
                s = _activeStream;
                _activeClient = null;
                _activeStream = null;
            }
            if (s != null) { try { s.Close(); } catch { } }
            if (c != null) { try { c.Close(); } catch { } }
        }

        private void Log(string message)
        {
            EventHandler<string> handler = ServerLog;
            if (handler != null) handler(this, message);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _sendGate.Dispose();
            _workflowGate.Dispose();
        }
    }
}
