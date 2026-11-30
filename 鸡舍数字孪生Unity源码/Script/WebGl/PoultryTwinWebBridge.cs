using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Unity WebGL 场景与宿主 Web 后台之间的双向桥接层。
///
/// 设计目标：宿主页面只通过两个方法就能完全掌控场景。
///   Web -> Unity：unityInstance.SendMessage('PoultryTwinBridge', 'HandleCommand', jsonString)
///   Unity -> Web：window.addEventListener('message', ...) 收 { source:'poultry-twin', type, payload }
///
/// 为什么要一个统一入口 HandleCommand，而不是暴露一堆 SendMessage 方法：
/// SendMessage 只接受单个 string 参数，如果每个功能一个方法，前端要维护一张
/// 「方法名 -> 参数个数」的表，加功能就得改前端。统一走 JSON 之后，
/// 前端永远只调 HandleCommand 一个方法，新增命令不需要前端改结构。
///
/// 编辑器里同样可用：不会真的发 postMessage，而是打到 Console，
/// 并且能用 Inspector 上的调试命令框手动触发，不用每次都构建 WebGL 才能测。
/// </summary>
[DefaultExecutionOrder(-300)]
[DisallowMultipleComponent]
public class PoultryTwinWebBridge : MonoBehaviour
{
    // 宿主页面通过这个名字 SendMessage，改名要同步改前端。
    public const string BridgeObjectName = "PoultryTwinBridge";

    [Header("上报开关")]
    [Tooltip("机器人位姿变化上报。")]
    public bool pushRobotPose = true;
    [Tooltip("环境参数上报。")]
    public bool pushEnvironment = true;
    [Tooltip("异常统计变化上报。")]
    public bool pushAbnormalCounts = true;
    [Tooltip("任务状态变化上报。")]
    public bool pushTaskState = true;
    [Tooltip("四个固定监测点的数值上报（宿主后台已有数据源时可以关掉）。")]
    public bool pushMonitorPoints = false;
    [Tooltip("Unity 的 Warning/Error 日志转发给宿主页面，方便在浏览器控制台看。")]
    public bool forwardWarningLogs = true;

    [Header("节流（秒）")]
    [Tooltip("机器人位姿上报间隔，越小越平滑，但 WebGL 下建议不低于 0.1。")]
    public float robotPoseInterval = 0.2f;
    public float environmentInterval = 1f;
    public float monitorPointInterval = 2f;

    [Header("安全")]
    [Tooltip("校验宿主 origin。iframe 跨域嵌入时填宿主域名，例如 https://admin.example.com；留 * 表示不校验（仅建议开发期）。")]
    public string targetOrigin = "*";

    [Header("联动开关")]
    [Tooltip("允许宿主用 applyRobotPose 覆盖场景里机器人的位置。默认关，避免和 Unity 自己的位姿轮询打架。")]
    public bool allowWebPoseOverride = false;

    [Header("引用（留空则运行时自动查找）")]
    public PoultryTwinHUDController hud;
    public PoultryTwinHUDActions hudActions;
    public FixedMonitoringPointSystem pointSystem;
    public RobotSceneController sceneRobot;
    public CameraSwitcher cameraSwitcher;

    [Header("编辑器调试")]
    [Tooltip("在 Inspector 里填一段命令 JSON，右键组件选「执行调试命令」即可触发，不用构建 WebGL。")]
    public string debugCommand = "{\"action\":\"requestSnapshot\"}";

    public static PoultryTwinWebBridge Instance { get; private set; }

    private RobotMotionApiClient motionClient;
    private RobotBackendMotionClient backendMotionClient;

    private bool readySent;
    private float nextPoseTime;
    private float nextEnvironmentTime;
    private float nextMonitorTime;
    private float nextStateCheckTime;

    private bool hasLastPose;
    private Vector3 lastPose;
    private float lastHeading;

    private string lastAbnormalSignature = "";
    private string lastTaskSignature = "";
    private string lastEnvironmentSignature = "";

    private bool isEmitting;
    private bool loggedMissingHud;

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void PT_NotifyWeb(string type, string json, string targetOrigin);

