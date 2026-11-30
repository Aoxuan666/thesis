using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 数字孪生总览 HUD 的数据控制器。
/// 负责实时更新文字、数值与环境趋势图；不会重建 UI 布局。
/// Builder 做局部模块更新后会调用 RefreshVisuals，使新生成的 Text / 图表立即显示最近一次数据。
/// </summary>
[DisallowMultipleComponent]
public class PoultryTwinHUDController : MonoBehaviour
{
    private const string DefaultRobotId = "B868892072574743";

    public struct EnvironmentSnapshot
    {
        public float temperature;
        public float humidity;
        public float co2;
        public float windSpeed;
        public float light;
        public float ammonia;
        public float pm10;
        public float tsp;
        public bool hasData;
    }

    public struct RobotSnapshot
    {
        public string robotId;
        public string taskState;
        public string inspectionState;
        public float x;
        public float y;
        public float heading;
        public bool hasHeading;
        public float speed;
        public int liftPosition;
        public int battery;
        public bool chargeStatus;
        public bool cameraNormal;
        public bool relayNormal;
        public bool hasData;
    }

    [Header("环境趋势采样设置")]
    [Tooltip("演示模式下，趋势图新增测试点的间隔（秒）")]
    public float demoSampleIntervalSeconds = 2f;

    [Tooltip("真实接口模式下，趋势图记录环境数据的最小间隔（秒）")]
    public float environmentSampleIntervalSeconds = 5f;
    [Header("顶部信息")]
    public Text dateTimeText;
    public Text taskStateText;
    public Text taskIdText;
    public Text robotIdText;
    public Text durationText;
    public Text alarmBadgeText;

    [Header("机器人状态")]
    public Text robotStatusText;
    public Text deviceStatusText;
    public Text[] deviceStatusValueTexts;
    public Text positionText;
    public Text[] robotMetricValueTexts;
    public Text liftPositionText;
    public Text batteryPercentText;
    public Text batteryValueText;
    public Text chargeStateText;
    public Image batteryFill;

    [Header("环境参数")]
    public Text environmentText;
    public Text environmentPrimaryText;
    public Text environmentSecondaryText;
    public Text[] environmentMetricValueTexts;
    public Text environmentTrendText;
    public EnvironmentTrendChart environmentTrendChart;
    public EnvironmentTrendChart expandedEnvironmentTrendChart;
    public Text environmentTrendTimeText;
    public Text[] environmentTrendLegendTexts;
    public Text expandedEnvironmentTrendTimeText;
    public Text[] expandedEnvironmentTimeLabels;
    public Text[] expandedTemperatureAxisLabels;
    public Text[] expandedHumidityAxisLabels;

    [Header("异常概览")]
    public Text deadCountText;
    public Text openMouthCountText;
    public Text soundCountText;
    public Text infraredCountText;
    public Text totalCountText;
    public Text selectedAbnormalTitleText;
    public Text selectedAbnormalCountText;
    private int selectedAbnormalType;

    [Header("测试显示")]
    [Tooltip("尚未接入机器人接口时，启动后显示一组测试数据。接入真实接口后取消勾选。")]
    public bool showDemoOnStart = true;

    [Header("环境趋势图")]
    [Tooltip("趋势图保留最近多少分钟的采样数据。超过时间窗口的数据会自动删除。")]
    public float environmentHistoryMinutes = 30f;

    private DateTime taskStartTime;
    private bool taskRunning = true;
    private string currentTaskId = "TASK_20260624_001";

    private readonly List<float> temperatureHistory = new List<float>();
    private readonly List<float> humidityHistory = new List<float>();
    private readonly List<float> co2History = new List<float>();
    private readonly List<float> ammoniaHistory = new List<float>();
    private readonly List<DateTime> environmentTimeHistory = new List<DateTime>();
    private int expandedTrendMetric;
    private float lastEnvironmentSampleTime = -999f;
    private float lastDemoSampleTime;
    private int demoSampleIndex = 23;
    private bool hasRealEnvironmentStream;

    // 保存最近一份数据。局部模块更新后，新创建的 Text/Chart 可以立刻恢复显示。
    private string cachedTaskState = "巡检中";
    private string cachedRobotId = DefaultRobotId;
    private bool hasRobotData;
    private bool cachedCameraNormal = true;
    private bool cachedRelayNormal = true;
    private bool[] cachedCameraChannels = new bool[8];
    private bool[] cachedRelayChannels = new bool[4];
    private string cachedInspectionState = "巡检中";
    private float cachedX;
    private float cachedY;
    private float cachedHeading;
    private bool cachedHasHeading = true;
    private float cachedSpeed;
    private int cachedLiftPosition;
    private int cachedBattery = 100;
    private bool cachedChargeStatus;

