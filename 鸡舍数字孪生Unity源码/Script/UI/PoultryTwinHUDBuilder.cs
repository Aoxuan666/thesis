using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// 浅色数字孪生监控 UI 生成器（普通 Unity UI Text 版）。
/// - “生成/刷新完整UI”会删除整个 PoultryTwinDashboard 后重建。
/// - 其余“仅更新某模块”只删除该模块的内部子物体，不改变模块外框本身的
///   位置、尺寸、锚点、背景色、边框等手动调整结果。
/// </summary>
[DisallowMultipleComponent]
public class PoultryTwinHUDBuilder : MonoBehaviour
{
    [Header("字体")]
    [Tooltip("拖入支持中文的普通 Unity Font（TTF/OTF）。例如已导入项目的 msyh。")]
    public Font chineseFont;

    [Header("生成选项")]
    public string dashboardRootName = "PoultryTwinDashboard";
    public bool showDemoOnStart = true;

    [Header("可选按钮联动")]
    public WebGLCameraController cameraController;
    public Transform overviewTarget;
    public Transform robotTarget;

    private readonly Color cardColor = new Color(0.93f, 0.98f, 0.99f, 0.90f);
    private readonly Color cardBorder = new Color(0.32f, 0.76f, 0.81f, 0.75f);
    private readonly Color titleColor = new Color(0.06f, 0.19f, 0.26f, 1f);
    private readonly Color bodyColor = new Color(0.14f, 0.27f, 0.32f, 1f);
    private readonly Color accentColor = new Color(0.04f, 0.60f, 0.68f, 1f);
    private readonly Color greenColor = new Color(0.10f, 0.67f, 0.36f, 1f);
    private readonly Color redColor = new Color(0.90f, 0.23f, 0.20f, 1f);
    private readonly Color orangeColor = new Color(0.95f, 0.58f, 0.10f, 1f);
    private readonly Color purpleColor = new Color(0.55f, 0.34f, 0.86f, 1f);
    private readonly Color blueColor = new Color(0.12f, 0.46f, 0.86f, 1f);

    #region 完整生成

