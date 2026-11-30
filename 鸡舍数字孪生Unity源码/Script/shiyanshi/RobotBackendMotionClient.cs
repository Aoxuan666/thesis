using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// 通过后端（RuoYi-Vue-Plus，203.176.92.165:8299）转发控制底盘。
/// 目的：测试时只连互联网即可控制机器人，不必同时连思岚底盘自带的 WiFi。
///
/// 支持三种鉴权：
///   BearerToken —— 直接粘贴后台登录后的 access_token（最快验证，token 过期需换）
///   Login       —— 用后台账号密码自动登录并缓存 token，401 时自动重登一次
///   OpenSign    —— /open/** 的 appKey + HMAC 签名（需要后端新增控制类开放接口）
/// </summary>
[DisallowMultipleComponent]
public class RobotBackendMotionClient : MonoBehaviour
{
    public enum AuthMode
    {
        BearerToken,
        Login,
        OpenSign
    }

    [Header("后端地址")]
    [SerializeField] private string baseUrl = "http://203.176.92.165:8299";

    [Header("鉴权方式")]
    [SerializeField] private AuthMode authMode = AuthMode.BearerToken;

    [Tooltip("BearerToken 模式使用：后台登录返回的 access_token。")]
    [SerializeField] private string bearerToken = "";

    [Tooltip("Login 模式使用：后台账号。")]
    [SerializeField] private string userName = "";

    [Tooltip("Login 模式使用：后台密码。")]
    [SerializeField] private string password = "";

    [Tooltip("Login 模式使用：租户编号，RuoYi 默认 000000。")]
    [SerializeField] private string tenantId = "000000";

    [Tooltip("Login 模式使用：客户端 id，必须与后端 sys_client 表中一致。")]
    [SerializeField] private string clientId = "";

    [Header("OpenSign 模式密钥")]
    [SerializeField] private string appKey = "68a7665985228c33ccdb38ff";
    [SerializeField] private string appSecret = "f2cea5378cf70d4315fa714a92f3bd3f7bbda18a6fb9f9e9";

    [Header("目标机器人")]
    [SerializeField] private string robotImei = "B868892072574743";

    [Header("接口路径模板")]
    [Tooltip("方向移动。{name} 会被替换成下面的方向名称。")]
    [SerializeField] private string movePath = "/system/manual/{name}";

    [Tooltip("返回充电桩。")]
    [SerializeField] private string chargePath = "/system/manual/charge";

    [Tooltip("原地旋转，{degree} 替换为角度。留空表示不支持。")]
    [SerializeField] private string rotatePath = "/system/manual/rotate/{degree}";

    [Tooltip("结束一切动作。{robotId} 替换为机器人 IMEI。")]
    [SerializeField] private string stopAllPath = "/system/RobotInitialize/stopAll/{robotId}";

    [Tooltip("升降台控制，{position} 替换为毫米值。留空表示不支持。")]
    [SerializeField] private string liftPath = "/system/upRelay/upLifting/{position}/{robotId}";

    [Header("方向名称映射")]
    [Tooltip("后端 /system/manual/{manualName} 里前进对应的取值。")]
    [SerializeField] private string forwardName = "forward";
    [SerializeField] private string backwardName = "backward";
    [SerializeField] private string turnLeftName = "left";
    [SerializeField] private string turnRightName = "right";

    [Tooltip("打开后直接传底盘方向码 0=前进 1=后退 2=右 3=左，忽略上面的名称。")]
    [SerializeField] private bool useNumericDirection = false;

    [Header("请求设置")]
    [SerializeField] private float requestTimeoutSeconds = 8f;
    [SerializeField] private bool logRequests = true;

    private string cachedToken = "";
    private long tokenExpireAtUnix;
    private bool loginInProgress;

    /// <summary>
    /// 运行时优先读取 Resources/RobotBackendConfig.json。
    /// 因为 RobotMotionApiClient 是运行时挂载的，Inspector 配置不便于保存，这里用配置文件。
    /// </summary>
    private const string SettingsResourcePath = "RobotBackendConfig";

    private void Awake()
    {
        LoadSettingsFromResources();
    }

    public void LoadSettingsFromResources()
    {
        TextAsset asset = Resources.Load<TextAsset>(SettingsResourcePath);
        if (asset == null || string.IsNullOrWhiteSpace(asset.text))
        {
            return;
        }

        RobotBackendSettings settings;
        try
        {
            settings = JsonUtility.FromJson<RobotBackendSettings>(asset.text);
        }
        catch (Exception exception)
        {
            Debug.LogError("[RobotBackendMotionClient] 配置解析失败：" + exception.Message, this);
            return;
        }

        if (settings == null)
        {
            return;
        }

        ApplySettings(settings);
        Debug.Log(
            "[RobotBackendMotionClient] 已加载配置 " + SettingsResourcePath + ".json，" +
            "authMode=" + authMode + "，robot=" + robotImei,
            this
        );
    }