    private bool hasEnvironmentData;
    private float cachedTemperature = 24.7f;
    private float cachedHumidity = 59.0f;
    private float cachedCo2 = 677f;
    private float cachedWindSpeed;
    private float cachedLight = 1220f;
    private float cachedAmmonia;
    private float cachedPm10 = 40f;
    private float cachedTsp = 223f;

    private int cachedDeadCount;
    private int cachedOpenMouthCount = 0;
    private int cachedSoundCount;
    private int cachedInfraredCount;

    private void Start()
    {
        taskStartTime = DateTime.Now.AddMinutes(-32);

        if (showDemoOnStart)
        {
            SetDemoValues();
            lastDemoSampleTime = Time.unscaledTime;
        }
        else
        {
            RefreshVisuals();
        }
    }

    private void Update()
    {
        if (dateTimeText != null)
        {
            dateTimeText.text = GetDisplayDateTime().ToString("yyyy-MM-dd  HH:mm:ss");
        }

        if (durationText != null && taskRunning)
        {
            TimeSpan span = DateTime.Now - taskStartTime;
            durationText.text = "运行时长：" + span.ToString(@"hh\:mm\:ss");
        }

        // 仅用于未接入接口时的视觉测试：每隔若干秒推进一个新的环境采样点。
        if (showDemoOnStart && Time.unscaledTime - lastDemoSampleTime >= demoSampleIntervalSeconds)
        {
            lastDemoSampleTime = Time.unscaledTime;
            AppendDemoEnvironmentSample();
        }
    }

    [ContextMenu("填入测试数据")]
    public void SetDemoValues()
    {
        taskStartTime = DateTime.Now.AddMinutes(-32);
        SeedDemoEnvironmentHistory(true);

        int last = Mathf.Max(0, temperatureHistory.Count - 1);
        float demoTemperature = temperatureHistory[last];
        float demoHumidity = humidityHistory[last];

        ApplyTaskInfo("巡检中", "TASK_20260624_001", DefaultRobotId, true);
        ApplyRobotDisplay(
            cameraNormal: true,
            relayNormal: true,
            inspectionState: "巡检中",
            x: 0.45f,
            y: 3.18f,
            headingDeg: -82.66f,
            speed: 0.00f,
            liftPosition: 0,
            battery: 100,
            chargeStatus: false
        );

        // 已经生成了 24 个测试历史点，这里只更新最新环境数值，不再重复插入一个点。
        CacheEnvironment(demoTemperature, demoHumidity, 677f, 0.0f, 1220f, 0.0f, 40f, 223f);
        lastEnvironmentSampleTime = Time.unscaledTime;
        RenderEnvironment();
        SetAbnormalCounts(0, 0, 0, 0);
    }

    /// <summary>
    /// 局部 UI 重建后调用。只渲染已缓存的数据，不新增趋势采样点。
    /// </summary>
    public void RefreshVisuals()
    {
        RenderTaskInfo();
        RenderRobotDisplay();
        RenderEnvironment();
        RenderAbnormalCounts();

        if (dateTimeText != null)
        {
            dateTimeText.text = GetDisplayDateTime().ToString("yyyy-MM-dd  HH:mm:ss");
        }

        if (durationText != null && taskRunning)
        {
            TimeSpan span = DateTime.Now - taskStartTime;
            durationText.text = "运行时长：" + span.ToString(@"hh\:mm\:ss");
        }
    }

    public void ApplyTaskInfo(string taskState, string taskId, string robotId, bool isRunning)
    {
        taskId = Safe(taskId);
        bool isNewTask = string.IsNullOrEmpty(currentTaskId) || currentTaskId != taskId;
        bool resumed = !taskRunning && isRunning;

        if (isNewTask || resumed)
        {
            taskStartTime = DateTime.Now;
        }

        cachedTaskState = Safe(taskState);
        currentTaskId = taskId;
        cachedRobotId = Safe(robotId);
        taskRunning = isRunning;

        RenderTaskInfo();
    }

    /// <summary>
    /// HUD 顶部显示的日期时间。
    /// 旧实现把日期固定成 2025-12-29（为了截图好看），只取系统的时分秒，
    /// 于是画面上永远显示「2025-12-29 + 真实时间」。现在统一用系统时间。
    /// </summary>
    private static DateTime GetDisplayDateTime()
    {
        return DateTime.Now;
    }