    [ContextMenu("生成/刷新完整UI（会覆盖全部布局）")]
    public void BuildDashboard()
    {
        EnsureCanvas();

        Transform old = transform.Find(dashboardRootName);
        if (old != null)
        {
            DestroyObject(old.gameObject);
        }

        GameObject root = CreateUI(dashboardRootName, transform, typeof(RectTransform));
        root.AddComponent<CrispUIEnhancer>();
        RectTransform rootRt = root.GetComponent<RectTransform>();
        Stretch(rootRt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        PoultryTwinHUDController hud = root.AddComponent<PoultryTwinHUDController>();
        PoultryTwinHUDActions actions = root.AddComponent<PoultryTwinHUDActions>();
        PoultryTwinHUDLanguageSwitcher languageSwitcher = root.AddComponent<PoultryTwinHUDLanguageSwitcher>();
        SyncRuntimeReferences(hud, actions);

        BuildHeader(root.transform, hud, actions);
        BuildTaskBar(root.transform, hud);
        BuildLeftPanel(root.transform, hud);
        BuildRightPanel(root.transform, hud);
        BuildViewControls(root.transform, actions);
        BuildBottomPanel(root.transform, hud, actions);

        actions.CachePanels();
        hud.RefreshVisuals();
        languageSwitcher.Initialize();
        languageSwitcher.ApplyLanguage(PoultryTwinHUDLanguageSwitcher.CurrentLanguage);

        Debug.Log("已生成完整 PoultryTwinDashboard。之后若只改一个区域，请使用组件菜单中的“仅更新某模块”。");
    }

    [ContextMenu("删除生成的UI")]
    public void RemoveDashboard()
    {
        Transform old = transform.Find(dashboardRootName);
        if (old != null)
        {
            DestroyObject(old.gameObject);
        }
    }

    #endregion

    #region 模块局部更新菜单

    [ContextMenu("仅更新顶部标题模块 HeaderBar")]
    public void RefreshHeaderBar()
    {
        if (!TryGetModule("HeaderBar", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildHeaderContent(panel, hud, actions);
        FinishModuleRefresh(hud, actions);
    }

    [ContextMenu("仅更新任务信息模块 TaskStatusBar")]
    public void RefreshTaskStatusBar()
    {
        if (!TryGetModule("TaskStatusBar", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildTaskBarContent(panel, hud);
        FinishModuleRefresh(hud, actions);
    }

    [ContextMenu("仅更新左侧机器人模块 LeftPanel")]
    public void RefreshLeftPanel()
    {
        if (!TryGetModule("LeftPanel", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildLeftPanelContent(panel, hud);
        FinishModuleRefresh(hud, actions);
    }

    [ContextMenu("仅更新右侧环境模块 RightPanel")]
    public void RefreshRightPanel()
    {
        if (!TryGetModule("RightPanel", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildRightPanelContent(panel, hud);
        FinishModuleRefresh(hud, actions);
    }

    [ContextMenu("仅更新视角控制模块 ViewControlBar")]
    public void RefreshViewControlBar()
    {
        if (!TryGetModule("ViewControlBar", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildViewControlsContent(panel, actions);
        FinishModuleRefresh(hud, actions);
    }

    [ContextMenu("仅更新底部异常与巡检模块 BottomPanel")]
    public void RefreshBottomPanel()
    {
        if (!TryGetModule("BottomPanel", out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)) return;
        ClearChildren(panel);
        BuildBottomPanelContent(panel, hud, actions);
        FinishModuleRefresh(hud, actions);
    }

    #endregion

    #region 模块外壳 + 模块内容

    private void BuildHeader(Transform parent, PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        RectTransform header = Panel(
            "HeaderBar", parent, cardColor,
            new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -14f), new Vector2(0f, 58f));
        AddBorder(header, cardBorder, 1.2f);
        BuildHeaderContent(header, hud, actions);
    }

    private void BuildHeaderContent(RectTransform header, PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        hud.dateTimeText = Text("DateTimeText", header, "", 17, bodyColor, TextAnchor.MiddleLeft);
        Pin(hud.dateTimeText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(26f, 0f), new Vector2(260f, 32f));

        Text title = Text("SystemTitleText", header, "笼养肉鸡舍数字孪生监控平台", 30, titleColor, TextAnchor.MiddleCenter, FontStyle.Bold);
        Pin(title.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(560f, 42f));

        Button alarm = Button("AlarmButton", header, "告警（0）", redColor, new Vector2(1f, 0.5f), new Vector2(-310f, 0f), new Vector2(112f, 34f), null);
        hud.alarmBadgeText = alarm.GetComponentInChildren<Text>();
        AddButtonHook(alarm, actions, PoultryTwinHUDActionType.ShowAlarmList);

        Button language = Button("LanguageToggleButton", header, "EN", accentColor, new Vector2(1f, 0.5f), new Vector2(-430f, 0f), new Vector2(72f, 34f), null);
        PoultryTwinHUDLanguageSwitcher languageSwitcher = header.GetComponentInParent<PoultryTwinHUDLanguageSwitcher>();
        if (languageSwitcher != null)
        {
            languageSwitcher.toggleButton = language;
            languageSwitcher.toggleButtonText = language.GetComponentInChildren<Text>();
            language.onClick.AddListener(languageSwitcher.ToggleLanguage);
        }

        Button abnormalList = Button("AbnormalListButton", header, "异常列表", accentColor, new Vector2(1f, 0.5f), new Vector2(-184f, 0f), new Vector2(112f, 34f), null);
        AddButtonHook(abnormalList, actions, PoultryTwinHUDActionType.ToggleAbnormalList);

        Button fullscreen = Button("FullscreenButton", header, "全屏", accentColor, new Vector2(1f, 0.5f), new Vector2(-58f, 0f), new Vector2(92f, 34f), null);
        AddButtonHook(fullscreen, actions, PoultryTwinHUDActionType.ToggleFullscreen);
    }

    private void BuildTaskBar(Transform parent, PoultryTwinHUDController hud)
    {
        RectTransform taskBar = Panel(
            "TaskStatusBar", parent, new Color(0.91f, 0.98f, 0.99f, 0.93f),
            new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -86f), new Vector2(780f, 42f));
        AddBorder(taskBar, cardBorder, 1.0f);
        BuildTaskBarContent(taskBar, hud);
    }

    private void BuildTaskBarContent(RectTransform taskBar, PoultryTwinHUDController hud)
    {
        hud.taskStateText = Text("TaskStateText", taskBar, "当前任务：巡检中", 16, accentColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(hud.taskStateText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 0f), new Vector2(170f, 30f));

        hud.taskIdText = Text("TaskIdText", taskBar, "任务ID：TASK_20260624_001", 15, bodyColor, TextAnchor.MiddleLeft);
        Pin(hud.taskIdText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(205f, 0f), new Vector2(245f, 30f));

        hud.robotIdText = Text("RobotIdText", taskBar, "机器人：B868892072574743", 15, bodyColor, TextAnchor.MiddleLeft);
        Pin(hud.robotIdText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(465f, 0f), new Vector2(125f, 30f));

        hud.durationText = Text("DurationText", taskBar, "运行时长：00:00:00", 15, bodyColor, TextAnchor.MiddleLeft);
        Pin(hud.durationText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(600f, 0f), new Vector2(160f, 30f));
    }

    private void BuildLeftPanel(Transform parent, PoultryTwinHUDController hud)
    {
        RectTransform panel = Panel(
            "LeftPanel", parent, cardColor,
            new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
            new Vector2(20f, -18f), new Vector2(270f, 548f));
        AddBorder(panel, cardBorder, 1.2f);
        BuildLeftPanelContent(panel, hud);
    }

    private void BuildLeftPanelContent(RectTransform panel, PoultryTwinHUDController hud)
    {
        Text title = Text("PanelTitle", panel, "机器人状态", 22, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -25f), new Vector2(220f, 30f));
        AccentLine(panel, new Vector2(18f, -52f), new Vector2(234f, 2f));

        Color sectionColor = new Color(1f, 1f, 1f, 0.48f);
        RectTransform deviceCard = Panel("DeviceStatusCard", panel, sectionColor, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -68f), new Vector2(-32f, 128f));
        AddBorder(deviceCard, new Color(cardBorder.r, cardBorder.g, cardBorder.b, 0.45f), 0.7f);
        Text deviceTitle = Text("DeviceTitle", deviceCard, "设备状态", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(deviceTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(12f, -13f), new Vector2(-24f, 22f));
        hud.deviceStatusValueTexts = new Text[3];
        hud.deviceStatusValueTexts[0] = DeviceStatusRow(deviceCard, "摄像头", 66f);
        hud.deviceStatusValueTexts[1] = DeviceStatusRow(deviceCard, "继电器", 38f);
        hud.deviceStatusValueTexts[2] = DeviceStatusRow(deviceCard, "巡检任务", 10f);
        hud.deviceStatusText = null;

        RectTransform positionCard = Panel("PositionCard", panel, sectionColor, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -206f), new Vector2(-32f, 132f));
        AddBorder(positionCard, new Color(cardBorder.r, cardBorder.g, cardBorder.b, 0.45f), 0.7f);
        Text positionTitle = Text("PositionTitle", positionCard, "位置信息", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(positionTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(12f, -13f), new Vector2(-24f, 22f));
        hud.liftPositionText = null;
        hud.robotMetricValueTexts = new Text[4];
        hud.robotMetricValueTexts[0] = EnvironmentMetric(positionCard, "X 坐标", new Vector2(8f, 48f), new Color(0.92f, 0.97f, 1f, 0.90f));
        hud.robotMetricValueTexts[1] = EnvironmentMetric(positionCard, "Y 坐标", new Vector2(126f, 48f), new Color(0.92f, 0.97f, 1f, 0.90f));
        hud.robotMetricValueTexts[2] = EnvironmentMetric(positionCard, "航向角", new Vector2(8f, 6f), new Color(0.95f, 0.95f, 1f, 0.90f));
        hud.robotMetricValueTexts[3] = EnvironmentMetric(positionCard, "速度", new Vector2(126f, 6f), new Color(0.93f, 0.98f, 0.96f, 0.90f));
        hud.positionText = null;
        hud.robotStatusText = null;

        RectTransform powerCard = Panel("PowerCard", panel, sectionColor, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 112f), new Vector2(-32f, 86f));
        AddBorder(powerCard, new Color(cardBorder.r, cardBorder.g, cardBorder.b, 0.45f), 0.7f);
        Text powerTitle = Text("PowerTitle", powerCard, "电源状态", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(powerTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -12f), new Vector2(100f, 22f));

        RectTransform batteryBack = Panel("BatteryBack", powerCard, new Color(0.76f, 0.83f, 0.84f, 1f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(12f, 14f), new Vector2(148f, 14f));
        Image fill = CreateImage("BatteryFill", batteryBack, greenColor);
        Stretch(fill.rectTransform, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(2f, 2f), new Vector2(-2f, -2f));
        fill.type = Image.Type.Filled;
        fill.fillMethod = Image.FillMethod.Horizontal;
        fill.fillAmount = 1f;
        hud.batteryFill = fill;

        hud.batteryValueText = Text("BatteryValue", powerCard, "100%", 21, titleColor, TextAnchor.MiddleRight, FontStyle.Bold);
        Pin(hud.batteryValueText.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-12f, 20f), new Vector2(70f, 30f));
        hud.chargeStateText = Text("ChargeState", powerCard, "○ 未充电", 10, new Color(0.08f, 0.20f, 0.24f, 1f), TextAnchor.MiddleRight, FontStyle.Bold);
        Pin(hud.chargeStateText.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -13f), new Vector2(76f, 20f));
        hud.batteryPercentText = null;

        RectTransform preview = Panel("CameraPreviewPlaceholder", panel, new Color(0.08f, 0.16f, 0.20f, 0.92f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 16f), new Vector2(-32f, 80f));
        AddBorder(preview, cardBorder, 0.8f);
        Text previewText = Text("PreviewText", preview, "●  ROBOT VISION\n<color=#D5E8EC>视频信号待接入</color>", 13, new Color(0.32f, 0.92f, 0.86f, 1f), TextAnchor.MiddleCenter, FontStyle.Bold);
        Stretch(previewText.rectTransform, Vector2.zero, Vector2.one, new Vector2(8f, 6f), new Vector2(-8f, -6f));
    }

    private void BuildRightPanel(Transform parent, PoultryTwinHUDController hud)
    {
        RectTransform panel = Panel(
            "RightPanel", parent, cardColor,
            new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(-20f, -18f), new Vector2(278f, 548f));
        AddBorder(panel, cardBorder, 1.2f);
        BuildRightPanelContent(panel, hud);
    }

    private void BuildRightPanelContent(RectTransform panel, PoultryTwinHUDController hud)
    {
        Text title = Text("PanelTitle", panel, "环境参数", 22, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -25f), new Vector2(200f, 30f));
        AccentLine(panel, new Vector2(18f, -52f), new Vector2(240f, 2f));

        Color sectionColor = new Color(1f, 1f, 1f, 0.48f);
        RectTransform airCard = Panel("AirEnvironmentCard", panel, sectionColor, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -68f), new Vector2(-32f, 142f));
        AddBorder(airCard, new Color(cardBorder.r, cardBorder.g, cardBorder.b, 0.45f), 0.7f);
        Text airTitle = Text("AirTitle", airCard, "空气环境", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(airTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(12f, -13f), new Vector2(-24f, 22f));
        Text liveBadge = Text("LiveBadge", airCard, "● LIVE", 11, greenColor, TextAnchor.MiddleRight, FontStyle.Bold);
        Pin(liveBadge.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -13f), new Vector2(58f, 22f));
        hud.environmentMetricValueTexts = new Text[8];
        hud.environmentMetricValueTexts[0] = EnvironmentMetric(airCard, "温度", new Vector2(8f, 52f), new Color(1f, 0.95f, 0.93f, 0.88f));
        hud.environmentMetricValueTexts[1] = EnvironmentMetric(airCard, "湿度", new Vector2(126f, 52f), new Color(0.92f, 0.97f, 1f, 0.88f));
        hud.environmentMetricValueTexts[2] = EnvironmentMetric(airCard, "CO₂", new Vector2(8f, 8f), new Color(0.94f, 0.98f, 0.97f, 0.88f));
        hud.environmentMetricValueTexts[3] = EnvironmentMetric(airCard, "氨气", new Vector2(126f, 8f), new Color(1f, 0.97f, 0.91f, 0.88f));
        hud.environmentPrimaryText = null;

        RectTransform auxiliaryCard = Panel("AuxiliaryEnvironmentCard", panel, sectionColor, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -220f), new Vector2(-32f, 142f));
        AddBorder(auxiliaryCard, new Color(cardBorder.r, cardBorder.g, cardBorder.b, 0.45f), 0.7f);
        Text auxiliaryTitle = Text("AuxiliaryTitle", auxiliaryCard, "颗粒物与照明", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(auxiliaryTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(12f, -13f), new Vector2(-24f, 22f));
        hud.environmentMetricValueTexts[4] = EnvironmentMetric(auxiliaryCard, "风速", new Vector2(8f, 52f), new Color(0.92f, 0.98f, 1f, 0.88f));
        hud.environmentMetricValueTexts[5] = EnvironmentMetric(auxiliaryCard, "光照", new Vector2(126f, 52f), new Color(1f, 0.98f, 0.90f, 0.88f));
        hud.environmentMetricValueTexts[6] = EnvironmentMetric(auxiliaryCard, "PM10", new Vector2(8f, 8f), new Color(0.96f, 0.95f, 1f, 0.88f));
        hud.environmentMetricValueTexts[7] = EnvironmentMetric(auxiliaryCard, "PM2.5", new Vector2(126f, 8f), new Color(0.94f, 0.97f, 0.98f, 0.88f));
        hud.environmentSecondaryText = null;
        hud.environmentText = null;

        RectTransform trend = Panel("EnvironmentTrendCard", panel, new Color(0.84f, 0.94f, 0.95f, 0.92f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(-32f, 166f));
        AddBorder(trend, cardBorder, 0.8f);
        Image trendImage = trend.GetComponent<Image>();
        trendImage.raycastTarget = true;
        Button trendButton = trend.gameObject.AddComponent<Button>();
        trendButton.targetGraphic = trendImage;
        AddButtonHook(trendButton, panel.GetComponentInParent<PoultryTwinHUDActions>(), PoultryTwinHUDActionType.ToggleEnvironmentTrend);

        Text trendTitle = Text("TrendTitle", trend, "环境变化趋势", 15, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(trendTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -14f), new Vector2(150f, 22f));
        Text sampleHint = Text("SampleHint", trend, "最近30分钟", 11, new Color(bodyColor.r, bodyColor.g, bodyColor.b, 0.72f), TextAnchor.MiddleRight);
        Pin(sampleHint.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -14f), new Vector2(96f, 22f));
        Text expandHint = Text("ExpandHint", trend, "点击放大", 10, accentColor, TextAnchor.MiddleRight, FontStyle.Bold);
        Pin(expandHint.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 4f), new Vector2(70f, 18f));

        // 上方参数表已经显示当前数值；趋势卡只显示图例和曲线，不再额外堆叠一行文字。
        hud.environmentTrendText = null;

        GameObject chartObject = CreateUI("EnvironmentTrendChart", trend, typeof(RectTransform), typeof(CanvasRenderer), typeof(EnvironmentTrendChart));
        Stretch(chartObject.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(12f, 24f), new Vector2(-12f, -82f));
        hud.environmentTrendChart = chartObject.GetComponent<EnvironmentTrendChart>();

        Text legendTemp = Text("LegendTemperature", trend, "● 温度 ℃", 11, new Color(0.91f, 0.29f, 0.22f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(legendTemp.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -40f), new Vector2(108f, 18f));

        Text legendHumidity = Text("LegendHumidity", trend, "● 湿度 %", 11, new Color(0.10f, 0.46f, 0.88f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(legendHumidity.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(126f, -40f), new Vector2(108f, 18f));

        Text legendCo2 = Text("LegendCO2", trend, "● CO₂", 11, new Color(0.13f, 0.62f, 0.55f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(legendCo2.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -61f), new Vector2(108f, 18f));

        Text legendAmmonia = Text("LegendAmmonia", trend, "● 氨气", 11, new Color(0.95f, 0.58f, 0.10f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(legendAmmonia.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(126f, -61f), new Vector2(108f, 18f));
        hud.environmentTrendLegendTexts = new[] { legendTemp, legendHumidity, legendCo2, legendAmmonia };

        hud.environmentTrendTimeText = Text("TrendTimeAxis", trend, "", 9, new Color(bodyColor.r, bodyColor.g, bodyColor.b, 0.72f), TextAnchor.MiddleCenter);
        Pin(hud.environmentTrendTimeText.rectTransform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 11f), new Vector2(-22f, 16f));
    }

    private void BuildViewControls(Transform parent, PoultryTwinHUDActions actions)
    {
        RectTransform bar = Panel(
            "ViewControlBar", parent, new Color(0.94f, 0.99f, 1f, 0.86f),
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 165f), new Vector2(560f, 46f));
        AddBorder(bar, cardBorder, 1.0f);
        BuildViewControlsContent(bar, actions);
    }

    private void BuildViewControlsContent(RectTransform bar, PoultryTwinHUDActions actions)
    {
        Button reset = Button("ResetViewButton", bar, "复位视角", accentColor, new Vector2(0f, 0.5f), new Vector2(60f, 0f), new Vector2(98f, 32f), null);
        AddButtonHook(reset, actions, PoultryTwinHUDActionType.ResetView);

        Button follow = Button("FollowRobotButton", bar, "跟随机器人", accentColor, new Vector2(0f, 0.5f), new Vector2(174f, 0f), new Vector2(110f, 32f), null);
        AddButtonHook(follow, actions, PoultryTwinHUDActionType.FollowRobot);

        Button overview = Button("OverviewButton", bar, "全景模式", accentColor, new Vector2(0f, 0.5f), new Vector2(300f, 0f), new Vector2(100f, 32f), null);
        AddButtonHook(overview, actions, PoultryTwinHUDActionType.Overview);

        Button hide = Button("HideHUDButton", bar, "隐藏UI", accentColor, new Vector2(0f, 0.5f), new Vector2(422f, 0f), new Vector2(90f, 32f), null);
        AddButtonHook(hide, actions, PoultryTwinHUDActionType.ToggleUI);
    }

    private void BuildBottomPanel(Transform parent, PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        RectTransform bottom = Panel(
            "BottomPanel", parent, new Color(0.94f, 0.99f, 1f, 0.94f),
            new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 14f), new Vector2(-40f, 138f));
        AddBorder(bottom, cardBorder, 1.2f);
        BuildBottomPanelContent(bottom, hud, actions);
    }

    private void BuildBottomPanelContent(RectTransform bottom, PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        Text abnormalTitle = Text("AbnormalTitle", bottom, "场景异常筛选（本次任务）", 18, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(abnormalTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -14f), new Vector2(320f, 24f));

        hud.deadCountText = StatCard(bottom, "DeadStat", "死鸡异常", new Color(0.94f, 0.25f, 0.22f, 1f), new Vector2(18f, 20f));
        hud.openMouthCountText = StatCard(bottom, "OpenMouthStat", "张嘴异常", new Color(0.96f, 0.52f, 0.12f, 1f), new Vector2(138f, 20f));
        hud.soundCountText = StatCard(bottom, "SoundStat", "声音异常", new Color(0.48f, 0.30f, 0.86f, 1f), new Vector2(258f, 20f));
        hud.infraredCountText = StatCard(bottom, "InfraredStat", "停产异常", new Color(0.13f, 0.43f, 0.84f, 1f), new Vector2(378f, 20f));
        hud.totalCountText = StatCard(bottom, "TotalStat", "异常总数", accentColor, new Vector2(498f, 20f));

        Dropdown abnormalDropdown = CreateAbnormalDropdown(bottom);
        Pin(abnormalDropdown.GetComponent<RectTransform>(), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(628f, 30f), new Vector2(170f, 40f));
        abnormalDropdown.onValueChanged.AddListener(hud.SelectAbnormalType);

        hud.selectedAbnormalTitleText = null;
        hud.selectedAbnormalCountText = null;
        Text sceneFilterHint = Text("SceneFilterHint", bottom, "筛选后联动高亮三维场景标记", 11, bodyColor, TextAnchor.MiddleLeft);
        Pin(sceneFilterHint.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(816f, 69f), new Vector2(250f, 18f));
        Button locateFiltered = Button("LocateFilteredAbnormalButton", bottom, "◎ 定位异常", accentColor, new Vector2(0f, 0f), new Vector2(884f, 24f), new Vector2(145f, 38f), actions.LocateFirstAbnormal);
        Button viewAbnormalList = Button("ViewAbnormalListButton", bottom, "查看异常列表", new Color(0.28f, 0.43f, 0.49f, 1f), new Vector2(0f, 0f), new Vector2(1042f, 24f), new Vector2(155f, 38f), actions.ToggleAbnormalList);

        RectTransform control = Panel("PatrolControlCard", bottom, new Color(0.88f, 0.97f, 0.98f, 0.95f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(590f, 104f));
        AddBorder(control, cardBorder, 0.9f);
        Text controlTitle = Text("ControlTitle", control, "巡检控制", 17, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(controlTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -16f), new Vector2(120f, 24f));
        Text controlState = Text("ControlState", control, "● 当前：自动巡检", 13, greenColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(controlState.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(18f, 18f), new Vector2(92f, 28f));

        Button startInspection = Button("StartInspectionApiButton", control, "\u5f00\u59cb\u5de1\u68c0", greenColor, new Vector2(1f, 0.5f), new Vector2(-383f, -12f), new Vector2(90f, 38f), null);
        AddButtonHook(startInspection, actions, PoultryTwinHUDActionType.StartInspectionApi);

        Button stopInspection = Button("StopInspectionApiButton", control, "\u7ed3\u675f\u5de1\u68c0", redColor, new Vector2(1f, 0.5f), new Vector2(-283f, -12f), new Vector2(90f, 38f), null);
        AddButtonHook(stopInspection, actions, PoultryTwinHUDActionType.StopInspectionApi);
        Button exportExcel = Button("ExportAbnormalExcelButton", control, "\u4e0b\u8f7d Excel", new Color(0.18f, 0.48f, 0.68f, 1f), new Vector2(1f, 0.5f), new Vector2(-183f, -12f), new Vector2(90f, 38f), null);
        AddButtonHook(exportExcel, actions, PoultryTwinHUDActionType.ExportAbnormalExcel);
        Button openControl = Button("OpenRobotControlButton", control, "打开控制台  ›", accentColor, new Vector2(1f, 0.5f), new Vector2(-18f, -12f), new Vector2(155f, 40f), null);
        AddButtonHook(openControl, actions, PoultryTwinHUDActionType.ToggleRobotControl);
    }

    #endregion

    #region 局部更新工具

    private void EnsureCanvas()
    {
        if (chineseFont == null)
        {
            Debug.LogWarning("PoultryTwinHUD：尚未指定中文 Font。请在 Builder 的 Chinese Font 字段拖入 msyh 等中文 TTF/OTF 字体。");
        }

        Canvas canvas = GetComponent<Canvas>();
        if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 20;
        canvas.pixelPerfect = true;

        CanvasScaler scaler = GetComponent<CanvasScaler>();
        if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        if (GetComponent<GraphicRaycaster>() == null)
        {
            gameObject.AddComponent<GraphicRaycaster>();
        }
    }

    private bool TryGetModule(string moduleName, out RectTransform panel, out PoultryTwinHUDController hud, out PoultryTwinHUDActions actions)
    {
        panel = null;
        hud = null;
        actions = null;

        Transform dashboard = transform.Find(dashboardRootName);
        if (dashboard == null)
        {
            Debug.LogWarning("找不到 " + dashboardRootName + "。请先执行一次“生成/刷新完整UI”。");
            return false;
        }

        Transform module = dashboard.Find(moduleName);
        if (module == null)
        {
            Debug.LogWarning("找不到模块 " + moduleName + "。请先执行一次“生成/刷新完整UI”。");
            return false;
        }

        panel = module.GetComponent<RectTransform>();
        hud = dashboard.GetComponent<PoultryTwinHUDController>();
        actions = dashboard.GetComponent<PoultryTwinHUDActions>();

        if (panel == null || hud == null || actions == null)
        {
            Debug.LogWarning("模块更新失败：缺少 RectTransform、PoultryTwinHUDController 或 PoultryTwinHUDActions。");
            return false;
        }

        SyncRuntimeReferences(hud, actions);
        return true;
    }

    private void FinishModuleRefresh(PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        actions.CachePanels();
        hud.RefreshVisuals();
        PoultryTwinHUDLanguageSwitcher languageSwitcher = hud != null ? hud.GetComponent<PoultryTwinHUDLanguageSwitcher>() : null;
        if (languageSwitcher != null)
        {
            languageSwitcher.Initialize();
            languageSwitcher.ApplyLanguage(PoultryTwinHUDLanguageSwitcher.CurrentLanguage);
        }
        Debug.Log("已完成局部 UI 更新。仅模块内部内容已替换，模块外框自身的位置、尺寸和样式未修改。");
    }

    private void SyncRuntimeReferences(PoultryTwinHUDController hud, PoultryTwinHUDActions actions)
    {
        if (hud != null)
        {
            hud.showDemoOnStart = showDemoOnStart;
        }

        if (actions != null)
        {
            actions.cameraController = cameraController;
            actions.overviewTarget = overviewTarget;
            actions.robotTarget = robotTarget;
        }
    }

    private void ClearChildren(Transform target)
    {
        for (int i = target.childCount - 1; i >= 0; i--)
        {
            DestroyObject(target.GetChild(i).gameObject);
        }
    }

    private static void DestroyObject(GameObject target)
    {
        if (target == null) return;

        if (Application.isPlaying)
        {
            UnityEngine.Object.Destroy(target);
        }
        else
        {
            UnityEngine.Object.DestroyImmediate(target);
        }
    }

    #endregion

    #region 通用 UI 创建工具

    private Text StatCard(RectTransform parent, string name, string label, Color color, Vector2 position)
    {
        bool isTotal = name == "TotalStat";
        Color background = isTotal ? color : new Color(color.r, color.g, color.b, 0.10f);
        Color foreground = isTotal ? Color.white : color;
        RectTransform card = Panel(name, parent, background, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), position, new Vector2(110f, 58f));
        AddBorder(card, new Color(color.r, color.g, color.b, isTotal ? 0.95f : 0.55f), 0.8f);

        Text labelText = Text("Label", card, label, 12, foreground, TextAnchor.MiddleLeft, FontStyle.Bold);
        Pin(labelText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -13f), new Vector2(-18f, 18f));

        Text count = Text("Count", card, "0", 23, foreground, TextAnchor.MiddleRight, FontStyle.Bold);
        Pin(count.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 7f), new Vector2(58f, 28f));
        return count;
    }

    private Dropdown CreateAbnormalDropdown(Transform parent)
    {
        GameObject root = CreateUI("AbnormalTypeDropdown", parent, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Dropdown));
        Image background = root.GetComponent<Image>();
        background.color = new Color(1f, 1f, 1f, 0.92f);
        Dropdown dropdown = root.GetComponent<Dropdown>();
        Text caption = Text("Label", root.transform, "全部异常", 13, titleColor, TextAnchor.MiddleLeft, FontStyle.Bold);
        Stretch(caption.rectTransform, Vector2.zero, Vector2.one, new Vector2(12f, 2f), new Vector2(-30f, -2f));
        Text arrow = Text("Arrow", root.transform, "▼", 10, accentColor, TextAnchor.MiddleCenter, FontStyle.Bold);
        Pin(arrow.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(22f, 22f));

        GameObject template = CreateUI("Template", root.transform, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(ScrollRect));
        RectTransform templateRt = template.GetComponent<RectTransform>();
        Pin(templateRt, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, -2f), new Vector2(0f, 150f));
        template.GetComponent<Image>().color = Color.white;
        GameObject viewport = CreateUI("Viewport", template.transform, typeof(RectTransform), typeof(RectMask2D));
        Stretch(viewport.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        GameObject content = CreateUI("Content", viewport.transform, typeof(RectTransform));
        RectTransform contentRt = content.GetComponent<RectTransform>();
        Pin(contentRt, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 150f));
        GameObject item = CreateUI("Item", content.transform, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Toggle));
        Pin(item.GetComponent<RectTransform>(), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 30f));
        Image itemBackground = item.GetComponent<Image>();
        itemBackground.color = new Color(0.96f, 0.99f, 1f, 1f);
        item.GetComponent<Toggle>().targetGraphic = itemBackground;
        Text itemLabel = Text("Item Label", item.transform, "全部异常", 12, bodyColor, TextAnchor.MiddleLeft);
        Stretch(itemLabel.rectTransform, Vector2.zero, Vector2.one, new Vector2(12f, 1f), new Vector2(-8f, -1f));
        ScrollRect scroll = template.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewport.GetComponent<RectTransform>();
        dropdown.template = templateRt;
        dropdown.captionText = caption;
        dropdown.itemText = itemLabel;
        dropdown.options.Clear();
        dropdown.options.Add(new Dropdown.OptionData("全部异常"));
        dropdown.options.Add(new Dropdown.OptionData("死鸡异常"));
        dropdown.options.Add(new Dropdown.OptionData("张嘴异常"));
        dropdown.options.Add(new Dropdown.OptionData("声音异常"));
        dropdown.options.Add(new Dropdown.OptionData("停产异常"));
        template.SetActive(false);
        return dropdown;
    }

    private Text EnvironmentMetric(RectTransform parent, string label, Vector2 position, Color background)
    {
        RectTransform card = Panel(label + "Metric", parent, background, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), position, new Vector2(110f, 38f));
        Text labelText = Text("Label", card, label, 10, new Color(0.08f, 0.20f, 0.24f, 1f), TextAnchor.UpperLeft, FontStyle.Bold);
        Pin(labelText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(8f, -5f), new Vector2(42f, 16f));
        Text valueText = Text("Value", card, "--", 15, titleColor, TextAnchor.LowerRight, FontStyle.Bold);
        Stretch(valueText.rectTransform, Vector2.zero, Vector2.one, new Vector2(34f, 3f), new Vector2(-7f, -3f));
        return valueText;
    }