    public void ApplySettings(RobotBackendSettings settings)
    {
        if (settings == null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(settings.baseUrl)) baseUrl = settings.baseUrl.Trim();
        if (!string.IsNullOrWhiteSpace(settings.bearerToken)) bearerToken = settings.bearerToken.Trim();
        if (!string.IsNullOrWhiteSpace(settings.userName)) userName = settings.userName.Trim();
        if (!string.IsNullOrWhiteSpace(settings.password)) password = settings.password;
        if (!string.IsNullOrWhiteSpace(settings.tenantId)) tenantId = settings.tenantId.Trim();
        if (!string.IsNullOrWhiteSpace(settings.clientId)) clientId = settings.clientId.Trim();
        if (!string.IsNullOrWhiteSpace(settings.robotImei)) robotImei = settings.robotImei.Trim();
        if (!string.IsNullOrWhiteSpace(settings.movePath)) movePath = settings.movePath.Trim();
        if (!string.IsNullOrWhiteSpace(settings.chargePath)) chargePath = settings.chargePath.Trim();
        if (!string.IsNullOrWhiteSpace(settings.rotatePath)) rotatePath = settings.rotatePath.Trim();
        if (!string.IsNullOrWhiteSpace(settings.stopAllPath)) stopAllPath = settings.stopAllPath.Trim();
        if (!string.IsNullOrWhiteSpace(settings.liftPath)) liftPath = settings.liftPath.Trim();
        if (!string.IsNullOrWhiteSpace(settings.forwardName)) forwardName = settings.forwardName.Trim();
        if (!string.IsNullOrWhiteSpace(settings.backwardName)) backwardName = settings.backwardName.Trim();
        if (!string.IsNullOrWhiteSpace(settings.turnLeftName)) turnLeftName = settings.turnLeftName.Trim();
        if (!string.IsNullOrWhiteSpace(settings.turnRightName)) turnRightName = settings.turnRightName.Trim();

        useNumericDirection = settings.useNumericDirection;

        switch ((settings.authMode ?? "").Trim().ToLowerInvariant())
        {
            case "login":
                authMode = AuthMode.Login;
                break;
            case "opensign":
                authMode = AuthMode.OpenSign;
                break;
            default:
                authMode = AuthMode.BearerToken;
                break;
        }
    }

    public bool HasCredentials
    {
        get
        {
            switch (authMode)
            {
                case AuthMode.BearerToken:
                    return !string.IsNullOrWhiteSpace(bearerToken);
                case AuthMode.Login:
                    return !string.IsNullOrWhiteSpace(userName) && !string.IsNullOrWhiteSpace(password);
                case AuthMode.OpenSign:
                    return !string.IsNullOrWhiteSpace(appKey) && !string.IsNullOrWhiteSpace(appSecret);
                default:
                    return false;
            }
        }
    }

    public string CurrentToken
    {
        get { return string.IsNullOrWhiteSpace(cachedToken) ? bearerToken : cachedToken; }
    }

    #region 对外命令

    /// <summary>
    /// 方向移动。direction：0=前进 1=后退 2=右转 3=左转（与底盘 MoveByAction 一致）。
    /// </summary>
    public void SendMove(int direction, Action<bool, string> onCompleted = null)
    {
        string name = ResolveDirectionName(direction);
        if (string.IsNullOrWhiteSpace(name))
        {
            Report(onCompleted, false, "方向参数无效：" + direction);
            return;
        }

        string path = ReplaceTokens(movePath, name, null, direction.ToString(CultureInfo.InvariantCulture));
        StartCoroutine(SendCommand("GET", path, null, onCompleted));
    }

    public void SendCharge(Action<bool, string> onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(chargePath))
        {
            Report(onCompleted, false, "未配置回充接口路径。");
            return;
        }

