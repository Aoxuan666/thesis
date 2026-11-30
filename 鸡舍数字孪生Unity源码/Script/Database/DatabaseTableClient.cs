using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// 通用数据库表查询客户端（Unity / WebGL 通用）。
///
/// 为什么不是直连数据库：
///   WebGL 产物跑在浏览器里，没有 TCP socket、没有多线程，也连不了 3306；
///   就算能连，把数据库账号密码打进 wasm 也等于公开。
///   所以正确姿势是「Unity → HTTP → 后端白名单查询接口 → 数据库」，本脚本负责前半段。
///
/// 特点：
///   1. 表名、列、条件、排序、分页全部来自 Resources/DatabaseQueryConfig.json，加表不用改代码；
///   2. 返回值是「行 + 列」的通用结构，后端换字段类型 / 换表结构都不影响上层；
///   3. 可选 HMAC-SHA256 签名，和 /open/robot/status 用的是同一套算法；
///   4. 支持定时刷新，同一查询不会并发重入。
///
/// 最简用法：
///   client.Query("house", result => {
///       if (!result.success) { Debug.LogError(result.error); return; }
///       foreach (TableRow row in result.rows) Debug.Log(row.GetString("house_name"));
///   });
/// </summary>
[DisallowMultipleComponent]
public class DatabaseTableClient : MonoBehaviour
{
    private const string EmptyBodySha256 =
        "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Header("配置")]
    [Tooltip("Resources 下的配置文件名（不带扩展名）。")]
    public string configResourcePath = "DatabaseQueryConfig";

    [Tooltip("临时覆盖配置里的 baseUrl，例如 http://127.0.0.1:8301。留空表示用配置值。")]
    public string baseUrlOverride = "";

    [Tooltip("进入运行后自动开始执行 autoRefresh = true 的查询。")]
    public bool autoStartRefresh = true;

    [Header("日志")]
    public bool logRequests = true;

    [Tooltip("把每行数据也打印出来，行多时建议关掉。")]
    public bool logRows = false;

    /// <summary>任意一次查询完成后触发（成功和失败都会触发）。</summary>
    public event Action<TableQueryResult> QueryCompleted;

    private DatabaseQueryConfig config;
    private bool configLoaded;