    [DllImport("__Internal")]
    private static extern int PT_IsEmbedded();
#endif

    private void Awake()
    {
        Instance = this;
        gameObject.name = BridgeObjectName;
        ResolveReferences();
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        Application.logMessageReceived -= HandleUnityLog;
    }

    private void Start()
    {
        if (forwardWarningLogs)
        {
            Application.logMessageReceived += HandleUnityLog;
        }

        // 等一帧，确保 HUD / 监测点都在自己的 Start 里初始化完，再报 ready。
        StartCoroutine(SendReadyNextFrame());
    }

    private System.Collections.IEnumerator SendReadyNextFrame()
    {
        yield return null;
        yield return null;
        EmitReady();
        PushSnapshot();
    }

    private void Update()
    {
        if (!readySent)
        {
            return;
        }

        float now = Time.unscaledTime;

        if (pushRobotPose && now >= nextPoseTime)
        {
            nextPoseTime = now + Mathf.Max(0.05f, robotPoseInterval);
            PushRobotPose(false);
        }

        if (pushEnvironment && now >= nextEnvironmentTime)
        {
            nextEnvironmentTime = now + Mathf.Max(0.2f, environmentInterval);
            PushEnvironment(false);
        }

        if (pushMonitorPoints && now >= nextMonitorTime)
        {
            nextMonitorTime = now + Mathf.Max(0.5f, monitorPointInterval);
            PushMonitorPoints();
        }

        // 异常计数和任务状态是从 UI 文本里读出来的，每帧读会产生持续的字符串分配，
        // WebGL 下 GC 尖峰很容易看出来（画面一顿）。降到约 3Hz 完全够用。
        if (now >= nextStateCheckTime)
        {
            nextStateCheckTime = now + 0.3f;

            if (pushAbnormalCounts)
            {
                PushAbnormalCountsIfChanged();
            }

            if (pushTaskState)
            {
                PushTaskStateIfChanged();
            }
        }
    }

    // ==================================================================
    // 宿主 -> Unity：统一命令入口
    // ==================================================================

    /// <summary>
    /// 宿主页面的唯一命令入口。参数是一段 JSON：
    /// {"action":"move","direction":"forward"}
    /// </summary>
    public void HandleCommand(string json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return;
        }

        string action = WebBridgeJson.GetString(json, "action", "");
        if (string.IsNullOrEmpty(action))
        {
            SendAck("", false, "缺少 action 字段");
            return;
        }

        ResolveReferences();

