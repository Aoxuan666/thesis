using System.Collections.Generic;
using UnityEngine;

[ExecuteAlways]
public class FixedMonitoringPoint : MonoBehaviour
{
    public enum PointState { Normal, Warning, Alarm, Offline }

    public string pointId = "P01";
    public string displayName = "前区左侧";
    public float temperature;
    public float humidity;
    public float co2;
    public float ammonia;
    public PointState state;
    public bool hasData;
    public Renderer markerRenderer;
    public Renderer cardRenderer;
    public Renderer accentRenderer;
    public TextMesh label;
    public TextMesh statusLabel;
    public TextMesh temperatureLabel;
    public TextMesh humidityLabel;
    public TextMesh co2Label;
    public TextMesh ammoniaLabel;
    public TextMesh alarmLabel;

    [Tooltip("扩展指标显示行。配置了扩展指标（光照、风速等）时才有内容。")]
    public TextMesh extraLabel;
    public Color normalColor;
    public Color warningColor;
    public Color alarmColor;
    public Color offlineColor;
    public Color cardColor = new Color(0.84f, 0.95f, 0.97f, 1f);
    public Color normalTextColor = new Color(0.02f, 0.03f, 0.04f, 1f);
    public bool temperatureAbnormal;
    public bool humidityAbnormal;
    public bool co2Abnormal;
    public bool ammoniaAbnormal;

    [Header("数据来源")]
    [Tooltip("接口返回的采集时间，原样显示在数据卡片上。")]
    public string lastSyncTime = "";
    [Tooltip("最近一次收到数据的时刻（Time.realtimeSinceStartup）。")]
    public float lastReceiveRealtime = -1f;
    [Tooltip("该点数据来自哪里：backend=后端接口，demo=本地演示。")]
    public string dataSource = "";

    [Header("扩展指标")]
    [Tooltip("除温湿度/CO₂/氨气之外的指标 key，例如 illuminance、windSpeed。")]
    public List<string> metricKeys = new List<string>();
    [Tooltip("与 metricKeys 一一对应的数值。")]
    public List<float> metricValues = new List<float>();
    [Tooltip("扩展指标格式化后的显示文本，例如「光照 320 lux · 风速 0.8 m/s」。")]
    public string extraMetricText = "";
    [Tooltip("扩展指标里超限的项，会拼到报警行后面。")]
    public List<string> extraAbnormalLabels = new List<string>();

    [Header("距离显示")]
    public bool alwaysShowFullData = true;
    public float fullDetailDistance = 4f;
    public float compactDataDistance = 9f;

    private string offlineReason = "";
    private bool forceExpanded;
    private MaterialPropertyBlock propertyBlock;
    private static Material sharedUnlitMaterial;

    private void OnEnable()
    {
        RefreshVisual();
    }

    public void ApplyData(float newTemperature, float newHumidity, float newCo2, float newAmmonia, PointState newState)
    {
        ApplyData(newTemperature, newHumidity, newCo2, newAmmonia, newState, false, false, false, false);
    }

    public void ApplyData(
        float newTemperature,
        float newHumidity,
        float newCo2,
        float newAmmonia,
        PointState newState,
        bool isTemperatureAbnormal,
        bool isHumidityAbnormal,
        bool isCo2Abnormal,
        bool isAmmoniaAbnormal)
    {
        temperature = newTemperature;
        humidity = newHumidity;
        co2 = newCo2;
        ammonia = newAmmonia;
        state = newState;
        temperatureAbnormal = isTemperatureAbnormal;
        humidityAbnormal = isHumidityAbnormal;
        co2Abnormal = isCo2Abnormal;
        ammoniaAbnormal = isAmmoniaAbnormal;
        hasData = true;
        offlineReason = "";
        lastReceiveRealtime = Time.realtimeSinceStartup;
        RefreshVisual();
    }

    /// <summary>
    /// 打上采集时间与数据来源，供界面区分「真实上传」和「本地演示」。
    /// </summary>
    public void SetSource(string source, string syncTime)
    {
        dataSource = source ?? "";
        lastSyncTime = syncTime ?? "";
    }