    private readonly Dictionary<string, DatabaseQueryDefinition> definitions =
        new Dictionary<string, DatabaseQueryDefinition>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, TableQueryResult> cache =
        new Dictionary<string, TableQueryResult>(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly List<Coroutine> refreshLoops = new List<Coroutine>();

    public DatabaseQueryConfig Config => config;

    public IEnumerable<string> QueryIds => definitions.Keys;

    private void Awake()
    {
        EnsureConfig();
    }

    private void Start()
    {
        if (autoStartRefresh)
        {
            StartAutoRefresh();
        }
    }

    private void OnDisable()
    {
        StopAutoRefresh();
    }

    #region 配置

    /// <summary>读取（并缓存）配置文件。重复调用安全。</summary>
    public bool EnsureConfig()
    {
        if (configLoaded)
        {
            return config != null;
        }

        configLoaded = true;

        TextAsset asset = Resources.Load<TextAsset>(configResourcePath);
        if (asset == null)
        {
            Debug.LogError(
                "[数据库] 找不到配置文件：Resources/" + configResourcePath + ".json",
                this
            );
            config = new DatabaseQueryConfig();
            return false;
        }

        try
        {
            config = JsonUtility.FromJson<DatabaseQueryConfig>(asset.text) ?? new DatabaseQueryConfig();
        }
        catch (Exception ex)
        {
            Debug.LogError("[数据库] 配置文件不是合法 JSON：" + ex.Message + "\n" + asset.text, this);
            config = new DatabaseQueryConfig();
            return false;
        }

        definitions.Clear();
        if (config.queries != null)
        {
            for (int i = 0; i < config.queries.Length; i++)
            {
                DatabaseQueryDefinition definition = config.queries[i];
                if (definition == null || string.IsNullOrWhiteSpace(definition.id))
                {
                    continue;
                }

                definition.id = definition.id.Trim();
                definitions[definition.id] = definition;
            }
        }

        if (!string.IsNullOrWhiteSpace(baseUrlOverride))
        {
            config.baseUrl = baseUrlOverride.Trim();
        }

        return true;
    }

    /// <summary>按 id 拿配置，不存在返回 null。</summary>
    public DatabaseQueryDefinition GetDefinition(string queryId)
    {
        EnsureConfig();
        if (string.IsNullOrWhiteSpace(queryId))
        {
            return null;
        }

        definitions.TryGetValue(queryId.Trim(), out DatabaseQueryDefinition definition);
        return definition;
    }

    #endregion

    #region 查询入口

    /// <summary>按配置 id 查询一次。</summary>
    public Coroutine Query(string queryId, Action<TableQueryResult> onDone = null)
    {
        DatabaseQueryDefinition definition = GetDefinition(queryId);
        if (definition == null)
        {
            Debug.LogWarning(
                "[数据库] 没有找到查询配置 id=" + queryId + "，请检查 Resources/" + configResourcePath + ".json",
                this
            );
            return null;
        }

        return StartCoroutine(Execute(definition, onDone));
    }

    /// <summary>
    /// 临时查一张表，不走配置。适合一次性调试。
    /// </summary>
    public Coroutine QueryTable(
        string table,
        string[] columns = null,
        DatabaseFilter[] filters = null,
        string orderBy = "",
        int pageNum = 1,
        int pageSize = 50,
        Action<TableQueryResult> onDone = null)
    {
        if (string.IsNullOrWhiteSpace(table))
        {
            Debug.LogWarning("[数据库] QueryTable 的 table 不能为空。", this);
            return null;
        }

        DatabaseQueryDefinition definition = new DatabaseQueryDefinition
        {
            id = "adhoc:" + table.Trim(),
            label = table.Trim(),
            table = table.Trim(),
            columns = columns ?? new string[0],
            where = filters ?? new DatabaseFilter[0],
            orderBy = orderBy ?? string.Empty,
            pageNum = pageNum,
            pageSize = pageSize
        };

        return StartCoroutine(Execute(definition, onDone));
    }

    /// <summary>刷新所有 autoRefresh = true 的配置。</summary>
    public void RefreshAutoQueries()
    {
        if (!EnsureConfig())
        {
            return;
        }

        foreach (KeyValuePair<string, DatabaseQueryDefinition> pair in definitions)
        {
            if (pair.Value != null && pair.Value.autoRefresh)
            {
                Query(pair.Key);
            }
        }
    }

    public void StartAutoRefresh()
    {
        if (!EnsureConfig())
        {
            return;
        }

        StopAutoRefresh();

        foreach (KeyValuePair<string, DatabaseQueryDefinition> pair in definitions)
        {
            DatabaseQueryDefinition definition = pair.Value;
            if (definition == null || !definition.autoRefresh)
            {
                continue;
            }

            refreshLoops.Add(StartCoroutine(AutoRefreshLoop(definition)));
        }
    }

    public void StopAutoRefresh()
    {
        for (int i = 0; i < refreshLoops.Count; i++)
        {
            if (refreshLoops[i] != null)
            {
                StopCoroutine(refreshLoops[i]);
            }
        }

        refreshLoops.Clear();
    }

    private IEnumerator AutoRefreshLoop(DatabaseQueryDefinition definition)
    {
        while (isActiveAndEnabled)
        {
            if (!running.Contains(definition.id))
            {
                yield return Execute(definition, null);
            }

            yield return new WaitForSecondsRealtime(Mathf.Max(1f, definition.refreshSeconds));
        }
    }

    #endregion

    #region 缓存读取

    /// <summary>上一次查询结果，没查过返回 null。</summary>
    public TableQueryResult GetResult(string queryId)
    {
        if (string.IsNullOrWhiteSpace(queryId))
        {
            return null;
        }

        cache.TryGetValue(queryId.Trim(), out TableQueryResult result);
        return result;
    }

    /// <summary>上一次查询的行；没查过或失败时返回空列表（不会返回 null）。</summary>
    public List<TableRow> GetRows(string queryId)
    {
        TableQueryResult result = GetResult(queryId);
        return result != null && result.rows != null ? result.rows : new List<TableRow>();
    }

    /// <summary>上一次查询的第一行，没有则返回 null。</summary>
    public TableRow GetFirstRow(string queryId)
    {
        TableQueryResult result = GetResult(queryId);
        return result?.First;
    }

    public bool HasFreshData(string queryId)
    {
        TableQueryResult result = GetResult(queryId);
        return result != null && result.success && result.RowCount > 0;
    }

    #endregion

    #region 请求执行

    private IEnumerator Execute(DatabaseQueryDefinition definition, Action<TableQueryResult> onDone)
    {
        string key = string.IsNullOrWhiteSpace(definition.id) ? definition.table : definition.id;

        if (!running.Add(key))
        {
            if (logRequests)
            {
                Debug.Log("[数据库] " + key + " 上一次请求还没结束，本次跳过。", this);
            }

            yield break;
        }

        TableQueryResult result = new TableQueryResult
        {
            queryId = key,
            table = definition.table,
            pageNum = Mathf.Max(1, definition.pageNum),
            pageSize = Mathf.Clamp(definition.pageSize <= 0 ? 50 : definition.pageSize, 1, 1000)
        };

        float startedAt = Time.realtimeSinceStartup;
        string path = NormalizePath(config != null ? config.queryPath : "/open/db/query");
        string baseUrl = ResolveBaseUrl();

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            result.error = "没有配置 baseUrl（Resources/" + configResourcePath + ".json）";
        }
        else
        {
            SortedDictionary<string, string> parameters = BuildParameters(definition, result.pageNum, result.pageSize);
            string url = baseUrl + path + "?" + BuildCanonicalQuery(parameters);

            if (logRequests)
            {
                Debug.Log("[数据库] GET " + url, this);
            }

            using (UnityWebRequest request = CreateRequest(url, path, parameters))
            {
                if (request == null)
                {
                    result.error = "请求创建失败（检查签名配置）";
                }
                else
                {
                    request.timeout = config != null ? Mathf.Clamp(config.timeoutSeconds, 3, 60) : 15;
                    request.SetRequestHeader("Accept", "application/json");

                    yield return request.SendWebRequest();

                    string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;

                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        result.error = "HTTP " + request.responseCode + " " + request.error;

                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            result.error += "\n返回：" + Trim(body, 400);
                        }
                    }
                    else
                    {
                        ParseResponse(body, result);
                    }
                }
            }
        }

        result.elapsedMs = (Time.realtimeSinceStartup - startedAt) * 1000f;
        running.Remove(key);
        cache[key] = result;

        if (result.success)
        {
            if (logRequests)
            {
                Debug.Log(
                    "[数据库] " + key + "（" + definition.table + "）成功："
                    + result.RowCount + " 行 / 共 " + result.total + " 条，"
                    + result.elapsedMs.ToString("F0", CultureInfo.InvariantCulture) + " ms",
                    this
                );
            }

            if (logRows && result.RowCount > 0)
            {
                int limit = Mathf.Min(result.RowCount, 20);
                StringBuilder builder = new StringBuilder("[数据库] " + key + " 前 " + limit + " 行：");
                for (int i = 0; i < limit; i++)
                {
                    builder.Append("\n  ").Append(result.rows[i].ToLine());
                }

                Debug.Log(builder.ToString(), this);
            }
        }
        else
        {
            Debug.LogWarning("[数据库] " + key + " 查询失败：" + result.error, this);
        }

        try
        {
            onDone?.Invoke(result);
        }
        catch (Exception ex)
        {
            Debug.LogError("[数据库] 查询回调抛异常：" + ex, this);
        }

        QueryCompleted?.Invoke(result);
    }

    private UnityWebRequest CreateRequest(
        string url,
        string path,
        SortedDictionary<string, string> parameters)
    {
        UnityWebRequest request = UnityWebRequest.Get(url);

        if (config == null || !config.useSignature)
        {
            return request;
        }

        string appKey = (config.appKey ?? string.Empty).Trim();
        string appSecret = (config.appSecret ?? string.Empty).Trim();

        if (appKey.Length == 0 || appSecret.Length == 0)
        {
            Debug.LogError("[数据库] 打开了 useSignature，但 appKey / appSecret 为空。", this);
            request.Dispose();
            return null;
        }

        string timestamp = GetUnixTimestampSeconds().ToString(CultureInfo.InvariantCulture);
        string nonce = Guid.NewGuid().ToString("N").Substring(0, 16);
        string query = BuildCanonicalQuery(parameters);
        string stringToSign = string.Join(
            "\n",
            new[] { appKey, timestamp, nonce, "GET", path, query, EmptyBodySha256 }
        );

        string signature;
        try
        {
            signature = ComputeHmacSha256(appSecret, stringToSign);
        }
        catch (Exception ex)
        {
            Debug.LogError("[数据库] 签名失败：" + ex.Message, this);
            request.Dispose();
            return null;
        }

        request.SetRequestHeader("X-App-Key", appKey);
        request.SetRequestHeader("X-Timestamp", timestamp);
        request.SetRequestHeader("X-Nonce", nonce);
        request.SetRequestHeader("X-Sign", signature);
        return request;
    }

    private SortedDictionary<string, string> BuildParameters(
        DatabaseQueryDefinition definition,
        int pageNum,
        int pageSize)
    {
        SortedDictionary<string, string> parameters =
            new SortedDictionary<string, string>(StringComparer.Ordinal);

        parameters["table"] = (definition.table ?? string.Empty).Trim();

        List<string> columns = new List<string>();
        if (definition.columns != null)
        {
            for (int i = 0; i < definition.columns.Length; i++)
            {
                string column = definition.columns[i];
                if (!string.IsNullOrWhiteSpace(column))
                {
                    columns.Add(column.Trim());
                }
            }
        }

        if (columns.Count > 0)
        {
            parameters["columns"] = string.Join(",", columns.ToArray());
        }

        if (!string.IsNullOrWhiteSpace(definition.orderBy))
        {
            parameters["orderBy"] = definition.orderBy.Trim();
        }

        parameters["pageNum"] = pageNum.ToString(CultureInfo.InvariantCulture);
        parameters["pageSize"] = pageSize.ToString(CultureInfo.InvariantCulture);

        if (config != null && !string.IsNullOrWhiteSpace(config.tenantId))
        {
            parameters["tenantId"] = config.tenantId.Trim();
        }

        AddExtraParams(parameters, definition.extraParams);

        // 条件用 w0 / w1 … 而不是重复的 where，既避免签名时键冲突，也方便后端按序解析。
        if (definition.where != null)
        {
            int index = 0;
            for (int i = 0; i < definition.where.Length; i++)
            {
                DatabaseFilter filter = definition.where[i];
                if (filter == null || string.IsNullOrWhiteSpace(filter.column))
                {
                    continue;
                }

                parameters["w" + index.ToString(CultureInfo.InvariantCulture)] = filter.ToParameterValue();
                index++;
            }
        }

        return parameters;
    }

    private static void AddExtraParams(
        SortedDictionary<string, string> parameters,
        DatabaseParam[] extraParams)
    {
        if (extraParams == null)
        {
            return;
        }

        for (int i = 0; i < extraParams.Length; i++)
        {
            DatabaseParam param = extraParams[i];
            if (param == null || string.IsNullOrWhiteSpace(param.key))
            {
                continue;
            }

            string key = param.key.Trim();

            // 内置参数优先，避免被配置里的同名项覆盖。
            if (parameters.ContainsKey(key))
            {
                continue;
            }

            parameters[key] = param.value ?? string.Empty;
        }
    }

    private string ResolveBaseUrl()
    {
        string url = !string.IsNullOrWhiteSpace(baseUrlOverride)
            ? baseUrlOverride
            : config != null ? config.baseUrl : string.Empty;

        return (url ?? string.Empty).Trim().TrimEnd('/');
    }

    private static string NormalizePath(string path)
    {
        string normalized = string.IsNullOrWhiteSpace(path) ? "/open/db/query" : path.Trim();
        return normalized.StartsWith("/", StringComparison.Ordinal) ? normalized : "/" + normalized;
    }

    #endregion

    #region 响应解析

    /// <summary>解析接口返回。支持 {code,data:{records,total}} / {data:[]} / 裸数组 / 单行对象。</summary>
    private static void ParseResponse(string body, TableQueryResult result)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            result.error = "接口返回为空";
            return;
        }

        object root;
        try
        {
            root = DatabaseJson.Parse(body);
        }
        catch (Exception ex)
        {
            result.error = "JSON 解析失败：" + ex.Message + "\n返回：" + Trim(body, 400);
            return;
        }

        Dictionary<string, object> rootObject = root as Dictionary<string, object>;
        object data = null;

        if (rootObject != null)
        {
            result.code = (int)DatabaseJson.GetLong(rootObject, "code", 200);
            result.message = DatabaseJson.GetString(rootObject, "msg", string.Empty);
            if (string.IsNullOrEmpty(result.message))
            {
                result.message = DatabaseJson.GetString(rootObject, "message", string.Empty);
            }

            bool hasDataContainer = false;

            if (rootObject.TryGetValue("data", out object dataValue))
            {
                data = dataValue;
                hasDataContainer = true;
            }
            else if (rootObject.TryGetValue("rows", out object rowsValue))
            {
                data = rowsValue;
                result.total = DatabaseJson.GetLong(rootObject, "total", 0);
                hasDataContainer = true;
            }
            else if (rootObject.TryGetValue("records", out object recordsValue))
            {
                data = recordsValue;
                result.total = DatabaseJson.GetLong(rootObject, "total", 0);
                hasDataContainer = true;
            }

            // RuoYi 有时用 code=0 表示成功，这里两种都认。
            bool codeOk = result.code == 0 || result.code == 200;
            if (!codeOk)
            {
                result.error = string.IsNullOrEmpty(result.message)
                    ? "接口返回 code=" + result.code
                    : result.message;
                return;
            }

            // 只有 code/msg 没有 data 字段：当成空结果，不要把整个响应体当一行数据。
            if (!hasDataContainer)
            {
                result.success = true;
                return;
            }
        }
        else
        {
            data = root;
        }

        if (data == null)
        {
            result.success = true;
            return;
        }

        List<object> rowList = data as List<object>;
        Dictionary<string, object> dataObject = data as Dictionary<string, object>;

        if (dataObject != null)
        {
            result.total = DatabaseJson.GetLong(dataObject, "total", result.total);
            result.pageNum = (int)DatabaseJson.GetLong(dataObject, "pageNum", result.pageNum);
            result.pageSize = (int)DatabaseJson.GetLong(dataObject, "pageSize", result.pageSize);

            ParseColumns(dataObject, result);

            rowList = DatabaseJson.GetList(dataObject, "records")
                      ?? DatabaseJson.GetList(dataObject, "rows")
                      ?? DatabaseJson.GetList(dataObject, "list");

            // 没有 records/rows/list，说明 data 本身就是一行。
            if (rowList == null)
            {
                rowList = new List<object> { dataObject };
            }
        }

        if (rowList != null)
        {
            for (int i = 0; i < rowList.Count; i++)
            {
                Dictionary<string, object> rowObject = rowList[i] as Dictionary<string, object>;
                if (rowObject == null)
                {
                    continue;
                }

                result.rows.Add(TableRowFrom(rowObject));
            }
        }

        if (result.rows.Count > 0 && result.columns.Count == 0)
        {
            // 后端没给列元数据时，按第一行的字段补，界面仍然能拿到列名。
            foreach (string name in result.rows[0].Columns)
            {
                result.columns.Add(new TableColumnInfo(name, name, string.Empty));
            }
        }

        if (result.total <= 0)
        {
            result.total = result.rows.Count;
        }

        result.success = true;
    }

    private static void ParseColumns(Dictionary<string, object> dataObject, TableQueryResult result)
    {
        List<object> columns = DatabaseJson.GetList(dataObject, "columns");
        if (columns == null)
        {
            return;
        }

        for (int i = 0; i < columns.Count; i++)
        {
            Dictionary<string, object> columnObject = columns[i] as Dictionary<string, object>;
            if (columnObject != null)
            {
                result.columns.Add(new TableColumnInfo(
                    DatabaseJson.GetString(columnObject, "name", string.Empty),
                    DatabaseJson.GetString(columnObject, "label", string.Empty),
                    DatabaseJson.GetString(columnObject, "type", string.Empty)
                ));
                continue;
            }

            string name = DatabaseJson.ToDisplay(columns[i]);
            if (!string.IsNullOrEmpty(name))
            {
                result.columns.Add(new TableColumnInfo(name, name, string.Empty));
            }
        }
    }

    private static TableRow TableRowFrom(Dictionary<string, object> rowObject)
    {
        TableRow row = new TableRow();
        foreach (KeyValuePair<string, object> pair in rowObject)
        {
            row.Set(pair.Key, DatabaseJson.ToDisplay(pair.Value));
        }

        return row;
    }

    private static string Trim(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text;
        }

        return text.Substring(0, maxLength) + "…";
    }

    #endregion

    #region 签名 / 编码

    private static long GetUnixTimestampSeconds()
    {
        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (long)(DateTime.UtcNow - epoch).TotalSeconds;
    }

    private static string BuildCanonicalQuery(SortedDictionary<string, string> parameters)
    {
        StringBuilder builder = new StringBuilder();
        foreach (KeyValuePair<string, string> pair in parameters)
        {
            if (builder.Length > 0)
            {
                builder.Append('&');
            }

            builder.Append(Rfc3986Encode(pair.Key));
            builder.Append('=');
            builder.Append(Rfc3986Encode(pair.Value));
        }

        return builder.ToString();
    }

    private static string Rfc3986Encode(string value)
    {
        return Uri.EscapeDataString(value ?? string.Empty).Replace("%7E", "~");
    }

    private static string ComputeHmacSha256(string secret, string value)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(secret);
        byte[] valueBytes = Encoding.UTF8.GetBytes(value);

        using (HMACSHA256 hmac = new HMACSHA256(keyBytes))
        {
            byte[] hash = hmac.ComputeHash(valueBytes);
            StringBuilder hex = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }

            return hex.ToString();
        }
    }

    #endregion
}

