using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 固定监测点系统（通用版）
///
/// 三件事被拆开，后期扩展不用改代码：
///   1. 点位：由 pointDefinitions 列表驱动，4 个、6 个、8 个都行；空列表时回退到内置四点。
///      → 加点的三种方式：Inspector 加一条 / Resources/MonitoringPointConfig.json 的 points / 运行时 RegisterPoint。
///   2. 指标：温湿度/CO₂/氨气是标准位；光照、风速、静压这些走扩展指标，靠 metricSettings 配显示名和上下限。
///   3. 数据入口：所有数据源最终只调 PushSample(MonitorPointSample)。HTTP 轮询、WebSocket、本地脚本都一样。
/// </summary>
[ExecuteAlways]
public class FixedMonitoringPointSystem : MonoBehaviour
{
    [Header("点位定义")]
    [Tooltip("留空则使用内置四个点位（P01~P04）。要改点位数量/名称/位置，只改这里，或改 Resources/MonitoringPointConfig.json 里的 points。")]
    public List<MonitorPointDefinition> pointDefinitions = new List<MonitorPointDefinition>();

    [Header("布局")]
    [Tooltip("用哪个对象的范围来摆放点位。留空则自动找场景里的鸡舍（CageHouseGenerator，或名字含 ChickenHouse / 鸡舍 的根对象）。")]
    public Transform houseBoundsSource;

    [Tooltip("左右点位的间距。仅在拿不到鸡舍范围时作为兜底。")]
    public float leftRightSpacing = 6f;
    [Tooltip("前后点位的间距。仅在拿不到鸡舍范围时作为兜底。")]
    public float frontBackSpacing = 8f;
    [Tooltip("点位离鸡舍地面的高度（米）。配置文件的 pointHeight 会覆盖这里。")]
    public float pointHeight = 3.6f;
    [Tooltip("高度封顶比例（相对屋高）。0.8 = 最多到屋高的 80%，1 = 不封顶，按 pointHeight 原值摆。")]
    [Range(0.1f, 1f)]
    public float heightCeilingRatio = 0.8f;
    [Tooltip("每行几个点。默认 2（左右两列），行数按点位总数自动算。")]
    [Range(1, 6)]
    public int layoutColumns = 2;
    [Tooltip("按鸡舍实际范围自动摆放。关掉后用下面的左右/前后间距硬摆。")]
    public bool autoFitToHouseBounds = true;
    [Tooltip("左右两侧各离墙多少米。填 <=0 则退回按比例内缩。")]
    public float sideEdgeMargin = 2.5f;
    [Tooltip("前后两端各离墙多少米。填 <=0 则退回按比例内缩。")]
    public float frontBackEdgeMargin = 6f;
    [Tooltip("比例内缩兜底：左右方向往内收多少（仅在 Edge Margin <=0 时生效）。")]
    [Range(0.02f, 0.48f)]
    public float sideInsetRatio = 0.16f;
    [Tooltip("比例内缩兜底：前后方向往内收多少（仅在 Edge Margin <=0 时生效）。")]
    [Range(0.02f, 0.48f)]
    public float frontBackInsetRatio = 0.22f;
    public float markerScale = 0.22f;
    public float cardHeightOffset = 0.75f;
    public float cardVisualScale = 1f;
    [Tooltip("已有点位和当前布局相差多少米就重摆。改动布局后不用手动删点。")]
    public float layoutDriftTolerance = 0.8f;
    [Tooltip("自动找鸡舍时，允许鸡舍中心离本物体最远多少米。场景里鸡舍离得远是正常的，这里只用来挡住被拖到几千米外的旧副本。")]
    public float maxHouseSearchRadius = 5000f;

    [Header("显示")]
    public bool showLabels = true;
    public Color normalColor = new Color(0.10f, 0.72f, 0.42f, 1f);
    public Color warningColor = new Color(1f, 0.62f, 0.10f, 1f);
    public Color alarmColor = new Color(0.92f, 0.22f, 0.18f, 1f);
    public Color offlineColor = new Color(0.42f, 0.50f, 0.54f, 1f);
    public Color cardColor = new Color(0.84f, 0.95f, 0.97f, 1f);
    public Color cardTextColor = new Color(0.02f, 0.03f, 0.04f, 1f);

    [Header("标准指标适宜范围")]
    public Vector2 temperatureRange = new Vector2(18f, 28f);
    public Vector2 humidityRange = new Vector2(45f, 70f);
    public float co2Maximum = 1500f;
    public float ammoniaMaximum = 15f;

    [Header("扩展指标")]
    [Tooltip("扩展指标的显示名、单位、上下限。没在这里配的扩展指标，按 key 原样显示、不判超限。")]
    public List<MonitorMetricSetting> metricSettings = new List<MonitorMetricSetting>();

    [Tooltip("数据卡片上最多显示几项扩展指标，超出的仍然会存进点位组件，只是不显示。")]
    [Range(0, 4)]
    public int maxExtraMetricsOnCard = 2;

    [Header("运行时")]
    [Tooltip("还没有数据时，自动填一组演示数据（卡片上会标注「演示」）。")]
    public bool autoFillDemoDataOnStart = true;
    [Tooltip("运行时若场景点位与定义不一致（例如旧场景里还留着 P05、P06），自动重建。")]
    public bool autoRebuildPointSetOnStart = true;
    [Tooltip("运行时自动挂载环境数据接口组件。")]
    public bool autoCreateApiClient = true;
    [Tooltip("接口下发未定义点位时，自动在场景里补一个点。关掉则忽略并告警。")]
    public bool autoCreateUnknownPoints = true;
    [Tooltip("超过这个秒数没收到某点的新数据，自动标记离线。<=0 表示不自动判定。")]
    public float offlineAfterSeconds = 30f;
    [Tooltip("场景启动后多久还没有任何数据，才把点位标成离线，避免刚打开就一片灰。")]
    public float startupGraceSeconds = 15f;

    // ── 兼容旧场景已保存的字段，不再参与计算 ───────────────────────────
    [HideInInspector] public float middleLayerHeightOffset = 0.8f;
    [HideInInspector] public bool raiseRearRow = false;
    [HideInInspector] public float rearLayerHeightOffset = 1.6f;

    private const string SettingsResourcePath = "MonitoringPointConfig";

    private static readonly MonitorPointDefinition[] DefaultDefinitions =
    {
        new MonitorPointDefinition("P01", "前区左侧"),
        new MonitorPointDefinition("P02", "前区右侧"),
        new MonitorPointDefinition("P03", "后区左侧"),
        new MonitorPointDefinition("P04", "后区右侧")
    };