    /// <summary>
    /// 给现有 RobotOpenApiClient 调用的实时数据入口。
    /// </summary>
    public void ApplyRobotStatus(RobotStatusMessage status, RobotRuntimeState runtimeState)
    {
        if (status == null || status.Data == null)
        {
            return;
        }

        // 一旦收到真实接口数据，停止演示曲线继续覆盖实时数据显示。
        showDemoOnStart = false;

        RobotStatusData data = status.Data;
        cachedCameraChannels = CopyChannels(data.CameraStatus, 8);
        cachedRelayChannels = CopyChannels(data.Relay, 4);
        float headingDegree = data.angel * Mathf.Rad2Deg;
        float speed = Mathf.Abs(data.Speed);

        ApplyTaskInfo(
            RuntimeStateToChinese(runtimeState),
            string.IsNullOrWhiteSpace(data.CurrentTask) ? "--" : data.CurrentTask,
            string.IsNullOrWhiteSpace(status.RobotID) ? DefaultRobotId : status.RobotID,
            runtimeState != RobotRuntimeState.NoPatrolCommand &&
            runtimeState != RobotRuntimeState.Unknown &&
            runtimeState != RobotRuntimeState.Offline
        );

        ApplyRobotDisplay(
            cameraNormal: runtimeState != RobotRuntimeState.Offline && HasChannelData(data.CameraStatus),
            relayNormal: runtimeState != RobotRuntimeState.Offline && HasChannelData(data.Relay),
            inspectionState: InspectionToChinese(data.Inspection, runtimeState),
            x: data.x,
            y: data.y,
            headingDeg: headingDegree,
            speed: speed,
            liftPosition: data.LiftPosition,
            battery: data.Battery,
            chargeStatus: data.ChargeStatus,
            hasHeading: data.HasHeading
        );

        if (data.EnvironmentSensors != null)
        {
            if (!hasRealEnvironmentStream)
            {
                hasRealEnvironmentStream = true;
                temperatureHistory.Clear();
                humidityHistory.Clear();
                co2History.Clear();
                ammoniaHistory.Clear();
                environmentTimeHistory.Clear();
                lastEnvironmentSampleTime = -999f;
            }

            RobotEnvironmentSensors env = data.EnvironmentSensors;
            ApplyEnvironment(
                env.Temperate,
                env.Humidity,
                env.CarbonDioxide,
                env.WindSpeed,
                env.Light,
                env.Ammonia,
                env.PM10,
                env.PM25
            );
        }
    }

    public void ApplyRobotDisplay(
        bool cameraNormal,
        bool relayNormal,
        string inspectionState,
        float x,
        float y,
        float headingDeg,
        float speed,
        int liftPosition,
        int battery,
        bool chargeStatus,
        bool hasHeading = true)
    {
        hasRobotData = true;
        cachedCameraNormal = cameraNormal;
        cachedRelayNormal = relayNormal;
        cachedInspectionState = Safe(inspectionState);
        cachedX = x;
        cachedY = y;
        cachedHeading = headingDeg;
        cachedHasHeading = hasHeading;
        cachedSpeed = speed;
        cachedLiftPosition = liftPosition;
        cachedBattery = Mathf.Clamp(battery, 0, 100);
        cachedChargeStatus = chargeStatus;

        RenderRobotDisplay();
    }

    public void ApplyEnvironment(float temperature, float humidity, float co2, float windSpeed, float light, float ammonia, float pm10, float tsp)
    {
        CacheEnvironment(temperature, humidity, co2, windSpeed, light, ammonia, pm10, tsp);
        AddEnvironmentSampleIfDue(temperature, humidity, false);
        RenderEnvironment();
    }

    public bool TryGetLatestEnvironment(out EnvironmentSnapshot snapshot)
    {
        snapshot = new EnvironmentSnapshot
        {
            temperature = cachedTemperature,
            humidity = cachedHumidity,
            co2 = cachedCo2,
            windSpeed = cachedWindSpeed,
            light = cachedLight,
            ammonia = cachedAmmonia,
            pm10 = cachedPm10,
            tsp = cachedTsp,
            hasData = hasEnvironmentData
        };

        return hasEnvironmentData;
    }

