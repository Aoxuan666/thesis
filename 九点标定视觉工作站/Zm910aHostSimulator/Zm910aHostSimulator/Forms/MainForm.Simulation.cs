using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Zm910aHostSimulator.Protocol;
using Zm910aHostSimulator.Simulation;

namespace Zm910aHostSimulator.Forms
{
    /// <summary>
    /// ZM910A 上位机模拟器——论文仿真联调协议扩展部分（sim.* 全链路触发与模拟图像调度）。
    /// 每次标定 / 示教 / 检测 / 相机切图触发均随 TCP 报文携带精确模拟图像指令，
    /// 驱动论文分支下的真实 HALCON 视觉工作站（NinePointRotationCalibration.Station）调用对应模拟图并完成真实解析。
    /// </summary>
    public partial class MainForm
    {
        private Button _btnLaunchStation;
        private Label _pillSimMode;
        private Label _pillTemplates;

        private CheckBox _chkRemoteCamEn;
        private CheckBox _chkRemoteCamConn;
        private CheckBox _chkRemoteCalEn;
        private CheckBox _chkRemoteInspEn;

        private ComboBox _cmbCalFault;
        private ComboBox _cmbTeachFault;
        private ComboBox _cmbInspFault;
        private CheckBox _chkAutoPushFrameToVision;

        private string _customExternalImagePath = string.Empty;
        private bool _isAutoStepping14Points;

        private static string GetSelectedFaultCode(ComboBox combo)
        {
            if (combo == null || combo.SelectedIndex <= 0) return string.Empty;
            string text = Convert.ToString(combo.SelectedItem, CultureInfo.InvariantCulture) ?? string.Empty;
            if (text.IndexOf("BLANK_IMAGE", StringComparison.OrdinalIgnoreCase) >= 0) return "BLANK_IMAGE";
            if (text.IndexOf("CAMERA_CAPTURE_FAILED", StringComparison.OrdinalIgnoreCase) >= 0) return "CAMERA_CAPTURE_FAILED";
            if (text.IndexOf("CAMERA_TIMEOUT", StringComparison.OrdinalIgnoreCase) >= 0) return "CAMERA_TIMEOUT";
            return string.Empty;
        }

        private void AttachSimImageDirective(
            ProtocolEnvelope envelope,
            ResourceImageAsset asset,
            string injectFault = null,
            string explicitExternalPath = null)
        {
            if (envelope == null || envelope.Data == null) return;

            if (!string.IsNullOrWhiteSpace(injectFault))
            {
                envelope.Data["simInjectFault"] = injectFault.Trim().ToUpperInvariant();
            }

            if (!string.IsNullOrWhiteSpace(explicitExternalPath) && File.Exists(explicitExternalPath))
            {
                envelope.Data["simImageKey"] = "custom_external";
                envelope.Data["simImagePath"] = Path.GetFileName(explicitExternalPath);
                envelope.Data["simImageFullPath"] = Path.GetFullPath(explicitExternalPath);
                envelope.Data["simImageLabel"] = "自定义外部图: " + Path.GetFileName(explicitExternalPath);
                return;
            }

            ResourceImageAsset effective = asset ?? _feedBridge.CurrentAsset;
            if (effective == null) return;

            envelope.Data["simImageKey"] = effective.Key ?? string.Empty;
            envelope.Data["simImagePath"] = (effective.RelativePath ?? string.Empty).Replace('\\', '/');
            envelope.Data["simImageFullPath"] = effective.FullPath ?? string.Empty;
            envelope.Data["simImageLabel"] = effective.DisplayName ?? effective.Key ?? string.Empty;
        }