    private readonly Dictionary<string, FixedMonitoringPoint> points =
        new Dictionary<string, FixedMonitoringPoint>();

    private readonly Dictionary<string, float> lastReceiveTime =
        new Dictionary<string, float>();

    private static readonly HashSet<FixedMonitoringPoint> pendingDestroy =
        new HashSet<FixedMonitoringPoint>();

    private readonly HashSet<string> warnedUnknownPoints = new HashSet<string>();
    private float systemStartTime;
    private float nextWatchdogTime;

    // 鸡舍来源与范围只解析一次：场景里几千个渲染器，反复扫会拖慢启动。
    private Transform cachedHouseSource;
    private bool houseSourceSearched;
    private Transform cachedBoundsSource;
    private Bounds cachedHouseBounds;
    private bool hasCachedHouseBounds;

    /// <summary>已经写过日志的缺失字段，避免刷屏。</summary>
    private readonly HashSet<string> reportedMissingFields = new HashSet<string>();

    #region 生命周期

    private void Awake()
    {
        systemStartTime = Time.realtimeSinceStartup;
        LoadConfigFromResources();
        CachePoints();
    }

    private void OnEnable()
    {
        CachePoints();

        if (Application.isPlaying)
        {
            if (autoRebuildPointSetOnStart)
            {
                // 鸡舍生成器是在自己的 Start 里才把笼具建出来的，
                // 这里要等一帧再量鸡舍范围，否则量到的是还没生成的空场景。
                StartCoroutine(RebuildPointSetAfterHouseReady());
            }

            if (autoCreateApiClient)
            {
                EnsureApiClient();
            }
        }

        if (autoFillDemoDataOnStart && ShouldFillDemoData())
        {
            FillDemoData();
        }
    }

    private System.Collections.IEnumerator RebuildPointSetAfterHouseReady()
    {
        yield return null;
        EnsurePointSet();
    }

    private void Start()
    {
        if (autoFillDemoDataOnStart && ShouldFillDemoData())
        {
            FillDemoData();
        }
    }

    private void Update()
    {
        if (!Application.isPlaying || offlineAfterSeconds <= 0f)
        {
            return;
        }

        if (Time.realtimeSinceStartup < nextWatchdogTime)
        {
            return;
        }

        nextWatchdogTime = Time.realtimeSinceStartup + 1f;
        MarkStalePoints();
    }

    #endregion

    #region 配置

    /// <summary>
    /// 读取 Resources/MonitoringPointConfig.json 里与「点位 / 指标 / 布局」相关的部分。
    /// 数据源（sources）由 FixedMonitoringPointApiClient 自己读，两边读同一个文件但只管各自的部分。
    /// </summary>
    public void LoadConfigFromResources()
    {
        TextAsset asset = Resources.Load<TextAsset>(SettingsResourcePath);
        if (asset == null || string.IsNullOrWhiteSpace(asset.text))
        {
            return;
        }

        MonitoringPointSettings settings;
        try
        {
            settings = JsonUtility.FromJson<MonitoringPointSettings>(asset.text);
        }
        catch (Exception exception)
        {
            Debug.LogError("[监测点系统] 配置解析失败：" + exception.Message, this);
            return;
        }

        if (settings == null)
        {
            return;
        }

        ApplySettings(settings);
    }

    public void ApplySettings(MonitoringPointSettings settings)
    {
        if (settings == null)
        {
            return;
        }

        if (settings.points != null && settings.points.Count > 0)
        {
            pointDefinitions = settings.points;
        }

        if (settings.metricSettings != null && settings.metricSettings.Count > 0)
        {
            metricSettings = settings.metricSettings;
        }

        if (settings.layoutColumns > 0) layoutColumns = settings.layoutColumns;

        // 布局尺寸也用配置覆盖：老场景里存的可能是旧六点布局的 20/50，
        // 那样四个点会散到 ±10 / ±25，相机根本框不进来。
        if (settings.leftRightSpacing > 0f) leftRightSpacing = settings.leftRightSpacing;
        if (settings.frontBackSpacing > 0f) frontBackSpacing = settings.frontBackSpacing;
        if (settings.pointHeight > 0f) pointHeight = settings.pointHeight;
        if (settings.heightCeilingRatio > 0f) heightCeilingRatio = settings.heightCeilingRatio;

        // 内缩/边距和卡片大小同样以配置为准，否则场景里烘焙的旧值会盖掉配置。
        if (settings.sideEdgeMargin > 0f) sideEdgeMargin = settings.sideEdgeMargin;
        if (settings.frontBackEdgeMargin > 0f) frontBackEdgeMargin = settings.frontBackEdgeMargin;
        if (settings.sideInsetRatio > 0f) sideInsetRatio = settings.sideInsetRatio;
        if (settings.frontBackInsetRatio > 0f) frontBackInsetRatio = settings.frontBackInsetRatio;
        if (settings.cardVisualScale > 0f) cardVisualScale = settings.cardVisualScale;
        if (settings.layoutDriftTolerance > 0f) layoutDriftTolerance = settings.layoutDriftTolerance;

        if (settings.offlineAfterSeconds > 0f) offlineAfterSeconds = settings.offlineAfterSeconds;
        if (settings.startupGraceSeconds > 0f) startupGraceSeconds = settings.startupGraceSeconds;

        if (settings.temperatureRange != null && settings.temperatureRange.Count >= 2)
        {
            temperatureRange = new Vector2(settings.temperatureRange[0], settings.temperatureRange[1]);
        }

        if (settings.humidityRange != null && settings.humidityRange.Count >= 2)
        {
            humidityRange = new Vector2(settings.humidityRange[0], settings.humidityRange[1]);
        }

        if (settings.co2Maximum > 0f) co2Maximum = settings.co2Maximum;
        if (settings.ammoniaMaximum > 0f) ammoniaMaximum = settings.ammoniaMaximum;

        autoFillDemoDataOnStart = settings.autoFillDemoDataOnStart;
        autoCreateUnknownPoints = settings.autoCreateUnknownPoints;
    }

    #endregion

    #region 点位定义

