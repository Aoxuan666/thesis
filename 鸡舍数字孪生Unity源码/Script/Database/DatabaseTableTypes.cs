using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// 通用表查询 —— 数据类型定义。
///
/// 设计目标：Unity 侧只认「表名 + 列 + 条件 + 排序 + 分页」，
/// 不认具体业务。以后要看哪张表，改 Resources/DatabaseQueryConfig.json 即可，不用改代码。
/// </summary>

/// <summary>一条查询条件：column op value。op 支持 eq/ne/gt/ge/lt/le/like/in/isNull/notNull。</summary>
[Serializable]
public class DatabaseFilter
{
    public string column;
    public string op = "eq";
    public string value;

    public DatabaseFilter()
    {
    }

    public DatabaseFilter(string column, string op, string value)
    {
        this.column = column;
        this.op = string.IsNullOrEmpty(op) ? "eq" : op;
        this.value = value;
    }

    /// <summary>转成接口参数 wN=column:op:value。value 里的冒号会被后端按“前两段”切分，不会截断。</summary>
    public string ToParameterValue()
    {
        return (column ?? string.Empty).Trim()
               + ":"
               + (string.IsNullOrEmpty(op) ? "eq" : op.Trim())
               + ":"
               + (value ?? string.Empty);
    }
}

/// <summary>额外的固定参数，例如 houseCode / tenantId；同名时以客户端内置参数为准。</summary>
[Serializable]
public class DatabaseParam
{
    public string key;
    public string value;

    public DatabaseParam()
    {
    }

    public DatabaseParam(string key, string value)
    {
        this.key = key;
        this.value = value;
    }
}

/// <summary>一条查询配置。一条配置 = 一次固定查询，可以在代码里按 id 反复调用。</summary>
[Serializable]
public class DatabaseQueryDefinition
{
    [Tooltip("查询标识。代码里用 Query(\"id\") 取数据，建议用英文短名，例如 house / robot。")]
    public string id = "";

    [Tooltip("只用于日志和界面显示。")]
    public string label = "";

    [Tooltip("表名。必须是后端白名单里的表，否则接口会拒绝。")]
    public string table = "";

    [Tooltip("要返回的列。留空或全部为空表示返回该表所有允许的列。")]
    public string[] columns = new string[0];

    [Tooltip("查询条件，多条件之间是 AND。")]
    public DatabaseFilter[] where = new DatabaseFilter[0];

    [Tooltip("排序，例如 create_time desc。只允许白名单列，后端会校验。")]
    public string orderBy = "";

    [Range(1, 100000)]
    public int pageNum = 1;

    [Range(1, 1000)]
    public int pageSize = 50;

    [Tooltip("随查询一起发送的固定参数，例如 houseCode。")]
    public DatabaseParam[] extraParams = new DatabaseParam[0];

    [Tooltip("按下面的间隔自动重新查询。")]
    public bool autoRefresh = false;

    [Tooltip("自动刷新间隔（秒）。")]
    public float refreshSeconds = 5f;
}

/// <summary>Resources/DatabaseQueryConfig.json 的根对象。</summary>
[Serializable]
public class DatabaseQueryConfig
{
    [Tooltip("后端根地址，例如 http://203.176.92.165:8299；末尾不要带 /。")]
    public string baseUrl = "";

    [Tooltip("查询接口路径，默认 /open/db/query。")]
    public string queryPath = "/open/db/query";

    [Tooltip("多租户隔离用。非空时每次查询都会带上 tenantId 参数。")]
    public string tenantId = "";

    [Tooltip("开放接口的 appKey。useSignature 为 true 时必填。")]
    public string appKey = "";

    [Tooltip("开放接口的 appSecret。WebGL 产物里能看到它，生产环境务必改成后端代理。")]
    public string appSecret = "";

    [Tooltip("按后端真实要求决定：/open/** 需要 HMAC 签名时打开。")]
    public bool useSignature = false;

    [Range(3, 60)]
    public int timeoutSeconds = 15;

    public DatabaseQueryDefinition[] queries = new DatabaseQueryDefinition[0];
}

/// <summary>结果集的列元数据。后端没返回时会按第一行的字段自动补。</summary>
public class TableColumnInfo
{
    public string name = "";
    public string label = "";
    public string type = "";

    public TableColumnInfo()
    {
    }

    public TableColumnInfo(string name, string label, string type)
    {
        this.name = name ?? "";
        this.label = string.IsNullOrEmpty(label) ? this.name : label;
        this.type = type ?? "";
    }
}

/// <summary>
/// 一行数据。所有值先按字符串保存，取用时再按需转换，
/// 这样后端换字段类型（数字/字符串/时间戳）都不影响上层。
/// 取值不区分大小写，也忽略下划线差异：houseCode / house_code / HOUSECODE 都能取到。
/// </summary>
public class TableRow
{
    private readonly Dictionary<string, string> values =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly Dictionary<string, string> relaxed =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public TableRow()
    {
    }

    public TableRow(IDictionary<string, string> source)
    {
        if (source == null)
        {
            return;
        }

        foreach (KeyValuePair<string, string> pair in source)
        {
            Set(pair.Key, pair.Value);
        }
    }