        try
        {
            Dispatch(action.Trim(), json);
        }
        catch (Exception exception)
        {
            Debug.LogError("[WebBridge] 执行命令 " + action + " 失败：" + exception.Message);
            SendAck(action, false, exception.Message);
            Emit(WebBridgeEvents.Error, ToJson(new WebBridgeAckPayload
            {
                action = action,
                ok = false,
                message = exception.Message
            }));
        }
    }

    private void Dispatch(string action, string json)
    {
        switch (action)
        {
            case WebBridgeActions.Move:
                DoMove(json);
                break;

            case WebBridgeActions.Stop:
                DoStop();
                break;

            case WebBridgeActions.Charge:
                DoCharge();
                break;

            case WebBridgeActions.StartInspection:
                RequireActions().StartInspectionApi();
                SendAck(action, true, "开始巡检");
                break;

            case WebBridgeActions.StopInspection:
                RequireActions().StopInspectionApi();
                SendAck(action, true, "停止巡检");
                break;

            case WebBridgeActions.SelectAbnormalType:
                RequireHud().SelectAbnormalType(WebBridgeJson.GetInt(json, "option", 0));
                SendAck(action, true, "");
                break;

            case WebBridgeActions.LocateFirstAbnormal:
                RequireActions().LocateFirstAbnormal();
                SendAck(action, true, "");
                break;

            case WebBridgeActions.SwitchCamera:
                DoSwitchCamera(json);
                break;

            case WebBridgeActions.CameraMode:
                DoCameraMode(json);
                break;

            case WebBridgeActions.TogglePanel:
                DoTogglePanel(json);
                break;

            case WebBridgeActions.ExportAbnormal:
                RequireActions().ExportAbnormalExcel();
                SendAck(action, true, "已开始导出");
                break;

            case WebBridgeActions.SetLanguage:
                DoSetLanguage(json);
                break;

            case WebBridgeActions.ApplyEnvironment:
                DoApplyEnvironment(json);
                break;

            case WebBridgeActions.ApplyMonitorPoints:
                DoApplyMonitorPoints(json);
                break;

            case WebBridgeActions.ApplyRobotPose:
                DoApplyRobotPose(json);
                break;

            case WebBridgeActions.SetDemoMode:
                DoSetDemoMode(json);
                break;

            case WebBridgeActions.SetQuality:
                DoSetQuality(json);
                break;

            case WebBridgeActions.RequestSnapshot:
                PushSnapshot();
                SendAck(action, true, "");
                break;

            default:
                SendAck(action, false, "未支持的命令：" + action);
                break;
        }
    }

    private void DoMove(string json)
    {
        string direction = WebBridgeJson.GetString(json, "direction", "forward").ToLowerInvariant();

        // 模式切换：host 可以在不点 HUD 按钮的情况下切自动/手动。
        if (direction == "auto" || direction == "automatic")
        {
            RequireActions().ApplyRobotCommand("自动巡检");
            SendAck(WebBridgeActions.Move, true, "已切换自动巡检");
            return;
        }

        if (direction == "manual")
        {
            RequireActions().ApplyRobotCommand("手动控制");
            SendAck(WebBridgeActions.Move, true, "已切换手动控制");
            return;
        }

        string command;
        switch (direction)
        {
            case "forward":
            case "front":
            case "up":
            case "w":
            case "前进":
            case "1":
                command = "前进";
                break;

            case "backward":
            case "back":
            case "down":
            case "s":
            case "后退":
            case "2":
                command = "后退";
                break;

            case "left":
            case "a":
            case "左转":
            case "3":
                command = "左转";
                break;

            case "right":
            case "d":
            case "右转":
            case "4":
                command = "右转";
                break;

            case "stop":
            case "0":
                DoStop();
                return;

            default:
                SendAck(WebBridgeActions.Move, false, "未知方向：" + direction);
                return;
        }

        RequireActions().ApplyRobotCommand(command);
        SendAck(WebBridgeActions.Move, true, command);
    }

    private void DoStop()
    {
        if (backendMotionClient == null)
        {
            backendMotionClient = FindObjectOfType<RobotBackendMotionClient>();
        }

        if (backendMotionClient != null && backendMotionClient.HasCredentials)
        {
            backendMotionClient.SendStopAll();
            SendAck(WebBridgeActions.Stop, true, "已发送紧急停止");
            return;
        }

        // 没有后端通道时只能停掉缩放，没有可发的停止指令，明确告诉宿主而不是假装成功。
        SendAck(WebBridgeActions.Stop, false, "未配置后端控制通道，无法下发停止指令");
    }

    private void DoCharge()
    {
        if (motionClient == null)
        {
            motionClient = FindObjectOfType<RobotMotionApiClient>();
        }

        if (motionClient == null)
        {
            SendAck(WebBridgeActions.Charge, false, "场景里没有 RobotMotionApiClient");
            return;
        }

        motionClient.ReturnToChargingDock();
        SendAck(WebBridgeActions.Charge, true, "已发送回充指令");
    }

    private void DoSwitchCamera(string json)
    {
        if (cameraSwitcher == null)
        {
            cameraSwitcher = FindObjectOfType<CameraSwitcher>();
        }

        if (cameraSwitcher == null)
        {
            SendAck(WebBridgeActions.SwitchCamera, false, "场景里没有 CameraSwitcher");
            return;
        }

        string mode = WebBridgeJson.GetString(json, "mode", "");
        if (string.Equals(mode, "next", StringComparison.OrdinalIgnoreCase))
        {
            cameraSwitcher.SwitchNext();
            SendAck(WebBridgeActions.SwitchCamera, true, cameraSwitcher.GetCurrentCameraName());
            return;
        }

        string name = WebBridgeJson.GetString(json, "name", "");
        if (!string.IsNullOrEmpty(name))
        {
            bool found = cameraSwitcher.SwitchToName(name);
            SendAck(WebBridgeActions.SwitchCamera, found,
                found ? name : "没有名为 " + name + " 的相机");
            return;
        }

        int index = WebBridgeJson.GetInt(json, "index", -1);
        if (index >= 0)
        {
            bool ok = cameraSwitcher.SwitchTo(index);
            SendAck(WebBridgeActions.SwitchCamera, ok,
                ok ? cameraSwitcher.GetCurrentCameraName() : "相机索引越界");
            return;
        }

        cameraSwitcher.SwitchNext();
        SendAck(WebBridgeActions.SwitchCamera, true, cameraSwitcher.GetCurrentCameraName());
    }

    private void DoCameraMode(string json)
    {
        string mode = WebBridgeJson.GetString(json, "mode", "reset").ToLowerInvariant();
        PoultryTwinHUDActions actions = RequireActions();

        switch (mode)
        {
            case "follow":
            case "robot":
                actions.FollowRobot();
                break;
            case "overview":
            case "panorama":
                actions.Overview();
                break;
            default:
                actions.ResetView();
                break;
        }

        SendAck(WebBridgeActions.CameraMode, true, mode);
    }

    private void DoTogglePanel(string json)
    {
        string panel = WebBridgeJson.GetString(json, "panel", "").ToLowerInvariant();
        PoultryTwinHUDActions actions = RequireActions();

        switch (panel)
        {
            case "side":
                actions.ToggleSidePanels();
                break;
            case "abnormal":
            case "abnormallist":
                actions.ToggleAbnormalList();
                break;
            case "robot":
            case "robotcontrol":
                actions.ToggleRobotControl();
                break;
            case "trend":
            case "environment":
            case "environmenttrend":
                actions.ToggleEnvironmentTrend();
                break;
            case "alarm":
            case "alarmlist":
                actions.ShowAlarmList();
                break;
            default:
                SendAck(WebBridgeActions.TogglePanel, false, "未知面板：" + panel);
                return;
        }

        SendAck(WebBridgeActions.TogglePanel, true, panel);
    }

    private void DoSetLanguage(string json)
    {
        string lang = WebBridgeJson.GetString(json, "lang", "zh").ToLowerInvariant();
        PoultryTwinHUDLanguageSwitcher switcher = FindObjectOfType<PoultryTwinHUDLanguageSwitcher>();

        if (switcher == null)
        {
            SendAck(WebBridgeActions.SetLanguage, false, "场景里没有语言切换组件");
            return;
        }

        bool english = lang == "en" || lang == "english";
        switcher.ApplyLanguage(english
            ? PoultryTwinHUDLanguageSwitcher.Language.English
            : PoultryTwinHUDLanguageSwitcher.Language.Chinese);

        SendAck(WebBridgeActions.SetLanguage, true, english ? "English" : "中文");
    }

    private void DoApplyEnvironment(string json)
    {
        PoultryTwinHUDController controller = RequireHud();
        controller.ApplyEnvironment(
            WebBridgeJson.GetFloat(json, "temperature", 0f),
            WebBridgeJson.GetFloat(json, "humidity", 0f),
            WebBridgeJson.GetFloat(json, "co2", 0f),
            WebBridgeJson.GetFloat(json, "windSpeed", 0f),
            WebBridgeJson.GetFloat(json, "light", 0f),
            WebBridgeJson.GetFloat(json, "ammonia", 0f),
            WebBridgeJson.GetFloat(json, "pm10", 0f),
            WebBridgeJson.GetFloat(json, "tsp", 0f));

        SendAck(WebBridgeActions.ApplyEnvironment, true, "");
    }

    private void DoApplyMonitorPoints(string json)
    {
        if (pointSystem == null)
        {
            pointSystem = FindObjectOfType<FixedMonitoringPointSystem>();
        }

        if (pointSystem == null)
        {
            SendAck(WebBridgeActions.ApplyMonitorPoints, false, "场景里没有 FixedMonitoringPointSystem");
            return;
        }

        List<string> items = WebBridgeJson.GetObjectArray(json, "points");
        if (items.Count == 0)
        {
            // 也允许宿主直接发一条 {"action":"applyMonitorPoints","pointId":"P01",...}
            if (WebBridgeJson.HasKey(json, "pointId"))
            {
                items.Add(json);
            }
            else
            {
                SendAck(WebBridgeActions.ApplyMonitorPoints, false, "points 数组为空");
                return;
            }
        }

        int applied = 0;
        for (int i = 0; i < items.Count; i++)
        {
            MonitorPointSample sample = new MonitorPointSample
            {
                pointId = WebBridgeJson.GetString(items[i], "pointId", ""),
                pointName = WebBridgeJson.GetString(items[i], "pointName", ""),
                houseCode = WebBridgeJson.GetString(items[i], "houseCode", ""),
                syncTime = WebBridgeJson.GetString(items[i], "syncTime", ""),
                dataSource = "web"
            };

            if (string.IsNullOrEmpty(sample.pointId))
            {
                continue;
            }

            sample.temperature = WebBridgeJson.GetFloat(items[i], "temperature", float.NaN);
            sample.humidity = WebBridgeJson.GetFloat(items[i], "humidity", float.NaN);
            sample.co2 = WebBridgeJson.GetFloat(items[i], "co2", float.NaN);
            sample.ammonia = WebBridgeJson.GetFloat(items[i], "ammonia", float.NaN);

            if (sample.IsEmpty)
            {
                continue;
            }

            if (pointSystem.PushSample(sample))
            {
                applied++;
            }
        }

        SendAck(WebBridgeActions.ApplyMonitorPoints, applied > 0,
            "已应用 " + applied + "/" + items.Count + " 个监测点");
    }

    private void DoApplyRobotPose(string json)
    {
        if (!allowWebPoseOverride)
        {
            SendAck(WebBridgeActions.ApplyRobotPose, false,
                "allowWebPoseOverride 未开启，Unity 仍使用自己的位姿来源");
            return;
        }

        if (sceneRobot == null)
        {
            sceneRobot = FindObjectOfType<RobotSceneController>();
        }

        if (sceneRobot == null)
        {
            SendAck(WebBridgeActions.ApplyRobotPose, false, "场景里没有 RobotSceneController");
            return;
        }

        Vector3 position = new Vector3(
            WebBridgeJson.GetFloat(json, "x", 0f),
            WebBridgeJson.GetFloat(json, "y", sceneRobot.transform.position.y),
            WebBridgeJson.GetFloat(json, "z", 0f));

        sceneRobot.SetWorldPosition(position);

        float yaw = WebBridgeJson.GetFloat(json, "yaw", float.NaN);
        if (!float.IsNaN(yaw))
        {
            sceneRobot.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        SendAck(WebBridgeActions.ApplyRobotPose, true, "");
    }

    private void DoSetDemoMode(string json)
    {
        bool enabled = WebBridgeJson.GetBool(json, "enabled", false);

        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
        }

        if (hud != null)
        {
            hud.showDemoOnStart = enabled;
            if (enabled)
            {
                hud.SetDemoValues();
            }
        }

        if (pointSystem == null)
        {
            pointSystem = FindObjectOfType<FixedMonitoringPointSystem>();
        }

        if (pointSystem != null)
        {
            pointSystem.autoFillDemoDataOnStart = enabled;
            if (enabled)
            {
                pointSystem.FillDemoData();
            }
        }

        SendAck(WebBridgeActions.SetDemoMode, true, enabled ? "已开启演示数据" : "已关闭演示数据");
    }

    private void DoSetQuality(string json)
    {
        int level = WebBridgeJson.GetInt(json, "level", -1);
        if (level < 0)
        {
            SendAck(WebBridgeActions.SetQuality, false, "缺少 level");
            return;
        }

        int max = Mathf.Max(0, QualitySettings.names.Length - 1);
        int clamped = Mathf.Clamp(level, 0, max);
        QualitySettings.SetQualityLevel(clamped, true);

        SendAck(WebBridgeActions.SetQuality, true,
            "画质级别 " + clamped + "（共 " + (max + 1) + " 级）");
    }

    // ==================================================================
    // Unity -> 宿主：事件上报
    // ==================================================================

    private void EmitReady()
    {
        readySent = true;

        Emit(WebBridgeEvents.Ready, ToJson(new WebBridgeReadyPayload
        {
            app = "poultry-twin",
            productName = Application.productName,
            version = Application.version,
            sceneName = SceneManager.GetActiveScene().name,
            embedded = IsEmbedded(),
            actions = WebBridgeActions.All
        }));
    }

    /// <summary>请求一次全量快照。宿主页面初始化、切标签页回来、重连时调用。</summary>
    public void PushSnapshot()
    {
        PushRobotPose(true);
        PushEnvironment(true);
        PushAbnormalCountsIfChanged(true);
        PushTaskStateIfChanged(true);

        if (pushMonitorPoints)
        {
            PushMonitorPoints();
        }
    }

    private void PushRobotPose(bool force)
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
        }

        WebBridgeRobotPosePayload payload = new WebBridgeRobotPosePayload();

        if (hud != null && hud.TryGetLatestRobot(out PoultryTwinHUDController.RobotSnapshot snapshot) &&
            snapshot.hasData)
        {
            payload.robotId = snapshot.robotId;
            payload.x = snapshot.x;
            payload.y = snapshot.y;
            payload.heading = snapshot.heading;
            payload.hasHeading = snapshot.hasHeading;
            payload.speed = snapshot.speed;
            payload.hasData = true;

            // 位姿来自 SLAM 平面坐标，z 给 0，Unity 场景里的高度由场景自己决定。
            payload.z = 0f;
        }
        else if (sceneRobot != null)
        {
            Vector3 position = sceneRobot.WorldPosition;
            payload.x = position.x;
            payload.y = position.z;
            payload.heading = sceneRobot.transform.eulerAngles.y;
            payload.hasHeading = true;
            payload.hasData = false;
        }
        else
        {
            payload.hasData = false;
        }

        if (!force)
        {
            // 位姿没变化就不刷，省掉 WebGL 下不必要的 postMessage 开销。
            if (hasLastPose)
            {
                bool same = Mathf.Abs(payload.x - lastPose.x) < 0.001f &&
                            Mathf.Abs(payload.y - lastPose.y) < 0.001f &&
                            Mathf.Abs(Mathf.DeltaAngle(payload.heading, lastHeading)) < 0.05f;
                if (same)
                {
                    return;
                }
            }
        }

        hasLastPose = true;
        lastPose = new Vector3(payload.x, payload.y, 0f);
        lastHeading = payload.heading;

        Emit(WebBridgeEvents.RobotPose, ToJson(payload));
    }

    private void PushEnvironment(bool force)
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
        }

        if (hud == null || !hud.TryGetLatestEnvironment(out PoultryTwinHUDController.EnvironmentSnapshot snapshot))
        {
            return;
        }

        string signature = snapshot.hasData
            ? string.Format("{0:F2}|{1:F2}|{2:F1}|{3:F2}|{4:F1}|{5:F2}",
                snapshot.temperature, snapshot.humidity, snapshot.co2,
                snapshot.windSpeed, snapshot.light, snapshot.ammonia)
            : "empty";

        if (!force && signature == lastEnvironmentSignature)
        {
            return;
        }

        lastEnvironmentSignature = signature;

        Emit(WebBridgeEvents.Environment, ToJson(new WebBridgeEnvironmentPayload
        {
            temperature = snapshot.temperature,
            humidity = snapshot.humidity,
            co2 = snapshot.co2,
            windSpeed = snapshot.windSpeed,
            light = snapshot.light,
            ammonia = snapshot.ammonia,
            pm10 = snapshot.pm10,
            tsp = snapshot.tsp,
            hasData = snapshot.hasData
        }));
    }

    private void PushAbnormalCountsIfChanged(bool force = false)
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
            if (hud == null)
            {
                return;
            }
        }

        // HUD 没有暴露读取计数的接口，这里直接读它绑定的 Text，改动最小。
        int dead = ReadTextNumber(hud.deadCountText);
        int openMouth = ReadTextNumber(hud.openMouthCountText);
        int sound = ReadTextNumber(hud.soundCountText);
        int infrared = ReadTextNumber(hud.infraredCountText);
        int total = ReadTextNumber(hud.totalCountText);

        string signature = dead + "/" + openMouth + "/" + sound + "/" + infrared + "/" + total;
        if (!force && signature == lastAbnormalSignature)
        {
            return;
        }

        lastAbnormalSignature = signature;

        Emit(WebBridgeEvents.AbnormalCounts, ToJson(new WebBridgeAbnormalPayload
        {
            dead = dead,
            openMouth = openMouth,
            sound = sound,
            infrared = infrared,
            total = total > 0 ? total : dead + openMouth + sound + infrared
        }));
    }

    private void PushTaskStateIfChanged(bool force = false)
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
            if (hud == null)
            {
                return;
            }
        }

        string state = hud.taskStateText != null ? hud.taskStateText.text : "";
        string taskId = hud.taskIdText != null ? hud.taskIdText.text : "";
        string robotId = hud.robotIdText != null ? hud.robotIdText.text : "";

        string signature = state + "|" + taskId + "|" + robotId;
        if (!force && signature == lastTaskSignature)
        {
            return;
        }

        lastTaskSignature = signature;

        Emit(WebBridgeEvents.TaskState, ToJson(new WebBridgeTaskPayload
        {
            state = state,
            taskId = taskId,
            robotId = robotId,
            running = state.Contains("巡检") || state.Contains("运行")
        }));
    }

    private void PushMonitorPoints()
    {
        if (pointSystem == null)
        {
            pointSystem = FindObjectOfType<FixedMonitoringPointSystem>();
        }

        if (pointSystem == null)
        {
            return;
        }

        string[] ids = pointSystem.GetRegisteredPointIds();
        if (ids == null || ids.Length == 0)
        {
            return;
        }

        List<WebBridgeMonitorPointPayload> items = new List<WebBridgeMonitorPointPayload>(ids.Length);

        for (int i = 0; i < ids.Length; i++)
        {
            FixedMonitoringPoint point = pointSystem.GetPoint(ids[i]);
            if (point == null)
            {
                continue;
            }

            items.Add(new WebBridgeMonitorPointPayload
            {
                pointId = point.pointId,
                pointName = point.displayName,
                temperature = point.temperature,
                humidity = point.humidity,
                co2 = point.co2,
                ammonia = point.ammonia,
                state = point.state.ToString(),
                syncTime = point.lastSyncTime,
                hasData = point.hasData
            });
        }

        WebBridgeMonitorPointList list = new WebBridgeMonitorPointList
        {
            items = items.ToArray()
        };

        Emit(WebBridgeEvents.MonitorPoints, ToJson(list));
    }

    public void SendCameraChanged(int index, string cameraName)
    {
        Emit(WebBridgeEvents.CameraChanged, ToJson(new WebBridgeCameraPayload
        {
            index = index,
            name = cameraName
        }));
    }

    private void SendAck(string action, bool ok, string message)
    {
        Emit(WebBridgeEvents.Ack, ToJson(new WebBridgeAckPayload
        {
            action = action,
            ok = ok,
            message = message
        }));
    }

    private void HandleUnityLog(string condition, string stackTrace, LogType type)
    {
        if (isEmitting)
        {
            return;
        }

        if (type != LogType.Warning && type != LogType.Error && type != LogType.Exception)
        {
            return;
        }

        Emit(WebBridgeEvents.Log, ToJson(new WebBridgeLogPayload
        {
            level = type == LogType.Warning ? "warn" : "error",
            message = condition
        }));
    }

    // ==================================================================
    // 底层：序列化 + 发送
    // ==================================================================

    private static string ToJson(object payload)
    {
        return payload == null ? "{}" : JsonUtility.ToJson(payload);
    }

    private void Emit(string type, string json)
    {
        isEmitting = true;

        try
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            PT_NotifyWeb(type, json, string.IsNullOrEmpty(targetOrigin) ? "*" : targetOrigin);
#else
            // 编辑器 / 桌面端：没有 postMessage，打到 Console 便于验证命令是否走通。
            if (type != WebBridgeEvents.RobotPose && type != WebBridgeEvents.Environment)
            {
                Debug.Log("[WebBridge->Web] " + type + " " + json);
            }
#endif
        }
        finally
        {
            isEmitting = false;
        }
    }

    private bool IsEmbedded()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        return PT_IsEmbedded() == 1;