    /// <summary>
    /// 当前生效的点位定义。列表为空时回退到内置四点，保证老场景照常工作。
    /// </summary>
    public List<MonitorPointDefinition> ResolveDefinitions()
    {
        List<MonitorPointDefinition> result = new List<MonitorPointDefinition>();

        if (pointDefinitions != null)
        {
            for (int i = 0; i < pointDefinitions.Count; i++)
            {
                MonitorPointDefinition definition = pointDefinitions[i];
                if (definition == null || definition.disabled || string.IsNullOrWhiteSpace(definition.pointId))
                {
                    continue;
                }

                result.Add(definition);
            }
        }

        if (result.Count == 0)
        {
            for (int i = 0; i < DefaultDefinitions.Length; i++)
            {
                result.Add(DefaultDefinitions[i]);
            }
        }

        return result;
    }

    public string[] GetDefinedPointIds()
    {
        List<MonitorPointDefinition> definitions = ResolveDefinitions();
        string[] ids = new string[definitions.Count];
        for (int i = 0; i < definitions.Count; i++)
        {
            ids[i] = definitions[i].pointId;
        }

        return ids;
    }

    /// <summary>
    /// 运行时加一个点位。不需要重建整个点集，适合「后端突然多上报了一个点」。
    /// </summary>
    public FixedMonitoringPoint RegisterPoint(string pointId, string displayName, bool createInScene)
    {
        string id = NormalizePointId(pointId);
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (points.Count == 0)
        {
            CachePoints();
        }

        if (pointDefinitions == null)
        {
            pointDefinitions = new List<MonitorPointDefinition>();
        }

        FixedMonitoringPoint existing;
        if (points.TryGetValue(id, out existing) && existing != null)
        {
            return existing;
        }

        bool existsInDefinitions = false;
        if (pointDefinitions != null)
        {
            for (int i = 0; i < pointDefinitions.Count; i++)
            {
                if (pointDefinitions[i] != null && pointDefinitions[i].pointId == id)
                {
                    existsInDefinitions = true;
                    break;
                }
            }
        }

        if (!existsInDefinitions)
        {
            pointDefinitions.Add(new MonitorPointDefinition(
                id, string.IsNullOrEmpty(displayName) ? id : displayName));
        }

        if (!createInScene)
        {
            return null;
        }

        List<MonitorPointDefinition> definitions = ResolveDefinitions();
        Vector3[] positions = ComputePositions(definitions.Count);
        Vector3 position = positions.Length == 0
            ? Vector3.zero
            : positions[Mathf.Clamp(definitions.Count - 1, 0, positions.Length - 1)];

        FixedMonitoringPoint created = CreatePoint(
            id,
            string.IsNullOrEmpty(displayName) ? id : displayName,
            position);

        CachePoints();
        return created;
    }

    public FixedMonitoringPoint GetPoint(string pointId)
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        FixedMonitoringPoint point;
        if (points.TryGetValue(NormalizePointId(pointId), out point))
        {
            return point;
        }

