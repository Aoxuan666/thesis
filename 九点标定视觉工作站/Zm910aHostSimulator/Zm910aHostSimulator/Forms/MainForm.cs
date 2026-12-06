using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Zm910aHostSimulator.Protocol;
using Zm910aHostSimulator.Simulation;

namespace Zm910aHostSimulator.Forms
{
    /// <summary>
    /// ZM910A 上位机全链路步进模拟器主窗体（C# WinForms / TCP 协议 v1.1）。
    /// 设计目标：所有触发与应答动作均对应清晰独立的按钮，一步一步完成：
    ///   ① TCP 建连 / 握手 / 心跳 / 异常协议测试
    ///   ② 左(R1) / 右(R2) 双吸嘴 14 点 (9+5) 标定逐点应答、拒绝、运动失败与中止
    ///   ③ 两步示教实时轴位应答（teaching.pose.request/response）与远程示教推送（teaching.submit/result）
    ///   ④ 生产检测全工况触发（全OK / 坏板白叉NG / 缺板 / 空料 / 大角度跨±180°连续R / 并发BUSY / 边界非法）
    ///   ⑤ 模拟图像资源包生成、实时预览与虚拟相机投图联动 + 可选内置虚拟视觉端本机自闭环演练
    /// </summary>
    public partial class MainForm : Form
    {
        private sealed class ProtocolLogEntry
        {
            public string TimeText { get; set; }
            public string Direction { get; set; }
            public string Type { get; set; }
            public string Summary { get; set; }
            public string MessageId { get; set; }
            public string CorrelationId { get; set; }
            public string PrettyJson { get; set; }
            public bool IsHeartbeat { get; set; }
        }

        private sealed class PendingCalStartInfo
        {
            public string RequestMessageId { get; set; }
            public string SessionId { get; set; }
            public string Nozzle { get; set; }
            public string AxisR { get; set; }
            public double StepX { get; set; }
            public double StepY { get; set; }
            public double StepR { get; set; }
        }

        private sealed class PendingCalMoveInfo
        {
            public string RequestMessageId { get; set; }
            public string SessionId { get; set; }
            public string AxisR { get; set; }
            public int PointNumber { get; set; }
            public string Kind { get; set; }
            public double OffsetX { get; set; }
            public double OffsetY { get; set; }
            public double OffsetR { get; set; }
            public bool SharedOrigin { get; set; }
        }

        private sealed class PendingTeachPoseInfo
        {
            public string RequestMessageId { get; set; }
            public string Nozzle { get; set; }
            public string AxisR { get; set; }
        }

        private readonly SimulationScenarioConfig _scenarioConfig;
        private readonly VirtualCameraFeedBridge _feedBridge;
        private readonly HostTcpClient _tcpClient;
        private readonly MockVisionLoopbackServer _mockServer;
        private readonly System.Windows.Forms.Timer _heartbeatTimer;
        private readonly List<ProtocolLogEntry> _logEntries = new List<ProtocolLogEntry>();

        // 虚拟机械轴当前实时位置
        private double _axisX;
        private double _axisY;
        private double _axisR1;
        private double _axisR2;

        // 标定会话锁存状态
        private string _activeCalSessionId = string.Empty;
        private string _activeCalNozzle = "Left";
        private double _latchedOriginX;
        private double _latchedOriginY;
        private double _latchedOriginR;
        private PendingCalStartInfo _pendingCalStart;
        private PendingCalMoveInfo _pendingCalMove;
        private PendingTeachPoseInfo _pendingTeachPose;
        private string _lastSentMessageId = string.Empty;
        private int _heartbeatCount;
        private bool _heartbeatInFlight;
        private readonly HashSet<string> _heartbeatMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 顶部状态栏控件
        private TextBox _txtHostIp;
        private NumericUpDown _nudPort;
        private TextBox _txtStationName;
        private Button _btnConnect;
        private Button _btnDisconnect;
        private Button _btnToggleMockServer;
        private Label _pillTcp;
        private Label _pillHeartbeat;
        private Label _pillReady;
        private Label _pillCamConn;
        private Label _pillCalReady;
        private Label _pillInspEn;
        private Label _lblAxisTelemetry;
        private Label _lblFeedStatus;

        // Tab 1: 建连与心跳
        private Button _btnSendHello;
        private Button _btnSendHeartbeatOnce;
        private Button _btnToggleAutoHeartbeat;
        private CheckBox _chkAutoHelloAndHeartbeat;
        private CheckBox _chkWatchdog6s;
        private Label _lblVisionStatusDetail;
        private CheckBox _chkMockCamEn;
        private CheckBox _chkMockCamConn;
        private CheckBox _chkMockCalEn;
        private CheckBox _chkMockInspEn;

        // Tab 2: 14点标定
        private ComboBox _cmbCalNozzle;
        private NumericUpDown _nudOriginX;
        private NumericUpDown _nudOriginY;
        private NumericUpDown _nudOriginR;
        private CheckBox _chkAutoReplyCal;
        private NumericUpDown _nudAutoDelayMs;
        private Label _lblCalPendingBanner;
        private Button _btnCalStartAccept;
        private Button _btnCalStartReject;
        private TextBox _txtRejectReason;
        private Button _btnCalReplyCurrentMove;
        private ComboBox _cmbMotionFailCode;
        private TextBox _txtMotionFailMsg;
        private Button _btnCalMotionFailed;
        private Button _btnCalCancel;
        private readonly Button[] _calPointButtons = new Button[14];
        private DataGridView _gridCalPoints;
        private Label _lblCalSummary;

        // Tab 3: 左右示教
        private NumericUpDown _nudTeachLeftX, _nudTeachLeftY, _nudTeachLeftR;
        private NumericUpDown _nudTeachRightX, _nudTeachRightY, _nudTeachRightR;
        private Label _lblTeachPosePending;
        private Button _btnTeachPoseReplyOk;
        private Button _btnTeachPoseReplyFail;
        private CheckBox _chkAutoReplyTeachPose;
        private Label _lblTeachStatusLeft;
        private Label _lblTeachStatusRight;

        // Tab 4: 生产检测
        private NumericUpDown _nudInspRLeft;
        private NumericUpDown _nudInspRRight;
        private NumericUpDown _nudInspExpectedCount;
        private CheckBox _chkInspArchive;
        private ComboBox _cmbInspRMode;
        private Label _lblInspSummary;
        private DataGridView _gridInspItems;

        // Tab 5: 资源包管理
        private TextBox _txtPackRoot;
        private TextBox _txtFeedDir;
        private CheckBox _chkAutoSyncFeed;
        private ComboBox _cmbAssetCategory;
        private DataGridView _gridAssets;

        // 右侧预览与报文监控
        private PictureBox _picPreview;
        private Label _lblPreviewTitle;
        private Label _lblPreviewMeta;
        private CheckBox _chkHideHeartbeatLogs;
        private DataGridView _gridLogs;
        private TextBox _txtJsonInspector;

        public MainForm()
        {
            _scenarioConfig = SimulationScenarioConfig.CreateDefault();
            _feedBridge = new VirtualCameraFeedBridge(_scenarioConfig);
            _tcpClient = new HostTcpClient();
            _mockServer = new MockVisionLoopbackServer(_scenarioConfig, _feedBridge);

            _axisX = _scenarioConfig.LeftNozzle.OriginX;
            _axisY = _scenarioConfig.LeftNozzle.OriginY;
            _axisR1 = _scenarioConfig.LeftNozzle.OriginR;
            _axisR2 = _scenarioConfig.RightNozzle.OriginR;

            _heartbeatTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _heartbeatTimer.Tick += async (s, e) => await SendHeartbeatAsync(silent: true);

            InitializeUi();
            WireEvents();
            EnsureInitialResourcePack();
            RefreshAxisTelemetry();
            RefreshCalibrationPointGrid();
            RefreshAssetGrid();
            UpdatePendingActionButtons();
        }

        private void InitializeUi()
        {
            Text = "ZM910A 上位机全链路仿真触发模拟器（论文仿真联调协议 · 驱动真实 HALCON 视觉工作站）";
            Size = new Size(1560, 950);
            MinimumSize = new Size(1240, 760);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = ColorPanelBg;
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);

            Panel topBar = BuildTopBanner();
            SplitContainer mainSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 6,
                BackColor = Color.FromArgb(220, 226, 236)
            };

            TabControl stepTabs = BuildStepTabs();
            mainSplit.Panel1.Controls.Add(stepTabs);
            mainSplit.Panel1.Padding = new Padding(6);
            mainSplit.Panel1.BackColor = ColorPanelBg;

            Control rightPane = BuildRightMonitorPane();
            mainSplit.Panel2.Controls.Add(rightPane);
            mainSplit.Panel2.Padding = new Padding(6);
            mainSplit.Panel2.BackColor = ColorPanelBg;

            Controls.Add(mainSplit);
            Controls.Add(topBar);