    /// <summary>
    /// 接口超时或不可用：保留最后一次数值，但把点位标成离线。
    /// </summary>
    public void ApplyOffline(string reason)
    {
        state = PointState.Offline;
        offlineReason = string.IsNullOrEmpty(reason) ? "接口无响应" : reason;
        RefreshVisual();
    }

    /// <summary>
    /// 写入扩展指标。
    /// 指标名→中文名、单位、上下限判断都由 FixedMonitoringPointSystem 统一处理，
    /// 这里只负责存原值 + 显示文本，避免点位组件关心业务规则。
    /// </summary>
    public void ApplyExtraMetrics(
        List<string> keys,
        List<float> values,
        string displayText,
        List<string> abnormalLabels)
    {
        metricKeys.Clear();
        metricValues.Clear();

        if (keys != null)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                metricKeys.Add(keys[i]);
                metricValues.Add(values != null && i < values.Count ? values[i] : 0f);
            }
        }

        extraMetricText = displayText == null ? "" : displayText;

        extraAbnormalLabels.Clear();
        if (abnormalLabels != null)
        {
            extraAbnormalLabels.AddRange(abnormalLabels);
        }

        RefreshVisual();
    }

    public void RefreshVisual()
    {
        Color stateColor = GetStateColor();
        SetRendererColor(markerRenderer, stateColor);
        SetRendererColor(cardRenderer, cardColor);
        SetRendererColor(accentRenderer, stateColor);
        UpdateLabelForDistance(float.MaxValue);
    }

    public void UpdateLabelForDistance(float cameraDistance)
    {
        if (label == null)
        {
            return;
        }

        if (temperatureLabel != null)
        {
            UpdateGridLabels();
            return;
        }

        if (!hasData)
        {
            label.text = pointId + "  " + displayName + "\n等待环境数据";
            return;
        }

        if (alwaysShowFullData || forceExpanded || cameraDistance <= fullDetailDistance)
        {
            label.text =
                pointId + "  " + displayName + "    " + GetStateText() + "\n" +
                "温度 " + temperature.ToString("F1") + "℃    湿度 " + humidity.ToString("F1") + "%\n" +
                "CO₂ " + co2.ToString("F0") + " ppm    氨气 " + ammonia.ToString("F1") + " ppm";
        }
        else if (cameraDistance <= compactDataDistance)
        {
            label.text =
                pointId + "  " + displayName + "  " + GetStateText() + "\n" +
                temperature.ToString("F1") + "℃  " + humidity.ToString("F1") + "%";
        }
        else
        {
            label.text = pointId + "  " + GetStateText();
        }
    }

    private void UpdateGridLabels()
    {
        label.text = pointId + "  " + displayName;

        if (statusLabel != null)
        {
            string stateText = hasData
                ? GetStateText()
                : (state == PointState.Offline ? "离线" : "等待");
            statusLabel.text = "● " + stateText;
            statusLabel.color = (hasData || state == PointState.Offline) ? GetStateColor() : offlineColor;
        }

        if (!hasData)
        {
            temperatureLabel.text = "温度 --";
            humidityLabel.text = "湿度 --";
            co2Label.text = "CO₂ --";
            ammoniaLabel.text = "氨气 --";
            if (extraLabel != null)
            {
                extraLabel.text = "";
            }
            if (alarmLabel != null)
            {
                alarmLabel.text = state == PointState.Offline
                    ? "离线 · " + offlineReason
                    : "等待环境数据";
                alarmLabel.color = offlineColor;
            }
            return;
        }

        temperatureLabel.text = "温度 " + temperature.ToString("F1") + "℃";
        humidityLabel.text = "湿度 " + humidity.ToString("F1") + "%";
        co2Label.text = "CO₂ " + co2.ToString("F0") + " ppm";
        ammoniaLabel.text = "氨气 " + ammonia.ToString("F1") + " ppm";

        temperatureLabel.color = temperatureAbnormal ? alarmColor : normalTextColor;
        humidityLabel.color = humidityAbnormal ? alarmColor : normalTextColor;
        co2Label.color = co2Abnormal ? alarmColor : normalTextColor;
        ammoniaLabel.color = ammoniaAbnormal ? alarmColor : normalTextColor;

        // 扩展指标行：没配置就留空，卡片布局不受影响。
        if (extraLabel != null)
        {
            extraLabel.text = extraMetricText;
            extraLabel.color = extraAbnormalLabels.Count > 0 ? alarmColor : normalTextColor;
        }

        if (alarmLabel != null)
        {
            if (state == PointState.Offline)
            {
                string shortTime = ShortenTime(lastSyncTime);
                alarmLabel.text = shortTime.Length == 0
                    ? "离线 · " + offlineReason
                    : "离线 · 最后 " + shortTime;
                alarmLabel.color = offlineColor;
            }
            else
            {
                bool hasAlarm = temperatureAbnormal || humidityAbnormal || co2Abnormal ||
                                ammoniaAbnormal || extraAbnormalLabels.Count > 0 ||
                                state == PointState.Warning || state == PointState.Alarm;
                // dataSource=demo 时明确标注「演示」，避免和真实上传的数据混在一起看不出区别。
                string stamp = dataSource == "demo" ? "演示" : ShortenTime(lastSyncTime);
                alarmLabel.text = hasAlarm
                    ? BuildAlarmText()
                    : (stamp.Length == 0 ? "环境参数正常" : "环境参数正常 · " + stamp);
                alarmLabel.color = hasAlarm ? alarmColor : normalTextColor;
            }
        }
    }

    /// <summary>
    /// 把 "2026-10-26 20:19:41" 这类时间压成 "20:19:41"，避免卡片文字超宽。
    /// </summary>
    private static string ShortenTime(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "";
        }

        string text = raw.Trim();
        if (text.Length <= 8)
        {
            return text;
        }

        return text.Substring(text.Length - 8);
    }

    private string BuildAlarmText()
    {
        string text = "报警：";
        bool hasPrevious = false;
        AppendAlarm(ref text, ref hasPrevious, temperatureAbnormal, "温度");
        AppendAlarm(ref text, ref hasPrevious, humidityAbnormal, "湿度");
        AppendAlarm(ref text, ref hasPrevious, co2Abnormal, "CO₂");
        AppendAlarm(ref text, ref hasPrevious, ammoniaAbnormal, "氨气");

        for (int i = 0; i < extraAbnormalLabels.Count; i++)
        {
            string label = extraAbnormalLabels[i];
            if (string.IsNullOrEmpty(label))
            {
                continue;
            }

            if (hasPrevious)
            {
                text += "、";
            }

            text += label;
            hasPrevious = true;
        }

        return hasPrevious ? text : "报警：环境异常";
    }

    private void AppendAlarm(ref string text, ref bool hasPrevious, bool active, string labelText)
    {
        if (!active)
        {
            return;
        }

        if (hasPrevious)
        {
            text += "、";
        }

        text += labelText;
        hasPrevious = true;
    }

    public void ToggleExpanded()
    {
        forceExpanded = !forceExpanded;
        Camera camera = Camera.main;
        UpdateLabelForDistance(camera == null ? 0f : Vector3.Distance(camera.transform.position, transform.position));
    }

    private void SetRendererColor(Renderer target, Color color)
    {
        if (target == null)
        {
            return;
        }

        ApplyUnlitMaterial(target);
        if (propertyBlock == null)
        {
            propertyBlock = new MaterialPropertyBlock();
        }

        target.GetPropertyBlock(propertyBlock);
        propertyBlock.SetColor("_Color", color);
        propertyBlock.SetColor("_BaseColor", color);
        target.SetPropertyBlock(propertyBlock);
    }

    private static void ApplyUnlitMaterial(Renderer target)
    {
        if (sharedUnlitMaterial == null)
        {
            Shader shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            }

            if (shader == null)
            {
                return;
            }

            sharedUnlitMaterial = new Material(shader)
            {
                name = "FixedMonitor_Unlit",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        target.sharedMaterial = sharedUnlitMaterial;
    }

    private Color GetStateColor()
    {
        switch (state)
        {
            case PointState.Warning:
                return warningColor;
            case PointState.Alarm:
                return alarmColor;
            case PointState.Offline:
                return offlineColor;
            default:
                return normalColor;
        }
    }

    private string GetStateText()
    {
        switch (state)
        {
            case PointState.Warning:
                return "告警";
            case PointState.Alarm:
                return "报警";
            case PointState.Offline:
                return "离线";
            default:
                return "正常";
        }
    }
}