/// <summary>
/// 极简 JSON 解析（只依赖标准库，WebGL 可用）。
/// 数字保留原始字符串，避免 19 位 ID 被 double 吃掉精度。
/// </summary>
internal static class DatabaseJson
{
    internal struct JsonNumber
    {
        public string Raw;
    }

    public static object Parse(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        int index = 0;
        object value = ParseValue(text, ref index);
        return value;
    }

    public static Dictionary<string, object> AsObject(object value)
    {
        return value as Dictionary<string, object>;
    }

    public static string GetString(Dictionary<string, object> source, string key, string fallback)
    {
        if (source == null || !source.TryGetValue(key, out object value) || value == null)
        {
            return fallback;
        }

        string text = ToDisplay(value);
        return text ?? fallback;
    }

    public static long GetLong(Dictionary<string, object> source, string key, long fallback)
    {
        if (source == null || !source.TryGetValue(key, out object value) || value == null)
        {
            return fallback;
        }

        string text = ToDisplay(value);
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result))
        {
            return result;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue))
        {
            return (long)doubleValue;
        }

        return fallback;
    }

    public static List<object> GetList(Dictionary<string, object> source, string key)
    {
        if (source == null || !source.TryGetValue(key, out object value))
        {
            return null;
        }

        return value as List<object>;
    }

    /// <summary>把任意 JSON 值转成适合显示的字符串。</summary>
    public static string ToDisplay(object value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        if (value is string text)
        {
            return text;
        }

        if (value is bool flag)
        {
            return flag ? "true" : "false";
        }

        if (value is JsonNumber number)
        {
            return number.Raw;
        }

        if (value is Dictionary<string, object> || value is List<object>)
        {
            return Serialize(value);
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static object ParseValue(string text, ref int index)
    {
        SkipWhitespace(text, ref index);

        if (index >= text.Length)
        {
            return null;
        }

        char c = text[index];
        switch (c)
        {
            case '{':
                return ParseObject(text, ref index);
            case '[':
                return ParseArray(text, ref index);
            case '"':
                return ParseString(text, ref index);
            case 't':
                index += 4;
                return true;
            case 'f':
                index += 5;
                return false;
            case 'n':
                index += 4;
                return null;
            default:
                return ParseNumber(text, ref index);
        }
    }

    private static Dictionary<string, object> ParseObject(string text, ref int index)
    {
        Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
        index++; // {
        SkipWhitespace(text, ref index);

        if (index < text.Length && text[index] == '}')
        {
            index++;
            return result;
        }

        while (index < text.Length)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length || text[index] != '"')
            {
                break;
            }

            string key = ParseString(text, ref index);
            SkipWhitespace(text, ref index);

            if (index < text.Length && text[index] == ':')
            {
                index++;
            }

            object value = ParseValue(text, ref index);
            result[key] = value;

            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ',')
            {
                index++;
                continue;
            }

            if (index < text.Length && text[index] == '}')
            {
                index++;
            }

            break;
        }

        return result;
    }

    private static List<object> ParseArray(string text, ref int index)
    {
        List<object> result = new List<object>();
        index++; // [
        SkipWhitespace(text, ref index);

        if (index < text.Length && text[index] == ']')
        {
            index++;
            return result;
        }

        while (index < text.Length)
        {
            result.Add(ParseValue(text, ref index));
            SkipWhitespace(text, ref index);

            if (index < text.Length && text[index] == ',')
            {
                index++;
                continue;
            }

            if (index < text.Length && text[index] == ']')
            {
                index++;
            }

            break;
        }

        return result;
    }

    private static string ParseString(string text, ref int index)
    {
        index++; // "
        StringBuilder builder = new StringBuilder();

        while (index < text.Length)
        {
            char c = text[index++];
            if (c == '"')
            {
                break;
            }

            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            if (index >= text.Length)
            {
                break;
            }

            char escaped = text[index++];
            switch (escaped)
            {
                case '"':
                    builder.Append('"');
                    break;
                case '\\':
                    builder.Append('\\');
                    break;
                case '/':
                    builder.Append('/');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    if (index + 4 <= text.Length
                        && int.TryParse(
                            text.Substring(index, 4),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture,
                            out int code))
                    {
                        builder.Append((char)code);
                        index += 4;
                    }

                    break;
                default:
                    builder.Append(escaped);
                    break;
            }
        }

        return builder.ToString();
    }

    private static object ParseNumber(string text, ref int index)
    {
        int start = index;

        while (index < text.Length)
        {
            char c = text[index];
            if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
            {
                index++;
                continue;
            }

            break;
        }

        string raw = text.Substring(start, index - start);
        return new JsonNumber { Raw = raw };
    }

    private static void SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length)
        {
            char c = text[index];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
            {
                index++;
                continue;
            }

            break;
        }
    }

    private static string Serialize(object value)
    {
        StringBuilder builder = new StringBuilder();
        SerializeValue(value, builder);
        return builder.ToString();
    }

    private static void SerializeValue(object value, StringBuilder builder)
    {
        if (value == null)
        {
            builder.Append("null");
            return;
        }

        if (value is string text)
        {
            builder.Append('"').Append(text.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            return;
        }

        if (value is bool flag)
        {
            builder.Append(flag ? "true" : "false");
            return;
        }

        if (value is JsonNumber number)
        {
            builder.Append(number.Raw);
            return;
        }

        if (value is Dictionary<string, object> dictionary)
        {
            builder.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> pair in dictionary)
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                builder.Append('"').Append(pair.Key.Replace("\"", "\\\"")).Append("\":");
                SerializeValue(pair.Value, builder);
            }

            builder.Append('}');
            return;
        }

        if (value is List<object> list)
        {
            builder.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                SerializeValue(list[i], builder);
            }

            builder.Append(']');
            return;
        }

        builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
    }
}