            Shown += (s, e) =>
            {
                try
                {
                    mainSplit.SplitterDistance = (int)(mainSplit.Width * 0.58);
                }
                catch { }
            };
        }

        private Panel BuildTopBanner()
        {
            Panel container = new Panel
            {
                Dock = DockStyle.Top,
                Height = 128,
                BackColor = ColorHeaderBg,
                Padding = new Padding(10, 4, 10, 4)
            };

            FlowLayoutPanel row1 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 40,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = ColorHeaderBg
            };

            Label lblIp = new Label { Text = "视觉IP:", ForeColor = Color.White, AutoSize = true, Margin = new Padding(2, 10, 2, 4) };
            _txtHostIp = new TextBox { Text = "127.0.0.1", Width = 108, Margin = new Padding(2, 7, 8, 4) };

            Label lblPort = new Label { Text = "端口:", ForeColor = Color.White, AutoSize = true, Margin = new Padding(2, 10, 2, 4) };
            _nudPort = CreateNumeric(1, 65535, 9100, 0, 1, 68);
            _nudPort.Margin = new Padding(2, 7, 8, 4);

            Label lblStation = new Label { Text = "机台号:", ForeColor = Color.White, AutoSize = true, Margin = new Padding(2, 10, 2, 4) };
            _txtStationName = new TextBox { Text = "ZM910A-SIM-01", Width = 114, Margin = new Padding(2, 7, 10, 4) };

            _btnConnect = CreateActionButton("1. 连接视觉端", ColorSuccess, 114, 30);
            _btnDisconnect = CreateActionButton("断开连接", ColorDanger, 78, 30);
            _btnDisconnect.Enabled = false;
            _btnLaunchStation = CreateActionButton("启动并连接仿真视觉(9100)", Color.FromArgb(14, 116, 144), 184, 30);
            _btnLaunchStation.Click += async (s, e) => await LaunchAndConnectSimulationStationAsync();
            _btnToggleMockServer = CreateActionButton("内置模拟视觉(9101)", ColorPrimary, 142, 30);

            row1.Controls.AddRange(new Control[]
            {
                lblIp, _txtHostIp, lblPort, _nudPort, lblStation, _txtStationName,
                _btnConnect, _btnDisconnect, _btnLaunchStation, _btnToggleMockServer
            });

            FlowLayoutPanel rowPills = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = ColorHeaderBg,
                Padding = new Padding(0, 1, 0, 1)
            };

            _pillTcp = CreateStatusPill("TCP: 未连接");
            _pillHeartbeat = CreateStatusPill("心跳: 停止");
            _pillReady = CreateStatusPill("Ready: ?");
            _pillCamConn = CreateStatusPill("相机: ?");
            _pillCalReady = CreateStatusPill("标定就绪: ?");
            _pillInspEn = CreateStatusPill("检测: ?");
            _pillSimMode = CreateStatusPill("仿真: ?");
            _pillTemplates = CreateStatusPill("模板: ?");

            rowPills.Controls.AddRange(new Control[]
            {
                _pillTcp, _pillHeartbeat, _pillReady, _pillCamConn, _pillCalReady, _pillInspEn, _pillSimMode, _pillTemplates
            });

            FlowLayoutPanel row2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.FromArgb(34, 46, 64),
                Padding = new Padding(6, 3, 6, 2)
            };

            _lblAxisTelemetry = new Label
            {
                Text = "虚拟机械轴实时位置: X=650.000  Y=210.000  R1=0.000°  R2=0.000°",
                ForeColor = Color.FromArgb(148, 226, 255),
                AutoSize = true,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                Margin = new Padding(4, 6, 16, 4)
            };

            Button btnGoOriginL = CreateSecondaryButton("移至左标定原点", 118, 26);
            Button btnGoOriginR = CreateSecondaryButton("移至右标定原点", 118, 26);
            Button btnGoTeachL = CreateSecondaryButton("移至左示教位", 104, 26);
            Button btnGoTeachR = CreateSecondaryButton("移至右示教位", 104, 26);

            btnGoOriginL.Click += (s, e) => SetVirtualAxis(_scenarioConfig.LeftNozzle.OriginX, _scenarioConfig.LeftNozzle.OriginY, _scenarioConfig.LeftNozzle.OriginR, _axisR2, "左标定原点");
            btnGoOriginR.Click += (s, e) => SetVirtualAxis(_scenarioConfig.RightNozzle.OriginX, _scenarioConfig.RightNozzle.OriginY, _axisR1, _scenarioConfig.RightNozzle.OriginR, "右标定原点");
            btnGoTeachL.Click += (s, e) => SetVirtualAxis((double)_nudTeachLeftX.Value, (double)_nudTeachLeftY.Value, (double)_nudTeachLeftR.Value, _axisR2, "左示教位");
            btnGoTeachR.Click += (s, e) => SetVirtualAxis((double)_nudTeachRightX.Value, (double)_nudTeachRightY.Value, _axisR1, (double)_nudTeachRightR.Value, "右示教位");

            _lblFeedStatus = new Label
            {
                Text = "虚拟相机投图: 未选择",
                ForeColor = Color.FromArgb(220, 232, 245),
                AutoSize = true,
                Margin = new Padding(12, 6, 4, 4)
            };

            row2.Controls.AddRange(new Control[] { _lblAxisTelemetry, btnGoOriginL, btnGoOriginR, btnGoTeachL, btnGoTeachR, _lblFeedStatus });

            container.Controls.Add(row2);
            container.Controls.Add(rowPills);
            container.Controls.Add(row1);
            return container;
        }

        private TabControl BuildStepTabs()
        {
            TabControl tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold)
            };

            tabs.TabPages.Add(BuildTab1Connection());
            tabs.TabPages.Add(BuildTab2Calibration());
            tabs.TabPages.Add(BuildTab3Teaching());
            tabs.TabPages.Add(BuildTab4Inspection());
            tabs.TabPages.Add(BuildTab5ResourcePack());
            return tabs;
        }

        private TabPage BuildTab1Connection()
        {
            TabPage page = new TabPage("① 建连与心跳") { BackColor = ColorPanelBg, Padding = new Padding(4) };

            GroupBox grpBasic = CreateStyledGroup("步骤 1 · 建连握手与 2s 心跳保活（每个触发独立按钮）");
            FlowLayoutPanel flow1 = CreateWrappingFlow(grpBasic);

            Button btnStepConnect = CreateActionButton("1.1 建立 TCP 连接", ColorSuccess, 165, 34);
            btnStepConnect.Click += async (s, e) => await ConnectToVisionAsync();

            _btnSendHello = CreateActionButton("1.2 发送握手 system.hello", ColorPrimary, 196, 34);
            _btnSendHello.Click += async (s, e) => await SendHelloAsync();

            _btnSendHeartbeatOnce = CreateActionButton("1.3 手动发 1 次心跳", Color.FromArgb(46, 125, 152), 165, 34);
            _btnSendHeartbeatOnce.Click += async (s, e) => await SendHeartbeatAsync(silent: false);

            _btnToggleAutoHeartbeat = CreateActionButton("1.4 开启 2s 自动心跳", ColorWarning, 175, 34);
            _btnToggleAutoHeartbeat.Click += (s, e) => ToggleAutoHeartbeat();

            _chkAutoHelloAndHeartbeat = new CheckBox
            {
                Text = "建连后自动握手并开启 2s 心跳（防 6s 超时断线）",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(6, 9, 8, 4),
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Regular)
            };

            _chkWatchdog6s = new CheckBox
            {
                Text = "启用 6000ms 无活动断线看门狗",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(6, 9, 8, 4),
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Regular)
            };
            _chkWatchdog6s.CheckedChanged += (s, e) => _tcpClient.EnableInactivityWatchdog = _chkWatchdog6s.Checked;

            flow1.Controls.AddRange(new Control[] { btnStepConnect, _btnSendHello, _btnSendHeartbeatOnce, _btnToggleAutoHeartbeat, _chkAutoHelloAndHeartbeat, _chkWatchdog6s });

            GroupBox grpBoundary = CreateStyledGroup("协议边界与异常处理验证（验证 system.error）");
            FlowLayoutPanel flow2 = CreateWrappingFlow(grpBoundary);

            Button btnDup = CreateSecondaryButton("1.5 重发上一条 messageId (验 DUPLICATE_MESSAGE)", 320, 32);
            btnDup.Click += async (s, e) => await SendDuplicateMessageTestAsync();

            Button btnUnknown = CreateSecondaryButton("1.6 发送未知消息类型 (验 MESSAGE_TYPE_UNSUPPORTED)", 340, 32);
            btnUnknown.Click += async (s, e) => await SendUnsupportedTypeTestAsync();

            flow2.Controls.AddRange(new Control[] { btnDup, btnUnknown });

            GroupBox grpStatus = CreateStyledGroup("视觉工作站实时能力与开关状态（来自 system.ack 与主动推送 system.status）");
            _lblVisionStatusDetail = new Label
            {
                Text = "尚未握手。连接视觉工作站后请先点击 [1.2 发送握手 system.hello] 读取工作站实时状态。",
                Dock = DockStyle.Top,
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(40, 52, 68),
                Padding = new Padding(4, 6, 4, 6)
            };
            grpStatus.Controls.Add(_lblVisionStatusDetail);

            GroupBox grpSimEnv = CreateStyledGroup("论文仿真视觉工作站一键环境控制（sim.bootstrap / sim.config · 直连 9100 真实 HALCON 工作站）");
            FlowLayoutPanel flowSimEnv = CreateWrappingFlow(grpSimEnv);

            Button btnBootstrap = CreateActionButton("1.7 初始化真实HALCON模板 (sim.bootstrap)", ColorSuccess, 286, 32);
            btnBootstrap.Click += async (s, e) => await SendSimBootstrapAsync("init_templates");

            Button btnResetAll = CreateActionButton("1.8 重置标定+示教 (reset_all)", ColorWarning, 212, 32);
            btnResetAll.Click += async (s, e) => await SendSimBootstrapAsync("reset_all");

            Button btnClearTemplates = CreateSecondaryButton("1.9 清空模板 (验 TEMPLATE_MISSING)", 246, 30);
            btnClearTemplates.Click += async (s, e) => await SendSimBootstrapAsync("clear_templates");

            _chkRemoteCamEn = new CheckBox { Text = "相机使能", Checked = true, AutoSize = true, Margin = new Padding(6, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkRemoteCamConn = new CheckBox { Text = "相机在线", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkRemoteCalEn = new CheckBox { Text = "标定使能", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkRemoteInspEn = new CheckBox { Text = "检测使能", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };

            Button btnSyncRemoteSwitches = CreateActionButton("同步开关到视觉工作站 (sim.config)", ColorPrimary, 236, 30);
            btnSyncRemoteSwitches.Click += async (s, e) => await SendSimRemoteSwitchesAsync();

            flowSimEnv.Controls.AddRange(new Control[]
            {
                btnBootstrap, btnResetAll, btnClearTemplates,
                _chkRemoteCamEn, _chkRemoteCamConn, _chkRemoteCalEn, _chkRemoteInspEn, btnSyncRemoteSwitches
            });

            GroupBox grpMock = CreateStyledGroup("可选：内置模拟视觉端控制（无真实视觉工作站进程时纯本机演练，连接 127.0.0.1:9101）");
            FlowLayoutPanel flowMock = CreateWrappingFlow(grpMock);

            Button btnMockConnect = CreateActionButton("一键启停模拟视觉并连接 9101", Color.FromArgb(88, 66, 158), 228, 32);
            btnMockConnect.Click += async (s, e) => await QuickStartAndConnectMockServerAsync();

            _chkMockCamEn = new CheckBox { Text = "相机使能", Checked = true, AutoSize = true, Margin = new Padding(6, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkMockCamConn = new CheckBox { Text = "相机在线", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkMockCalEn = new CheckBox { Text = "标定使能", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkMockInspEn = new CheckBox { Text = "检测使能", Checked = true, AutoSize = true, Margin = new Padding(4, 9, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };

            Button btnPushMockStatus = CreateSecondaryButton("推送模拟视觉开关变化 (system.status)", 250, 30);
            btnPushMockStatus.Click += async (s, e) =>
            {
                if (!_mockServer.IsRunning)
                {
                    AddSystemLog("请先启动内置模拟视觉端。");
                    return;
                }
                await _mockServer.UpdateSwitchesAsync(_chkMockCamEn.Checked, _chkMockCamConn.Checked, _chkMockCalEn.Checked, _chkMockInspEn.Checked);
            };

            flowMock.Controls.AddRange(new Control[] { btnMockConnect, _chkMockCamEn, _chkMockCamConn, _chkMockCalEn, _chkMockInspEn, btnPushMockStatus });

            page.Controls.Add(CreateScrollableGroupStack(grpBasic, grpSimEnv, grpBoundary, grpStatus, grpMock));
            return page;
        }

        private TabPage BuildTab2Calibration()
        {
            TabPage page = new TabPage("② 14点标定交互") { BackColor = ColorPanelBg, Padding = new Padding(6) };

            // 1. 参数与模式区
            GroupBox grpCfg = CreateStyledGroup("标定参数与应答模式（默认人工一步一步点按钮；亦可勾选自动响应）");
            FlowLayoutPanel cfgFlow = CreateWrappingFlow(grpCfg);

            _cmbCalNozzle = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 142, Margin = new Padding(3, 4, 6, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _cmbCalNozzle.Items.AddRange(new object[] { "左吸嘴 (Left / R1)", "右吸嘴 (Right / R2)" });
            _cmbCalNozzle.SelectedIndex = 0;
            _cmbCalNozzle.SelectedIndexChanged += (s, e) => OnSelectedCalNozzleChanged();

            _nudOriginX = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.LeftNozzle.OriginX, 3, 1, 82);
            _nudOriginY = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.LeftNozzle.OriginY, 3, 1, 82);
            _nudOriginR = CreateNumeric(-720, 720, (decimal)_scenarioConfig.LeftNozzle.OriginR, 3, 1, 72);

            _chkAutoReplyCal = new CheckBox { Text = "自动回复14点", AutoSize = true, Margin = new Padding(6, 7, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _nudAutoDelayMs = CreateNumeric(50, 5000, 250, 0, 50, 64);

            Button btnPreviewCalRef = CreateSecondaryButton("推标定模板参考图", 128, 28);
            btnPreviewCalRef.Click += async (s, e) =>
            {
                string nozzle = GetSelectedCalNozzle();
                string key = nozzle == "Right" ? "cal_R_ref" : "cal_L_ref";
                SelectAndPreviewAsset(key, true);
                if (_tcpClient.IsConnected) await SendSimCameraFrameAsync(_feedBridge.FindByKey(key));
            };

            _cmbCalFault = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 176, Margin = new Padding(3, 4, 6, 4), Font = new Font("Microsoft YaHei UI", 8.25f) };
            _cmbCalFault.Items.AddRange(new object[]
            {
                "正常标定模拟图",
                "故障: BLANK_IMAGE (验MATCH_FAILED)",
                "故障: CAMERA_CAPTURE_FAILED"
            });
            _cmbCalFault.SelectedIndex = 0;

            Button btnRemoteStartAutoCal = CreateActionButton("2.0A 触发视觉发起14点标定", Color.FromArgb(88, 66, 158), 186, 28);
            btnRemoteStartAutoCal.Click += async (s, e) => await SendSimCalibrationStartAsync("auto");

            Button btnOneClick14 = CreateActionButton("2.0B 一键逐点触发14点+求解", ColorSuccess, 194, 28);
            btnOneClick14.Click += async (s, e) => await RunAll14PointsSimTriggerSequenceAsync();

            cfgFlow.Controls.AddRange(new Control[]
            {
                CreateFieldLabel("吸嘴:"), _cmbCalNozzle,
                CreateFieldLabel("原点X:"), _nudOriginX,
                CreateFieldLabel("Y:"), _nudOriginY,
                CreateFieldLabel("R:"), _nudOriginR,
                _chkAutoReplyCal, CreateFieldLabel("延时ms:"), _nudAutoDelayMs,
                CreateFieldLabel("图源:"), _cmbCalFault,
                btnPreviewCalRef, btnRemoteStartAutoCal, btnOneClick14
            });

            // 2. 挂起指令横幅 + 握手/异常按钮
            GroupBox grpCtrl = CreateStyledGroup("当前挂起请求与握手 / 异常处理触发");
            FlowLayoutPanel ctrlContainer = CreateWrappingFlow(grpCtrl);

            _lblCalPendingBanner = new Label
            {
                Text = "当前状态：空闲等待视觉工作站下发 calibration.started 或 calibration.move.request ...",
                Width = 760,
                Height = 28,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
                Margin = new Padding(2, 2, 2, 4),
                BackColor = Color.FromArgb(236, 242, 250),
                ForeColor = Color.FromArgb(30, 56, 92),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold)
            };
            grpCtrl.SizeChanged += (s, e) =>
            {
                _lblCalPendingBanner.Width = Math.Max(360, grpCtrl.ClientSize.Width - 26);
            };

            _btnCalStartAccept = CreateActionButton("2.1 同意启动 && 锁存原点", ColorSuccess, 196, 32);
            _btnCalStartAccept.Click += async (s, e) => await ReplyCalibrationStartedAsync(true);

            _btnCalStartReject = CreateActionButton("2.2 拒绝启动 (false)", ColorDanger, 152, 32);
            _btnCalStartReject.Click += async (s, e) => await ReplyCalibrationStartedAsync(false);

            _txtRejectReason = new TextBox { Text = "Machine in production", Width = 148, Margin = new Padding(2, 7, 6, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };

            _btnCalReplyCurrentMove = CreateActionButton("2.3 回复当前等待点到位 (motion.arrived)", ColorPrimary, 266, 32);
            _btnCalReplyCurrentMove.Click += async (s, e) => await ReplyPendingMoveArrivedAsync(null);

            _cmbMotionFailCode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145, Margin = new Padding(4, 6, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _cmbMotionFailCode.Items.AddRange(new object[] { "SOFT_LIMIT", "EMERGENCY_STOP", "SERVO_ALARM", "NOT_IN_CALIBRATION_MODE", "SESSION_MISMATCH", "SETTLE_TIMEOUT" });
            _cmbMotionFailCode.SelectedIndex = 0;

            _txtMotionFailMsg = new TextBox { Text = "Target exceeds soft limit", Width = 146, Margin = new Padding(2, 6, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };

            _btnCalMotionFailed = CreateActionButton("2.4 运动失败 (motion.failed)", ColorWarning, 196, 32);
            _btnCalMotionFailed.Click += async (s, e) => await ReplyPendingMoveFailedAsync();

            _btnCalCancel = CreateActionButton("2.5 主动中止 (cancel)", ColorDanger, 154, 32);
            _btnCalCancel.Click += async (s, e) => await SendCalibrationCancelAsync();

            Button btnCalSolve = CreateActionButton("2.6 触发视觉求解并保存 (sim.solve)", Color.FromArgb(14, 116, 144), 232, 32);
            btnCalSolve.Click += async (s, e) => await SendSimCalibrationSolveAsync();

            ctrlContainer.Controls.AddRange(new Control[]
            {
                _lblCalPendingBanner,
                _btnCalStartAccept, _btnCalStartReject, CreateFieldLabel("拒因:"), _txtRejectReason,
                _btnCalReplyCurrentMove, _btnCalCancel, btnCalSolve,
                _cmbMotionFailCode, _txtMotionFailMsg, _btnCalMotionFailed
            });

            // 3. 14点独立触发按钮矩阵（严格等宽 5 列 x 3 行，永不向右溢出）
            GroupBox grpPoints = new GroupBox
            {
                Text = "14 点独立触发按钮（有等待点时回 motion.arrived+模拟图；无等待点时直发 sim.calibration.trigger.point 驱动视觉调图解析）",
                Dock = DockStyle.Top,
                Height = 178,
                Padding = new Padding(6, 4, 6, 6),
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 42, 58),
                BackColor = Color.White
            };

            TableLayoutPanel matrix = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 3
            };
            for (int c = 0; c < 5; c++) matrix.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
            for (int r = 0; r < 3; r++) matrix.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

            List<CalibrationPointSpec> plan = _scenarioConfig.BuildCalibrationPlan(_scenarioConfig.LeftNozzle);
            for (int i = 0; i < 14; i++)
            {
                CalibrationPointSpec pt = plan[i];
                int pointNumber = pt.PointNumber;
                string shortLabel = pt.Kind == "translation"
                    ? string.Format("点{0:00} {1}{2}\n({3:+0;-0;0},{4:+0;-0;0})", pt.PointNumber, pt.Tag, pt.SharedOrigin ? "★" : "", pt.OffsetX, pt.OffsetY)
                    : string.Format("点{0:00} {1}{2}\n(dR {3:+0;-0;0}°)", pt.PointNumber, pt.Tag, pt.SharedOrigin ? "★" : "", pt.OffsetR);

                Button pbtn = new Button
                {
                    Text = shortLabel,
                    Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(242, 245, 250),
                    ForeColor = Color.FromArgb(36, 46, 62),
                    Font = new Font("Microsoft YaHei UI", 8.0f, FontStyle.Bold),
                    Cursor = Cursors.Hand,
                    Margin = new Padding(3)
                };
                pbtn.FlatAppearance.BorderColor = Color.FromArgb(182, 194, 212);
                pbtn.Click += async (s, e) => await OnCalibrationPointButtonClickedAsync(pointNumber);
                _calPointButtons[i] = pbtn;

                int row = i < 5 ? 0 : (i < 10 ? 1 : 2);
                int col = i % 5;
                matrix.Controls.Add(pbtn, col, row);
            }

            Button btnResetPoints = CreateSecondaryButton("重置14点状态", 100, 38);
            btnResetPoints.Dock = DockStyle.Fill;
            btnResetPoints.Click += (s, e) => ResetCalibrationUiState();
            matrix.Controls.Add(btnResetPoints, 4, 2);
            grpPoints.Controls.Add(matrix);

            // 4. 标定汇总结果条
            _lblCalSummary = new Label
            {
                Text = "标定求解汇总：尚未完成标定。",
                Dock = DockStyle.Top,
                Height = 28,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
                BackColor = Color.FromArgb(240, 244, 248),
                ForeColor = Color.FromArgb(30, 46, 66),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold)
            };

            // 5. 14点采集明细表格（填满剩余全部高度）
            _gridCalPoints = CreateStyledGrid();
            _gridCalPoints.Columns.Add("pt", "点号");
            _gridCalPoints.Columns.Add("kind", "类型");
            _gridCalPoints.Columns.Add("mach", "机械 X / Y / R");
            _gridCalPoints.Columns.Add("img", "视觉 Row / Col / Angle");
            _gridCalPoints.Columns.Add("score", "得分");
            _gridCalPoints.Columns.Add("status", "状态");
            _gridCalPoints.Columns[0].FillWeight = 9;
            _gridCalPoints.Columns[1].FillWeight = 14;
            _gridCalPoints.Columns[2].FillWeight = 29;
            _gridCalPoints.Columns[3].FillWeight = 27;
            _gridCalPoints.Columns[4].FillWeight = 10;
            _gridCalPoints.Columns[5].FillWeight = 11;

            // Fill 放最前（视觉底部），Top 逆序添加（视觉自上而下：grpCfg -> grpCtrl -> grpPoints -> _lblCalSummary -> _gridCalPoints）
            page.Controls.Add(_gridCalPoints);
            page.Controls.Add(_lblCalSummary);
            page.Controls.Add(grpPoints);
            page.Controls.Add(grpCtrl);
            page.Controls.Add(grpCfg);
            return page;
        }

        private TabPage BuildTab3Teaching()
        {
            TabPage page = new TabPage("③ 左右示教交互") { BackColor = ColorPanelBg, Padding = new Padding(4) };

            // 坐标配置区
            GroupBox grpPoses = CreateStyledGroup("左右吸嘴示教机械坐标配置（与资源包物理真值一一对应）");
            TableLayoutPanel poseTbl = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 7, RowCount = 2, AutoSize = true };

            _nudTeachLeftX = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.LeftNozzle.TeachMachineX, 3, 1, 86);
            _nudTeachLeftY = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.LeftNozzle.TeachMachineY, 3, 1, 86);
            _nudTeachLeftR = CreateNumeric(-720, 720, (decimal)_scenarioConfig.LeftNozzle.TeachMachineR, 3, 1, 76);

            _nudTeachRightX = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.RightNozzle.TeachMachineX, 3, 1, 86);
            _nudTeachRightY = CreateNumeric(-2000, 2000, (decimal)_scenarioConfig.RightNozzle.TeachMachineY, 3, 1, 86);
            _nudTeachRightR = CreateNumeric(-720, 720, (decimal)_scenarioConfig.RightNozzle.TeachMachineR, 3, 1, 76);

            Button btnRestoreTeach = CreateSecondaryButton("恢复资源包真值", 120, 28);
            btnRestoreTeach.Click += (s, e) =>
            {
                _nudTeachLeftX.Value = (decimal)_scenarioConfig.LeftNozzle.TeachMachineX;
                _nudTeachLeftY.Value = (decimal)_scenarioConfig.LeftNozzle.TeachMachineY;
                _nudTeachLeftR.Value = (decimal)_scenarioConfig.LeftNozzle.TeachMachineR;
                _nudTeachRightX.Value = (decimal)_scenarioConfig.RightNozzle.TeachMachineX;
                _nudTeachRightY.Value = (decimal)_scenarioConfig.RightNozzle.TeachMachineY;
                _nudTeachRightR.Value = (decimal)_scenarioConfig.RightNozzle.TeachMachineR;
            };

            Button btnPreviewPosRef = CreateSecondaryButton("推定位模板参考图", 128, 28);
            btnPreviewPosRef.Click += async (s, e) =>
            {
                SelectAndPreviewAsset("teach_ref", true);
                if (_tcpClient.IsConnected) await SendSimCameraFrameAsync(_feedBridge.FindByKey("teach_ref"));
            };

            poseTbl.Controls.Add(CreateFieldLabel("左吸嘴 R1 · X:"), 0, 0);
            poseTbl.Controls.Add(_nudTeachLeftX, 1, 0);
            poseTbl.Controls.Add(CreateFieldLabel("Y:"), 2, 0);
            poseTbl.Controls.Add(_nudTeachLeftY, 3, 0);
            poseTbl.Controls.Add(CreateFieldLabel("R1:"), 4, 0);
            poseTbl.Controls.Add(_nudTeachLeftR, 5, 0);
            poseTbl.Controls.Add(btnRestoreTeach, 6, 0);

            poseTbl.Controls.Add(CreateFieldLabel("右吸嘴 R2 · X:"), 0, 1);
            poseTbl.Controls.Add(_nudTeachRightX, 1, 1);
            poseTbl.Controls.Add(CreateFieldLabel("Y:"), 2, 1);
            poseTbl.Controls.Add(_nudTeachRightY, 3, 1);
            poseTbl.Controls.Add(CreateFieldLabel("R2:"), 4, 1);
            poseTbl.Controls.Add(_nudTeachRightR, 5, 1);
            poseTbl.Controls.Add(btnPreviewPosRef, 6, 1);
            grpPoses.Controls.Add(poseTbl);

            // 方式 A：响应视觉 teaching.pose.request
            GroupBox grpWayA = CreateStyledGroup("方式 A · 响应视觉「记录轴坐标」主动查询 (teaching.pose.request → teaching.pose.response)");
            FlowLayoutPanel wayAFlow = CreateWrappingFlow(grpWayA);

            _lblTeachPosePending = new Label
            {
                Text = "等待视觉工作站点击「记录轴坐标」发起 teaching.pose.request ...",
                Width = 760,
                Height = 28,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
                Margin = new Padding(2, 2, 2, 4),
                BackColor = Color.FromArgb(236, 242, 250),
                ForeColor = Color.FromArgb(30, 56, 92),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold)
            };
            grpWayA.SizeChanged += (s, e) =>
            {
                _lblTeachPosePending.Width = Math.Max(360, grpWayA.ClientSize.Width - 26);
            };

            _btnTeachPoseReplyOk = CreateActionButton("3.A1 回复实时轴坐标 (success=true)", ColorSuccess, 240, 34);
            _btnTeachPoseReplyOk.Click += async (s, e) => await ReplyTeachingPoseAsync(true);

            _btnTeachPoseReplyFail = CreateActionButton("3.A2 模拟读轴失败 (success=false)", ColorDanger, 224, 34);
            _btnTeachPoseReplyFail.Click += async (s, e) => await ReplyTeachingPoseAsync(false);

            _chkAutoReplyTeachPose = new CheckBox
            {
                Text = "收到查询时自动回复（防3s超时）",
                AutoSize = true,
                Margin = new Padding(6, 9, 6, 4),
                Font = new Font("Microsoft YaHei UI", 8.5f)
            };

            Button btnQueryLeftPose = CreateActionButton("3.A0 触发视觉查左轴 (sim.pose.query)", Color.FromArgb(88, 66, 158), 238, 32);
            btnQueryLeftPose.Click += async (s, e) => await SendSimTeachingPoseQueryAsync("Left");

            Button btnQueryRightPose = CreateActionButton("触发视觉查右轴 (sim.pose.query)", Color.FromArgb(88, 66, 158), 214, 32);
            btnQueryRightPose.Click += async (s, e) => await SendSimTeachingPoseQueryAsync("Right");

            _cmbTeachFault = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 176, Margin = new Padding(4, 6, 4, 4), Font = new Font("Microsoft YaHei UI", 8.25f) };
            _cmbTeachFault.Items.AddRange(new object[]
            {
                "正常示教模拟图",
                "故障: BLANK_IMAGE (验MATCH_FAILED)",
                "故障: CAMERA_CAPTURE_FAILED"
            });
            _cmbTeachFault.SelectedIndex = 0;

            Button btnSwitchTeachL6 = CreateActionButton("3.A3 触发视觉左图定位 (6板·sim.locate)", ColorPrimary, 250, 32);
            btnSwitchTeachL6.Click += async (s, e) => await SendSimTeachingLocateAsync("Left", "teach_L_6");

            Button btnSwitchTeachR6 = CreateActionButton("3.A4 触发视觉右图定位 (6板·sim.locate)", ColorPrimary, 250, 32);
            btnSwitchTeachR6.Click += async (s, e) => await SendSimTeachingLocateAsync("Right", "teach_R_6");

            Button btnSwitchTeachL1 = CreateSecondaryButton("触发左单板定位 (1板)", 152, 30);
            btnSwitchTeachL1.Click += async (s, e) => await SendSimTeachingLocateAsync("Left", "teach_L_1");

            Button btnSwitchTeachR1 = CreateSecondaryButton("触发右单板定位 (1板)", 152, 30);
            btnSwitchTeachR1.Click += async (s, e) => await SendSimTeachingLocateAsync("Right", "teach_R_1");

            wayAFlow.Controls.AddRange(new Control[]
            {
                _lblTeachPosePending,
                btnQueryLeftPose, btnQueryRightPose, _btnTeachPoseReplyOk, _btnTeachPoseReplyFail, _chkAutoReplyTeachPose,
                CreateFieldLabel("示教图源:"), _cmbTeachFault,
                btnSwitchTeachL6, btnSwitchTeachR6, btnSwitchTeachL1, btnSwitchTeachR1
            });

            // 方式 B：上位机主动发送 teaching.submit
            GroupBox grpWayB = CreateStyledGroup("方式 B · 上位机主动推送远程示教 (teaching.submit + 模拟图指令 → teaching.result)");
            FlowLayoutPanel wayBFlow = CreateWrappingFlow(grpWayB);

            Button btnSubLNoCap = CreateActionButton("3.B1 推送左 R1 轴坐标 (仅记轴·不拍照)", ColorPrimary, 252, 34);
            btnSubLNoCap.Click += async (s, e) => await SendTeachingSubmitAsync("Left", captureImage: false);

            Button btnSubRNoCap = CreateActionButton("3.B2 推送右 R2 轴坐标 (仅记轴·不拍照)", ColorPrimary, 252, 34);
            btnSubRNoCap.Click += async (s, e) => await SendTeachingSubmitAsync("Right", captureImage: false);

            Button btnSubLCap = CreateActionButton("3.B3 左 R1 一键示教 (6板模拟图+真解析)", ColorSuccess, 266, 34);
            btnSubLCap.Click += async (s, e) =>
            {
                SelectAndPreviewAsset("teach_L_6", true);
                await SendTeachingSubmitAsync("Left", captureImage: true, assetKey: "teach_L_6");
            };

            Button btnSubRCap = CreateActionButton("3.B4 右 R2 一键示教 (6板模拟图+真解析)", ColorSuccess, 266, 34);
            btnSubRCap.Click += async (s, e) =>
            {
                SelectAndPreviewAsset("teach_R_6", true);
                await SendTeachingSubmitAsync("Right", captureImage: true, assetKey: "teach_R_6");
            };

            Button btnSubLCap1 = CreateSecondaryButton("左 R1 单板一键示教", 142, 30);
            btnSubLCap1.Click += async (s, e) =>
            {
                SelectAndPreviewAsset("teach_L_1", true);
                await SendTeachingSubmitAsync("Left", captureImage: true, assetKey: "teach_L_1");
            };

            Button btnSubRCap1 = CreateSecondaryButton("右 R2 单板一键示教", 142, 30);
            btnSubRCap1.Click += async (s, e) =>
            {
                SelectAndPreviewAsset("teach_R_1", true);
                await SendTeachingSubmitAsync("Right", captureImage: true, assetKey: "teach_R_1");
            };

            Button btnSubConflict = CreateSecondaryButton("3.B5 边界：Left + R2 冲突 (PROTOCOL_INVALID)", 296, 30);
            btnSubConflict.Click += async (s, e) => await SendTeachingConflictTestAsync();

            Button btnClearLeftTeach = CreateSecondaryButton("3.B6 清除左示教", 118, 30);
            btnClearLeftTeach.Click += async (s, e) => await SendSimTeachingClearAsync("Left");

            Button btnClearRightTeach = CreateSecondaryButton("清除右示教", 96, 30);
            btnClearRightTeach.Click += async (s, e) => await SendSimTeachingClearAsync("Right");

            Button btnClearAllTeach = CreateSecondaryButton("清除双侧示教", 108, 30);
            btnClearAllTeach.Click += async (s, e) => await SendSimTeachingClearAsync("Both");

            wayBFlow.Controls.AddRange(new Control[]
            {
                btnSubLNoCap, btnSubRNoCap, btnSubLCap, btnSubRCap, btnSubLCap1, btnSubRCap1,
                btnSubConflict, btnClearLeftTeach, btnClearRightTeach, btnClearAllTeach
            });

            // 示教状态反馈看板
            GroupBox grpTeachResult = CreateStyledGroup("左右示教状态反馈");
            TableLayoutPanel resTbl = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 2, AutoSize = true };
            _lblTeachStatusLeft = new Label { Text = "左吸嘴 (Left / R1)：尚未收到示教反馈。", AutoSize = true, Font = new Font("Microsoft YaHei UI", 8.75f), Padding = new Padding(4) };
            _lblTeachStatusRight = new Label { Text = "右吸嘴 (Right / R2)：尚未收到示教反馈。", AutoSize = true, Font = new Font("Microsoft YaHei UI", 8.75f), Padding = new Padding(4) };
            resTbl.Controls.Add(_lblTeachStatusLeft, 0, 0);
            resTbl.Controls.Add(_lblTeachStatusRight, 0, 1);
            grpTeachResult.Controls.Add(resTbl);

            page.Controls.Add(CreateScrollableGroupStack(grpPoses, grpWayA, grpWayB, grpTeachResult));
            return page;
        }

        private TabPage BuildTab4Inspection()
        {
            TabPage page = new TabPage("④ 生产检测触发") { BackColor = ColorPanelBg, Padding = new Padding(6) };

            // 1. 触发参数区
            GroupBox grpParams = CreateStyledGroup("生产检测触发参数 (inspection.trigger)");
            FlowLayoutPanel pFlow = CreateWrappingFlow(grpParams);

            _nudInspRLeft = CreateNumeric(-720, 720, 12.500m, 3, 1, 82);
            _nudInspRRight = CreateNumeric(-720, 720, -3.200m, 3, 1, 82);
            _nudInspExpectedCount = CreateNumeric(0, 64, 6, 0, 1, 58);
            _chkInspArchive = new CheckBox { Text = "归档图像", AutoSize = true, Margin = new Padding(6, 7, 6, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };

            _cmbInspRMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 168, Margin = new Padding(4, 4, 6, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _cmbInspRMode.Items.AddRange(new object[]
            {
                "v1.1 标准双R (R1+R2)",
                "v1.0 兼容单R (currentR)",
                "省略R角 (纯视觉模式)",
                "非法：仅传 currentRLeft"
            });
            _cmbInspRMode.SelectedIndex = 0;

            _cmbInspFault = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 176, Margin = new Padding(4, 4, 6, 4), Font = new Font("Microsoft YaHei UI", 8.25f) };
            _cmbInspFault.Items.AddRange(new object[]
            {
                "正常检测工况图",
                "故障: BLANK_IMAGE (空料)",
                "故障: CAMERA_CAPTURE_FAILED",
                "故障: CAMERA_TIMEOUT"
            });
            _cmbInspFault.SelectedIndex = 0;

            pFlow.Controls.AddRange(new Control[]
            {
                CreateFieldLabel("当前 R1(左):"), _nudInspRLeft,
                CreateFieldLabel("当前 R2(右):"), _nudInspRRight,
                CreateFieldLabel("期望板数:"), _nudInspExpectedCount,
                _chkInspArchive,
                CreateFieldLabel("R角模式:"), _cmbInspRMode,
                CreateFieldLabel("图源:"), _cmbInspFault
            });

            // 2. 全工况一键切图 + 触发按钮区（自动折行，全部按钮完整可见）
            GroupBox grpTriggers = CreateStyledGroup("全工况一步触发按钮（随 inspection.trigger 携带精确模拟图指令 → 视觉工作站调图并真实 HALCON 解析）");
            FlowLayoutPanel tFlow = CreateWrappingFlow(grpTriggers);

            Button btnOk6 = CreateActionButton("4.1 6板全OK来料 (NONE)", ColorSuccess, 188, 34);
            btnOk6.Click += async (s, e) => await TriggerSceneInspectionAsync("insp_ok_6", 12.500, -3.200, 6);

            Button btnNgMark = CreateActionButton("4.2 6板白叉坏板 (MANUAL_MARK)", ColorWarning, 232, 34);
            btnNgMark.Click += async (s, e) => await TriggerSceneInspectionAsync("insp_ng_mark", 12.500, -3.200, 6);

            Button btnMismatch = CreateActionButton("4.3 缺板5块 (COUNT_MISMATCH)", ColorDanger, 224, 34);
            btnMismatch.Click += async (s, e) => await TriggerSceneInspectionAsync("insp_mismatch_5", 12.500, -3.200, 6);

            Button btnEmpty = CreateActionButton("4.4 空皮带无料 (NO_MATERIAL)", Color.FromArgb(46, 125, 152), 210, 34);
            btnEmpty.Click += async (s, e) => await TriggerSceneInspectionAsync("insp_empty_0", 12.500, -3.200, 6);

            Button btnLargeAngle = CreateActionButton("4.5 大角度+跨±180° (+175°/-176°)", ColorPrimary, 238, 34);
            btnLargeAngle.Click += async (s, e) => await TriggerSceneInspectionAsync("insp_large_angle", 175.000, -176.000, 6);

            Button btnCustom = CreateActionButton("4.6 按当前预览图与参数触发", Color.FromArgb(52, 73, 94), 192, 34);
            btnCustom.Click += async (s, e) => await SendInspectionTriggerAsync(_cmbInspRMode.SelectedIndex);

            Button btnInvalidSingleR = CreateSecondaryButton("4.7 边界：仅传左R (PROTOCOL_INVALID)", 246, 30);
            btnInvalidSingleR.Click += async (s, e) => await SendInspectionTriggerAsync(3);

            Button btnOmitR = CreateSecondaryButton("4.8 边界：省略R角触发", 162, 30);
            btnOmitR.Click += async (s, e) => await SendInspectionTriggerAsync(2);

            Button btnConcurrentBusy = CreateSecondaryButton("4.9 并发双发 (验 BUSY 互斥)", 192, 30);
            btnConcurrentBusy.Click += async (s, e) => await SendConcurrentBusyInspectionTestAsync();

            Button btnLegacySingleR = CreateSecondaryButton("4.10 v1.0 兼容单R触发 (currentR)", 216, 30);
            btnLegacySingleR.Click += async (s, e) => await SendInspectionTriggerAsync(1);

            Button btnFaultCap = CreateSecondaryButton("4.11 注入采图故障 (IMAGE_MISSING)", 224, 30);
            btnFaultCap.Click += async (s, e) => await SendInspectionTriggerAsync(0, overrideFault: "CAMERA_CAPTURE_FAILED");

            Button btnExternalImg = CreateSecondaryButton("4.12 选任意本地图触发检测...", 192, 30);
            btnExternalImg.Click += async (s, e) => await TriggerCustomExternalImageInspectionAsync();

            tFlow.Controls.AddRange(new Control[]
            {
                btnOk6, btnNgMark, btnMismatch, btnEmpty, btnLargeAngle, btnCustom,
                btnInvalidSingleR, btnOmitR, btnConcurrentBusy, btnLegacySingleR, btnFaultCap, btnExternalImg
            });

            // 3. 整帧摘要条
            _lblInspSummary = new Label
            {
                Text = "生产检测结果：尚未触发检测。",
                Dock = DockStyle.Top,
                Height = 28,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
                BackColor = Color.FromArgb(240, 244, 248),
                ForeColor = Color.FromArgb(30, 46, 66),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold)
            };

            // 4. 逐板结果表格
            _gridInspItems = CreateStyledGrid();
            _gridInspItems.Columns.Add("idx", "板号");
            _gridInspItems.Columns.Add("valid", "有效");
            _gridInspItems.Columns.Add("mark", "坏板标记");
            _gridInspItems.Columns.Add("pose", "像素 Row/Col/Ang");
            _gridInspItems.Columns.Add("score", "得分");
            _gridInspItems.Columns.Add("left", "左吸嘴 R1 (X, Y, dR, pickR)");
            _gridInspItems.Columns.Add("right", "右吸嘴 R2 (X, Y, dR, pickR)");
            _gridInspItems.Columns[0].FillWeight = 7;
            _gridInspItems.Columns[1].FillWeight = 8;
            _gridInspItems.Columns[2].FillWeight = 11;
            _gridInspItems.Columns[3].FillWeight = 20;
            _gridInspItems.Columns[4].FillWeight = 8;
            _gridInspItems.Columns[5].FillWeight = 23;
            _gridInspItems.Columns[6].FillWeight = 23;

            page.Controls.Add(_gridInspItems);
            page.Controls.Add(_lblInspSummary);
            page.Controls.Add(grpTriggers);
            page.Controls.Add(grpParams);
            return page;
        }

        private TabPage BuildTab5ResourcePack()
        {
            TabPage page = new TabPage("⑤ 资源包与虚拟相机") { BackColor = ColorPanelBg, Padding = new Padding(6) };

            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            GroupBox grpPaths = CreateStyledGroup("模拟图像资源包与虚拟相机投图联动（支持 MVS 虚拟相机 / 文件夹监控相机）");
            TableLayoutPanel pTbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, AutoSize = true };
            pTbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pTbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pTbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _txtPackRoot = new TextBox { Text = _feedBridge.ResourcePackRoot, Dock = DockStyle.Fill, ReadOnly = true, Margin = new Padding(4, 6, 4, 4) };
            Button btnRegen = CreateActionButton("一键重新生成资源包", ColorPrimary, 152, 30);
            btnRegen.Click += (s, e) => RegenerateResourcePackInteractive();

            Button btnOpenPack = CreateSecondaryButton("打开目录", 86, 30);
            btnOpenPack.Click += (s, e) =>
            {
                if (Directory.Exists(_feedBridge.ResourcePackRoot))
                    Process.Start("explorer.exe", _feedBridge.ResourcePackRoot);
            };

            _txtFeedDir = new TextBox { Text = _feedBridge.ActiveFeedDirectory, Dock = DockStyle.Fill, Margin = new Padding(4, 6, 4, 4) };
            _txtFeedDir.TextChanged += (s, e) => _feedBridge.ActiveFeedDirectory = _txtFeedDir.Text.Trim();

            Button btnBrowseFeed = CreateSecondaryButton("选择投图目录", 104, 30);
            btnBrowseFeed.Click += (s, e) =>
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog { Description = "选择虚拟相机实时监控目录（将自动写入 current.bmp / current.png）" })
                {
                    if (Directory.Exists(_txtFeedDir.Text)) dlg.SelectedPath = _txtFeedDir.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _txtFeedDir.Text = dlg.SelectedPath;
                        _feedBridge.ActiveFeedDirectory = dlg.SelectedPath;
                    }
                }
            };

            _chkAutoSyncFeed = new CheckBox { Text = "步骤自动切图", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 4, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkAutoSyncFeed.CheckedChanged += (s, e) => _feedBridge.AutoSyncToVirtualCameraFeed = _chkAutoSyncFeed.Checked;

            pTbl.Controls.Add(CreateFieldLabel("资源包根目录:"), 0, 0);
            pTbl.Controls.Add(_txtPackRoot, 1, 0);
            pTbl.Controls.Add(btnRegen, 2, 0);
            pTbl.Controls.Add(btnOpenPack, 3, 0);

            pTbl.Controls.Add(CreateFieldLabel("虚拟相机投图目录:"), 0, 1);
            pTbl.Controls.Add(_txtFeedDir, 1, 1);
            pTbl.Controls.Add(btnBrowseFeed, 2, 1);
            pTbl.Controls.Add(_chkAutoSyncFeed, 3, 1);
            grpPaths.Controls.Add(pTbl);

            FlowLayoutPanel filterFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2, 4, 2, 4) };
            _cmbAssetCategory = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(4, 5, 8, 4) };
            _cmbAssetCategory.Items.AddRange(new object[] { "全部资源", "左标定 (R1)", "右标定 (R2)", "示教资源", "生产检测" });
            _cmbAssetCategory.SelectedIndex = 0;
            _cmbAssetCategory.SelectedIndexChanged += (s, e) => RefreshAssetGrid();

            Button btnPushSelected = CreateActionButton("推送选中图到视觉视口 (sim.camera.frame)", ColorSuccess, 266, 30);
            btnPushSelected.Click += async (s, e) => await PushSelectedAssetToFeedAndVisionAsync();

            _chkAutoPushFrameToVision = new CheckBox
            {
                Text = "选中即同步视觉视口",
                Checked = false,
                AutoSize = true,
                Margin = new Padding(6, 8, 6, 4),
                Font = new Font("Microsoft YaHei UI", 8.5f)
            };

            Button btnBrowseExternal = CreateSecondaryButton("浏览外部图推送视觉...", 152, 30);
            btnBrowseExternal.Click += async (s, e) =>
            {
                using (OpenFileDialog dlg = new OpenFileDialog
                {
                    Title = "选择本地图片并通过 sim.camera.frame 推送至视觉工作站",
                    Filter = "图像文件 (*.png;*.bmp;*.jpg;*.jpeg)|*.png;*.bmp;*.jpg;*.jpeg|全部文件 (*.*)|*.*"
                })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    _customExternalImagePath = dlg.FileName;
                    DisplayPreviewImage(_customExternalImagePath, "自定义外部图像", _customExternalImagePath);
                    if (_tcpClient.IsConnected) await SendSimCameraFrameAsync(null, _customExternalImagePath);
                }
            };

            filterFlow.Controls.AddRange(new Control[] { CreateFieldLabel("资源分类筛选:"), _cmbAssetCategory, btnPushSelected, _chkAutoPushFrameToVision, btnBrowseExternal });

            _gridAssets = CreateStyledGrid();
            _gridAssets.Columns.Add("cat", "分类");
            _gridAssets.Columns.Add("name", "资源名称");
            _gridAssets.Columns.Add("rel", "相对路径");
            _gridAssets.Columns.Add("desc", "真值 / 用途说明");
            _gridAssets.Columns[0].FillWeight = 14;
            _gridAssets.Columns[1].FillWeight = 26;
            _gridAssets.Columns[2].FillWeight = 26;
            _gridAssets.Columns[3].FillWeight = 34;
            _gridAssets.SelectionChanged += (s, e) => PreviewSelectedAssetRow();

            root.Controls.Add(grpPaths, 0, 0);
            root.Controls.Add(filterFlow, 0, 1);
            root.Controls.Add(_gridAssets, 0, 2);

            page.Controls.Add(root);
            return page;
        }

        private Control BuildRightMonitorPane()
        {
            SplitContainer split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 6,
                BackColor = Color.FromArgb(220, 226, 236)
            };

            // 上半区：模拟照片实时预览
            Panel previewCard = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
            _lblPreviewTitle = new Label
            {
                Text = "当前模拟图像实时预览",
                Dock = DockStyle.Top,
                Height = 24,
                Font = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold),
                ForeColor = Color.FromArgb(26, 40, 58)
            };
            _lblPreviewMeta = new Label
            {
                Text = "资源包加载中...",
                Dock = DockStyle.Bottom,
                Height = 36,
                Font = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Regular),
                ForeColor = Color.FromArgb(72, 84, 102)
            };
            _picPreview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(22, 25, 30),
                BorderStyle = BorderStyle.FixedSingle
            };
            previewCard.Controls.Add(_picPreview);
            previewCard.Controls.Add(_lblPreviewTitle);
            previewCard.Controls.Add(_lblPreviewMeta);

            // 下半区：TCP 协议报文流 + JSON 格式化查看器
            Panel logCard = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
            FlowLayoutPanel logToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
            Label lblLogTitle = new Label { Text = "TCP 协议全链路报文监控", AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold), Margin = new Padding(2, 7, 10, 4) };
            _chkHideHeartbeatLogs = new CheckBox { Text = "隐藏心跳刷屏", Checked = true, AutoSize = true, Margin = new Padding(4, 7, 8, 4), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _chkHideHeartbeatLogs.CheckedChanged += (s, e) => RebuildLogGrid();

            Button btnClearLogs = CreateSecondaryButton("清空", 64, 26);
            btnClearLogs.Click += (s, e) => { _logEntries.Clear(); _gridLogs.Rows.Clear(); _txtJsonInspector.Clear(); };

            Button btnExportLogs = CreateSecondaryButton("导出JSON日志", 104, 26);
            btnExportLogs.Click += (s, e) => ExportLogsToFile();

            logToolbar.Controls.AddRange(new Control[] { lblLogTitle, _chkHideHeartbeatLogs, btnClearLogs, btnExportLogs });

            SplitContainer logSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 5
            };

            _gridLogs = CreateStyledGrid();
            _gridLogs.Columns.Add("time", "时间");
            _gridLogs.Columns.Add("dir", "方向");
            _gridLogs.Columns.Add("type", "报文类型");
            _gridLogs.Columns.Add("summary", "关键摘要");
            _gridLogs.Columns[0].FillWeight = 16;
            _gridLogs.Columns[1].FillWeight = 10;
            _gridLogs.Columns[2].FillWeight = 28;
            _gridLogs.Columns[3].FillWeight = 46;
            _gridLogs.SelectionChanged += (s, e) => ShowSelectedLogJson();

            _txtJsonInspector = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 8.75f, FontStyle.Regular),
                BackColor = Color.FromArgb(248, 250, 252),
                ForeColor = Color.FromArgb(24, 34, 48)
            };

            logSplit.Panel1.Controls.Add(_gridLogs);
            logSplit.Panel2.Controls.Add(_txtJsonInspector);

            logCard.Controls.Add(logSplit);
            logCard.Controls.Add(logToolbar);

            split.Panel1.Controls.Add(previewCard);
            split.Panel2.Controls.Add(logCard);

            Shown += (s, e) =>
            {
                try
                {
                    split.SplitterDistance = (int)(split.Height * 0.42);
                    logSplit.SplitterDistance = (int)(logSplit.Height * 0.52);
                }
                catch { }
            };

            return split;
        }

        private void WireEvents()
        {
            _btnConnect.Click += async (s, e) => await ConnectToVisionAsync();
            _btnDisconnect.Click += (s, e) => DisconnectFromVision();
            _btnToggleMockServer.Click += (s, e) => ToggleMockServer();

            _tcpClient.ConnectionChanged += (s, e) => RunOnUi(() => OnTcpConnectionChanged(e));
            _tcpClient.MessageSent += (s, e) => RunOnUi(() => OnProtocolFrameLogged(e));
            _tcpClient.MessageReceived += (s, e) => RunOnUi(() => OnIncomingProtocolFrame(e));
            _tcpClient.TransportLog += (s, msg) => AddSystemLog(msg);

            _mockServer.ServerLog += (s, msg) => AddSystemLog("[模拟视觉端] " + msg);
            _feedBridge.ActiveImageChanged += (s, asset) => RunOnUi(() =>
            {
                _lblFeedStatus.Text = "当前模拟图: " + Path.GetFileName(asset.FullPath) +
                    (_feedBridge.AutoSyncToVirtualCameraFeed ? " (已同步至投图目录)" : "");
            });

            FormClosing += (s, e) =>
            {
                _heartbeatTimer.Stop();
                _tcpClient.Dispose();
                _mockServer.Dispose();
            };
        }

        private void EnsureInitialResourcePack()
        {
            try
            {
                ResourcePackSummary created = _feedBridge.EnsureOrRegeneratePack(false);
                if (created != null)
                {
                    AddSystemLog("首次启动自动生成全链路模拟资源包，共 " + created.TotalImageCount + " 张图像 -> " + created.RootDirectory);
                }
                SelectAndPreviewAsset("insp_ok_6", false);
            }
            catch (Exception ex)
            {
                AddSystemLog("初始化资源包失败: " + ex.Message);
            }
        }

        private void RegenerateResourcePackInteractive()
        {
            try
            {
                ResourcePackSummary summary = _feedBridge.EnsureOrRegeneratePack(true);
                RefreshAssetGrid();
                SelectAndPreviewAsset("cal_L_01", true);
                string msg = string.Format(
                    CultureInfo.InvariantCulture,
                    "资源包已重新生成！\n目录：{0}\n左标定(含参考图)：{1} 张\n右标定(含参考图)：{2} 张\n示教图像：{3} 张\n生产检测图：{4} 张\n合计：{5} 张",
                    summary.RootDirectory, summary.LeftCalibrationCount, summary.RightCalibrationCount,
                    summary.TeachingCount, summary.InspectionCount, summary.TotalImageCount);
                AddSystemLog(msg.Replace("\n", " | "));
                MessageBox.Show(msg, "资源包生成完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("重新生成资源包失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ==================== TCP 连接、握手与心跳 ====================

        private async Task ConnectToVisionAsync(bool showErrorDialog = true)
        {
            try
            {
                string host = _txtHostIp.Text.Trim();
                int port = (int)_nudPort.Value;
                _btnConnect.Enabled = false;
                await _tcpClient.ConnectAsync(host, port, 5000);

                if (_tcpClient.IsConnected && (_chkAutoHelloAndHeartbeat == null || _chkAutoHelloAndHeartbeat.Checked))
                {
                    await SendHelloAsync();
                    if (_tcpClient.IsConnected && !_heartbeatTimer.Enabled)
                    {
                        StartAutoHeartbeat(sendImmediate: false);
                    }
                }
            }
            catch (Exception ex)
            {
                _btnConnect.Enabled = !_tcpClient.IsConnected;
                AddErrorLog("TCP 连接失败: " + ex.Message);
                if (showErrorDialog)
                {
                    MessageBox.Show("无法连接视觉工作站：" + ex.Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void DisconnectFromVision()
        {
            _heartbeatTimer.Stop();
            _tcpClient.Disconnect("用户手动断开");
        }

        private void OnTcpConnectionChanged(ConnectionStateEventArgs e)
        {
            _btnConnect.Enabled = !e.Connected;
            _btnDisconnect.Enabled = e.Connected;
            UpdateStatusPill(_pillTcp, e.Connected ? "TCP: 已连接 " + e.Endpoint : "TCP: 未连接", e.Connected, ColorSuccess, ColorDanger);
            if (!e.Connected)
            {
                _heartbeatTimer.Stop();
                _heartbeatInFlight = false;
                _heartbeatCount = 0;
                _btnToggleAutoHeartbeat.Text = "1.4 开启 2s 自动心跳";
                _btnToggleAutoHeartbeat.BackColor = ColorWarning;
                UpdateStatusPill(_pillHeartbeat, "心跳: 停止", false, ColorSuccess, ColorMuted);
                _pendingCalStart = null;
                _pendingCalMove = null;
                _pendingTeachPose = null;
                UpdatePendingActionButtons();
            }
        }

        private async Task SendHelloAsync()
        {
            if (!_tcpClient.IsConnected)
            {
                AddErrorLog("请先点击 [1.1 建立 TCP 连接]。");
                return;
            }

            try
            {
                ProtocolEnvelope hello = ProtocolEnvelope.Create(ProtocolMessageTypes.Hello);
                hello.Data["role"] = "host";
                hello.Data["station"] = _txtStationName.Text.Trim();
                hello.Data["simMode"] = true;
                hello.Data["simResourcePackRoot"] = _feedBridge.ResourcePackRoot;
                hello.Data["capabilities"] = new[] { "motion-xy-r1r2", "calibration-session-v1.1", "dual-r-inspection", "sim-image-trigger-v1.1" };
                _lastSentMessageId = hello.MessageId;

                Stopwatch sw = Stopwatch.StartNew();
                ProtocolEnvelope ack = await _tcpClient.SendAndWaitResponseAsync(hello, 4000);
                sw.Stop();
                ApplyVisionStatus(ack.Data, "握手 system.ack (" + sw.ElapsedMilliseconds + "ms)", syncRemoteSwitchCheckboxes: true);
            }
            catch (Exception ex)
            {
                AddErrorLog("握手失败: " + ex.Message);
            }
        }

        private async Task SendHeartbeatAsync(bool silent)
        {
            if (!_tcpClient.IsConnected)
            {
                if (!silent) AddErrorLog("未连接，无法发送心跳。");
                return;
            }
            if (_heartbeatInFlight) return;
            _heartbeatInFlight = true;

            try
            {
                ProtocolEnvelope hb = ProtocolEnvelope.Create(ProtocolMessageTypes.Heartbeat);
                lock (_heartbeatMessageIds)
                {
                    if (_heartbeatMessageIds.Count > 256) _heartbeatMessageIds.Clear();
                    _heartbeatMessageIds.Add(hb.MessageId);
                }
                if (!silent) _lastSentMessageId = hb.MessageId;
                Stopwatch sw = Stopwatch.StartNew();
                ProtocolEnvelope ack = await _tcpClient.SendAndWaitResponseAsync(hb, 3000);
                sw.Stop();
                _heartbeatCount++;
                RunOnUi(() =>
                {
                    UpdateStatusPill(_pillHeartbeat, "心跳 #" + _heartbeatCount + " (" + sw.ElapsedMilliseconds + "ms)", true, ColorSuccess, ColorMuted);
                    ApplyVisionStatus(ack.Data, "心跳应答", syncRemoteSwitchCheckboxes: false);
                });
            }
            catch (Exception ex)
            {
                if (_tcpClient.IsConnected)
                {
                    RunOnUi(() => UpdateStatusPill(_pillHeartbeat, "心跳超时!", false, ColorSuccess, ColorDanger));
                    AddErrorLog("心跳异常: " + ex.Message);
                }
            }
            finally
            {
                _heartbeatInFlight = false;
            }
        }

        private void StartAutoHeartbeat(bool sendImmediate)
        {
            if (!_tcpClient.IsConnected) return;
            _heartbeatTimer.Start();
            _btnToggleAutoHeartbeat.Text = "1.4 停止 2s 自动心跳";
            _btnToggleAutoHeartbeat.BackColor = ColorSuccess;
            UpdateStatusPill(_pillHeartbeat, "心跳: 保活中(2s)", true, ColorSuccess, ColorMuted);
            AddSystemLog("已自动启动 2000ms 心跳保活（如需测试 6s 超时断线，可随时点击 [1.4 停止 2s 自动心跳]）。");
            if (sendImmediate)
            {
                _ = SendHeartbeatAsync(silent: true);
            }
        }

        private void ToggleAutoHeartbeat()
        {
            if (_heartbeatTimer.Enabled)
            {
                _heartbeatTimer.Stop();
                _btnToggleAutoHeartbeat.Text = "1.4 开启 2s 自动心跳";
                _btnToggleAutoHeartbeat.BackColor = ColorWarning;
                UpdateStatusPill(_pillHeartbeat, "心跳: 已暂停", false, ColorSuccess, ColorMuted);
                AddSystemLog("已暂停 2s 周期心跳（若开启 6s 看门狗，6秒后将自动判定断线）。");
            }
            else
            {
                if (!_tcpClient.IsConnected)
                {
                    AddErrorLog("请先建立 TCP 连接再开启自动心跳。");
                    return;
                }
                StartAutoHeartbeat(sendImmediate: true);
            }
        }

        private async Task SendDuplicateMessageTestAsync()
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }
            string dupId = string.IsNullOrWhiteSpace(_lastSentMessageId) ? "dup-test-id-001" : _lastSentMessageId;
            ProtocolEnvelope env = ProtocolEnvelope.Create(ProtocolMessageTypes.Heartbeat, null, dupId);
            await _tcpClient.SendAsync(env);
        }

        private async Task SendUnsupportedTypeTestAsync()
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }
            ProtocolEnvelope env = ProtocolEnvelope.Create("custom.unknown.command");
            _lastSentMessageId = env.MessageId;
            await _tcpClient.SendAsync(env);
        }

        private void ToggleMockServer()
        {
            if (_mockServer.IsRunning)
            {
                _mockServer.Stop();
                _btnToggleMockServer.Text = "启动内置模拟视觉(9101)";
                _btnToggleMockServer.BackColor = ColorPrimary;
            }
            else
            {
                try
                {
                    _mockServer.Start(9101);
                    _btnToggleMockServer.Text = "停止内置模拟视觉(9101)";
                    _btnToggleMockServer.BackColor = ColorWarning;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("启动内置模拟视觉端失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private async Task QuickStartAndConnectMockServerAsync()
        {
            if (!_mockServer.IsRunning) ToggleMockServer();
            _txtHostIp.Text = "127.0.0.1";
            _nudPort.Value = 9101;
            await ConnectToVisionAsync();
            if (_tcpClient.IsConnected && !_heartbeatTimer.Enabled)
            {
                await SendHelloAsync();
                StartAutoHeartbeat(sendImmediate: false);
            }
        }

        // ==================== 收到视觉工作站消息分发 ====================

        private bool IsHeartbeatFrame(ProtocolEnvelope env)
        {
            if (env == null) return false;
            if (string.Equals(env.Type, ProtocolMessageTypes.Heartbeat, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(env.Type, ProtocolMessageTypes.Acknowledge, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(env.CorrelationId))
            {
                lock (_heartbeatMessageIds)
                {
                    return _heartbeatMessageIds.Contains(env.CorrelationId);
                }
            }
            return false;
        }

        private void OnIncomingProtocolFrame(ProtocolFrameEventArgs e)
        {
            OnProtocolFrameLogged(e);
            ProtocolEnvelope env = e.Envelope;
            string type = (env.Type ?? string.Empty).ToLowerInvariant();

            if (type == ProtocolMessageTypes.Acknowledge || type == ProtocolMessageTypes.SystemStatus)
            {
                bool isHbAck = IsHeartbeatFrame(env);
                if (!isHbAck)
                {
                    ApplyVisionStatus(env.Data, type, syncRemoteSwitchCheckboxes: true);
                }
            }
            else if (type == ProtocolMessageTypes.CalibrationStarted)
            {
                HandleIncomingCalibrationStarted(env);
            }
            else if (type == ProtocolMessageTypes.MoveRequest)
            {
                HandleIncomingCalibrationMoveRequest(env);
            }
            else if (type == ProtocolMessageTypes.CalibrationPointResult)
            {
                HandleIncomingCalibrationPointResult(env);
            }
            else if (type == ProtocolMessageTypes.CalibrationCompleted)
            {
                HandleIncomingCalibrationCompleted(env);
            }
            else if (type == ProtocolMessageTypes.TeachingPoseRequest)
            {
                HandleIncomingTeachingPoseRequest(env);
            }
            else if (type == ProtocolMessageTypes.TeachingResult)
            {
                HandleIncomingTeachingResult(env);
            }
            else if (type == ProtocolMessageTypes.InspectionResult)
            {
                HandleIncomingInspectionResult(env);
            }
            else if (type == ProtocolMessageTypes.SimAck)
            {
                HandleIncomingSimAck(env);
            }
            else if (type == ProtocolMessageTypes.Error)
            {
                string code = ProtocolDataHelper.GetString(env.Data, "code");
                string msg = ProtocolDataHelper.GetString(env.Data, "message");
                AddErrorLog("收到视觉 system.error [" + code + "]: " + msg);
            }
        }

        private void ApplyVisionStatus(IDictionary<string, object> data, string source, bool syncRemoteSwitchCheckboxes = true)
        {
            if (data == null) return;
            bool ready = ProtocolDataHelper.GetBool(data, "ready");
            bool camEn = ProtocolDataHelper.GetBool(data, "cameraEnabled");
            bool camConn = ProtocolDataHelper.GetBool(data, "cameraConnected");
            bool calEn = ProtocolDataHelper.GetBool(data, "calibrationEnabled");
            bool calReady = ProtocolDataHelper.GetBool(data, "calibrationReady");
            bool inspEn = ProtocolDataHelper.GetBool(data, "inspectionEnabled");
            string proto = ProtocolDataHelper.GetString(data, "protocolVersion", "1.1");
            bool simMode = ProtocolDataHelper.GetBool(data, "simulationMode", false);
            string camProvider = ProtocolDataHelper.GetString(data, "cameraProvider", "");
            bool lTpl = ProtocolDataHelper.GetBool(data, "leftTemplateReady", false);
            bool rTpl = ProtocolDataHelper.GetBool(data, "rightTemplateReady", false);
            bool pTpl = ProtocolDataHelper.GetBool(data, "positioningTemplateReady", false);
            bool lCal = ProtocolDataHelper.GetBool(data, "leftCalibrated", false);
            bool rCal = ProtocolDataHelper.GetBool(data, "rightCalibrated", false);
            bool lTeach = ProtocolDataHelper.GetBool(data, "leftTeachingComplete", false);
            bool rTeach = ProtocolDataHelper.GetBool(data, "rightTeachingComplete", false);

            UpdateStatusPill(_pillReady, ready ? "Ready: OK" : "Ready: NO", ready, ColorSuccess, ColorWarning);
            UpdateStatusPill(_pillCamConn, camConn ? "相机: 在线" : "相机: 离线", camConn, ColorSuccess, ColorDanger);
            UpdateStatusPill(_pillCalReady, calReady ? "标定就绪: 是" : "标定就绪: 否", calReady, ColorSuccess, ColorMuted);
            UpdateStatusPill(_pillInspEn, inspEn ? "检测: 开" : "检测: 关", inspEn, ColorSuccess, ColorMuted);
            if (_pillSimMode != null)
            {
                UpdateStatusPill(_pillSimMode, simMode ? "仿真: " + (string.IsNullOrEmpty(camProvider) ? "Simulated" : camProvider) : "模式: 物理", simMode, Color.FromArgb(14, 116, 144), ColorMuted);
            }
            if (_pillTemplates != null)
            {
                bool allTpl = lTpl && rTpl && pTpl;
                UpdateStatusPill(_pillTemplates,
                    string.Format(CultureInfo.InvariantCulture, "模板: L{0} R{1} P{2}", lTpl ? "✓" : "×", rTpl ? "✓" : "×", pTpl ? "✓" : "×"),
                    allTpl, ColorSuccess, ColorWarning);
            }

            if (syncRemoteSwitchCheckboxes)
            {
                if (_chkRemoteCamEn != null) _chkRemoteCamEn.Checked = camEn;
                if (_chkRemoteCamConn != null) _chkRemoteCamConn.Checked = camConn;
                if (_chkRemoteCalEn != null) _chkRemoteCalEn.Checked = calEn;
                if (_chkRemoteInspEn != null) _chkRemoteInspEn.Checked = inspEn;
            }

            _lblVisionStatusDetail.Text = string.Format(
                CultureInfo.InvariantCulture,
                "最近同步来源：{0}   协议版本：v{1}   相机驱动：{2} (simulationMode={3})\n" +
                "• ready = {4}   |   cameraEnabled = {5}   |   cameraConnected = {6}   |   calibrationEnabled = {7}   |   calibrationReady = {8}   |   inspectionEnabled = {9}\n" +
                "• 模板就绪：左标定={10} / 右标定={11} / 定位={12}   |   标定结果：左={13} / 右={14}   |   示教完成：左={15} / 右={16}",
                source, proto, string.IsNullOrWhiteSpace(camProvider) ? "—" : camProvider, simMode,
                ready, camEn, camConn, calEn, calReady, inspEn,
                lTpl, rTpl, pTpl, lCal, rCal, lTeach, rTeach);
        }

        // ==================== 步骤 2：14 点标定逐点交互 ====================

        private string GetSelectedCalNozzle()
        {
            return _cmbCalNozzle != null && _cmbCalNozzle.SelectedIndex == 1 ? "Right" : "Left";
        }

        private void OnSelectedCalNozzleChanged()
        {
            NozzlePhysicalModel m = _scenarioConfig.GetNozzle(GetSelectedCalNozzle());
            _nudOriginX.Value = (decimal)m.OriginX;
            _nudOriginY.Value = (decimal)m.OriginY;
            _nudOriginR.Value = (decimal)m.OriginR;
            ResetCalibrationUiState();
        }

        private void ResetCalibrationUiState()
        {
            _pendingCalStart = null;
            _pendingCalMove = null;
            _lblCalPendingBanner.Text = "当前状态：空闲等待视觉工作站下发 calibration.started 或 calibration.move.request ...";
            _lblCalPendingBanner.BackColor = Color.FromArgb(236, 242, 250);
            _lblCalSummary.Text = "标定求解汇总：尚未完成标定。";
            for (int i = 0; i < 14; i++)
            {
                _calPointButtons[i].BackColor = Color.FromArgb(242, 245, 250);
                _calPointButtons[i].ForeColor = Color.FromArgb(36, 46, 62);
            }
            RefreshCalibrationPointGrid();
            UpdatePendingActionButtons();
        }

        private void RefreshCalibrationPointGrid()
        {
            _gridCalPoints.Rows.Clear();
            List<CalibrationPointSpec> plan = _scenarioConfig.BuildCalibrationPlan(_scenarioConfig.GetNozzle(GetSelectedCalNozzle()));
            foreach (CalibrationPointSpec pt in plan)
            {
                _gridCalPoints.Rows.Add(
                    pt.PointNumber,
                    pt.Kind == "translation" ? "平移 " + pt.Tag : "旋转 " + pt.Tag,
                    string.Format(CultureInfo.InvariantCulture, "{0:0.000}, {1:0.000}, {2:0.000}°", pt.MachineX, pt.MachineY, pt.MachineR),
                    "—",
                    "—",
                    "待命");
            }
        }

        private void HandleIncomingCalibrationStarted(ProtocolEnvelope env)
        {
            string sessionId = ProtocolDataHelper.GetString(env.Data, "sessionId");
            string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(env.Data, "nozzle", "Left"));
            string axisR = ProtocolDataHelper.GetString(env.Data, "axisR", NozzleAxisHelper.GetAxisR(nozzle));
            double stepX = ProtocolDataHelper.GetDouble(env.Data, "stepX", 70.0);
            double stepY = ProtocolDataHelper.GetDouble(env.Data, "stepY", 70.0);
            double stepR = ProtocolDataHelper.GetDouble(env.Data, "stepR", 15.0);

            _cmbCalNozzle.SelectedIndex = nozzle == "Right" ? 1 : 0;
            ResetCalibrationUiState();

            _activeCalSessionId = sessionId;
            _activeCalNozzle = nozzle;
            _pendingCalStart = new PendingCalStartInfo
            {
                RequestMessageId = env.MessageId,
                SessionId = sessionId,
                Nozzle = nozzle,
                AxisR = axisR,
                StepX = stepX,
                StepY = stepY,
                StepR = stepR
            };

            _lblCalPendingBanner.Text = string.Format(
                CultureInfo.InvariantCulture,
                "【待应答】收到 calibration.started！会话={0}，吸嘴={1}/{2}，步距=({3:0.#}, {4:0.#}, {5:0.#}°) → 请点击 [2.1 同意启动标定]",
                sessionId, nozzle, axisR, stepX, stepY, stepR);
            _lblCalPendingBanner.BackColor = Color.FromArgb(255, 243, 205);

            UpdatePendingActionButtons();

            if (_chkAutoReplyCal.Checked)
            {
                _ = AutoReplyCalibrationStartDelayedAsync();
            }
        }

        private async Task AutoReplyCalibrationStartDelayedAsync()
        {
            await Task.Delay(Math.Max(50, (int)_nudAutoDelayMs.Value));
            RunOnUi(async () =>
            {
                if (_pendingCalStart != null) await ReplyCalibrationStartedAsync(true);
            });
        }

        private async Task ReplyCalibrationStartedAsync(bool accepted)
        {
            if (_pendingCalStart == null)
            {
                AddErrorLog("当前没有待应答的 calibration.started 请求。");
                return;
            }

            PendingCalStartInfo info = _pendingCalStart;
            _pendingCalStart = null;

            _latchedOriginX = (double)_nudOriginX.Value;
            _latchedOriginY = (double)_nudOriginY.Value;
            _latchedOriginR = (double)_nudOriginR.Value;

            ProtocolEnvelope ack = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationStartedAck, info.RequestMessageId);
            ack.Data["sessionId"] = info.SessionId;
            ack.Data["accepted"] = accepted;
            ack.Data["originX"] = ProtocolDataHelper.Round3(_latchedOriginX);
            ack.Data["originY"] = ProtocolDataHelper.Round3(_latchedOriginY);
            ack.Data["originR"] = ProtocolDataHelper.Round3(_latchedOriginR);
            ack.Data["reason"] = accepted ? string.Empty : _txtRejectReason.Text.Trim();

            if (accepted)
            {
                SetVirtualAxis(
                    _latchedOriginX,
                    _latchedOriginY,
                    info.Nozzle == "Left" ? _latchedOriginR : _axisR1,
                    info.Nozzle == "Right" ? _latchedOriginR : _axisR2,
                    "已锁存标定原点 (" + info.AxisR + ")");
                _lblCalPendingBanner.Text = "已同意启动标定并锁存原点，等待视觉下发第 1 点 calibration.move.request ...";
                _lblCalPendingBanner.BackColor = Color.FromArgb(224, 244, 234);
            }
            else
            {
                _lblCalPendingBanner.Text = "已拒绝本次标定请求，等待视觉回传 calibration.completed (SESSION_REJECTED) ...";
                _lblCalPendingBanner.BackColor = Color.FromArgb(252, 228, 230);
            }

            _lastSentMessageId = ack.MessageId;
            await _tcpClient.SendAsync(ack);
            UpdatePendingActionButtons();
        }

        private void HandleIncomingCalibrationMoveRequest(ProtocolEnvelope env)
        {
            string sessionId = ProtocolDataHelper.GetString(env.Data, "sessionId");
            string axisR = ProtocolDataHelper.GetString(env.Data, "axisR", NozzleAxisHelper.GetAxisR(_activeCalNozzle));
            int pt = ProtocolDataHelper.GetInt(env.Data, "pointNumber", 1);
            string kind = ProtocolDataHelper.GetString(env.Data, "kind", pt <= 9 ? "translation" : "rotation");
            double ox = ProtocolDataHelper.GetDouble(env.Data, "offsetX");
            double oy = ProtocolDataHelper.GetDouble(env.Data, "offsetY");
            double or = ProtocolDataHelper.GetDouble(env.Data, "offsetR");
            bool shared = ProtocolDataHelper.GetBool(env.Data, "sharedOrigin");

            _activeCalSessionId = sessionId;
            _activeCalNozzle = NozzleAxisHelper.NormalizeNozzle(axisR);

            _pendingCalMove = new PendingCalMoveInfo
            {
                RequestMessageId = env.MessageId,
                SessionId = sessionId,
                AxisR = axisR,
                PointNumber = pt,
                Kind = kind,
                OffsetX = ox,
                OffsetY = oy,
                OffsetR = or,
                SharedOrigin = shared
            };

            double targetX = _latchedOriginX + ox;
            double targetY = _latchedOriginY + oy;
            double targetR = _latchedOriginR + or;

            // 自动预选并展示对应点位的标定照片
            ResourceImageAsset asset = _feedBridge.FindCalibrationAsset(_activeCalNozzle, pt);
            if (asset != null) SelectAndPreviewAsset(asset, true);

            if (pt >= 1 && pt <= 14)
            {
                _calPointButtons[pt - 1].BackColor = ColorWarning;
                _calPointButtons[pt - 1].ForeColor = Color.White;
                if (pt - 1 < _gridCalPoints.Rows.Count)
                {
                    _gridCalPoints.Rows[pt - 1].Cells[2].Value = string.Format(CultureInfo.InvariantCulture, "{0:0.000}, {1:0.000}, {2:0.000}°", targetX, targetY, targetR);
                    _gridCalPoints.Rows[pt - 1].Cells[5].Value = "等待到位";
                }
            }

            _lblCalPendingBanner.Text = string.Format(
                CultureInfo.InvariantCulture,
                "【待应答】第 {0}/14 点 ({1})：偏移 ({2:+0.###;-0.###;0}, {3:+0.###;-0.###;0}, {4:+0.###;-0.###;0}°) → 目标 ({5:0.000}, {6:0.000}, {7:0.000}°) → 请点 [点{0:00}] 或 [2.3 回复到位]",
                pt, axisR, ox, oy, or, targetX, targetY, targetR);
            _lblCalPendingBanner.BackColor = Color.FromArgb(255, 243, 205);

            UpdatePendingActionButtons();

            if (_chkAutoReplyCal.Checked)
            {
                _ = AutoReplyCalibrationMoveDelayedAsync(pt);
            }
        }

        private async Task AutoReplyCalibrationMoveDelayedAsync(int expectedPoint)
        {
            await Task.Delay(Math.Max(50, (int)_nudAutoDelayMs.Value));
            RunOnUi(async () =>
            {
                if (_pendingCalMove != null && _pendingCalMove.PointNumber == expectedPoint)
                {
                    await ReplyPendingMoveArrivedAsync(expectedPoint);
                }
            });
        }

        private async Task OnCalibrationPointButtonClickedAsync(int pointNumber)
        {
            string nozzle = GetSelectedCalNozzle();
            ResourceImageAsset asset = _feedBridge.FindCalibrationAsset(nozzle, pointNumber);
            if (asset != null) SelectAndPreviewAsset(asset, true);

            if (_pendingCalMove != null && _pendingCalMove.PointNumber == pointNumber)
            {
                await ReplyPendingMoveArrivedAsync(pointNumber);
            }
            else if (_pendingCalMove != null)
            {
                AddSystemLog("已切换预览第 " + pointNumber + " 点标定图；注意：视觉当前正在等待的是第 " + _pendingCalMove.PointNumber + " 点到位应答。");
            }
            else if (_tcpClient.IsConnected)
            {
                // 无挂起 move.request 时，直接发送 sim.calibration.trigger.point 驱动视觉工作站调用该点模拟图并用真实 HALCON 解析
                await SendSimCalibrationTriggerPointAsync(nozzle, pointNumber);
            }
            else
            {
                AddSystemLog("已预览 " + NozzleAxisHelper.GetDisplayName(nozzle) + " 第 " + pointNumber + " 点模拟图（未连接视觉工作站）。");
            }
        }

        private async Task ReplyPendingMoveArrivedAsync(int? requiredPointNumber)
        {
            if (_pendingCalMove == null)
            {
                AddErrorLog("当前没有挂起等待的 calibration.move.request。");
                return;
            }
            if (requiredPointNumber.HasValue && _pendingCalMove.PointNumber != requiredPointNumber.Value)
            {
                AddErrorLog("当前挂起的是第 " + _pendingCalMove.PointNumber + " 点，而不是第 " + requiredPointNumber.Value + " 点。");
                return;
            }

            PendingCalMoveInfo info = _pendingCalMove;
            _pendingCalMove = null;

            // 先确保该点位的精确模拟图像已写入虚拟相机目录
            ResourceImageAsset asset = _feedBridge.FindCalibrationAsset(_activeCalNozzle, info.PointNumber);
            if (asset != null) SelectAndPreviewAsset(asset, true);

            double x = ProtocolDataHelper.Round3(_latchedOriginX + info.OffsetX);
            double y = ProtocolDataHelper.Round3(_latchedOriginY + info.OffsetY);
            double r = ProtocolDataHelper.Round3(_latchedOriginR + info.OffsetR);

            SetVirtualAxis(
                x, y,
                _activeCalNozzle == "Left" ? r : _axisR1,
                _activeCalNozzle == "Right" ? r : _axisR2,
                "标定点 " + info.PointNumber + " 到位");

            ProtocolEnvelope arrived = ProtocolEnvelope.Create(ProtocolMessageTypes.MotionArrived, info.RequestMessageId);
            arrived.Data["sessionId"] = info.SessionId;
            arrived.Data["pointNumber"] = info.PointNumber;
            arrived.Data["x"] = x;
            arrived.Data["y"] = y;
            arrived.Data["r"] = r;
            AttachSimImageDirective(arrived, asset, GetSelectedFaultCode(_cmbCalFault));

            _lastSentMessageId = arrived.MessageId;
            await _tcpClient.SendAsync(arrived);
            _lblCalPendingBanner.Text = "已回复第 " + info.PointNumber + " 点到位 (motion.arrived + 模拟图指令)，等待视觉调用模拟图并真实 HALCON 解析...";
            _lblCalPendingBanner.BackColor = Color.FromArgb(224, 244, 234);
            UpdatePendingActionButtons();
        }

        private async Task ReplyPendingMoveFailedAsync()
        {
            if (_pendingCalMove == null)
            {
                AddErrorLog("当前没有挂起的 calibration.move.request，无法发送 motion.failed。");
                return;
            }

            PendingCalMoveInfo info = _pendingCalMove;
            _pendingCalMove = null;

            string code = Convert.ToString(_cmbMotionFailCode.SelectedItem, CultureInfo.InvariantCulture) ?? ProtocolErrorCodes.SoftLimit;
            string msg = _txtMotionFailMsg.Text.Trim();

            ProtocolEnvelope failed = ProtocolEnvelope.Create(ProtocolMessageTypes.MotionFailed, info.RequestMessageId);
            failed.Data["sessionId"] = info.SessionId;
            failed.Data["pointNumber"] = info.PointNumber;
            failed.Data["code"] = code;
            failed.Data["message"] = string.IsNullOrWhiteSpace(msg) ? "Simulated motion failure" : msg;

            if (info.PointNumber >= 1 && info.PointNumber <= 14)
            {
                _calPointButtons[info.PointNumber - 1].BackColor = ColorDanger;
                _calPointButtons[info.PointNumber - 1].ForeColor = Color.White;
            }

            _lastSentMessageId = failed.MessageId;
            await _tcpClient.SendAsync(failed);
            UpdatePendingActionButtons();
        }

        private async Task SendCalibrationCancelAsync()
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }
            string sessionId = string.IsNullOrWhiteSpace(_activeCalSessionId) ? "cal-unknown" : _activeCalSessionId;
            ProtocolEnvelope cancel = ProtocolEnvelope.Create(ProtocolMessageTypes.CalibrationCancel);
            cancel.Data["sessionId"] = sessionId;
            cancel.Data["reason"] = "Operator stop from host simulator";
            _lastSentMessageId = cancel.MessageId;
            _pendingCalStart = null;
            _pendingCalMove = null;
            await _tcpClient.SendAsync(cancel);
            UpdatePendingActionButtons();
        }

        private void HandleIncomingCalibrationPointResult(ProtocolEnvelope env)
        {
            int pt = ProtocolDataHelper.GetInt(env.Data, "pointNumber");
            bool ok = ProtocolDataHelper.GetBool(env.Data, "success");
            double mx = ProtocolDataHelper.GetDouble(env.Data, "machineX");
            double my = ProtocolDataHelper.GetDouble(env.Data, "machineY");
            double mr = ProtocolDataHelper.GetDouble(env.Data, "machineR");
            double row = ProtocolDataHelper.GetDouble(env.Data, "imageRow");
            double col = ProtocolDataHelper.GetDouble(env.Data, "imageColumn");
            double ang = ProtocolDataHelper.GetDouble(env.Data, "imageAngle");
            double score = ProtocolDataHelper.GetDouble(env.Data, "score");
            string status = ProtocolDataHelper.GetString(env.Data, "status");
            string simImg = ProtocolDataHelper.GetString(env.Data, "simImageUsed");

            if (pt >= 1 && pt <= 14)
            {
                _calPointButtons[pt - 1].BackColor = ok ? ColorSuccess : ColorDanger;
                _calPointButtons[pt - 1].ForeColor = Color.White;

                if (pt - 1 < _gridCalPoints.Rows.Count)
                {
                    DataGridViewRow r = _gridCalPoints.Rows[pt - 1];
                    r.Cells[2].Value = string.Format(CultureInfo.InvariantCulture, "{0:0.000}, {1:0.000}, {2:0.000}°", mx, my, mr);
                    r.Cells[3].Value = string.Format(CultureInfo.InvariantCulture, "{0:0.00}, {1:0.00}, {2:0.00}°", row, col, ang);
                    r.Cells[4].Value = score.ToString("0.000", CultureInfo.InvariantCulture);
                    r.Cells[5].Value = ok
                        ? (string.IsNullOrWhiteSpace(simImg) ? "成功" : "OK · " + Path.GetFileName(simImg))
                        : status;
                }
            }
        }

        private void HandleIncomingCalibrationCompleted(ProtocolEnvelope env)
        {
            bool ok = ProtocolDataHelper.GetBool(env.Data, "success");
            string nozzle = ProtocolDataHelper.GetString(env.Data, "nozzle");
            string axisR = ProtocolDataHelper.GetString(env.Data, "axisR");
            string errCode = ProtocolDataHelper.GetString(env.Data, "errorCode");
            string msg = ProtocolDataHelper.GetString(env.Data, "message");
            double resX = ProtocolDataHelper.GetDouble(env.Data, "resolutionX");
            double resY = ProtocolDataHelper.GetDouble(env.Data, "resolutionY");
            double rmsPx = ProtocolDataHelper.GetDouble(env.Data, "rmsResidualPixels");
            double rmsCenter = ProtocolDataHelper.GetDouble(env.Data, "rotationCenterRmsPixels");
            double rmsAng = ProtocolDataHelper.GetDouble(env.Data, "rotationAngleRmsDegrees");
            int rmsScore = ProtocolDataHelper.GetInt(env.Data, "rmsScore");
            string grade = ProtocolDataHelper.GetString(env.Data, "rmsGrade");

            _pendingCalStart = null;
            _pendingCalMove = null;
            _activeCalSessionId = string.Empty;
            UpdatePendingActionButtons();

            _lblCalPendingBanner.Text = ok
                ? "【标定成功】" + nozzle + " (" + axisR + ") 14 点标定已完成并保存！"
                : "【标定结束/中止】errorCode=" + errCode + " (" + msg + ")，旧标定已保护。";
            _lblCalPendingBanner.BackColor = ok ? Color.FromArgb(216, 245, 226) : Color.FromArgb(252, 228, 230);

            _lblCalSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}) 结果: success={2}, errorCode={3} | 当量=({4:0.000000}, {5:0.000000}) mm/px | 平移RMS={6:0.000}px, 旋中RMS={7:0.000}px, 角度RMS={8:0.000}° | 评分={9} ({10})",
                nozzle, axisR, ok, errCode, resX, resY, rmsPx, rmsCenter, rmsAng, rmsScore, grade);
            _lblCalSummary.BackColor = ok ? Color.FromArgb(220, 246, 230) : Color.FromArgb(252, 232, 234);
        }

        // ==================== 步骤 3：左右吸嘴示教交互 ====================

        private void HandleIncomingTeachingPoseRequest(ProtocolEnvelope env)
        {
            string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(env.Data, "nozzle", "Left"));
            string axisR = ProtocolDataHelper.GetString(env.Data, "axisR", NozzleAxisHelper.GetAxisR(nozzle));

            _pendingTeachPose = new PendingTeachPoseInfo
            {
                RequestMessageId = env.MessageId,
                Nozzle = nozzle,
                AxisR = axisR
            };

            _lblTeachPosePending.Text = string.Format(
                CultureInfo.InvariantCulture,
                "【待应答】视觉正在查询 {0}/{1} 实时轴坐标 (teaching.pose.request) → 请点击 [3.A1 回复实时轴坐标]",
                nozzle, axisR);
            _lblTeachPosePending.BackColor = Color.FromArgb(255, 243, 205);
            UpdatePendingActionButtons();

            if (_chkAutoReplyTeachPose.Checked)
            {
                _ = ReplyTeachingPoseAsync(true);
            }
        }

        private async Task ReplyTeachingPoseAsync(bool success)
        {
            if (_pendingTeachPose == null)
            {
                AddErrorLog("当前没有挂起的 teaching.pose.request 查询。");
                return;
            }

            PendingTeachPoseInfo info = _pendingTeachPose;
            _pendingTeachPose = null;

            double x = info.Nozzle == "Right" ? (double)_nudTeachRightX.Value : (double)_nudTeachLeftX.Value;
            double y = info.Nozzle == "Right" ? (double)_nudTeachRightY.Value : (double)_nudTeachLeftY.Value;
            double r = info.Nozzle == "Right" ? (double)_nudTeachRightR.Value : (double)_nudTeachLeftR.Value;

            ProtocolEnvelope resp = ProtocolEnvelope.Create(ProtocolMessageTypes.TeachingPoseResponse, info.RequestMessageId);
            resp.Data["nozzle"] = info.Nozzle;
            resp.Data["axisR"] = info.AxisR;
            resp.Data["success"] = success;
            resp.Data["x"] = ProtocolDataHelper.Round3(x);
            resp.Data["y"] = ProtocolDataHelper.Round3(y);
            resp.Data["r"] = ProtocolDataHelper.Round3(r);
            resp.Data["message"] = success ? "OK" : "Simulated servo read failure";

            if (success)
            {
                SetVirtualAxis(x, y, info.Nozzle == "Left" ? r : _axisR1, info.Nozzle == "Right" ? r : _axisR2, "回复示教轴位");
            }

            _lastSentMessageId = resp.MessageId;
            await _tcpClient.SendAsync(resp);

            _lblTeachPosePending.Text = success
                ? "已回复 " + info.Nozzle + "/" + info.AxisR + " 实时轴坐标，接下来请点 [3.A3/3.A4 切换清晰示教图] 并在视觉端点击「模板匹配定位」。"
                : "已回复读轴失败 (success=false)。";
            _lblTeachPosePending.BackColor = success ? Color.FromArgb(220, 246, 230) : Color.FromArgb(252, 232, 234);
            UpdatePendingActionButtons();
        }

        private async Task SendTeachingSubmitAsync(string nozzle, bool captureImage, string assetKey = null)
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }

            string normalized = NozzleAxisHelper.NormalizeNozzle(nozzle);
            string axisR = NozzleAxisHelper.GetAxisR(normalized);
            double x = normalized == "Right" ? (double)_nudTeachRightX.Value : (double)_nudTeachLeftX.Value;
            double y = normalized == "Right" ? (double)_nudTeachRightY.Value : (double)_nudTeachLeftY.Value;
            double r = normalized == "Right" ? (double)_nudTeachRightR.Value : (double)_nudTeachLeftR.Value;

            ProtocolEnvelope submit = ProtocolEnvelope.Create(ProtocolMessageTypes.TeachingSubmit);
            submit.Data["nozzle"] = normalized;
            submit.Data["axisR"] = axisR;
            submit.Data["x"] = ProtocolDataHelper.Round3(x);
            submit.Data["y"] = ProtocolDataHelper.Round3(y);
            submit.Data["r"] = ProtocolDataHelper.Round3(r);
            submit.Data["captureImage"] = captureImage;
            if (captureImage)
            {
                string key = string.IsNullOrWhiteSpace(assetKey)
                    ? (normalized == "Right" ? "teach_R_6" : "teach_L_6")
                    : assetKey;
                AttachSimImageDirective(submit, _feedBridge.FindByKey(key), GetSelectedFaultCode(_cmbTeachFault));
            }

            SetVirtualAxis(x, y, normalized == "Left" ? r : _axisR1, normalized == "Right" ? r : _axisR2, "发送远程示教 " + axisR);
            _lastSentMessageId = submit.MessageId;
            await _tcpClient.SendAsync(submit);
        }

        private async Task SendTeachingConflictTestAsync()
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }
            ProtocolEnvelope submit = ProtocolEnvelope.Create(ProtocolMessageTypes.TeachingSubmit);
            submit.Data["nozzle"] = "Left";
            submit.Data["axisR"] = "R2"; // 故意冲突
            submit.Data["x"] = 500.0;
            submit.Data["y"] = 150.0;
            submit.Data["r"] = 0.0;
            _lastSentMessageId = submit.MessageId;
            await _tcpClient.SendAsync(submit);
        }

        private void HandleIncomingTeachingResult(ProtocolEnvelope env)
        {
            string nozzle = NozzleAxisHelper.NormalizeNozzle(ProtocolDataHelper.GetString(env.Data, "nozzle", "Left"));
            string axisR = ProtocolDataHelper.GetString(env.Data, "axisR", NozzleAxisHelper.GetAxisR(nozzle));
            bool ok = ProtocolDataHelper.GetBool(env.Data, "success");
            string errCode = ProtocolDataHelper.GetString(env.Data, "errorCode");
            string msg = ProtocolDataHelper.GetString(env.Data, "message");
            double mx = ProtocolDataHelper.GetDouble(env.Data, "machineX");
            double my = ProtocolDataHelper.GetDouble(env.Data, "machineY");
            double mr = ProtocolDataHelper.GetDouble(env.Data, "machineR");
            double row = ProtocolDataHelper.GetDouble(env.Data, "imageRow");
            double col = ProtocolDataHelper.GetDouble(env.Data, "imageColumn");
            double ang = ProtocolDataHelper.GetDouble(env.Data, "imageAngle");
            double score = ProtocolDataHelper.GetDouble(env.Data, "score");
            bool hasMach = ProtocolDataHelper.GetBool(env.Data, "hasMachinePose", ok);
            bool hasImg = ProtocolDataHelper.GetBool(env.Data, "hasImagePose", score > 0);
            bool complete = ProtocolDataHelper.GetBool(env.Data, "teachingComplete", ok && hasImg);
            string simImg = ProtocolDataHelper.GetString(env.Data, "simImageUsed");
            string simEng = ProtocolDataHelper.GetString(env.Data, "simEngine");

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}): success={2}, code={3}, complete={4} (轴={5}, 图={6}) | 机械=({7:0.000}, {8:0.000}, {9:0.000}°) | 图像=({10:0.00}, {11:0.00}, {12:0.00}°, score={13:0.000}){14} | {15}",
                nozzle == "Right" ? "右吸嘴" : "左吸嘴", axisR, ok, errCode, complete, hasMach, hasImg, mx, my, mr, row, col, ang, score,
                string.IsNullOrWhiteSpace(simImg) ? "" : " | 图=" + Path.GetFileName(simImg) + (string.IsNullOrWhiteSpace(simEng) ? "" : " [" + simEng + "]"),
                msg);

            Label target = nozzle == "Right" ? _lblTeachStatusRight : _lblTeachStatusLeft;
            target.Text = summary;
            target.ForeColor = ok ? (complete ? ColorSuccess : ColorPrimary) : ColorDanger;
        }

        private async Task TriggerMockTeachPoseRequestAsync(string nozzle)
        {
            if (!_mockServer.IsRunning)
            {
                AddSystemLog("未运行内置模拟视觉端；连接真实视觉工作站时请直接在视觉界面点击「记录轴坐标」。");
                return;
            }
            _ = Task.Run(async () =>
            {
                try { await _mockServer.RequestTeachingPoseAsync(nozzle); }
                catch (Exception ex) { AddSystemLog("模拟视觉发起查轴失败: " + ex.Message); }
            });
            await Task.CompletedTask;
        }

        private async Task TriggerMockTeachLocateAsync(string nozzle)
        {
            if (!_mockServer.IsRunning) { AddSystemLog("未运行内置模拟视觉端。"); return; }
            SelectAndPreviewAsset(nozzle == "Right" ? "teach_R_6" : "teach_L_6", true);
            await _mockServer.CompleteTeachingImageLocateAsync(nozzle);
        }

        // ==================== 步骤 4：生产实时检测触发 ====================

        private async Task TriggerSceneInspectionAsync(string sceneKey, double rLeft, double rRight, int expectedCount)
        {
            SelectAndPreviewAsset(sceneKey, true);
            _nudInspRLeft.Value = (decimal)rLeft;
            _nudInspRRight.Value = (decimal)rRight;
            _nudInspExpectedCount.Value = expectedCount;
            _cmbInspRMode.SelectedIndex = 0;
            SetVirtualAxis(_axisX, _axisY, rLeft, rRight, "触发生产检测 (" + sceneKey + ")");
            await SendInspectionTriggerAsync(0);
        }

        private async Task SendInspectionTriggerAsync(int rModeIndex, string overrideFault = null, string explicitExternalPath = null)
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }

            ProtocolEnvelope trigger = ProtocolEnvelope.Create(ProtocolMessageTypes.InspectionTrigger);
            double rLeft = ProtocolDataHelper.Round3((double)_nudInspRLeft.Value);
            double rRight = ProtocolDataHelper.Round3((double)_nudInspRRight.Value);
            int expected = (int)_nudInspExpectedCount.Value;

            if (rModeIndex == 0) // v1.1 双 R
            {
                trigger.Data["currentRLeft"] = rLeft;
                trigger.Data["currentRRight"] = rRight;
            }
            else if (rModeIndex == 1) // v1.0 单 R
            {
                trigger.Data["currentR"] = rLeft;
            }
            else if (rModeIndex == 3) // 非法仅传单侧 R
            {
                trigger.Data["currentRLeft"] = rLeft;
            }

            if (expected > 0) trigger.Data["expectedCount"] = expected;
            trigger.Data["archiveImage"] = _chkInspArchive.Checked;

            string fault = overrideFault ?? GetSelectedFaultCode(_cmbInspFault);
            AttachSimImageDirective(trigger, _feedBridge.CurrentAsset, fault, explicitExternalPath);

            _lastSentMessageId = trigger.MessageId;
            await _tcpClient.SendAsync(trigger);
        }

        private async Task SendConcurrentBusyInspectionTestAsync()
        {
            if (!_tcpClient.IsConnected) { AddErrorLog("请先连接视觉端。"); return; }
            SelectAndPreviewAsset("insp_ok_6", true);
            Task t1 = SendInspectionTriggerAsync(0);
            Task t2 = SendInspectionTriggerAsync(0);
            await Task.WhenAll(t1, t2);
        }

        private void HandleIncomingInspectionResult(ProtocolEnvelope env)
        {
            bool executed = ProtocolDataHelper.GetBool(env.Data, "executed");
            bool success = ProtocolDataHelper.GetBool(env.Data, "success");
            bool pass = ProtocolDataHelper.GetBool(env.Data, "pass");
            bool mapped = ProtocolDataHelper.GetBool(env.Data, "coordinateMapped");
            string errCode = ProtocolDataHelper.GetString(env.Data, "errorCode");
            string msg = ProtocolDataHelper.GetString(env.Data, "message");
            int expCnt = ProtocolDataHelper.GetInt(env.Data, "expectedCount");
            int actCnt = ProtocolDataHelper.GetInt(env.Data, "actualCount");
            double elapsed = ProtocolDataHelper.GetDouble(env.Data, "elapsedMilliseconds");
            double matchMs = ProtocolDataHelper.GetDouble(env.Data, "matchElapsedMilliseconds");
            double blobMs = ProtocolDataHelper.GetDouble(env.Data, "blobElapsedMilliseconds");
            string simImg = ProtocolDataHelper.GetString(env.Data, "simImageUsed");
            string simEng = ProtocolDataHelper.GetString(env.Data, "simEngine");

            _lblInspSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                "errorCode={0} | executed={1} success={2} pass={3} mapped={4} | 板数={5}/{6} | 耗时={7:0.0}ms (定位{8:0.0}+Blob{9:0.0}){10} | {11}",
                errCode, executed, success, pass, mapped, actCnt, expCnt, elapsed, matchMs, blobMs,
                string.IsNullOrWhiteSpace(simImg) ? "" : " | 图=" + Path.GetFileName(simImg) + (string.IsNullOrWhiteSpace(simEng) ? "" : " [" + simEng + "]"),
                msg);
            _lblInspSummary.BackColor = pass
                ? Color.FromArgb(216, 245, 226)
                : (success ? Color.FromArgb(255, 243, 205) : Color.FromArgb(252, 228, 230));

            _gridInspItems.Rows.Clear();
            List<Dictionary<string, object>> items = ProtocolDataHelper.GetObjectList(env.Data, "items");
            foreach (Dictionary<string, object> item in items)
            {
                int idx = ProtocolDataHelper.GetInt(item, "boardIndex");
                bool valid = ProtocolDataHelper.GetBool(item, "valid");
                bool mark = ProtocolDataHelper.GetBool(item, "hasManualMark");
                double row = ProtocolDataHelper.GetDouble(item, "row");
                double col = ProtocolDataHelper.GetDouble(item, "column");
                double ang = ProtocolDataHelper.GetDouble(item, "angle");
                double score = ProtocolDataHelper.GetDouble(item, "score");

                string leftText = "—";
                string rightText = "—";
                List<Dictionary<string, object>> targets = ProtocolDataHelper.GetObjectList(item, "targets");
                foreach (Dictionary<string, object> t in targets)
                {
                    string side = ProtocolDataHelper.GetString(t, "side");
                    string text = string.Format(
                        CultureInfo.InvariantCulture,
                        "X={0:0.000}, Y={1:0.000}, dR={2:+0.000;-0.000;0.000}, pickR={3:0.000}",
                        ProtocolDataHelper.GetDouble(t, "x"),
                        ProtocolDataHelper.GetDouble(t, "y"),
                        ProtocolDataHelper.GetDouble(t, "rOffset"),
                        ProtocolDataHelper.GetDouble(t, "pickR"));
                    if (string.Equals(side, "Right", StringComparison.OrdinalIgnoreCase)) rightText = text;
                    else leftText = text;
                }

                int rowIdx = _gridInspItems.Rows.Add(
                    idx,
                    valid ? "有效" : "无效",
                    mark ? "NG (白叉)" : "OK",
                    string.Format(CultureInfo.InvariantCulture, "{0:0.0}, {1:0.0}, {2:0.00}°", row, col, ang),
                    score.ToString("0.000", CultureInfo.InvariantCulture),
                    leftText,
                    rightText);

                if (mark)
                {
                    _gridInspItems.Rows[rowIdx].DefaultCellStyle.BackColor = Color.FromArgb(254, 234, 236);
                }
            }
        }

        // ==================== 步骤 5：资源包管理与预览 ====================

        private void RefreshAssetGrid()
        {
            if (_gridAssets == null) return;
            string filter = _cmbAssetCategory != null ? Convert.ToString(_cmbAssetCategory.SelectedItem) : "全部资源";
            _gridAssets.Rows.Clear();
            foreach (ResourceImageAsset asset in _feedBridge.Assets)
            {
                if (!string.IsNullOrEmpty(filter) && filter != "全部资源" && asset.Category != filter) continue;
                int idx = _gridAssets.Rows.Add(asset.Category, asset.DisplayName, asset.RelativePath, asset.Description);
                _gridAssets.Rows[idx].Tag = asset;
            }
        }

        private void PreviewSelectedAssetRow()
        {
            if (_gridAssets.SelectedRows.Count == 0) return;
            ResourceImageAsset asset = _gridAssets.SelectedRows[0].Tag as ResourceImageAsset;
            if (asset != null)
            {
                SelectAndPreviewAsset(asset, false);
                if (_chkAutoPushFrameToVision != null && _chkAutoPushFrameToVision.Checked && _tcpClient.IsConnected)
                {
                    _ = SendSimCameraFrameAsync(asset);
                }
            }
        }

        private async Task PushSelectedAssetToFeedAndVisionAsync()
        {
            if (_gridAssets.SelectedRows.Count == 0) return;
            ResourceImageAsset asset = _gridAssets.SelectedRows[0].Tag as ResourceImageAsset;
            if (asset != null)
            {
                SelectAndPreviewAsset(asset, true);
                AddSystemLog("已同步图片至虚拟相机目录 (" + _feedBridge.ActiveFeedDirectory + "): " + asset.RelativePath);
                if (_tcpClient.IsConnected)
                {
                    await SendSimCameraFrameAsync(asset);
                }
            }
        }

        private void SelectAndPreviewAsset(string key, bool syncToFeed)
        {
            ResourceImageAsset asset = _feedBridge.FindByKey(key);
            if (asset != null) SelectAndPreviewAsset(asset, syncToFeed);
        }

        private void SelectAndPreviewAsset(ResourceImageAsset asset, bool syncToFeed)
        {
            if (asset == null) return;
            _feedBridge.SelectAsset(asset, syncToFeed);
            DisplayPreviewImage(
                asset.FullPath,
                asset.Category + " · " + asset.DisplayName,
                asset.RelativePath + "   |   " + asset.Description);
        }

        // ==================== 通用状态与报文日志 ====================

        private void SetVirtualAxis(double x, double y, double r1, double r2, string reason)
        {
            _axisX = ProtocolDataHelper.Round3(x);
            _axisY = ProtocolDataHelper.Round3(y);
            _axisR1 = ProtocolDataHelper.Round3(r1);
            _axisR2 = ProtocolDataHelper.Round3(r2);
            RefreshAxisTelemetry();
            if (!string.IsNullOrEmpty(reason))
            {
                AddSystemLog(string.Format(CultureInfo.InvariantCulture, "虚拟机械轴更新 [{0}] -> X={1:0.000}, Y={2:0.000}, R1={3:0.000}°, R2={4:0.000}°", reason, _axisX, _axisY, _axisR1, _axisR2));
            }
        }

        private void RefreshAxisTelemetry()
        {
            RunOnUi(() =>
            {
                _lblAxisTelemetry.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "虚拟机械轴实时位置: X={0:0.000}  Y={1:0.000}  R1={2:0.000}°  R2={3:0.000}°",
                    _axisX, _axisY, _axisR1, _axisR2);
            });
        }

        private void UpdatePendingActionButtons()
        {
            RunOnUi(() =>
            {
                bool connected = _tcpClient.IsConnected;
                _btnCalStartAccept.Enabled = connected && _pendingCalStart != null;
                _btnCalStartReject.Enabled = connected && _pendingCalStart != null;
                _btnCalReplyCurrentMove.Enabled = connected && _pendingCalMove != null;
                _btnCalMotionFailed.Enabled = connected && _pendingCalMove != null;
                _btnCalCancel.Enabled = connected && !string.IsNullOrWhiteSpace(_activeCalSessionId);

                _btnTeachPoseReplyOk.Enabled = connected && _pendingTeachPose != null;
                _btnTeachPoseReplyFail.Enabled = connected && _pendingTeachPose != null;

                if (_pendingCalMove != null)
                {
                    _btnCalReplyCurrentMove.Text = "2.3 回复第 " + _pendingCalMove.PointNumber + " 点到位 (motion.arrived)";
                }
                else
                {
                    _btnCalReplyCurrentMove.Text = "2.3 回复当前等待点到位 (motion.arrived)";
                }
            });
        }

        private void OnProtocolFrameLogged(ProtocolFrameEventArgs e)
        {
            bool isHb = IsHeartbeatFrame(e.Envelope);

            ProtocolLogEntry entry = new ProtocolLogEntry
            {
                TimeText = e.TimestampLocal.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Direction = e.Direction,
                Type = e.Envelope.Type,
                Summary = BuildCompactSummary(e.Envelope) + " (" + e.ByteLength + "B)",
                MessageId = e.Envelope.MessageId,
                CorrelationId = e.Envelope.CorrelationId,
                PrettyJson = ProtocolJsonCodec.FormatPrettyJson(e.RawJson),
                IsHeartbeat = isHb
            };
            AppendLogEntry(entry);
        }

        private void AddSystemLog(string message)
        {
            AppendLogEntry(new ProtocolLogEntry
            {
                TimeText = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Direction = "SYS",
                Type = "simulator.event",
                Summary = message,
                PrettyJson = message
            });
        }

        private void AddErrorLog(string message)
        {
            AppendLogEntry(new ProtocolLogEntry
            {
                TimeText = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Direction = "ERR",
                Type = "simulator.error",
                Summary = message,
                PrettyJson = message
            });
        }

        private void AppendLogEntry(ProtocolLogEntry entry)
        {
            RunOnUi(() =>
            {
                _logEntries.Add(entry);
                if (_logEntries.Count > 1000) _logEntries.RemoveAt(0);
                if (_chkHideHeartbeatLogs.Checked && entry.IsHeartbeat) return;

                int idx = _gridLogs.Rows.Add(entry.TimeText, entry.Direction, entry.Type, entry.Summary);
                DataGridViewRow row = _gridLogs.Rows[idx];
                row.Tag = entry;
                if (entry.Direction == "TX") row.DefaultCellStyle.ForeColor = ColorPrimary;
                else if (entry.Direction == "RX") row.DefaultCellStyle.ForeColor = ColorSuccess;
                else if (entry.Direction == "ERR") row.DefaultCellStyle.ForeColor = ColorDanger;
                else row.DefaultCellStyle.ForeColor = ColorMuted;

                _gridLogs.ClearSelection();
                row.Selected = true;
                _gridLogs.FirstDisplayedScrollingRowIndex = idx;
                _txtJsonInspector.Text = entry.PrettyJson;
            });
        }

        private void RebuildLogGrid()
        {
            _gridLogs.Rows.Clear();
            foreach (ProtocolLogEntry entry in _logEntries)
            {
                if (_chkHideHeartbeatLogs.Checked && entry.IsHeartbeat) continue;
                int idx = _gridLogs.Rows.Add(entry.TimeText, entry.Direction, entry.Type, entry.Summary);
                DataGridViewRow row = _gridLogs.Rows[idx];
                row.Tag = entry;
                if (entry.Direction == "TX") row.DefaultCellStyle.ForeColor = ColorPrimary;
                else if (entry.Direction == "RX") row.DefaultCellStyle.ForeColor = ColorSuccess;
                else if (entry.Direction == "ERR") row.DefaultCellStyle.ForeColor = ColorDanger;
                else row.DefaultCellStyle.ForeColor = ColorMuted;
            }
        }

        private void ShowSelectedLogJson()
        {
            if (_gridLogs.SelectedRows.Count == 0) return;
            ProtocolLogEntry entry = _gridLogs.SelectedRows[0].Tag as ProtocolLogEntry;
            if (entry != null) _txtJsonInspector.Text = entry.PrettyJson;
        }

        private void ExportLogsToFile()
        {
            using (SaveFileDialog dlg = new SaveFileDialog
            {
                Filter = "Text Log (*.log)|*.log|All Files (*.*)|*.*",
                FileName = "zm910a-simulator-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                StringBuilder sb = new StringBuilder();
                foreach (ProtocolLogEntry entry in _logEntries)
                {
                    sb.AppendLine("[" + entry.TimeText + "] [" + entry.Direction + "] " + entry.Type + " | " + entry.Summary);
                    sb.AppendLine(entry.PrettyJson);
                    sb.AppendLine(new string('-', 60));
                }
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(false));
                AddSystemLog("已导出协议日志至: " + dlg.FileName);
            }
        }

        private static string BuildCompactSummary(ProtocolEnvelope env)
        {
            if (env == null || env.Data == null) return string.Empty;
            string t = (env.Type ?? string.Empty).ToLowerInvariant();
            if (t == ProtocolMessageTypes.MoveRequest)
            {
                return string.Format(CultureInfo.InvariantCulture, "pt={0}, d=({1},{2},{3}°)",
                    ProtocolDataHelper.GetInt(env.Data, "pointNumber"),
                    ProtocolDataHelper.GetDouble(env.Data, "offsetX"),
                    ProtocolDataHelper.GetDouble(env.Data, "offsetY"),
                    ProtocolDataHelper.GetDouble(env.Data, "offsetR"));
            }
            if (t == ProtocolMessageTypes.MotionArrived)
            {
                string simKey = ProtocolDataHelper.GetString(env.Data, "simImageKey");
                return string.Format(CultureInfo.InvariantCulture, "pt={0}, pos=({1:0.###},{2:0.###},{3:0.###}°){4}",
                    ProtocolDataHelper.GetInt(env.Data, "pointNumber"),
                    ProtocolDataHelper.GetDouble(env.Data, "x"),
                    ProtocolDataHelper.GetDouble(env.Data, "y"),
                    ProtocolDataHelper.GetDouble(env.Data, "r"),
                    string.IsNullOrWhiteSpace(simKey) ? "" : ", img=" + simKey);
            }
            if (t == ProtocolMessageTypes.SimCalibrationTriggerPoint)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} pt={1}, pos=({2:0.###},{3:0.###},{4:0.###}°), img={5}",
                    ProtocolDataHelper.GetString(env.Data, "axisR"),
                    ProtocolDataHelper.GetInt(env.Data, "pointNumber"),
                    ProtocolDataHelper.GetDouble(env.Data, "x"),
                    ProtocolDataHelper.GetDouble(env.Data, "y"),
                    ProtocolDataHelper.GetDouble(env.Data, "r"),
                    ProtocolDataHelper.GetString(env.Data, "simImageKey"));
            }
            if (t == ProtocolMessageTypes.CalibrationPointResult)
            {
                string simUsed = ProtocolDataHelper.GetString(env.Data, "simImageUsed");
                return string.Format(CultureInfo.InvariantCulture, "pt={0}, ok={1}, score={2:0.000}{3}",
                    ProtocolDataHelper.GetInt(env.Data, "pointNumber"),
                    ProtocolDataHelper.GetBool(env.Data, "success"),
                    ProtocolDataHelper.GetDouble(env.Data, "score"),
                    string.IsNullOrWhiteSpace(simUsed) ? "" : ", img=" + Path.GetFileName(simUsed));
            }
            if (t == ProtocolMessageTypes.CalibrationCompleted)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}, ok={1}, code={2}, score={3}",
                    ProtocolDataHelper.GetString(env.Data, "nozzle"),
                    ProtocolDataHelper.GetBool(env.Data, "success"),
                    ProtocolDataHelper.GetString(env.Data, "errorCode"),
                    ProtocolDataHelper.GetInt(env.Data, "rmsScore"));
            }
            if (t == ProtocolMessageTypes.InspectionTrigger)
            {
                string simKey = ProtocolDataHelper.GetString(env.Data, "simImageKey");
                return string.Format(CultureInfo.InvariantCulture, "exp={0}{1}",
                    ProtocolDataHelper.GetInt(env.Data, "expectedCount"),
                    string.IsNullOrWhiteSpace(simKey) ? "" : ", img=" + simKey);
            }
            if (t == ProtocolMessageTypes.InspectionResult)
            {
                string simUsed = ProtocolDataHelper.GetString(env.Data, "simImageUsed");
                return string.Format(CultureInfo.InvariantCulture, "code={0}, pass={1}, boards={2}/{3}{4}",
                    ProtocolDataHelper.GetString(env.Data, "errorCode"),
                    ProtocolDataHelper.GetBool(env.Data, "pass"),
                    ProtocolDataHelper.GetInt(env.Data, "actualCount"),
                    ProtocolDataHelper.GetInt(env.Data, "expectedCount"),
                    string.IsNullOrWhiteSpace(simUsed) ? "" : ", img=" + Path.GetFileName(simUsed));
            }
            if (t == ProtocolMessageTypes.TeachingResult)
            {
                string simUsed = ProtocolDataHelper.GetString(env.Data, "simImageUsed");
                return string.Format(CultureInfo.InvariantCulture, "{0}, ok={1}, code={2}, complete={3}{4}",
                    ProtocolDataHelper.GetString(env.Data, "nozzle"),
                    ProtocolDataHelper.GetBool(env.Data, "success"),
                    ProtocolDataHelper.GetString(env.Data, "errorCode"),
                    ProtocolDataHelper.GetBool(env.Data, "teachingComplete"),
                    string.IsNullOrWhiteSpace(simUsed) ? "" : ", img=" + Path.GetFileName(simUsed));
            }
            if (t == ProtocolMessageTypes.SimAck)
            {
                return string.Format(CultureInfo.InvariantCulture, "act={0}, ok={1}, code={2}: {3}",
                    ProtocolDataHelper.GetString(env.Data, "action"),
                    ProtocolDataHelper.GetBool(env.Data, "success"),
                    ProtocolDataHelper.GetString(env.Data, "errorCode"),
                    ProtocolDataHelper.GetString(env.Data, "message"));
            }
            if (t.StartsWith("sim.", StringComparison.Ordinal))
            {
                string simKey = ProtocolDataHelper.GetString(env.Data, "simImageKey");
                string act = ProtocolDataHelper.GetString(env.Data, "action");
                string noz = ProtocolDataHelper.GetString(env.Data, "nozzle");
                return string.Format(CultureInfo.InvariantCulture, "{0}{1}{2}",
                    string.IsNullOrWhiteSpace(act) ? "" : "act=" + act + " ",
                    string.IsNullOrWhiteSpace(noz) ? "" : "nozzle=" + noz + " ",
                    string.IsNullOrWhiteSpace(simKey) ? "" : "img=" + simKey).Trim();
            }
            if (t == ProtocolMessageTypes.Error)
            {
                return ProtocolDataHelper.GetString(env.Data, "code") + ": " + ProtocolDataHelper.GetString(env.Data, "message");
            }
            if (t == ProtocolMessageTypes.Acknowledge || t == ProtocolMessageTypes.SystemStatus)
            {
                return string.Format(CultureInfo.InvariantCulture, "ready={0}, cam={1}, calReady={2}, insp={3}",
                    ProtocolDataHelper.GetBool(env.Data, "ready"),
                    ProtocolDataHelper.GetBool(env.Data, "cameraConnected"),
                    ProtocolDataHelper.GetBool(env.Data, "calibrationReady"),
                    ProtocolDataHelper.GetBool(env.Data, "inspectionEnabled"));
            }
            return env.MessageId;
        }
    }
}