    public bool TryGetLatestRobot(out RobotSnapshot snapshot)
    {
        snapshot = new RobotSnapshot
        {
            robotId = cachedRobotId,
            taskState = cachedTaskState,
            inspectionState = cachedInspectionState,
            x = cachedX,
            y = cachedY,
            heading = cachedHeading,
            hasHeading = cachedHasHeading,
            speed = cachedSpeed,
            liftPosition = cachedLiftPosition,
            battery = cachedBattery,
            chargeStatus = cachedChargeStatus,
            cameraNormal = cachedCameraNormal,
            relayNormal = cachedRelayNormal,
            hasData = hasRobotData
        };

        return hasRobotData;
    }

    public void SetAbnormalCounts(int dead, int openMouth, int sound, int infrared)
    {
        cachedDeadCount = Mathf.Max(0, dead);
        cachedOpenMouthCount = Mathf.Max(0, openMouth);
        cachedSoundCount = Mathf.Max(0, sound);
        cachedInfraredCount = Mathf.Max(0, infrared);
        RenderAbnormalCounts();
    }

    public void ResetForRobotSelection()
    {
        hasRealEnvironmentStream = false;
        temperatureHistory.Clear();
        humidityHistory.Clear();
        co2History.Clear();
        ammoniaHistory.Clear();
        environmentTimeHistory.Clear();
        lastEnvironmentSampleTime = -999f;
        RenderEnvironment();
    }

    private void RenderTaskInfo()
    {
        SetText(taskStateText, "当前任务：<b>" + Safe(cachedTaskState) + "</b>");
        SetText(taskIdText, "任务ID：" + Safe(currentTaskId));
        SetText(robotIdText, "机器人：" + Safe(cachedRobotId));
    }

    private void RenderRobotDisplay()
    {
        string headingText = cachedHasHeading
            ? FormatFigureNumber(cachedHeading, "F2") + "°"
            : "--";

        string deviceStatus =
            Dot(cachedCameraNormal) + " 摄像头" + StatusTag(cachedCameraNormal ? "已上报" : "无数据", cachedCameraNormal) + "\n" +
            Dot(cachedRelayNormal) + " 继电器" + StatusTag(cachedRelayNormal ? "已上报" : "无数据", cachedRelayNormal) + "\n" +
            Dot(cachedInspectionState == "巡检中") + " 巡检" + StatusTag(Safe(cachedInspectionState), cachedInspectionState == "巡检中");

        string positionStatus =
            "坐标       <b>X " + FormatFigureNumber(cachedX, "F2") + "    Y " + FormatFigureNumber(cachedY, "F2") + "</b>\n" +
            "航向角    <b>" + headingText + "</b>\n" +
            "速度       <b>" + cachedSpeed.ToString("F2") + " m/s</b>\n" +
            "升降台    <b>" + cachedLiftPosition + "</b>";

        if (deviceStatusText != null)
        {
            deviceStatusText.text = deviceStatus;
        }

        if (deviceStatusValueTexts != null && deviceStatusValueTexts.Length >= 3)
        {
            SetChannelStatusValue(deviceStatusValueTexts[0], cachedCameraChannels, 8);
            SetChannelStatusValue(deviceStatusValueTexts[1], cachedRelayChannels, 4);
            SetStatusValue(deviceStatusValueTexts[2], Safe(cachedInspectionState), cachedInspectionState == "巡检中");
        }

        if (positionText != null)
        {
            positionText.text = positionStatus;
        }

        if (robotMetricValueTexts != null && robotMetricValueTexts.Length >= 4)
        {
            SetText(robotMetricValueTexts[0], FormatFigureNumber(cachedX, "F2"));
            SetText(robotMetricValueTexts[1], FormatFigureNumber(cachedY, "F2"));
            SetText(
                robotMetricValueTexts[2],
                cachedHasHeading ? FormatFigureNumber(cachedHeading, "F1") + "<size=11>°</size>" : "--"
            );
            SetText(robotMetricValueTexts[3], cachedSpeed.ToString("F2") + " <size=10>m/s</size>");
        }
        SetText(liftPositionText, "升降台 " + cachedLiftPosition);

        if (robotStatusText != null)
        {
            robotStatusText.text = "<b>设备状态</b>\n" + deviceStatus + "\n\n<b>位置信息</b>\n" + positionStatus;
        }

        if (batteryPercentText != null)
        {
            batteryPercentText.text = "充电：" + (cachedChargeStatus ? "充电中" : "未充电") + "\n" +
                                      "电量：" + cachedBattery + "%";
        }
        SetText(batteryValueText, cachedBattery + "%");
        SetText(chargeStateText, cachedChargeStatus ? "● 充电中" : "○ 未充电");

        if (batteryFill != null)
        {
            batteryFill.fillAmount = cachedBattery / 100f;
            batteryFill.color = cachedBattery >= 50
                ? new Color(0.12f, 0.73f, 0.42f, 1f)
                : (cachedBattery >= 20
                    ? new Color(0.95f, 0.63f, 0.10f, 1f)
                    : new Color(0.90f, 0.22f, 0.18f, 1f));
        }
    }