        return null;
    }

    private string NormalizePointId(string raw)
    {
        string text = raw == null ? "" : raw.Trim();
        if (text.Length == 0)
        {
            return "";
        }

        string digits = text;
        if (digits.Length > 1 && (digits[0] == 'P' || digits[0] == 'p'))
        {
            digits = digits.Substring(1);
        }

        int number;
        if (int.TryParse(digits, out number) && number > 0 && number < 100)
        {
            return "P" + number.ToString("00");
        }

        return text;
    }

    #endregion

    #region 数据入口（通用）

    /// <summary>
    /// 所有数据源的统一入口：HTTP 轮询、WebSocket、本地脚本、演示数据，最后都走这里。
    /// 返回 false 表示这个点位被忽略（未定义且关闭了自动补点）。
    /// </summary>
    public bool PushSample(MonitorPointSample sample)
    {
        if (sample == null)
        {
            return false;
        }

        if (points.Count == 0)
        {
            CachePoints();
        }

        string id = NormalizePointId(sample.pointId);
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        FixedMonitoringPoint point;
        if (!points.TryGetValue(id, out point) || point == null)
        {
            if (!autoCreateUnknownPoints)
            {
                if (warnedUnknownPoints.Add(id))
                {
                    Debug.LogWarning("[监测点系统] 收到未定义点位 " + id + "，已忽略（autoCreateUnknownPoints=false）。", this);
                }

                return false;
            }

            point = RegisterPoint(id, sample.pointName, true);
            if (point == null)
            {
                return false;
            }

            if (warnedUnknownPoints.Add(id))
            {
                Debug.Log("[监测点系统] 收到未定义点位 " + id + "，已在场景里自动补一个点。", this);
            }
        }

        // 缺的指标沿用上一次的值，避免一次不完整的上报把其它字段清零。
        float temperature = ResolveValue(id, sample.temperature, "temperature", point.temperature);
        float humidity = ResolveValue(id, sample.humidity, "humidity", point.humidity);
        float co2 = ResolveValue(id, sample.co2, "co2", point.co2);
        float ammonia = ResolveValue(id, sample.ammonia, "ammonia", point.ammonia);

        bool badTemperature = temperature < temperatureRange.x || temperature > temperatureRange.y;
        bool badHumidity = humidity < humidityRange.x || humidity > humidityRange.y;
        bool badCo2 = co2 > co2Maximum;
        bool badAmmonia = ammonia > ammoniaMaximum;

        // 扩展指标：先算好显示文本和超限项，再交给点位渲染。
        List<string> abnormalLabels = new List<string>();
        string extraText = BuildExtraMetricText(sample, abnormalLabels);

        point.ApplyExtraMetrics(sample.extraKeys, sample.extraValues, extraText, abnormalLabels);
        point.SetSource(sample.dataSource, sample.syncTime);

        bool hasWarning = badTemperature || badHumidity || badCo2 || badAmmonia || abnormalLabels.Count > 0;

        point.ApplyData(
            temperature, humidity, co2, ammonia,
            hasWarning ? FixedMonitoringPoint.PointState.Warning : FixedMonitoringPoint.PointState.Normal,
            badTemperature, badHumidity, badCo2, badAmmonia);

        lastReceiveTime[id] = Time.realtimeSinceStartup;
        return true;
    }

    /// <summary>
    /// 兼容旧调用：只给四个标准指标，不带扩展指标。
    /// </summary>
    public void ApplyPointData(
        string pointId,
        float temperature,
        float humidity,
        float co2,
        float ammonia,
        FixedMonitoringPoint.PointState state)
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        FixedMonitoringPoint point;
        if (!points.TryGetValue(NormalizePointId(pointId), out point) || point == null)
        {
            Debug.LogWarning("未找到固定监测点：" + pointId);
            return;
        }

        point.ApplyData(temperature, humidity, co2, ammonia, state);
        lastReceiveTime[NormalizePointId(pointId)] = Time.realtimeSinceStartup;
    }

    public void ApplyPointDataWithStandards(
        string pointId,
        float temperature,
        float humidity,
        float co2,
        float ammonia)
    {
        ApplyPointDataWithStandards(pointId, temperature, humidity, co2, ammonia, "", "");
    }

    public void ApplyPointDataWithStandards(
        string pointId,
        float temperature,
        float humidity,
        float co2,
        float ammonia,
        string syncTime,
        string source)
    {
        MonitorPointSample sample = new MonitorPointSample
        {
            pointId = pointId,
            syncTime = syncTime,
            dataSource = source,
            temperature = temperature,
            humidity = humidity,
            co2 = co2,
            ammonia = ammonia
        };

        PushSample(sample);
    }

    private float ResolveValue(string pointId, float value, string fieldName, float fallback)
    {
        if (!float.IsNaN(value))
        {
            return value;
        }

        string key = pointId + "/" + fieldName;
        if (reportedMissingFields.Add(key))
        {
            Debug.LogWarning(
                "[监测点系统] " + pointId + " 缺少 " + fieldName + "，本次沿用上一次的值。" +
                "如果是字段名不一致，请检查 MonitorPointConfig.json 的 fieldMap 或代码里的字段别名表。",
                this
            );
        }

        return fallback;
    }

    /// <summary>
    /// 把扩展指标拼成一行文本，同时收集超限项。
    /// 指标名→中文名、单位、上下限全部来自 metricSettings，加新指标只改配置。
    /// </summary>
    private string BuildExtraMetricText(MonitorPointSample sample, List<string> abnormalLabels)
    {
        if (sample == null || sample.extraKeys == null || sample.extraKeys.Count == 0)
        {
            return "";
        }

        int shown = 0;
        string text = "";

        for (int i = 0; i < sample.extraKeys.Count; i++)
        {
            string key = sample.extraKeys[i];
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            float value = i < sample.extraValues.Count ? sample.extraValues[i] : 0f;
            MonitorMetricSetting setting = FindMetricSetting(key);
            string label = setting != null ? setting.ResolveLabel() : key;
            string unit = setting != null ? setting.unit : "";

            bool abnormal = setting != null && setting.useRange && (value < setting.min || value > setting.max);
            if (abnormal)
            {
                abnormalLabels.Add(label);
            }

            if (shown >= Mathf.Max(0, maxExtraMetricsOnCard))
            {
                continue;
            }

            if (shown > 0)
            {
                text += "  ";
            }

            text += label + " " + FormatMetricValue(value);
            if (!string.IsNullOrEmpty(unit))
            {
                text += " " + unit;
            }

            shown++;
        }

        return text;
    }

    private static string FormatMetricValue(float value)
    {
        return Mathf.Abs(value) >= 100f
            ? value.ToString("F0")
            : value.ToString("F1");
    }

    private MonitorMetricSetting FindMetricSetting(string key)
    {
        if (metricSettings == null || string.IsNullOrEmpty(key))
        {
            return null;
        }

        for (int i = 0; i < metricSettings.Count; i++)
        {
            MonitorMetricSetting setting = metricSettings[i];
            if (setting == null)
            {
                continue;
            }

            if (string.Equals(setting.key, key, StringComparison.OrdinalIgnoreCase))
            {
                return setting;
            }

            // 别名匹配：后端把 illuminance 叫成 lux 时，不用改代码也能认出来。
            if (setting.aliases != null)
            {
                for (int j = 0; j < setting.aliases.Count; j++)
                {
                    if (string.Equals(setting.aliases[j], key, StringComparison.OrdinalIgnoreCase))
                    {
                        return setting;
                    }
                }
            }
        }

        return null;
    }

    #endregion

    #region 离线判定

    /// <summary>
    /// 超时判定。只把「收到过数据但断了」和「启动宽限期后仍无数据」的点标离线，
    /// 不清空数值，避免曲线和数字突然归零。
    /// </summary>
    public void MarkStalePoints()
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        float now = Time.realtimeSinceStartup;
        bool graceOver = now - systemStartTime > Mathf.Max(0f, startupGraceSeconds);

        foreach (KeyValuePair<string, FixedMonitoringPoint> pair in points)
        {
            FixedMonitoringPoint point = pair.Value;
            if (point == null)
            {
                continue;
            }

            float last;
            if (lastReceiveTime.TryGetValue(pair.Key, out last))
            {
                if (now - last > offlineAfterSeconds)
                {
                    point.ApplyOffline("数据超时");
                }

                continue;
            }

            if (graceOver)
            {
                point.ApplyOffline("无数据");
            }
        }
    }

    public void MarkPointOffline(string pointId, string reason)
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        FixedMonitoringPoint point;
        if (points.TryGetValue(NormalizePointId(pointId), out point) && point != null)
        {
            point.ApplyOffline(reason);
        }
    }

    public void MarkAllPointsOffline(string reason)
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        foreach (FixedMonitoringPoint point in points.Values)
        {
            if (point != null)
            {
                point.ApplyOffline(reason);
            }
        }
    }

    /// <summary>当前已注册的点位编号。</summary>
    public string[] GetRegisteredPointIds()
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        string[] ids = new string[points.Count];
        points.Keys.CopyTo(ids, 0);
        return ids;
    }

    #endregion

    #region 演示数据

    [ContextMenu("填充演示环境数据")]
    public void FillDemoData()
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        List<MonitorPointDefinition> definitions = ResolveDefinitions();

        for (int i = 0; i < definitions.Count; i++)
        {
            MonitorPointSample sample = new MonitorPointSample
            {
                pointId = definitions[i].pointId,
                pointName = definitions[i].displayName,
                dataSource = "demo",
                // 按序号递推，点位数量变了也不用改这里。
                temperature = 24.3f + i * 0.9f,
                humidity = 58.0f + i * 2.6f,
                co2 = 640f + i * 90f,
                ammonia = 0.9f + i * 0.6f
            };

            // 顺带造一个扩展指标，演示「后端多给一个字段，卡片自动多一行」的效果。
            sample.SetExtraMetric("illuminance", 260f + i * 12f);

            PushSample(sample);
        }
    }

    private bool ShouldFillDemoData()
    {
        if (points.Count == 0)
        {
            CachePoints();
        }

        if (points.Count == 0)
        {
            return false;
        }

        // 已经切到真实接口时不再塞演示数据，避免真假数据混在一张图上。
        FixedMonitoringPointApiClient apiClient = GetComponent<FixedMonitoringPointApiClient>();
        if (apiClient != null && apiClient.UsesBackend)
        {
            return false;
        }

        foreach (FixedMonitoringPoint point in points.Values)
        {
            if (point != null && point.hasData)
            {
                return false;
            }
        }

        return true;
    }

    #endregion

    #region 点位生成

    [ContextMenu("生成/刷新监测点")]
    public void GeneratePoints()
    {
        ClearGeneratedPoints();

        cardColor = new Color(0.84f, 0.95f, 0.97f, 1f);
        cardTextColor = new Color(0.02f, 0.03f, 0.04f, 1f);

        List<MonitorPointDefinition> definitions = ResolveDefinitions();
        Vector3[] positions = ComputePositions(definitions.Count);

        for (int i = 0; i < definitions.Count; i++)
        {
            MonitorPointDefinition definition = definitions[i];
            Vector3 position = definition.useManualPosition
                ? definition.manualPosition
                : positions[i];

            CreatePoint(definition.pointId, definition.displayName, position);
        }

        CachePoints();
        LogLayoutDiagnostics(definitions, positions);

        if (autoFillDemoDataOnStart)
        {
            FillDemoData();
        }
    }

    /// <summary>
    /// 打印鸡舍范围和四个点位坐标。位置不对时，先看这条日志就知道是范围取错了还是轴转错了。
    /// </summary>
    private void LogLayoutDiagnostics(List<MonitorPointDefinition> definitions, Vector3[] positions)
    {
        Bounds bounds;
        if (TryGetLocalHouseBounds(out bounds))
        {
            Debug.Log(
                "[监测点系统] 鸡舍范围（宿主局部坐标）min=" + bounds.min.ToString("F1") +
                " max=" + bounds.max.ToString("F1") +
                "，尺寸 " + bounds.size.ToString("F1"), this);
        }
        else
        {
            Debug.LogWarning(
                "[监测点系统] 没找到鸡舍模型，布局退回到左右/前后间距硬摆。" +
                "想摆准，可以在 Inspector 的 House Bounds Source 里指定鸡舍根对象。", this);
        }

        for (int i = 0; i < definitions.Count && i < positions.Length; i++)
        {
            Vector3 p = definitions[i].useManualPosition ? definitions[i].manualPosition : positions[i];
            Debug.Log(
                "[监测点系统] " + definitions[i].pointId + " " + definitions[i].displayName +
                " → " + p.ToString("F2") + (definitions[i].useManualPosition ? "（手填）" : "（自动）"),
                this);
        }
    }

    /// <summary>
    /// 保证场景里的点位和定义一致：多删、少补、位置偏了重摆。只在运行时调用。
    /// </summary>
    public void EnsurePointSet()
    {
        NormalizeHostTransform();
        CachePoints();

        List<MonitorPointDefinition> definitions = ResolveDefinitions();
        bool needRebuild = points.Count != definitions.Count;

        if (!needRebuild)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                if (!points.ContainsKey(definitions[i].pointId))
                {
                    needRebuild = true;
                    break;
                }
            }
        }

        // 数量对但位置不对，也要重摆。上一版把点位摆到了鸡舍外面，
        // 如果只看数量，用户重新构建后还是老位置，改了等于没改。
        if (!needRebuild)
        {
            needRebuild = HasLayoutDrift(definitions);
        }

        if (!needRebuild)
        {
            return;
        }

        Debug.Log(
            "[监测点系统] 场景现有 " + points.Count + " 个点，与定义 " + definitions.Count + " 个不一致或位置偏离，自动重建。",
            this
        );

        CleanupOrphanPoints();

        bool previousDemoFlag = autoFillDemoDataOnStart;
        autoFillDemoDataOnStart = false;
        GeneratePoints();
        autoFillDemoDataOnStart = previousDemoFlag;

        // 重建出来的点是空的，这里补一次数据，否则卡片会停在「等待」。
        if (autoFillDemoDataOnStart && ShouldFillDemoData())
        {
            FillDemoData();
        }
    }

    /// <summary>现有点位和「按当前配置应该在哪」差得远不远。差超过 layoutDriftTolerance 米就算漂移。</summary>
    private bool HasLayoutDrift(List<MonitorPointDefinition> definitions)
    {
        if (definitions == null || definitions.Count == 0)
        {
            return false;
        }

        Vector3[] layout = ComputePositions(definitions.Count);
        float tolerance = Mathf.Max(0.1f, layoutDriftTolerance);

        for (int i = 0; i < definitions.Count; i++)
        {
            FixedMonitoringPoint point;
            if (!points.TryGetValue(definitions[i].pointId, out point) || point == null)
            {
                return true;
            }

            Vector3 expected = definitions[i].useManualPosition
                ? definitions[i].manualPosition
                : (i < layout.Length ? layout[i] : Vector3.zero);

            if ((point.transform.localPosition - expected).sqrMagnitude > tolerance * tolerance)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 把宿主对象的变换归零。
    ///
    /// 点位是用 SetParent(transform, false) + localPosition 生成的，所以最终位置
    /// = 宿主变换 × 局部坐标。历史场景里宿主被拖到了 (10.11, 7.09, 15.48) 并绕 Y 转了 179.56°，
    /// 结果四个点会整体飘到离地 8.5 米的半空、还偏到一侧，看着像是「没有卡片」。
    ///
    /// 宿主只承载本系统，旧的烘焙点位会在重建时被清掉，所以归零是安全的。
    /// </summary>
    private void NormalizeHostTransform()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        Vector3 position = transform.localPosition;
        Quaternion rotation = transform.localRotation;
        Vector3 scale = transform.localScale;

        bool positionDirty = position.sqrMagnitude > 0.0001f;
        bool rotationDirty = Quaternion.Angle(rotation, Quaternion.identity) > 0.5f;
        bool scaleDirty = (scale - Vector3.one).sqrMagnitude > 0.0001f;

        if (!positionDirty && !rotationDirty && !scaleDirty)
        {
            return;
        }

        Debug.LogWarning(
            "[监测点系统] 宿主对象「" + name + "」的变换不是单位值（位置 " + position +
            "，Y 轴旋转 " + rotation.eulerAngles.y.ToString("F1") + "°，缩放 " + scale +
            "），四个点位会整体偏移到半空，已在运行时重置为原点。",
            this);

        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;
        transform.localScale = Vector3.one;
    }

    /// <summary>
    /// 旧版本把点位直接烘焙成了场景根对象，它们不在本系统下面，
    /// ClearGeneratedPoints 按子物体遍历碰不到，会和新建的点位同时留在场景里。
    /// 这里把这些游离的 FixedMonitor_* 根对象清掉。
    /// </summary>
    private void CleanupOrphanPoints()
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject[] roots = scene.GetRootGameObjects();

        for (int i = 0; i < roots.Length; i++)
        {
            GameObject root = roots[i];

            if (root == null || !root.name.StartsWith("FixedMonitor_"))
            {
                continue;
            }

            // 已经挂在本系统下面的，交给 ClearGeneratedPoints 处理。
            if (root.transform == transform || root.transform.IsChildOf(transform))
            {
                continue;
            }

            Debug.Log("[监测点系统] 清理游离的旧点位：" + root.name, root);

            if (Application.isPlaying)
            {
                Destroy(root);
            }
            else
            {
                DestroyImmediate(root);
            }
        }
    }

    private void EnsureApiClient()
    {
        if (GetComponent<FixedMonitoringPointApiClient>() == null)
        {
            gameObject.AddComponent<FixedMonitoringPointApiClient>();
        }
    }

    /// <summary>
    /// 按点位数量算网格坐标。layoutColumns 控制每行几个，行数自动算。
    ///
    /// 轴的方向按鸡舍在世界里的实际朝向定（生成器绕 Y 转了 90°）：
    ///   · X = 短边，7 排笼具的方向 —— 这是「左侧 / 右侧」
    ///   · Z = 长边，63 组笼具的方向 —— 这是「前区 / 后区」
    /// 4 个点 + 2 列 = 前左 / 前右 / 后左 / 后右。
    /// </summary>
    private Vector3[] ComputePositions(int count)
    {
        count = Mathf.Max(count, 1);

        int columns = Mathf.Clamp(layoutColumns, 1, count);
        int rows = Mathf.CeilToInt((float)count / columns);

        if (autoFitToHouseBounds && TryGetLocalHouseBounds(out Bounds bounds))
        {
            float width = Mathf.Max(bounds.size.x, 0.01f);
            float length = Mathf.Max(bounds.size.z, 0.01f);

            // 优先用「离墙多少米」，尺度变化时不用重新算比例；
            // 边距填 0 才退回比例内缩。
            float sideMargin = sideEdgeMargin > 0f
                ? Mathf.Min(sideEdgeMargin, width * 0.45f)
                : width * Mathf.Clamp(sideInsetRatio, 0.02f, 0.48f);

            float frontBackMargin = frontBackEdgeMargin > 0f
                ? Mathf.Min(frontBackEdgeMargin, length * 0.45f)
                : length * Mathf.Clamp(frontBackInsetRatio, 0.02f, 0.48f);

            float leftX = bounds.min.x + sideMargin;
            float rightX = bounds.max.x - sideMargin;
            float frontZ = bounds.min.z + frontBackMargin;
            float rearZ = bounds.max.z - frontBackMargin;
            // 默认按屋高的 80% 封顶，避免点位/卡片顶穿屋顶（卡片还高出 point 一个偏移）。
            // 想要绝对高度就把 heightCeilingRatio 改成 1（不封顶）。
            float ratio = Mathf.Clamp(heightCeilingRatio, 0.1f, 1f);
            float height = pointHeight;
            if (ratio < 0.999f)
            {
                height = Mathf.Min(height, Mathf.Max(0.8f, bounds.size.y * ratio));
            }
            float baseY = bounds.min.y + Mathf.Max(0.5f, height);

            return BuildGrid(count, columns, rows, leftX, rightX, frontZ, rearZ, baseY);
        }

        float halfWidth = leftRightSpacing * 0.5f;
        float halfLength = frontBackSpacing * 0.5f;

        return BuildGrid(
            count, columns, rows,
            -halfWidth, halfWidth,
            -halfLength, halfLength,
            pointHeight);
    }

    /// <summary>
    /// 生成网格坐标。列（i % columns）决定左右 —— 落在 X 上；
    /// 行（i / columns）决定前后 —— 落在 Z 上。
    /// </summary>
    private static Vector3[] BuildGrid(
        int count, int columns, int rows,
        float leftX, float rightX,
        float frontZ, float rearZ,
        float y)
    {
        Vector3[] result = new Vector3[count];

        for (int i = 0; i < count; i++)
        {
            int column = i % columns;
            int row = i / columns;

            float x = columns <= 1
                ? (leftX + rightX) * 0.5f
                : Mathf.Lerp(leftX, rightX, column / (float)(columns - 1));

            float z = rows <= 1
                ? (frontZ + rearZ) * 0.5f
                : Mathf.Lerp(frontZ, rearZ, row / (float)(rows - 1));

            result[i] = new Vector3(x, y, z);
        }

        return result;
    }

    /// <summary>
    /// 鸡舍在世界坐标下的范围，再换算成宿主局部坐标。
    ///
    /// 旧实现用 transform.root 扫 Renderer，但本组件自己就挂在根对象上，
    /// transform.root == transform，扫到的全是「监测点自己的卡片和圆球」，
    /// 于是四个点围着旧点位排布，越算越偏，最后飘到鸡舍外的空地上。
    /// 现在改成找真正的鸡舍模型。
    /// </summary>
    private bool TryGetLocalHouseBounds(out Bounds localBounds)
    {
        localBounds = new Bounds(Vector3.zero, Vector3.zero);

        Bounds worldBounds;
        if (!TryResolveHouseWorldBounds(out worldBounds))
        {
            return false;
        }

        Vector3 min = worldBounds.min;
        Vector3 max = worldBounds.max;
        bool found = false;

        for (int x = 0; x <= 1; x++)
        for (int y = 0; y <= 1; y++)
        for (int z = 0; z <= 1; z++)
        {
            Vector3 corner = new Vector3(
                x == 0 ? min.x : max.x,
                y == 0 ? min.y : max.y,
                z == 0 ? min.z : max.z);

            Vector3 local = transform.InverseTransformPoint(corner);

            if (!found)
            {
                localBounds = new Bounds(local, Vector3.zero);
                found = true;
            }
            else
            {
                localBounds.Encapsulate(local);
            }
        }

        return found && localBounds.size.x > 0.01f && localBounds.size.z > 0.01f;
    }

    private bool TryResolveHouseWorldBounds(out Bounds worldBounds)
    {
        worldBounds = new Bounds(Vector3.zero, Vector3.zero);

        Transform source = ResolveHouseSource();
        if (source == null)
        {
            return false;
        }

        // 场景里有几千个渲染器，启动时算两次（漂移检测 + 真正生成）会白等一秒，
        // 同一个来源算过一次就复用。
        if (hasCachedHouseBounds && cachedBoundsSource == source)
        {
            worldBounds = cachedHouseBounds;
            return true;
        }

        Renderer[] renderers = source.GetComponentsInChildren<Renderer>(true);
        bool found = false;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (!IsHouseGeometry(renderer))
            {
                continue;
            }

            Bounds rendererBounds = renderer.bounds;
            if (rendererBounds.size.sqrMagnitude <= 0.000001f)
            {
                continue;
            }

            if (!found)
            {
                worldBounds = rendererBounds;
                found = true;
            }
            else
            {
                worldBounds.Encapsulate(rendererBounds);
            }
        }

        if (found)
        {
            // 场景里偶尔会有被拖到几千米外的旧副本。用它的范围布局，
            // 四个点会直接飞出可视区，比「不自动布局」更糟。
            if (!IsHouseBoundsPlausible(worldBounds))
            {
                Debug.LogWarning(
                    "[监测点系统] 鸡舍候选范围不可信（中心 " + worldBounds.center.ToString("F1") +
                    "，尺寸 " + worldBounds.size.ToString("F1") + "），已忽略。" +
                    "可以在 Inspector 的 House Bounds Source 里手动指定正确的鸡舍对象。", this);
                return false;
            }

            cachedHouseBounds = worldBounds;
            cachedBoundsSource = source;
            hasCachedHouseBounds = true;
        }

        return found;
    }

    /// <summary>鸡舍尺寸和位置是否说得通：太大/太小/离宿主太远，都当成找错了对象。</summary>
    private bool IsHouseBoundsPlausible(Bounds worldBounds)
    {
        Vector3 size = worldBounds.size;
        if (size.x < 3f || size.z < 3f || size.x > 600f || size.z > 600f)
        {
            return false;
        }

        Vector3 center = worldBounds.center;
        Vector3 host = transform.position;
        float offsetX = center.x - host.x;
        float offsetZ = center.z - host.z;
        float limit = Mathf.Max(50f, maxHouseSearchRadius);

        return offsetX * offsetX + offsetZ * offsetZ <= limit * limit;
    }

    private Transform ResolveHouseSource()
    {
        if (houseBoundsSource != null)
        {
            return houseBoundsSource;
        }

        if (houseSourceSearched && cachedHouseSource != null)
        {
            return cachedHouseSource;
        }

        cachedHouseSource = FindHouseSource();
        houseSourceSearched = true;
        return cachedHouseSource;
    }

    /// <summary>鸡舍实体几何：有 Mesh 的普通渲染器，排除文字、点自身、粒子/线、异常鸡只标记。</summary>
    private bool IsHouseGeometry(Renderer renderer)
    {
        if (renderer == null)
        {
            return false;
        }

        if (renderer.GetComponent<TextMesh>() != null)
        {
            return false;
        }

        if (renderer is LineRenderer || renderer is TrailRenderer || renderer is ParticleSystemRenderer)
        {
            return false;
        }

        MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
        if (meshFilter == null || meshFilter.sharedMesh == null)
        {
            return false;
        }

        Transform rendererTransform = renderer.transform;

        // 本系统自己生成的球和卡片，不能参与鸡舍范围的统计。
        if (rendererTransform == transform || rendererTransform.IsChildOf(transform))
        {
            return false;
        }

        if (renderer.GetComponentInParent<FixedMonitoringPoint>() != null)
        {
            return false;
        }

        // 异常鸡只是运行时撒在笼子里的标记，数量会变，会影响包围盒。
        if (renderer.gameObject.name.StartsWith("Abnormal_", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 找鸡舍：先按组件类型（CageHouseGenerator），再按根对象名字。
    /// 用类型名字符串比较而不是直接引用类型，是为了把这三个脚本单独拷到别的工程时不会编译失败。
    /// </summary>
    private Transform FindHouseSource()
    {
        MonoBehaviour[] behaviours = FindObjectsOfType<MonoBehaviour>(true);
        for (int i = 0; i < behaviours.Length; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (behaviour == null || behaviour == this)
            {
                continue;
            }

            string typeName = behaviour.GetType().Name;
            if (typeName == "CageHouseGenerator" || typeName == "ChickenHouseGenerator")
            {
                return behaviour.transform;
            }
        }

        GameObject[] roots = SceneManager.GetActiveScene().GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            GameObject root = roots[i];
            if (root == null)
            {
                continue;
            }

            string rootName = root.name;
            if (rootName.IndexOf("ChickenHouse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rootName.IndexOf("CageHouse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rootName.IndexOf("鸡舍", StringComparison.Ordinal) >= 0)
            {
                return root.transform;
            }
        }

        return null;
    }

    private FixedMonitoringPoint CreatePoint(string pointId, string displayName, Vector3 localPosition)
    {
        GameObject root = new GameObject("FixedMonitor_" + pointId);
        root.transform.SetParent(transform, false);
        root.transform.localPosition = localPosition;

        GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        marker.name = "Marker";
        marker.transform.SetParent(root.transform, false);
        marker.transform.localScale = Vector3.one * markerScale;

        FixedMonitoringPoint point = root.AddComponent<FixedMonitoringPoint>();
        point.pointId = pointId;
        point.displayName = displayName;
        point.markerRenderer = marker.GetComponent<Renderer>();
        point.normalColor = normalColor;
        point.warningColor = warningColor;
        point.alarmColor = alarmColor;
        point.offlineColor = offlineColor;
        point.normalTextColor = cardTextColor;
        point.alwaysShowFullData = true;

        FixedMonitoringPointClick click = marker.AddComponent<FixedMonitoringPointClick>();
        click.target = point;

        if (showLabels)
        {
            CreatePointCard(root.transform, point, pointId, displayName);
        }

        point.RefreshVisual();
        return point;
    }

    private void CreatePointCard(Transform root, FixedMonitoringPoint point, string pointId, string displayName)
    {
        GameObject cardObject = new GameObject("DataCard");
        cardObject.transform.SetParent(root, false);
        cardObject.transform.localPosition = new Vector3(0f, cardHeightOffset, 0f);
        FixedMonitoringPointBillboard billboard = cardObject.AddComponent<FixedMonitoringPointBillboard>();

        GameObject background = GameObject.CreatePrimitive(PrimitiveType.Cube);
        background.name = "Background";
        background.transform.SetParent(cardObject.transform, false);
        float s = Mathf.Max(0.1f, cardVisualScale);
        background.transform.localScale = new Vector3(3.20f * s, 1.82f * s, 0.025f);
        point.cardRenderer = background.GetComponent<Renderer>();
        point.cardColor = cardColor;

        FixedMonitoringPointBillboardRenderer billboardRenderer =
            background.AddComponent<FixedMonitoringPointBillboardRenderer>();
        billboardRenderer.target = billboard;

        FixedMonitoringPointClick cardClick = background.AddComponent<FixedMonitoringPointClick>();
        cardClick.target = point;

        GameObject accent = GameObject.CreatePrimitive(PrimitiveType.Cube);
        accent.name = "StateAccent";
        accent.transform.SetParent(cardObject.transform, false);
        accent.transform.localPosition = new Vector3(0f, 0.885f * s, -0.02f);
        accent.transform.localScale = new Vector3(3.20f * s, 0.06f * s, 0.035f);
        point.accentRenderer = accent.GetComponent<Renderer>();

        Collider accentCollider = accent.GetComponent<Collider>();
        if (accentCollider != null)
        {
            if (Application.isPlaying)
            {
                Destroy(accentCollider);
            }
            else
            {
                DestroyImmediate(accentCollider);
            }
        }

        point.label = CreateCardText(
            cardObject.transform, "Title", new Vector3(-1.38f * s, 0.68f * s, -0.03f),
            0.030f * s, TextAnchor.UpperLeft, cardTextColor);
        point.label.text = pointId + "  " + displayName;

        point.statusLabel = CreateCardText(
            cardObject.transform, "Status", new Vector3(1.38f * s, 0.68f * s, -0.03f),
            0.026f * s, TextAnchor.UpperRight, normalColor);
        point.statusLabel.text = "● 等待";

        point.temperatureLabel = CreateCardText(
            cardObject.transform, "Temperature", new Vector3(-1.36f * s, 0.30f * s, -0.03f),
            0.026f * s, TextAnchor.UpperLeft, cardTextColor);
        point.humidityLabel = CreateCardText(
            cardObject.transform, "Humidity", new Vector3(0.22f * s, 0.30f * s, -0.03f),
            0.026f * s, TextAnchor.UpperLeft, cardTextColor);
        point.co2Label = CreateCardText(
            cardObject.transform, "CO2", new Vector3(-1.36f * s, -0.16f * s, -0.03f),
            0.026f * s, TextAnchor.UpperLeft, cardTextColor);
        point.ammoniaLabel = CreateCardText(
            cardObject.transform, "Ammonia", new Vector3(0.22f * s, -0.16f * s, -0.03f),
            0.026f * s, TextAnchor.UpperLeft, cardTextColor);

        // 扩展指标行，插在标准指标和报警行之间，卡片高度不用改。
        point.extraLabel = CreateCardText(
            cardObject.transform, "ExtraMetrics", new Vector3(-1.36f * s, -0.37f * s, -0.03f),
            0.024f * s, TextAnchor.UpperLeft, cardTextColor);
        point.extraLabel.text = "";

        point.alarmLabel = CreateCardText(
            cardObject.transform, "Alarm", new Vector3(-1.36f * s, -0.58f * s, -0.03f),
            0.024f * s, TextAnchor.UpperLeft, cardTextColor);
        point.alarmLabel.text = "等待环境数据";
    }

    private static TextMesh CreateCardText(
        Transform parent,
        string objectName,
        Vector3 localPosition,
        float characterSize,
        TextAnchor anchor,
        Color color)
    {
        GameObject textObject = new GameObject(objectName);
        textObject.transform.SetParent(parent, false);
        textObject.transform.localPosition = localPosition;

        TextMesh textMesh = textObject.AddComponent<TextMesh>();

        // WebGL 下 TextMesh 必须显式指定带中文字形的字体。
        // 用内置 Arial 时，编辑器里靠系统字体回退能显示，打包成 WebGL 就是一片空白。
        Font font = ResolveCardFont();
        if (font != null)
        {
            textMesh.font = font;
            MeshRenderer renderer = textObject.GetComponent<MeshRenderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = font.material;
            }
        }

        textMesh.fontSize = 48;
        textMesh.characterSize = characterSize;
        textMesh.anchor = anchor;
        textMesh.alignment = anchor == TextAnchor.UpperRight
            ? TextAlignment.Right
            : TextAlignment.Left;
        textMesh.color = color;
        return textMesh;
    }

    private static Font cardFont;

    private static Font ResolveCardFont()
    {
        if (cardFont != null)
        {
            return cardFont;
        }

        cardFont = Resources.Load<Font>("Fonts/ChineseFont");

        if (cardFont == null)
        {
            Debug.LogWarning(
                "[监测点系统] 没找到 Resources/Fonts/ChineseFont.ttf。" +
                "退回内置字体后，卡片上的中文在 WebGL 里会显示为空白（编辑器里看不出来）。");
            cardFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        return cardFont;
    }

    #endregion

    #region 缓存

    private void CachePoints()
    {
        points.Clear();

        if (pendingDestroy.Count > 0)
        {
            pendingDestroy.RemoveWhere(IsDestroyedPoint);
        }

        FixedMonitoringPoint[] children = GetComponentsInChildren<FixedMonitoringPoint>(true);
        for (int i = 0; i < children.Length; i++)
        {
            FixedMonitoringPoint point = children[i];
            if (point == null || pendingDestroy.Contains(point))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(point.pointId))
            {
                points[point.pointId] = point;
            }
        }
    }

    private static bool IsDestroyedPoint(FixedMonitoringPoint point)
    {
        return point == null;
    }

    private void ClearGeneratedPoints()
    {
        List<GameObject> targets = new List<GameObject>();
        for (int i = 0; i < transform.childCount; i++)
        {
            Transform child = transform.GetChild(i);
            if (child.name.StartsWith("FixedMonitor_"))
            {
                targets.Add(child.gameObject);
            }
        }

        for (int i = 0; i < targets.Count; i++)
        {
            // Destroy 要等到帧末才生效，先登记，避免同帧 CachePoints 又把旧点位收进来。
            FixedMonitoringPoint[] stale = targets[i].GetComponentsInChildren<FixedMonitoringPoint>(true);
            for (int j = 0; j < stale.Length; j++)
            {
                if (stale[j] != null)
                {
                    pendingDestroy.Add(stale[j]);
                }
            }

            targets[i].SetActive(false);

            if (Application.isPlaying)
            {
                Destroy(targets[i]);
            }
            else
            {
                DestroyImmediate(targets[i]);
            }
        }
    }

    #endregion
}
