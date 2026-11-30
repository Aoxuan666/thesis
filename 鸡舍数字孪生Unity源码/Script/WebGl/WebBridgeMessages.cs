using System;

/// <summary>
/// Unity 上报给宿主页面（Web 后台）的事件负载定义。
///
/// 全部用 [Serializable] class + public 字段，因为 JsonUtility 只认这种结构：
/// 不支持属性、不支持字典、不支持顶层数组。数组要包一层对象。
/// </summary>
public static class WebBridgeEvents
{
    // ---- 事件名常量：Unity 与前端共用，改名两边都要动 ----
    public const string Ready = "ready";
    public const string Snapshot = "snapshot";
    public const string RobotPose = "robot-pose";
    public const string AbnormalCounts = "abnormal-counts";
    public const string Environment = "environment";
    public const string TaskState = "task-state";
    public const string MonitorPoints = "monitor-points";
    public const string CameraChanged = "camera-changed";
    public const string Ack = "ack";
    public const string Log = "log";
    public const string Error = "error";
}

/// <summary>
/// 桥接层支持的所有命令。前端可以用 ready 事件里的 actions 字段做能力自检，
/// 版本不一致时能直接看出来而不是静默失败。
/// </summary>
public static class WebBridgeActions
{
    public const string Move = "move";
    public const string Stop = "stop";
    public const string Charge = "charge";
    public const string StartInspection = "startInspection";
    public const string StopInspection = "stopInspection";
    public const string SelectAbnormalType = "selectAbnormalType";
    public const string LocateFirstAbnormal = "locateFirstAbnormal";
    public const string SwitchCamera = "switchCamera";
    public const string CameraMode = "cameraMode";
    public const string TogglePanel = "togglePanel";
    public const string ExportAbnormal = "exportAbnormal";
    public const string SetLanguage = "setLanguage";
    public const string ApplyEnvironment = "applyEnvironment";
    public const string ApplyMonitorPoints = "applyMonitorPoints";
    public const string ApplyRobotPose = "applyRobotPose";
    public const string SetDemoMode = "setDemoMode";
    public const string SetQuality = "setQuality";
    public const string RequestSnapshot = "requestSnapshot";

    public static readonly string[] All =
    {
        Move, Stop, Charge, StartInspection, StopInspection,
        SelectAbnormalType, LocateFirstAbnormal, SwitchCamera, CameraMode,
        TogglePanel, ExportAbnormal, SetLanguage, ApplyEnvironment,
        ApplyMonitorPoints, ApplyRobotPose, SetDemoMode, SetQuality,
        RequestSnapshot
    };
}

[Serializable]
public class WebBridgeReadyPayload
{
    public string app = "poultry-twin";
    public string productName = "";
    public string version = "";
    public string sceneName = "";
    public bool embedded;
    public string[] actions;
}

[Serializable]
public class WebBridgeRobotPosePayload
{
    public string robotId = "";
    public float x;
    public float y;
    public float z;
    public float heading;
    public float speed;
    public bool hasHeading;
    public bool hasData;
}

[Serializable]
public class WebBridgeAbnormalPayload
{
    public int dead;
    public int openMouth;
    public int sound;
    public int infrared;
    public int total;
}

[Serializable]
public class WebBridgeEnvironmentPayload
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

[Serializable]
public class WebBridgeTaskPayload
{
    public string state = "";
    public string taskId = "";
    public string robotId = "";
    public bool running;
    public float elapsedSeconds;
}

[Serializable]
public class WebBridgeCameraPayload
{
    public int index;
    public string name = "";
}

[Serializable]
public class WebBridgeAckPayload
{
    public string action = "";
    public bool ok;
    public string message = "";
}

[Serializable]
public class WebBridgeLogPayload
{
    public string level = "log";
    public string message = "";
}

[Serializable]
public class WebBridgeMonitorPointPayload
{
    public string pointId = "";
    public string pointName = "";
    public float temperature;
    public float humidity;
    public float co2;
    public float ammonia;
    public string state = "";
    public string syncTime = "";
    public bool hasData;
}

[Serializable]
public class WebBridgeMonitorPointList
{
    public WebBridgeMonitorPointPayload[] items;
}