    private void RenderEnvironment()
    {
        bool english = PoultryTwinHUDLanguageSwitcher.IsEnglish();
        string primaryEnvironment = english
            ? "TEMP     <b>" + cachedTemperature.ToString("F1") + " C</b>\n" +
              "HUMI     <b>" + cachedHumidity.ToString("F1") + " %</b>\n" +
              "CO2      <b>" + cachedCo2.ToString("F0") + " ppm</b>\n" +
              "NH3      <b>" + cachedAmmonia.ToString("F1") + " ppm</b>"
            : "温度     <b>" + cachedTemperature.ToString("F1") + " ℃</b>\n" +
              "湿度     <b>" + cachedHumidity.ToString("F1") + " %</b>\n" +
              "CO₂      <b>" + cachedCo2.ToString("F0") + " ppm</b>\n" +
              "氨气     <b>" + cachedAmmonia.ToString("F1") + " ppm</b>";

        string secondaryEnvironment = english
            ? "WIND     <b>" + cachedWindSpeed.ToString("F1") + " m/s</b>\n" +
              "LIGHT    <b>" + cachedLight.ToString("F0") + " lx</b>\n" +
              "PM10     <b>" + cachedPm10.ToString("F0") + " ug/m3</b>\n" +
              "PM2.5    <b>" + cachedTsp.ToString("F0") + " ug/m3</b>"
            : "风速     <b>" + cachedWindSpeed.ToString("F1") + " m/s</b>\n" +
              "光照     <b>" + cachedLight.ToString("F0") + " lx</b>\n" +
              "PM10    <b>" + cachedPm10.ToString("F0") + " μg/m³</b>\n" +
              "PM2.5    <b>" + cachedTsp.ToString("F0") + " μg/m³</b>";

        SetText(environmentPrimaryText, primaryEnvironment);
        SetText(environmentSecondaryText, secondaryEnvironment);
        if (environmentMetricValueTexts != null && environmentMetricValueTexts.Length >= 8)
        {
            SetText(environmentMetricValueTexts[0], cachedTemperature.ToString("F1") + " <size=11>℃</size>");
            SetText(environmentMetricValueTexts[1], cachedHumidity.ToString("F1") + " <size=11>%</size>");
            SetText(environmentMetricValueTexts[2], cachedCo2.ToString("F0") + " <size=11>ppm</size>");
            SetText(environmentMetricValueTexts[3], cachedAmmonia.ToString("F1") + " <size=11>ppm</size>");
            SetText(environmentMetricValueTexts[4], cachedWindSpeed.ToString("F1") + " <size=11>m/s</size>");
            SetText(environmentMetricValueTexts[5], cachedLight.ToString("F0") + " <size=11>lx</size>");
            SetText(environmentMetricValueTexts[6], cachedPm10.ToString("F0") + " <size=10>μg/m³</size>");
            SetText(environmentMetricValueTexts[7], cachedTsp.ToString("F0") + " <size=10>μg/m³</size>");
        }

        if (environmentText != null)
        {
            environmentText.text = primaryEnvironment + "\n" + secondaryEnvironment;
        }

        // 当前数值已在上方参数表展示；趋势图区域只保留图形与图例，避免标题被重复数据挤乱。
        if (environmentTrendText != null)
        {
            environmentTrendText.text = string.Empty;
        }

        if (environmentTrendChart != null)
        {
            environmentTrendChart.SetData(temperatureHistory, humidityHistory);
            environmentTrendChart.SetAdditionalSeries(co2History, ammoniaHistory);
        }

        if (expandedEnvironmentTrendChart != null)
        {
            expandedEnvironmentTrendChart.SetData(temperatureHistory, humidityHistory);
            UpdateExpandedTrendSeries();
        }

        string timeline = BuildEnvironmentTimeline();
        SetText(environmentTrendTimeText, timeline);
        SetText(expandedEnvironmentTrendTimeText, timeline);
        if (environmentTrendLegendTexts != null && environmentTrendLegendTexts.Length >= 4)
        {
            SetText(environmentTrendLegendTexts[0], "● " + (english ? "TEMP " : "温度 ") + cachedTemperature.ToString("F1") + (english ? "C" : "℃"));
            SetText(environmentTrendLegendTexts[1], "● " + (english ? "HUMI " : "湿度 ") + cachedHumidity.ToString("F1") + "%");
            SetText(environmentTrendLegendTexts[2], "● " + (english ? "CO2 " : "CO₂ ") + cachedCo2.ToString("F0"));
            SetText(environmentTrendLegendTexts[3], "● " + (english ? "NH3 " : "氨气 ") + cachedAmmonia.ToString("F1"));
        }
        UpdateExpandedEnvironmentTimeLabels();
        UpdateExpandedEnvironmentValueLabels();
    }