        private async Task LaunchAndConnectSimulationStationAsync()
        {
            if (_btnLaunchStation == null) return;
            string originalText = _btnLaunchStation.Text;
            _btnLaunchStation.Enabled = false;
            try
            {
                _txtHostIp.Text = "127.0.0.1";
                _nudPort.Value = 9100;

                if (HostTcpClient.IsLocalPortListening(9100))
                {
                    AddSystemLog("检测到本机 9100 端口已有视觉工作站正在监听，直接连接（避免重复启动冲突）...");
                    if (_tcpClient.IsConnected && string.Equals(_tcpClient.RemoteEndpoint, "127.0.0.1:9100", StringComparison.OrdinalIgnoreCase))
                    {
                        await SendHelloAsync();
                        if (!_heartbeatTimer.Enabled) StartAutoHeartbeat(sendImmediate: false);
                    }
                    else
                    {
                        await ConnectToVisionAsync(showErrorDialog: true);
                    }
                    return;
                }

                string exePath = ResolveSimulationStationExePath();
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    MessageBox.Show(
                        "未在同级目录找到论文仿真版视觉工作站可执行文件：\nNinePointRotationCalibration_Sim\\src\\NinePointRotationCalibration.Station\\bin\\Release\\NinePointRotationCalibration.Station.exe\n\n请先使用 MSBuild 或 Visual Studio 编译 NinePointRotationCalibration_Sim\\NinePointRotationCalibration.sln。",
                        "未找到视觉工作站",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath),
                    UseShellExecute = true
                };
                Process.Start(psi);
                AddSystemLog("正在启动论文仿真版视觉工作站：" + exePath + "，等待 127.0.0.1:9100 监听就绪...");

                _btnLaunchStation.Text = "等待 9100 监听中...";
                Stopwatch sw = Stopwatch.StartNew();
                bool ready = false;
                while (sw.ElapsedMilliseconds < 15000)
                {
                    if (HostTcpClient.IsLocalPortListening(9100))
                    {
                        ready = true;
                        break;
                    }
                    await Task.Delay(250);
                }

                if (!ready)
                {
                    AddErrorLog("等待 15 秒后 9100 端口仍未开始监听，请查看视觉工作站界面日志或手动点击「1. 连接视觉端」。");
                    return;
                }

                // 稍等 150ms 让服务端完成首帧初始化，随后自动建连 + 握手 + 开启 2s 心跳
                await Task.Delay(150);
                AddSystemLog("检测到视觉工作站 127.0.0.1:9100 已监听（耗时 " + sw.ElapsedMilliseconds + "ms），自动建立 TCP 连接与握手...");
                await ConnectToVisionAsync(showErrorDialog: true);
            }
            catch (Exception ex)
            {
                AddErrorLog("启动并连接本地视觉工作站失败: " + ex.Message);
            }
            finally
            {
                _btnLaunchStation.Text = originalText;
                _btnLaunchStation.Enabled = true;
            }
        }

