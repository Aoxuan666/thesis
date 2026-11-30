using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 一条监测点数据的通用载荷。
///
/// 为什么要有这个东西：不管是 HTTP 轮询、WebSocket 推送、本地脚本造数，还是以后接别的厂家网关，
/// 最终都转成一个 MonitorPointSample 交给 FixedMonitoringPointSystem.PushSample() 就完事了。
/// 数据源在变，落地的入口只有这一个。
///
/// 指标分两层：
///   1. 四个标准指标（温度/湿度/CO₂/氨气）—— 场景数据卡片有固定位置，写死在这里。
///   2. 扩展指标（光照、风速、静压……）—— 走 extraKeys/extraValues，不用改代码就能加。
///      JsonUtility 不支持字典，所以这里用两个平行 List 存，配置文件和 JSON 都能直接吃。
/// </summary>
[Serializable]
public class MonitorPointSample
{
    public string pointId = "";
    public string pointName = "";
    public string houseCode = "";
    public string syncTime = "";

    [Tooltip("数据来源标记：backend / demo / websocket 等，只用于界面提示。")]
    public string dataSource = "";

    public float temperature = float.NaN;
    public float humidity = float.NaN;
    public float co2 = float.NaN;
    public float ammonia = float.NaN;

    public List<string> extraKeys = new List<string>();
    public List<float> extraValues = new List<float>();

    /// <summary>四个标准指标里有没有至少一个值。</summary>
    public bool HasStandardData
    {
        get
        {
            return !float.IsNaN(temperature) || !float.IsNaN(humidity) ||
                   !float.IsNaN(co2) || !float.IsNaN(ammonia);
        }
    }

    /// <summary>一条数据都没有（标准指标和扩展指标都空）。</summary>
    public bool IsEmpty
    {
        get { return !HasStandardData && extraKeys.Count == 0; }
    }

    /// <summary>
    /// 按指标名写值。指标名是 temperature / humidity / co2 / ammonia 时写标准位，
    /// 其它一律进扩展位。字段映射（fieldMap）就是把后端字段名映射成这里的指标名。
    /// </summary>
    public void SetMetric(string key, float value)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        switch (key.Trim().ToLowerInvariant())
        {
            case "temperature":
            case "temp":
                temperature = value;
                return;
            case "humidity":
            case "hum":
                humidity = value;
                return;
            case "co2":
                co2 = value;
                return;
            case "ammonia":
            case "nh3":
                ammonia = value;
                return;
        }

        string normalized = key.Trim();
        int index = extraKeys.IndexOf(normalized);
        if (index >= 0)
        {
            extraValues[index] = value;
            return;
        }

        extraKeys.Add(normalized);
        extraValues.Add(value);
    }

    public bool TryGetMetric(string key, out float value)
    {
        value = 0f;
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        switch (key.Trim().ToLowerInvariant())
        {
            case "temperature":
            case "temp":
                value = temperature;
                return !float.IsNaN(value);
            case "humidity":
            case "hum":
                value = humidity;
                return !float.IsNaN(value);
            case "co2":
                value = co2;
                return !float.IsNaN(value);
            case "ammonia":
            case "nh3":
                value = ammonia;
                return !float.IsNaN(value);
        }

        int index = extraKeys.IndexOf(key.Trim());
        if (index < 0 || index >= extraValues.Count)
        {
            return false;
        }

        value = extraValues[index];
        return true;
    }

    public void SetExtraMetric(string key, float value)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        string normalized = key.Trim();
        int index = extraKeys.IndexOf(normalized);
        if (index >= 0)
        {
            extraValues[index] = value;
            return;
        }

        extraKeys.Add(normalized);
        extraValues.Add(value);
    }

    public MonitorPointSample Clone()
    {
        MonitorPointSample clone = new MonitorPointSample
        {
            pointId = pointId,
            pointName = pointName,
            houseCode = houseCode,
            syncTime = syncTime,
            dataSource = dataSource,
            temperature = temperature,
            humidity = humidity,
            co2 = co2,
            ammonia = ammonia
        };

        for (int i = 0; i < extraKeys.Count; i++)
        {
            clone.extraKeys.Add(extraKeys[i]);
            clone.extraValues.Add(i < extraValues.Count ? extraValues[i] : 0f);
        }

        return clone;
    }
}

/// <summary>
/// 场景里一个监测点的定义。改点位数量、改名、改位置，都只改这里（或配置文件），不用动代码。
/// </summary>
[Serializable]
public class MonitorPointDefinition
{
    [Tooltip("点位编号，必须和后端下发的一致。例如 P01。")]
    public string pointId = "P01";

    [Tooltip("显示名称，出现在数据卡片标题上。")]
    public string displayName = "监测点";

    [Tooltip("关掉后这个点不生成。默认 false=启用；用 disabled 而不是 enabled，是为了让配置文件里不写这个字段时也能正常生成。")]
    public bool disabled = false;

    [Tooltip("勾上后使用下面手填的坐标，不再参与自动网格布局。")]
    public bool useManualPosition = false;

    [Tooltip("手填坐标（相对本物体）。useManualPosition 打开才生效。")]
    public Vector3 manualPosition = Vector3.zero;

    public MonitorPointDefinition()
    {
    }

    public MonitorPointDefinition(string id, string name)
    {
        pointId = id;
        displayName = name;
    }
}

/// <summary>
/// 扩展指标的显示与告警配置。
/// 例如光照：key=illuminance，label=光照，unit=lux，min=10，max=80。
/// </summary>
[Serializable]
public class MonitorMetricSetting
{
    [Tooltip("指标名，必须和数据里的 key 一致。例如 illuminance。")]
    public string key = "";