    private void RenderAbnormalCounts()
    {
        int total = cachedDeadCount + cachedOpenMouthCount + cachedSoundCount + cachedInfraredCount;
        SetText(deadCountText, cachedDeadCount.ToString());
        SetText(openMouthCountText, cachedOpenMouthCount.ToString());
        SetText(soundCountText, cachedSoundCount.ToString());
        SetText(infraredCountText, cachedInfraredCount.ToString());
        SetText(totalCountText, total.ToString());
        SetText(alarmBadgeText, "告警（" + total + "）");
        RenderSelectedAbnormal(total);
    }

    public void SelectAbnormalType(int option)
    {
        selectedAbnormalType = Mathf.Clamp(option, 0, 4);
        RenderAbnormalCounts();
    }

    private void RenderSelectedAbnormal(int total)
    {
        string label;
        int count;
        switch (selectedAbnormalType)
        {
            case 1: label = "死鸡异常"; count = cachedDeadCount; break;
            case 2: label = "张嘴异常"; count = cachedOpenMouthCount; break;
            case 3: label = "声音异常"; count = cachedSoundCount; break;
            case 4: label = "停产异常"; count = cachedInfraredCount; break;
            default: label = "全部异常"; count = total; break;
        }
        SetText(selectedAbnormalTitleText, label);
        SetText(selectedAbnormalCountText, count.ToString());
    }

    private void CacheEnvironment(float temperature, float humidity, float co2, float windSpeed, float light, float ammonia, float pm10, float tsp)
    {
        hasEnvironmentData = true;
        cachedTemperature = temperature;
        cachedHumidity = humidity;
        cachedCo2 = co2;
        cachedWindSpeed = windSpeed;
        cachedLight = light;
        cachedAmmonia = ammonia;
        cachedPm10 = pm10;
        cachedTsp = tsp;
    }

    private void AddEnvironmentSampleIfDue(float temperature, float humidity, bool force)
    {
        bool firstSample = temperatureHistory.Count == 0 || humidityHistory.Count == 0;
        bool due = Time.unscaledTime - lastEnvironmentSampleTime >= Mathf.Max(1f, environmentSampleIntervalSeconds);
        if (!force && !firstSample && !due)
        {
            return;
        }

        AppendEnvironmentSample(temperature, humidity);
        lastEnvironmentSampleTime = Time.unscaledTime;
    }

    private void AppendEnvironmentSample(float temperature, float humidity)
    {
        AppendEnvironmentSample(temperature, humidity, DateTime.Now);
    }

    private void AppendEnvironmentSample(float temperature, float humidity, DateTime sampleTime)
    {
        temperatureHistory.Add(temperature);
        humidityHistory.Add(humidity);
        co2History.Add(cachedCo2);
        ammoniaHistory.Add(cachedAmmonia);
        environmentTimeHistory.Add(sampleTime);

        DateTime cutoff = sampleTime.AddMinutes(-Mathf.Max(1f, environmentHistoryMinutes));
        while (environmentTimeHistory.Count > 2 && environmentTimeHistory[0] < cutoff)
        {
            temperatureHistory.RemoveAt(0);
            humidityHistory.RemoveAt(0);
            co2History.RemoveAt(0);
            ammoniaHistory.RemoveAt(0);
            environmentTimeHistory.RemoveAt(0);
        }

        const int safetyLimit = 2000;
        while (environmentTimeHistory.Count > safetyLimit)
        {
            temperatureHistory.RemoveAt(0);
            humidityHistory.RemoveAt(0);
            co2History.RemoveAt(0);
            ammoniaHistory.RemoveAt(0);
            environmentTimeHistory.RemoveAt(0);
        }
    }