        private string ResolveSimulationStationExePath()
        {
            List<string> roots = new List<string>();
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir)) roots.Add(baseDir);
            if (!string.IsNullOrWhiteSpace(_feedBridge.ResourcePackRoot)) roots.Add(_feedBridge.ResourcePackRoot);

            List<string> found = new List<string>();
            foreach (string start in roots)
            {
                string cur = start;
                for (int depth = 0; depth < 7; depth++)
                {
                    string[] candidates =
                    {
                        Path.Combine(cur, "NinePointRotationCalibration_Sim", "src", "NinePointRotationCalibration.Station", "bin", "Release", "NinePointRotationCalibration.Station.exe"),
                        Path.Combine(cur, "NinePointRotationCalibration_Sim", "src", "NinePointRotationCalibration.Station", "bin", "Debug", "NinePointRotationCalibration.Station.exe"),
                        Path.Combine(cur, "NinePointRotationCalibration_Sim", "src", "NinePointRotationCalibration.Station", "bin", "x64", "Release", "NinePointRotationCalibration.Station.exe"),
                        Path.Combine(cur, "NinePointRotationCalibration_Sim", "src", "NinePointRotationCalibration.Station", "bin", "x64", "Debug", "NinePointRotationCalibration.Station.exe"),
                        Path.Combine(cur, "NinePointRotationCalibration.Station.exe")
                    };
                    foreach (string c in candidates)
                    {
                        if (File.Exists(c))
                        {
                            string full = Path.GetFullPath(c);
                            if (!found.Contains(full, StringComparer.OrdinalIgnoreCase)) found.Add(full);
                        }
                    }
                    DirectoryInfo parent = Directory.GetParent(cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (parent == null) break;
                    cur = parent.FullName;
                }
            }

            if (found.Count == 0) return null;
            return found
                .OrderByDescending(p => File.GetLastWriteTimeUtc(p))
                .First();
        }

        private async Task SendSimBootstrapAsync(string action)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再执行仿真环境控制 (" + action + ")。");
                return;
            }

            try
            {
                ProtocolEnvelope env = ProtocolEnvelope.Create(ProtocolMessageTypes.SimBootstrap);
                env.Data["action"] = action;
                env.Data["simResourcePackRoot"] = _feedBridge.ResourcePackRoot;
                _lastSentMessageId = env.MessageId;
                ProtocolEnvelope ack = await _tcpClient.SendAndWaitResponseAsync(env, 15000);
                HandleIncomingSimAck(ack);
            }
            catch (Exception ex)
            {
                AddErrorLog("执行 sim.bootstrap (" + action + ") 失败: " + ex.Message);
            }
        }

        private async Task SendSimRemoteSwitchesAsync()
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再同步开关状态。");
                return;
            }

            try
            {
                ProtocolEnvelope env = ProtocolEnvelope.Create(ProtocolMessageTypes.SimConfig);
                env.Data["simResourcePackRoot"] = _feedBridge.ResourcePackRoot;
                env.Data["ensureSimulatedCamera"] = true;
                env.Data["cameraEnabled"] = _chkRemoteCamEn.Checked;
                env.Data["cameraConnected"] = _chkRemoteCamConn.Checked;
                env.Data["calibrationEnabled"] = _chkRemoteCalEn.Checked;
                env.Data["inspectionEnabled"] = _chkRemoteInspEn.Checked;
                _lastSentMessageId = env.MessageId;
                ProtocolEnvelope ack = await _tcpClient.SendAndWaitResponseAsync(env, 6000);
                HandleIncomingSimAck(ack);
            }
            catch (Exception ex)
            {
                AddErrorLog("同步视觉工作站开关失败 (sim.config): " + ex.Message);
            }
        }

        private async Task SendSimCameraFrameAsync(ResourceImageAsset asset, string externalPath = null)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再推送模拟图像。");
                return;
            }

            try
            {
                ProtocolEnvelope env = ProtocolEnvelope.Create(ProtocolMessageTypes.SimCameraFrame);
                AttachSimImageDirective(env, asset, null, externalPath);
                _lastSentMessageId = env.MessageId;
                await _tcpClient.SendAsync(env);
            }
            catch (Exception ex)
            {
                AddErrorLog("推送模拟画面失败 (sim.camera.frame): " + ex.Message);
            }
        }

        private async Task SendSimCalibrationStartAsync(string mode)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再发起标定。");
                return;
            }

            try
            {
                string nozzle = GetSelectedCalNozzle();
                NozzlePhysicalModel model = _scenarioConfig.GetNozzle(nozzle);
                ProtocolEnvelope env = ProtocolEnvelope.Create(ProtocolMessageTypes.SimCalibrationStart);
                env.Data["nozzle"] = nozzle;
                env.Data["axisR"] = NozzleAxisHelper.GetAxisR(nozzle);
                env.Data["mode"] = mode;
                env.Data["stepX"] = ProtocolDataHelper.Round3(model.StepX);
                env.Data["stepY"] = ProtocolDataHelper.Round3(model.StepY);
                env.Data["stepR"] = ProtocolDataHelper.Round3(model.StepR);
                _lastSentMessageId = env.MessageId;
                await _tcpClient.SendAsync(env);
            }
            catch (Exception ex)
            {
                AddErrorLog("发起远程标定失败 (sim.calibration.start): " + ex.Message);
            }
        }

        private async Task SendSimCalibrationTriggerPointAsync(string nozzle, int pointNumber, string overrideFault = null)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再触发标定点。");
                return;
            }

            NozzlePhysicalModel model = _scenarioConfig.GetNozzle(nozzle);
            List<CalibrationPointSpec> plan = _scenarioConfig.BuildCalibrationPlan(model);
            CalibrationPointSpec pt = plan.FirstOrDefault(p => p.PointNumber == pointNumber);
            if (pt == null) return;

            ResourceImageAsset asset = _feedBridge.FindCalibrationAsset(nozzle, pointNumber);
            if (asset != null) SelectAndPreviewAsset(asset, true);

            double originX = (double)_nudOriginX.Value;
            double originY = (double)_nudOriginY.Value;
            double originR = (double)_nudOriginR.Value;
            double x = ProtocolDataHelper.Round3(originX + pt.OffsetX);
            double y = ProtocolDataHelper.Round3(originY + pt.OffsetY);
            double r = ProtocolDataHelper.Round3(originR + pt.OffsetR);

            SetVirtualAxis(
                x, y,
                nozzle == "Left" ? r : _axisR1,
                nozzle == "Right" ? r : _axisR2,
                "模拟触发标定点 " + pointNumber);

            string fault = overrideFault ?? GetSelectedFaultCode(_cmbCalFault);

            ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimCalibrationTriggerPoint);
            req.Data["nozzle"] = nozzle;
            req.Data["axisR"] = NozzleAxisHelper.GetAxisR(nozzle);
            req.Data["pointNumber"] = pointNumber;
            req.Data["x"] = x;
            req.Data["y"] = y;
            req.Data["r"] = r;
            AttachSimImageDirective(req, asset, fault);

            if (pointNumber >= 1 && pointNumber <= 14)
            {
                _calPointButtons[pointNumber - 1].BackColor = ColorWarning;
                _calPointButtons[pointNumber - 1].ForeColor = Color.White;
                if (pointNumber - 1 < _gridCalPoints.Rows.Count)
                {
                    _gridCalPoints.Rows[pointNumber - 1].Cells[2].Value =
                        string.Format(CultureInfo.InvariantCulture, "{0:0.000}, {1:0.000}, {2:0.000}°", x, y, r);
                    _gridCalPoints.Rows[pointNumber - 1].Cells[5].Value = "解析中...";
                }
            }

            _lblCalPendingBanner.Text = string.Format(
                CultureInfo.InvariantCulture,
                "【模拟单点触发】已向视觉发送 {0}/{1} 点{2:00} + 模拟图 ({3})，等待真实 HALCON 解析...",
                nozzle, NozzleAxisHelper.GetAxisR(nozzle), pointNumber, asset == null ? "" : Path.GetFileName(asset.FullPath));
            _lblCalPendingBanner.BackColor = Color.FromArgb(228, 240, 255);

            _lastSentMessageId = req.MessageId;
            await _tcpClient.SendAsync(req);
        }

        private async Task SendSimCalibrationSolveAsync(string nozzle = null)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站再触发标定求解。");
                return;
            }

            string targetNozzle = string.IsNullOrWhiteSpace(nozzle) ? GetSelectedCalNozzle() : NozzleAxisHelper.NormalizeNozzle(nozzle);
            ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimCalibrationSolve);
            req.Data["nozzle"] = targetNozzle;
            req.Data["axisR"] = NozzleAxisHelper.GetAxisR(targetNozzle);
            _lastSentMessageId = req.MessageId;
            _lblCalPendingBanner.Text = "正在通知视觉执行 " + targetNozzle + " 真实 HALCON 9+5 标定求解并落盘...";
            _lblCalPendingBanner.BackColor = Color.FromArgb(228, 240, 255);
            await _tcpClient.SendAsync(req);
        }

        private async Task RunAll14PointsSimTriggerSequenceAsync()
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站。");
                return;
            }
            if (_isAutoStepping14Points)
            {
                AddSystemLog("14 点一键步进演练正在进行中，请稍候。");
                return;
            }

            _isAutoStepping14Points = true;
            try
            {
                string nozzle = GetSelectedCalNozzle();
                int delayMs = Math.Max(60, (int)_nudAutoDelayMs.Value);
                ResetCalibrationUiState();
                AddSystemLog("开始执行 " + NozzleAxisHelper.GetDisplayName(nozzle) + " 14 点模拟触发全链路演练（每步调用对应模拟图 + 真实 HALCON 解析）...");

                for (int pt = 1; pt <= 14; pt++)
                {
                    if (!_tcpClient.IsConnected) break;
                    NozzlePhysicalModel model = _scenarioConfig.GetNozzle(nozzle);
                    CalibrationPointSpec spec = _scenarioConfig.BuildCalibrationPlan(model)[pt - 1];
                    ResourceImageAsset asset = _feedBridge.FindCalibrationAsset(nozzle, pt);
                    if (asset != null) SelectAndPreviewAsset(asset, true);

                    double x = ProtocolDataHelper.Round3((double)_nudOriginX.Value + spec.OffsetX);
                    double y = ProtocolDataHelper.Round3((double)_nudOriginY.Value + spec.OffsetY);
                    double r = ProtocolDataHelper.Round3((double)_nudOriginR.Value + spec.OffsetR);
                    SetVirtualAxis(x, y, nozzle == "Left" ? r : _axisR1, nozzle == "Right" ? r : _axisR2, "自动步进 点" + pt);

                    ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimCalibrationTriggerPoint);
                    req.Data["nozzle"] = nozzle;
                    req.Data["axisR"] = NozzleAxisHelper.GetAxisR(nozzle);
                    req.Data["pointNumber"] = pt;
                    req.Data["x"] = x;
                    req.Data["y"] = y;
                    req.Data["r"] = r;
                    AttachSimImageDirective(req, asset, GetSelectedFaultCode(_cmbCalFault));

                    _lastSentMessageId = req.MessageId;
                    ProtocolEnvelope resp = await _tcpClient.SendAndWaitResponseAsync(req, 8000);
                    if (resp != null && string.Equals(resp.Type, ProtocolMessageTypes.Error, StringComparison.OrdinalIgnoreCase))
                    {
                        AddErrorLog("点 " + pt + " 返回错误，终止一键 14 点演练。");
                        return;
                    }
                    if (resp != null && string.Equals(resp.Type, ProtocolMessageTypes.CalibrationPointResult, StringComparison.OrdinalIgnoreCase) &&
                        !ProtocolDataHelper.GetBool(resp.Data, "success", false))
                    {
                        AddErrorLog("点 " + pt + " 匹配失败，终止一键 14 点演练。");
                        return;
                    }
                    await Task.Delay(delayMs);
                }

                if (_tcpClient.IsConnected)
                {
                    await SendSimCalibrationSolveAsync(nozzle);
                }
            }
            catch (Exception ex)
            {
                AddErrorLog("一键 14 点演练异常: " + ex.Message);
            }
            finally
            {
                _isAutoStepping14Points = false;
            }
        }

        private async Task SendSimTeachingPoseQueryAsync(string nozzle)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站。");
                return;
            }

            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimTeachingPoseQuery);
            req.Data["nozzle"] = normalized;
            req.Data["axisR"] = NozzleAxisHelper.GetAxisR(normalized);
            _lastSentMessageId = req.MessageId;
            await _tcpClient.SendAsync(req);
        }

        private async Task SendSimTeachingLocateAsync(string nozzle, string assetKey)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站。");
                return;
            }

            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            ResourceImageAsset asset = _feedBridge.FindByKey(assetKey);
            if (asset != null) SelectAndPreviewAsset(asset, true);

            ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimTeachingLocate);
            req.Data["nozzle"] = normalized;
            req.Data["axisR"] = NozzleAxisHelper.GetAxisR(normalized);
            AttachSimImageDirective(req, asset, GetSelectedFaultCode(_cmbTeachFault));
            _lastSentMessageId = req.MessageId;
            await _tcpClient.SendAsync(req);
        }

        private async Task SendSimTeachingClearAsync(string nozzleOrBoth)
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站。");
                return;
            }

            try
            {
                ProtocolEnvelope req = ProtocolEnvelope.Create(ProtocolMessageTypes.SimTeachingClear);
                req.Data["nozzle"] = nozzleOrBoth;
                _lastSentMessageId = req.MessageId;
                ProtocolEnvelope ack = await _tcpClient.SendAndWaitResponseAsync(req, 5000);
                HandleIncomingSimAck(ack);
            }
            catch (Exception ex)
            {
                AddErrorLog("清除示教失败 (sim.teaching.clear): " + ex.Message);
            }
        }

        private async Task TriggerCustomExternalImageInspectionAsync()
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先连接视觉工作站。");
                return;
            }

            using (OpenFileDialog dlg = new OpenFileDialog
            {
                Title = "选择任意本地 PCB 图像触发视觉工作站实时检测",
                Filter = "图像文件 (*.png;*.bmp;*.jpg;*.jpeg)|*.png;*.bmp;*.jpg;*.jpeg|全部文件 (*.*)|*.*"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _customExternalImagePath = dlg.FileName;
                DisplayPreviewImage(_customExternalImagePath, "自定义外部图像", _customExternalImagePath);
                await SendInspectionTriggerAsync(_cmbInspRMode.SelectedIndex, overrideFault: null, explicitExternalPath: _customExternalImagePath);
            }
        }

        private void HandleIncomingSimAck(ProtocolEnvelope env)
        {
            if (env == null || env.Data == null) return;
            string action = ProtocolDataHelper.GetString(env.Data, "action");
            bool ok = ProtocolDataHelper.GetBool(env.Data, "success", true);
            string code = ProtocolDataHelper.GetString(env.Data, "errorCode", ProtocolErrorCodes.None);
            string msg = ProtocolDataHelper.GetString(env.Data, "message");
            string imgUsed = ProtocolDataHelper.GetString(env.Data, "simImageUsed");

            ApplyVisionStatus(env.Data, "sim.ack (" + action + ")");
            string info = string.Format(
                CultureInfo.InvariantCulture,
                "[sim.ack] action={0}, ok={1}, code={2}{3} | {4}",
                action, ok, code,
                string.IsNullOrWhiteSpace(imgUsed) ? "" : ", img=" + imgUsed,
                msg);
            if (ok) AddSystemLog(info);
            else AddErrorLog(info);
        }
    }
}
