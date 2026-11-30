using System;

/// <summary>
/// Resources/WebBridgeConfig.json 的结构。
///
/// 为什么需要配置文件：桥接组件是运行时自动 AddComponent 挂上去的，
/// Inspector 上的改动不会保存到场景里（组件本身不存在于场景文件中）。
/// 所以可配置项全部走这个 JSON，改完重新进 Play 就生效。
/// </summary>
[Serializable]
public class WebBridgeSettings
{
    /// <summary>总开关。关掉后不会自动创建桥接组件，场景行为与之前完全一致。</summary>
    public bool enabled = true;

    /// <summary>
    /// 校验宿主 origin。填宿主域名（如 https://admin.example.com）比 * 安全；
    /// 留 * 表示不校验，仅建议开发期使用。
    /// </summary>
    public string targetOrigin = "*";

    /// <summary>机器人位姿上报间隔（秒）。0.2 ≈ 5Hz，肉眼看已经流畅。</summary>
    public float robotPoseInterval = 0.2f;

    /// <summary>环境参数上报间隔（秒）。</summary>
    public float environmentInterval = 1f;

    /// <summary>监测点数值上报间隔（秒），仅在 pushMonitorPoints 打开时生效。</summary>
    public float monitorPointInterval = 2f;

    public bool pushRobotPose = true;
    public bool pushEnvironment = true;
    public bool pushAbnormalCounts = true;
    public bool pushTaskState = true;

    /// <summary>
    /// 上报四个固定监测点的数值。
    /// 如果宿主后台自己就是数据源头，打开会有回环，默认关。
    /// </summary>
    public bool pushMonitorPoints = false;

    /// <summary>把 Unity 的 Warning/Error 转发到浏览器控制台。</summary>
    public bool forwardWarningLogs = true;

    /// <summary>
    /// 允许宿主用 applyRobotPose 覆盖场景里机器人的位置。
    /// 默认关：Unity 自己已经在轮询位姿，两边同时写会抖动。
    /// </summary>
    public bool allowWebPoseOverride = false;

    /// <summary>启动时打印一份桥接配置摘要，方便排查宿主连不上的问题。</summary>
    public bool logOnStart = true;
}