    private void SeedDemoEnvironmentHistory(bool reset)
    {
        if (!reset && temperatureHistory.Count > 0)
        {
            return;
        }

        temperatureHistory.Clear();
        humidityHistory.Clear();
        co2History.Clear();
        ammoniaHistory.Clear();
        environmentTimeHistory.Clear();

        float sampleSeconds = Mathf.Max(1f, environmentSampleIntervalSeconds);
        int pointCount = Mathf.CeilToInt(Mathf.Max(1f, environmentHistoryMinutes) * 60f / sampleSeconds) + 1;
        DateTime latestTime = DateTime.Now;
        for (int i = 0; i < pointCount; i++)
        {
            float phase = (i - pointCount + 1) * 0.08f;
            float temperature = 24.7f + Mathf.Sin(phase) * 0.38f + Mathf.Sin(phase * 0.47f) * 0.12f;
            float humidity = 59.0f + Mathf.Cos(phase * 0.82f) * 0.72f + Mathf.Sin(phase * 0.38f) * 0.20f;
            DateTime sampleTime = latestTime.AddSeconds((i - pointCount + 1) * sampleSeconds);
            AppendEnvironmentSample(temperature, humidity, sampleTime);
        }

        demoSampleIndex = pointCount - 1;
    }

    private void AppendDemoEnvironmentSample()
    {
        demoSampleIndex++;
        float phase = demoSampleIndex * 0.08f;
        float temperature = 24.7f + Mathf.Sin(phase) * 0.38f + Mathf.Sin(phase * 0.47f) * 0.12f;
        float humidity = 59.0f + Mathf.Cos(phase * 0.82f) * 0.72f + Mathf.Sin(phase * 0.38f) * 0.20f;

        CacheEnvironment(temperature, humidity, 677f, 0.0f, 1220f, 0.0f, 40f, 223f);
        AddEnvironmentSampleIfDue(temperature, humidity, true);
        RenderEnvironment();
    }

    private static void SetText(Text target, string value)
    {
        if (target != null) target.text = value;
    }

    private static string FormatFigureNumber(float value, string format)
    {
        string formatted = value.ToString(format);
        return formatted.StartsWith("-") ? "\u2212" + formatted.Substring(1) : formatted;
    }

    private static void SetStatusValue(Text target, string value, bool normal)
    {
        if (target == null) return;
        target.text = value;
        target.color = normal ? new Color(0.04f, 0.47f, 0.28f, 1f) : new Color(0.78f, 0.16f, 0.14f, 1f);
    }

    private static void SetChannelStatusValue(Text target, bool[] channels, int channelCount)
    {
        if (target == null) return;
        int activeCount = 0;
        System.Text.StringBuilder dots = new System.Text.StringBuilder();
        for (int i = 0; i < channelCount; i++)
        {
            bool rawValue = channels != null && i < channels.Length && channels[i];
            bool active = rawValue;
            if (active) activeCount++;
            if (i > 0) dots.Append(" ");
            dots.Append(active ? "<color=#118A57>●</color>" : "<color=#718A92>●</color>");
        }
        target.supportRichText = true;
        target.color = new Color(0.10f, 0.24f, 0.29f, 1f);
        string countColor = activeCount > 0 ? "#117A50" : "#314B55";
        target.text = "<color=" + countColor + "><b>" + activeCount + "/" + channelCount + "</b></color>  <size=10>" + dots + "</size>";
    }

    private static bool[] CopyChannels(bool[] source, int channelCount)
    {
        bool[] result = new bool[channelCount];
        if (source == null) return result;
        int length = Mathf.Min(channelCount, source.Length);
        for (int i = 0; i < length; i++) result[i] = source[i];
        return result;
    }

    private string BuildEnvironmentTimeline()
    {
        if (environmentTimeHistory.Count == 0)
        {
            return "--:--:--        --:--:--        --:--:--";
        }

        int middle = environmentTimeHistory.Count / 2;
        return environmentTimeHistory[0].ToString("HH:mm:ss") +
               "        " + environmentTimeHistory[middle].ToString("HH:mm:ss") +
               "        " + environmentTimeHistory[environmentTimeHistory.Count - 1].ToString("HH:mm:ss");
    }

    private void UpdateExpandedEnvironmentTimeLabels()
    {
        if (expandedEnvironmentTimeLabels == null || expandedEnvironmentTimeLabels.Length == 0)
        {
            return;
        }

        for (int i = 0; i < expandedEnvironmentTimeLabels.Length; i++)
        {
            Text label = expandedEnvironmentTimeLabels[i];
            if (label == null)
            {
                continue;
            }

            if (environmentTimeHistory.Count == 0)
            {
                label.text = "--:--";
                continue;
            }

            float ratio = expandedEnvironmentTimeLabels.Length == 1 ? 0f : i / (float)(expandedEnvironmentTimeLabels.Length - 1);
            int index = Mathf.RoundToInt(ratio * (environmentTimeHistory.Count - 1));
            label.text = environmentTimeHistory[index].ToString("HH:mm:ss");
        }
    }