    private Text DeviceStatusRow(RectTransform parent, string label, float y)
    {
        RectTransform row = Panel(label + "StatusRow", parent, new Color(1f, 1f, 1f, 0.44f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, y), new Vector2(-16f, 24f));
        Text labelText = Text("Label", row, label, 12, new Color(0.08f, 0.20f, 0.24f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
        Stretch(labelText.rectTransform, Vector2.zero, Vector2.one, new Vector2(9f, 1f), new Vector2(-158f, -1f));
        Text valueText = Text("Value", row, "--", 12, greenColor, TextAnchor.MiddleCenter, FontStyle.Bold);
        Pin(valueText.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-7f, 0f), new Vector2(150f, 20f));
        return valueText;
    }

    private void AddButtonHook(Button button, PoultryTwinHUDActions actions, PoultryTwinHUDActionType type)
    {
        PoultryTwinHUDButtonHook hook = button.gameObject.AddComponent<PoultryTwinHUDButtonHook>();
        hook.actions = actions;
        hook.actionType = type;
    }

    private Button Button(string name, RectTransform parent, string label, Color color, Vector2 anchor, Vector2 position, Vector2 size, UnityAction action)
    {
        GameObject go = CreateUI(name, parent, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
        Image image = go.GetComponent<Image>();
        image.color = color;

        Button button = go.GetComponent<Button>();
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1f, 1f, 1f, 0.86f);
        colors.pressedColor = new Color(0.85f, 0.95f, 0.97f, 1f);
        colors.selectedColor = colors.highlightedColor;
        button.colors = colors;

        if (action != null) button.onClick.AddListener(action);

        RectTransform rt = go.GetComponent<RectTransform>();
        Pin(rt, anchor, anchor, anchor, position, size);

        Text text = Text("Text", rt, label, 14, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        Stretch(text.rectTransform, Vector2.zero, Vector2.one, new Vector2(5f, 2f), new Vector2(-5f, -2f));
        return button;
    }

    private RectTransform Panel(string name, Transform parent, Color color, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        Image image = CreateImage(name, parent, color);
        RectTransform rt = image.rectTransform;
        Pin(rt, anchorMin, anchorMax, pivot, position, size);
        return rt;
    }

    private Image CreateImage(string name, Transform parent, Color color)
    {
        GameObject go = CreateUI(name, parent, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        Image image = go.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private Text Text(string name, Transform parent, string value, float fontSize, Color color, TextAnchor alignment, FontStyle style = FontStyle.Normal)
    {
        GameObject go = CreateUI(name, parent, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        Text text = go.GetComponent<Text>();
        text.font = chineseFont != null ? chineseFont : Resources.GetBuiltinResource<Font>("Arial.ttf");
        text.text = value;
        text.fontSize = Mathf.RoundToInt(fontSize);
        text.fontStyle = style;
        text.color = color;
        text.alignment = alignment;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.raycastTarget = false;
        return text;
    }

    private void AddBorder(RectTransform panel, Color color, float width)
    {
        Outline outline = panel.gameObject.AddComponent<Outline>();
        outline.effectColor = color;
        outline.effectDistance = new Vector2(width, -width);
    }

    private void AccentLine(RectTransform parent, Vector2 position, Vector2 size)
    {
        Image line = CreateImage("AccentLine", parent, accentColor);
        Pin(line.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), position, size);
    }

    private static GameObject CreateUI(string name, Transform parent, params System.Type[] components)
    {
        GameObject go = new GameObject(name, components);
        go.transform.SetParent(parent, false);
        return go;
    }

    private static void Pin(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.pivot = pivot;
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
    }

    private static void Stretch(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
    {
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = offsetMin;
        rt.offsetMax = offsetMax;
    }

    #endregion
}