#else
        return false;
#endif
    }

    // ==================================================================
    // 辅助
    // ==================================================================

    /// <summary>
    /// 应用 Resources/WebBridgeConfig.json 里的配置。
    /// 由 WebBridgeBootstrap 在 AddComponent 之后立刻调用。
    ///
    /// 注意：必须在 Start 之前调用，forwardWarningLogs 才会在 Start 里正确订阅日志。
    /// </summary>
    public void ApplySettings(WebBridgeSettings settings)
    {
        if (settings == null)
        {
            return;
        }

        targetOrigin = string.IsNullOrEmpty(settings.targetOrigin) ? "*" : settings.targetOrigin;
        robotPoseInterval = Mathf.Max(0.05f, settings.robotPoseInterval);
        environmentInterval = Mathf.Max(0.2f, settings.environmentInterval);
        monitorPointInterval = Mathf.Max(0.5f, settings.monitorPointInterval);

        pushRobotPose = settings.pushRobotPose;
        pushEnvironment = settings.pushEnvironment;
        pushAbnormalCounts = settings.pushAbnormalCounts;
        pushTaskState = settings.pushTaskState;
        pushMonitorPoints = settings.pushMonitorPoints;
        forwardWarningLogs = settings.forwardWarningLogs;
        allowWebPoseOverride = settings.allowWebPoseOverride;
    }

    private void ResolveReferences()
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
        }
        if (hudActions == null)
        {
            hudActions = FindObjectOfType<PoultryTwinHUDActions>();
        }

        if (pointSystem == null)
        {
            pointSystem = FindObjectOfType<FixedMonitoringPointSystem>();
        }

        if (sceneRobot == null)
        {
            sceneRobot = FindObjectOfType<RobotSceneController>();
        }

        if (motionClient == null)
        {
            motionClient = FindObjectOfType<RobotMotionApiClient>();
        }
    }

    private PoultryTwinHUDController RequireHud()
    {
        if (hud == null)
        {
            hud = FindObjectOfType<PoultryTwinHUDController>();
        }

        if (hud == null)
        {
            if (!loggedMissingHud)
            {
                loggedMissingHud = true;
                Debug.LogWarning("[WebBridge] 场景里找不到 PoultryTwinHUDController，HUD 相关命令会失效。");
            }

            throw new InvalidOperationException("场景里没有 PoultryTwinHUDController");
        }

        return hud;
    }

    private PoultryTwinHUDActions RequireActions()
    {
        if (hudActions == null)
        {
            hudActions = FindObjectOfType<PoultryTwinHUDActions>();
        }

        if (hudActions == null)
        {
            throw new InvalidOperationException("场景里没有 PoultryTwinHUDActions");
        }

        return hudActions;
    }

    /// <summary>从 "5"、"共 5 只"、"--" 这类文本里取出第一个整数。</summary>
    private static int ReadTextNumber(UnityEngine.UI.Text text)
    {
        if (text == null || string.IsNullOrEmpty(text.text))
        {
            return 0;
        }

        string raw = text.text;
        int start = -1;

        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] >= '0' && raw[i] <= '9')
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return 0;
        }

        int end = start;
        while (end < raw.Length && raw[end] >= '0' && raw[end] <= '9')
        {
            end++;
        }

        int value;
        return int.TryParse(raw.Substring(start, end - start), out value) ? value : 0;
    }

    [ContextMenu("执行调试命令")]
    private void RunDebugCommand()
    {
        Debug.Log("[WebBridge] 执行调试命令：" + debugCommand);
        HandleCommand(debugCommand);
    }
}