        StartCoroutine(SendCommand("POST", ReplaceTokens(chargePath, null, null, null), "{}", onCompleted));
    }

    public void SendRotate(int degree, Action<bool, string> onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(rotatePath))
        {
            Report(onCompleted, false, "未配置旋转接口路径。");
            return;
        }

        string degreeText = degree.ToString(CultureInfo.InvariantCulture);
        StartCoroutine(SendCommand("GET", ReplaceTokens(rotatePath, null, degreeText, degreeText), null, onCompleted));
    }

    public void SendStopAll(Action<bool, string> onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(stopAllPath))
        {
            Report(onCompleted, false, "未配置停止接口路径。");
            return;
        }

        StartCoroutine(SendCommand("GET", ReplaceTokens(stopAllPath, null, null, null), null, onCompleted));
    }

    public void SendLift(int millimeter, Action<bool, string> onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(liftPath))
        {
            Report(onCompleted, false, "未配置升降接口路径。");
            return;
        }

        string positionText = millimeter.ToString(CultureInfo.InvariantCulture);
        string path = ReplaceTokens(liftPath, null, positionText, null);
        StartCoroutine(SendCommand("GET", path, null, onCompleted));
    }

    /// <summary>
    /// 登录换取 token（Login 模式下会在首次发命令时自动调用）。
    /// </summary>
    public void RequestLogin(Action<bool, string> onCompleted = null)
    {
        StartCoroutine(EnsureToken(onCompleted));
    }

    #endregion

    #region 内部实现

    private string ResolveDirectionName(int direction)
    {
        if (useNumericDirection)
        {
            return direction.ToString(CultureInfo.InvariantCulture);
        }

        switch (direction)
        {
            case 0: return forwardName;
            case 1: return backwardName;
            case 2: return turnRightName;
            case 3: return turnLeftName;
            default: return "";
        }
    }

    private string ReplaceTokens(string template, string directionName, string extra, string directionNumber)
    {
        string path = template == null ? "" : template.Trim();
        if (!string.IsNullOrEmpty(directionName))
        {
            path = path.Replace("{name}", UnityWebRequest.EscapeURL(directionName));
        }

        if (!string.IsNullOrEmpty(extra))
        {
            path = path.Replace("{degree}", extra);
            path = path.Replace("{position}", extra);
        }

        if (!string.IsNullOrEmpty(directionNumber))
        {
            path = path.Replace("{dir}", directionNumber);
        }

        path = path.Replace("{robotId}", UnityWebRequest.EscapeURL(robotImei));
        return path;
    }

    private void Report(Action<bool, string> callback, bool success, string message)
    {
        if (success)
        {
            Debug.Log("[RobotBackendMotionClient] " + message, this);
        }
        else
        {
            Debug.LogWarning("[RobotBackendMotionClient] " + message, this);
        }

        if (callback != null)
        {
            callback(success, message);
        }
    }

    private IEnumerator SendCommand(string method, string path, string jsonBody, Action<bool, string> onCompleted, bool allowRetry = true)
    {
        if (!HasCredentials && authMode != AuthMode.Login)
        {
            Report(
                onCompleted,
                false,
                "后端通道未配置鉴权信息（authMode=" + authMode + "）。请在 RobotBackendMotionClient 组件上填写 " +
                (authMode == AuthMode.OpenSign ? "appKey/appSecret" : "bearerToken") + "。"
            );
            yield break;
        }

        if (authMode == AuthMode.Login && string.IsNullOrWhiteSpace(CurrentToken))
        {
            bool loggedIn = false;
            string loginMessage = "";
            yield return EnsureToken((ok, msg) =>
            {
                loggedIn = ok;
                loginMessage = msg;
            });

            if (!loggedIn)
            {
                Report(onCompleted, false, "后台登录失败：" + loginMessage);
                yield break;
            }
        }

        string url = baseUrl.TrimEnd('/') + path;

        using (UnityWebRequest request = BuildRequest(method, url, jsonBody))
        {
            if (logRequests)
            {
                Debug.Log("[RobotBackendMotionClient] " + method + " " + url, this);
            }

            yield return request.SendWebRequest();

            long httpCode = request.responseCode;
            string responseText = request.downloadHandler == null ? "" : request.downloadHandler.text;
            bool transportOk = request.result == UnityWebRequest.Result.Success;

            if (!transportOk)
            {
                if (httpCode == 401 && allowRetry && authMode == AuthMode.Login)
                {
                    cachedToken = "";
                    yield return SendCommand(method, path, jsonBody, onCompleted, false);
                    yield break;
                }

                Report(
                    onCompleted,
                    false,
                    "请求失败（HTTP " + httpCode + "）：" + request.error + FormatBody(responseText)
                );
                yield break;
            }

            bool success;
            string message;
            ParseEnvelope(responseText, out success, out message);

            if (!success && allowRetry && IsAuthFailure(responseText) && authMode == AuthMode.Login)
            {
                cachedToken = "";
                yield return SendCommand(method, path, jsonBody, onCompleted, false);
                yield break;
            }

            Report(onCompleted, success, message + "（" + method + " " + path + "）");
        }
    }

    private UnityWebRequest BuildRequest(string method, string url, string jsonBody)
    {
        string pathPart;
        string canonicalQuery;
        SplitUrl(url, out pathPart, out canonicalQuery);

        string requestUrl = canonicalQuery.Length == 0 ? pathPart : pathPart + "?" + canonicalQuery;

        UnityWebRequest request;
        byte[] body = null;

        if (method == "POST")
        {
            body = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(jsonBody) ? "{}" : jsonBody);
            request = new UnityWebRequest(requestUrl, UnityWebRequest.kHttpVerbPOST);
            request.uploadHandler = new UploadHandlerRaw(body);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
        }
        else
        {
            request = UnityWebRequest.Get(requestUrl);
        }

        request.timeout = Mathf.Max(1, Mathf.RoundToInt(requestTimeoutSeconds));
        request.SetRequestHeader("Accept", "application/json");

        if (authMode == AuthMode.OpenSign &&
            requestUrl.IndexOf("/open/", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            string timestamp = NowUnixSeconds().ToString(CultureInfo.InvariantCulture);
            string nonce = Guid.NewGuid().ToString("N").Substring(0, 16);
            string bodyHash = body == null ? EmptyBodySha256 : ComputeSha256Hex(body);
            string stringToSign = string.Join("\n", new[]
            {
                appKey.Trim(),
                timestamp,
                nonce,
                method,
                ToSignaturePath(pathPart),
                canonicalQuery,
                bodyHash
            });

            request.SetRequestHeader("X-App-Key", appKey.Trim());
            request.SetRequestHeader("X-Timestamp", timestamp);
            request.SetRequestHeader("X-Nonce", nonce);
            request.SetRequestHeader("X-Sign", ComputeHmacSha256(appSecret.Trim(), stringToSign));
        }
        else
        {
            string token = CurrentToken;
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.SetRequestHeader("Authorization", "Bearer " + token);
            }

            if (!string.IsNullOrWhiteSpace(clientId))
            {
                request.SetRequestHeader("clientid", clientId.Trim());
            }
        }

        return request;
    }

    /// <summary>
    /// 拆出 path 与按 key 排序后的规范查询串（与后端验签规则一致）。
    /// </summary>
    private static void SplitUrl(string url, out string path, out string canonicalQuery)
    {
        int index = url.IndexOf('?');
        if (index < 0)
        {
            path = url;
            canonicalQuery = "";
            return;
        }

        path = url.Substring(0, index);
        string[] parts = url.Substring(index + 1).Split('&');
        List<string> pairs = new List<string>();
        for (int i = 0; i < parts.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(parts[i]))
            {
                pairs.Add(parts[i]);
            }
        }

        pairs.Sort(StringComparer.Ordinal);
        canonicalQuery = string.Join("&", pairs.ToArray());
    }

    private string ToSignaturePath(string absolutePath)
    {
        string root = baseUrl.TrimEnd('/');
        if (absolutePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return absolutePath.Substring(root.Length);
        }

        return absolutePath;
    }

    private static bool IsAuthFailure(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return false;
        }

        return responseText.IndexOf("\"code\":401", StringComparison.Ordinal) >= 0 ||
               responseText.IndexOf("认证失败", StringComparison.Ordinal) >= 0;
    }

    private static void ParseEnvelope(string responseText, out bool success, out string message)
    {
        success = false;
        message = "响应为空";

        if (string.IsNullOrWhiteSpace(responseText))
        {
            return;
        }

        if (responseText.IndexOf("\"code\":401", StringComparison.Ordinal) >= 0)
        {
            message = "鉴权失败（401），请检查 token 或账号";
            return;
        }

        try
        {
            BackendEnvelope envelope = JsonUtility.FromJson<BackendEnvelope>(responseText);
            if (envelope == null)
            {
                success = true;
                message = "已下发（未识别返回格式）";
                return;
            }

            success = envelope.code == 200;
            message = string.IsNullOrWhiteSpace(envelope.msg)
                ? (success ? "已下发" : "后端返回失败")
                : envelope.msg;
        }
        catch (Exception)
        {
            success = true;
            message = "已下发（返回非 JSON）";
        }
    }

    private static string FormatBody(string responseText)
    {
        return string.IsNullOrWhiteSpace(responseText) ? "" : "\n" + responseText;
    }

    #endregion

    #region 登录

    private IEnumerator EnsureToken(Action<bool, string> onCompleted)
    {
        if (authMode != AuthMode.Login)
        {
            bool ready = HasCredentials;
            if (!ready)
            {
                Report(onCompleted, false, "未配置鉴权信息。");
                yield break;
            }

            Report(onCompleted, true, "已使用现有 token。");
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(cachedToken) &&
            (tokenExpireAtUnix <= 0 || NowUnixSeconds() < tokenExpireAtUnix - 30))
        {
            Report(onCompleted, true, "复用已缓存的 token。");
            yield break;
        }

        if (loginInProgress)
        {
            Report(onCompleted, false, "登录正在进行中，请稍后重试。");
            yield break;
        }

        loginInProgress = true;

        string url = baseUrl.TrimEnd('/') + "/auth/login";
        string body = BuildLoginBody();

        using (UnityWebRequest request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Accept", "application/json");
            request.timeout = Mathf.Max(1, Mathf.RoundToInt(requestTimeoutSeconds));

            if (logRequests)
            {
                Debug.Log("[RobotBackendMotionClient] POST " + url + "\n" + body, this);
            }

            yield return request.SendWebRequest();
            loginInProgress = false;

            string responseText = request.downloadHandler == null ? "" : request.downloadHandler.text;

            if (request.result != UnityWebRequest.Result.Success)
            {
                Report(onCompleted, false, "登录请求失败：" + request.error + FormatBody(responseText));
                yield break;
            }

            LoginResponse response = null;
            try
            {
                response = JsonUtility.FromJson<LoginResponse>(responseText);
            }
            catch (Exception exception)
            {
                Report(onCompleted, false, "登录返回解析失败：" + exception.Message + FormatBody(responseText));
                yield break;
            }

            if (response == null || response.code != 200 || response.data == null ||
                string.IsNullOrWhiteSpace(response.data.access_token))
            {
                string reason = response == null ? "无返回结构" : response.msg;
                Report(onCompleted, false, "登录失败：" + reason + FormatBody(responseText));
                yield break;
            }

            cachedToken = response.data.access_token;
            tokenExpireAtUnix = response.data.expire_in > 0
                ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() + response.data.expire_in
                : 0;

            Report(onCompleted, true, "登录成功，已获取 token。");
        }
    }

    private string BuildLoginBody()
    {
        LoginRequest payload = new LoginRequest
        {
            clientId = clientId,
            grantType = "password",
            tenantId = tenantId,
            username = userName,
            password = password,
            code = "",
            uuid = ""
        };

        return JsonUtility.ToJson(payload);
    }

    #endregion

    #region 签名

    private const string EmptyBodySha256 =
        "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static long NowUnixSeconds()
    {
        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (long)(DateTime.UtcNow - epoch).TotalSeconds;
    }

    private static string ComputeSha256Hex(byte[] value)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(value);
            StringBuilder hex = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }

            return hex.ToString();
        }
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

    #region DTO

    [Serializable]
    private class BackendEnvelope
    {
        public int code;
        public string msg;
    }

    [Serializable]
    private class LoginRequest
    {
        public string clientId;
        public string grantType;
        public string tenantId;
        public string username;
        public string password;
        public string code;
        public string uuid;
    }

    [Serializable]
    private class LoginResponse
    {
        public int code;
        public string msg;
        public LoginData data;
    }

    [Serializable]
    private class LoginData
    {
        public string access_token;
        public string refresh_token;
        public long expire_in;
    }

    #endregion
}

/// <summary>
/// Resources/RobotBackendConfig.json 对应的配置结构。
/// 修改 JSON 后重新进入 Play 模式即可生效。
/// </summary>
[Serializable]
public class RobotBackendSettings
{
    public string baseUrl = "http://203.176.92.165:8299";
    public string authMode = "BearerToken";
    public string bearerToken = "";
    public string userName = "";
    public string password = "";
    public string tenantId = "000000";
    public string clientId = "";
    public string robotImei = "B868892072574743";
    public string movePath = "/system/manual/{name}";
    public string chargePath = "/system/manual/charge";
    public string rotatePath = "/system/manual/rotate/{degree}";
    public string stopAllPath = "/system/RobotInitialize/stopAll/{robotId}";
    public string liftPath = "/system/upRelay/upLifting/{position}/{robotId}";
    public string forwardName = "forward";
    public string backwardName = "backward";
    public string turnLeftName = "left";
    public string turnRightName = "right";
    public bool useNumericDirection = false;
}