    /// <summary>原始列名（保持后端返回的顺序由调用方自己排序，这里只保证可用）。</summary>
    public IEnumerable<string> Columns => values.Keys;

    public int Count => values.Count;

    public void Set(string column, string value)
    {
        if (string.IsNullOrEmpty(column))
        {
            return;
        }

        values[column] = value;
        relaxed[NormalizeKey(column)] = value;
    }

    public bool Has(string column)
    {
        return TryGetValue(column, out string value) && !string.IsNullOrEmpty(value);
    }

    public bool TryGetValue(string column, out string value)
    {
        value = null;
        if (string.IsNullOrEmpty(column))
        {
            return false;
        }

        if (values.TryGetValue(column, out value))
        {
            return true;
        }

        return relaxed.TryGetValue(NormalizeKey(column), out value);
    }

    /// <summary>取字符串。字段不存在或为空时返回 fallback。</summary>
    public string GetString(string column, string fallback = "")
    {
        return TryGetValue(column, out string value) && !string.IsNullOrEmpty(value)
            ? value
            : fallback;
    }

    /// <summary>取原始值，缺失返回 null（用于区分「空字符串」和「没有这个字段」）。</summary>
    public string GetRaw(string column)
    {
        return TryGetValue(column, out string value) ? value : null;
    }

    public int GetInt(string column, int fallback = 0)
    {
        string raw = GetRaw(column);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
        {
            return result;
        }

        if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue))
        {
            return (int)doubleValue;
        }

        return fallback;
    }

    public long GetLong(string column, long fallback = 0L)
    {
        string raw = GetRaw(column);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long result))
        {
            return result;
        }

        if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue))
        {
            return (long)doubleValue;
        }

        return fallback;
    }

    public float GetFloat(string column, float fallback = 0f)
    {
        string raw = GetRaw(column);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float result)
            ? result
            : fallback;
    }

    public double GetDouble(string column, double fallback = 0d)
    {
        string raw = GetRaw(column);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
            ? result
            : fallback;
    }

    public bool GetBool(string column, bool fallback = false)
    {
        string raw = GetRaw(column);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "y":
            case "yes":
            case "on":
            case "是":
                return true;
            case "false":
            case "0":
            case "n":
            case "no":
            case "off":
            case "否":
                return false;
            default:
                return fallback;
        }
    }

    /// <summary>
    /// 取时间。支持 "yyyy-MM-dd HH:mm:ss"、ISO8601、以及秒/毫秒时间戳。
    /// 解析不出来时返回 fallback。
    /// </summary>
    public DateTime GetDateTime(string column, DateTime? fallback = null)
    {
        string raw = GetRaw(column);
        DateTime defaultValue = fallback ?? DateTime.MinValue;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        raw = raw.Trim();

        // 秒 / 毫秒时间戳
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long stamp))
        {
            if (stamp > 100000000000L)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(stamp).LocalDateTime;
            }

            if (stamp > 1000000000L)
            {
                return DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime;
            }
        }

        string[] formats =
        {
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-dd",
            "yyyy/MM/dd HH:mm:ss",
            "yyyy/MM/dd",
            "yyyy-MM-dd'T'HH:mm:ss",
            "yyyy-MM-dd'T'HH:mm:ss.fff",
            "yyyy-MM-dd'T'HH:mm:ss'Z'"
        };

        if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime exact))
        {
            return exact;
        }

        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            return parsed;
        }

        return defaultValue;
    }

    /// <summary>整行拼成一行文本，调试用。</summary>
    public string ToLine()
    {
        List<string> parts = new List<string>();
        foreach (KeyValuePair<string, string> pair in values)
        {
            parts.Add(pair.Key + "=" + pair.Value);
        }

        return string.Join(" | ", parts.ToArray());
    }

    private static string NormalizeKey(string column)
    {
        string trimmed = column.Trim();
        char[] buffer = new char[trimmed.Length];
        int length = 0;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '_' || c == '-' || c == ' ')
            {
                continue;
            }

            buffer[length++] = char.ToLowerInvariant(c);
        }

        return new string(buffer, 0, length);
    }
}

/// <summary>一次查询的完整结果。</summary>
public class TableQueryResult
{
    public bool success;
    public int code;
    public string message = "";
    public string error = "";
    public string queryId = "";
    public string table = "";
    public List<TableColumnInfo> columns = new List<TableColumnInfo>();
    public List<TableRow> rows = new List<TableRow>();
    public long total;
    public int pageNum = 1;
    public int pageSize;
    public float elapsedMs;

    public int RowCount => rows == null ? 0 : rows.Count;

    public bool IsEmpty => RowCount == 0;

    /// <summary>第一行，没有数据时返回 null。</summary>
    public TableRow First => rows != null && rows.Count > 0 ? rows[0] : null;

    public string[] ColumnNames
    {
        get
        {
            if (columns == null || columns.Count == 0)
            {
                return new string[0];
            }

            string[] names = new string[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                names[i] = columns[i].name;
            }

            return names;
        }
    }

    /// <summary>按列名取某一列的所有值，方便直接喂给图表。</summary>
    public List<string> ColumnValues(string column)
    {
        List<string> result = new List<string>();
        if (rows == null)
        {
            return result;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            result.Add(rows[i].GetString(column));
        }

        return result;
    }
}