    private void UpdateExpandedEnvironmentValueLabels()
    {
        if (expandedEnvironmentTrendChart == null || !expandedEnvironmentTrendChart.TryGetSelectedRange(out float min, out float max))
        {
            return;
        }

        SetAxisVisible(expandedTemperatureAxisLabels, true);
        SetAxisVisible(expandedHumidityAxisLabels, false);
        UpdateAxisLabels(expandedTemperatureAxisLabels, min, max, expandedTrendMetric == 2 ? "F0" : "F1");
    }

    public void SetExpandedTrendMetric(int option)
    {
        if (expandedEnvironmentTrendChart == null) return;
        expandedTrendMetric = Mathf.Clamp(option, 0, 3);
        UpdateExpandedTrendSeries();
        UpdateExpandedEnvironmentValueLabels();
    }

    private void UpdateExpandedTrendSeries()
    {
        if (expandedEnvironmentTrendChart == null) return;
        IList<float> values;
        Color color;
        switch (expandedTrendMetric)
        {
            case 1:
                values = humidityHistory;
                color = new Color(0.10f, 0.46f, 0.88f, 1f);
                break;
            case 2:
                values = co2History;
                color = new Color(0.13f, 0.62f, 0.55f, 1f);
                break;
            case 3:
                values = ammoniaHistory;
                color = new Color(0.95f, 0.58f, 0.10f, 1f);
                break;
            default:
                values = temperatureHistory;
                color = new Color(0.91f, 0.29f, 0.22f, 1f);
                break;
        }
        expandedEnvironmentTrendChart.SetSingleSeries(values, color);
        if (expandedTemperatureAxisLabels != null)
        {
            for (int i = 0; i < expandedTemperatureAxisLabels.Length; i++)
            {
                if (expandedTemperatureAxisLabels[i] != null) expandedTemperatureAxisLabels[i].color = color;
            }
        }
    }

    private static void SetAxisVisible(Text[] labels, bool visible)
    {
        if (labels == null) return;
        for (int i = 0; i < labels.Length; i++)
        {
            if (labels[i] != null) labels[i].gameObject.SetActive(visible);
        }
    }

    private static void UpdateAxisLabels(Text[] labels, float min, float max, string format)
    {
        if (labels == null)
        {
            return;
        }

        for (int i = 0; i < labels.Length; i++)
        {
            if (labels[i] == null)
            {
                continue;
            }

            float ratio = labels.Length == 1 ? 0f : i / (float)(labels.Length - 1);
            labels[i].text = Mathf.Lerp(min, max, ratio).ToString(format);
        }
    }

    private static string Safe(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "--" : value;
    }

    private static bool HasChannelData(bool[] values)
    {
        return values != null && values.Length > 0;
    }

    private static string Dot(bool normal)
    {
        return normal ? "<color=#1AAE70>●</color>" : "<color=#E84A4A>●</color>";
    }

    private static string StatusTag(string value, bool normal)
    {
        string color = normal ? "#159A67" : "#D94A45";
        return "    <color=" + color + "><b>" + Safe(value) + "</b></color>";
    }

    private static string InspectionToChinese(int inspection, RobotRuntimeState state)
    {
        if (state == RobotRuntimeState.Offline) return "离线";
        if (state == RobotRuntimeState.Charging) return "充电中";
        if (inspection > 0 || state == RobotRuntimeState.InInspectionSegment) return "巡检中";
        if (state == RobotRuntimeState.NoPatrolCommand) return "待机";
        return "任务执行中";
    }

    private static string RuntimeStateToChinese(RobotRuntimeState state)
    {
        switch (state)
        {
            case RobotRuntimeState.Offline: return "离线";
            case RobotRuntimeState.NoPatrolCommand: return "待机";
            case RobotRuntimeState.TaskIssuedLowLift: return "任务已下发";
            case RobotRuntimeState.LiftingAtInspectionStart: return "开始巡检";
            case RobotRuntimeState.InInspectionSegment: return "巡检中";
            case RobotRuntimeState.LoweringAtInspectionEnd: return "巡检结束";
            case RobotRuntimeState.Charging: return "充电中";
            default: return "连接中";
        }
    }
}