    [Tooltip("界面上显示的名字，例如 光照。留空则直接显示 key。")]
    public string label = "";

    [Tooltip("单位，例如 lux。可以留空。")]
    public string unit = "";

    [Tooltip("同一指标的其它叫法。例如 illuminance 还可以写成 lux、light；后端换叫法不用改代码，也不用配 fieldMap。")]
    public List<string> aliases = new List<string>();

    [Tooltip("勾上后对这项指标做上下限判断。")]
    public bool useRange = false;
    public float min = 0f;
    public float max = 0f;

    public string ResolveLabel()
    {
        return string.IsNullOrEmpty(label) ? key : label;
    }
}

/// <summary>
/// 字段映射：把后端返回的字段名，映射到内部指标名。
/// 「内部指标名」可以是 temperature / humidity / co2 / ammonia，也可以是任意扩展指标名（如 illuminance）。
/// 换厂家、改字段名，只改配置里的 fieldMap，不用动代码。
/// </summary>
[Serializable]
public class MonitorFieldMapping
{
    [Tooltip("后端返回的字段名，例如 temp。")]
    public string from = "";

    [Tooltip("映射到的内部指标名，例如 temperature 或 illuminance。")]
    public string to = "";
}

/// <summary>
/// 一个数据源。一个场景可以配多个源（比如温湿度一个网关、氨气一个网关），各拉各的。
/// </summary>
[Serializable]
public class MonitorDataSourceConfig
{
    [Tooltip("数据源名称，会显示在 Console 日志里，方便排查。")]
    public string name = "";

    [Tooltip("接口地址。")]
    public string apiUrl = "";

    [Tooltip("拼在地址后面的查询串，不带问号。例如 tenantId=726405&houseCode=H01")]
    public string queryString = "";

    [Tooltip("请求方法：GET 或 POST。")]
    public string method = "GET";

    [Tooltip("POST 时的请求体。")]
    public string bodyJson = "";

    [Tooltip("单次请求超时（秒）。")]
    public int requestTimeoutSeconds = 10;

    [Tooltip("轮询间隔（秒）。")]
    public float pollIntervalSeconds = 5f;

    [Tooltip("勾上后这个数据源不请求。")]
    public bool disabled = false;

    [Tooltip("字段映射表。留空则走内置别名匹配 + 自动识别扩展指标。")]
    public List<MonitorFieldMapping> fieldMap = new List<MonitorFieldMapping>();
}

/// <summary>
/// Resources/MonitoringPointConfig.json 的完整结构。
/// 点位/指标/布局部分由 FixedMonitoringPointSystem 消费，数据源部分由 FixedMonitoringPointApiClient 消费，
/// 两边读同一个文件，各取所需。
/// </summary>
[Serializable]
public class MonitoringPointSettings
{
    [Header("数据源")]
    public string dataSourceMode = "Backend";
    public List<MonitorDataSourceConfig> sources = new List<MonitorDataSourceConfig>();

    [Tooltip("兼容单数据源写法，sources 为空时生效。")]
    public string apiUrl = "";
    public string queryString = "";

    public bool fetchOnStart = true;
    public bool enablePolling = true;
    public float pollingIntervalSeconds = 5f;
    public int requestTimeoutSeconds = 10;
    public bool logRequests = true;
    public bool normalizeNumericPointId = true;

    [Header("点位与指标")]
    public List<MonitorPointDefinition> points = new List<MonitorPointDefinition>();
    public List<MonitorMetricSetting> metricSettings = new List<MonitorMetricSetting>();

    public int layoutColumns = 2;

    [Tooltip("左右间距。<=0 表示沿用场景 Inspector 里的值。")]
    public float leftRightSpacing = 0f;
    [Tooltip("前后间距。<=0 表示沿用场景 Inspector 里的值。")]
    public float frontBackSpacing = 0f;
    [Tooltip("点位离地高度。<=0 表示沿用场景 Inspector 里的值。")]
    public float pointHeight = 0f;
    [Tooltip("高度封顶比例（相对屋高）。0.8 = 最多到屋高 80%；1 = 不封顶，完全按 pointHeight。<=0 表示沿用 Inspector 里的值。")]
    public float heightCeilingRatio = 0f;

    [Tooltip("左右两侧各离墙多少米。<=0 表示沿用场景 Inspector 里的值。")]
    public float sideEdgeMargin = 0f;
    [Tooltip("前后两端各离墙多少米。<=0 表示沿用场景 Inspector 里的值。")]
    public float frontBackEdgeMargin = 0f;
    [Tooltip("比例内缩兜底：左右方向。<=0 表示沿用场景 Inspector 里的值。")]
    public float sideInsetRatio = 0f;
    [Tooltip("比例内缩兜底：前后方向。<=0 表示沿用场景 Inspector 里的值。")]
    public float frontBackInsetRatio = 0f;
    [Tooltip("数据卡片整体缩放。<=0 表示沿用场景 Inspector 里的值。")]
    public float cardVisualScale = 0f;
    [Tooltip("点位偏离多少米就自动重摆。<=0 表示沿用场景 Inspector 里的值。")]
    public float layoutDriftTolerance = 0f;

    [Header("离线判定")]
    public float offlineAfterSeconds = 30f;
    public float startupGraceSeconds = 15f;

    [Header("标准指标适宜范围")]
    public List<float> temperatureRange = new List<float>();
    public List<float> humidityRange = new List<float>();
    public float co2Maximum = 0f;
    public float ammoniaMaximum = 0f;

    [Header("运行时行为")]
    public bool autoFillDemoDataOnStart = true;
    public bool autoCreateUnknownPoints = true;

    public string note = "";
}
