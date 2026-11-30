using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class RobotMotionApiClient : MonoBehaviour
{
    public enum GoHomeState
    {
        Idle,
        Creating,
        Returning,
        Succeeded,
        Failed,
        Aborted
    }

    public enum MotionChannel
    {
        LocalOnly,
        BackendOnly,
        Auto
    }

    [SerializeField] private string baseUrl = "http://192.168.12.1:1448";

    [Header("传输通道")]
    [Tooltip("LocalOnly：只走底盘 192.168.12.1:1448；BackendOnly：只走后端转发；Auto：先本地，本地不可达时自动切后端。")]
    [SerializeField] private MotionChannel channel = MotionChannel.Auto;

    [Tooltip("后端转发客户端。留空时会在运行时自动查找，找不到就挂一个到当前物体上。")]
    [SerializeField] private RobotBackendMotionClient backendClient;

    [Tooltip("Auto 模式下本地通道失败后，间隔多少秒再尝试本地通道。")]
    [SerializeField] private float localRetryCooldownSeconds = 30f;

    private bool localChannelUnavailable;
    private float nextLocalRetryTime;

    public MotionChannel Channel
    {
        get { return channel; }
        set { channel = value; }
    }

    /// <summary>当前时刻是否走后端转发通道。</summary>
    public bool IsUsingBackendChannel
    {
        get
        {
            if (channel == MotionChannel.BackendOnly)
            {
                return true;
            }

            if (channel == MotionChannel.LocalOnly)
            {
                return false;
            }

            return localChannelUnavailable;
        }
    }

    [Header("返回充电桩")]
    [SerializeField, Range(0, 2)] private int goHomeMoveMode = 0;
    [SerializeField, Min(0)] private int chargingRetryCount = 3;
    [SerializeField] private bool backToLandingAfterDockFailure = true;
    [SerializeField, Min(0.2f)] private float actionStatusPollInterval = 1f;
    [SerializeField, Min(1)] private int maxStatusRequestFailures = 5;

    public int LastActionId { get; private set; } = -1;
    public string LastActionStatusJson { get; private set; } = string.Empty;
    public bool IsCreatingAction { get; private set; }
    public bool IsReturningHome { get; private set; }
    public GoHomeState CurrentGoHomeState { get; private set; } = GoHomeState.Idle;
    public string LastGoHomeMessage { get; private set; } = string.Empty;

    public event Action<GoHomeState, string> GoHomeStateChanged;

    private float nextMoveAllowedTime;

    public void MoveForward()
    {
        SendMoveCommand(0);
    }

    public void MoveBackward()
    {
        SendMoveCommand(1);
    }

    public void TurnRight()
    {
        SendMoveCommand(2);
    }

    public void TurnLeft()
    {
        SendMoveCommand(3);
    }

    /// <summary>0=前进 1=后退 2=右转 3=左转。</summary>
    private void SendMoveCommand(int direction)
    {
        if (ShouldRouteToBackend())
        {
            if (Time.unscaledTime < nextMoveAllowedTime)
            {
                return;
            }

            nextMoveAllowedTime = Time.unscaledTime + 0.65f;

            RobotBackendMotionClient backend = ResolveBackend();
            if (backend == null)
            {
                Debug.LogError("机器人控制：需要走后端通道，但没有找到 RobotBackendMotionClient。", this);
                return;
            }

            backend.SendMove(direction);
            return;
        }

        StartCoroutine(CreateMoveAction(direction));
    }

    private bool ShouldRouteToBackend()
    {
        if (channel == MotionChannel.LocalOnly)
        {
            return false;
        }

        if (channel == MotionChannel.BackendOnly)
        {
            return true;
        }

        if (localChannelUnavailable && Time.unscaledTime >= nextLocalRetryTime)
        {
            localChannelUnavailable = false;
        }

        return localChannelUnavailable;
    }

    private RobotBackendMotionClient ResolveBackend()
    {
        if (backendClient != null)
        {
            return backendClient;
        }

        backendClient = GetComponent<RobotBackendMotionClient>();
        if (backendClient == null)
        {
            backendClient = FindObjectOfType<RobotBackendMotionClient>();
        }

        if (backendClient == null)
        {
            backendClient = gameObject.AddComponent<RobotBackendMotionClient>();
        }

        return backendClient;
    }

    private void MarkLocalChannelUnavailable(string reason)
    {
        localChannelUnavailable = true;
        nextLocalRetryTime = Time.unscaledTime + Mathf.Max(5f, localRetryCooldownSeconds);
        Debug.LogWarning(
            "机器人控制：底盘本地接口不可用（" + reason + "），改为走后端转发，" +
            Mathf.Max(5f, localRetryCooldownSeconds) + " 秒后再试本地通道。",
            this
        );
    }

    public void GetActionStatus(int actionId)
    {
        StartCoroutine(RequestActionStatus(actionId));
    }

    public void ReturnToChargingDock()
    {
        if (IsReturningHome || IsCreatingAction)
        {
            Debug.LogWarning("机器人已有运动动作正在提交或执行，请勿重复发起回充。", this);
            return;
        }

        if (ShouldRouteToBackend())
        {
            SendChargeViaBackend();
            return;
        }

        StartCoroutine(CreateGoHomeAction());
    }

    private void SendChargeViaBackend()
    {
        RobotBackendMotionClient backend = ResolveBackend();
        if (backend == null)
        {
            Debug.LogError("返回充电：需要走后端通道，但没有找到 RobotBackendMotionClient。", this);
            return;
        }

        IsReturningHome = true;
        SetGoHomeState(GoHomeState.Creating, "正在通过后端下发返回充电桩");

        backend.SendCharge((success, message) =>
        {
            if (success)
            {
                FinishGoHome(GoHomeState.Returning, "已通过后端下发回充：" + message);
            }
            else
            {
                FinishGoHome(GoHomeState.Failed, "后端下发回充失败：" + message);
            }
        });
    }

    private IEnumerator CreateMoveAction(int direction)
    {
        if (IsReturningHome || IsCreatingAction || Time.unscaledTime < nextMoveAllowedTime) yield break;
        IsCreatingAction = true;
        nextMoveAllowedTime = Time.unscaledTime + 0.65f;

        MoveActionRequest payload = new MoveActionRequest
        {
            action_name = "slamtec.agent.actions.MoveByAction",
            options = new MoveActionOptions
            {
                direction = direction,
                duration = 800,
                move_options = new MoveOptions
                {
                    mode = 0,
                    flags = Array.Empty<string>(),
                    yaw = 0f,
                    acceptable_precision = 0.1f,
                    fail_retry_count = 0,
                    speed_ratio = 0.1f
                }
            }
        };

        string json = JsonUtility.ToJson(payload);
        using (UnityWebRequest request = new UnityWebRequest(BuildUrl("/api/core/motion/v1/actions"), UnityWebRequest.kHttpVerbPOST))
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Accept", "application/json");

            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                if (channel == MotionChannel.Auto)
                {
                    RobotBackendMotionClient backend = ResolveBackend();
                    if (backend != null && backend.HasCredentials)
                    {
                        IsCreatingAction = false;
                        MarkLocalChannelUnavailable(request.error);
                        backend.SendMove(direction);
                        yield break;
                    }
                }

                Debug.LogError("机器人运动请求失败：" + request.error + "\n" + request.downloadHandler.text);
                IsCreatingAction = false;
                yield break;
            }

            MoveActionResponse response;
            string parseError;
            if (!TryParseActionResponse(request.downloadHandler.text, out response, out parseError) ||
                response.action_id <= 0)
            {
                Debug.LogError("机器人运动响应无效：" + parseError + FormatResponse(request.downloadHandler.text));
                IsCreatingAction = false;
                yield break;
            }

            LastActionId = response.action_id;
            IsCreatingAction = false;
            Debug.Log("机器人运动动作已创建，action_id=" + LastActionId + "，direction=" + direction);
        }
    }

    private IEnumerator CreateGoHomeAction()
    {
        IsCreatingAction = true;
        IsReturningHome = true;
        SetGoHomeState(GoHomeState.Creating, "正在提交返回充电桩动作");

        GoHomeActionRequest payload = new GoHomeActionRequest
        {
            action_name = "slamtec.agent.actions.GoHomeAction",
            options = new GoHomeActionOptions
            {
                gohome_options = new GoHomeOptions
                {
                    flags = "dock",
                    back_to_landing = backToLandingAfterDockFailure,
                    charging_retry_count = Mathf.Max(0, chargingRetryCount),
                    move_options = new GoHomeMoveOptions
                    {
                        mode = Mathf.Clamp(goHomeMoveMode, 0, 2)
                    }
                }
            }
        };

        string json = JsonUtility.ToJson(payload);
        using (UnityWebRequest request = CreateJsonPostRequest("/api/core/motion/v1/actions", json))
        {
            request.timeout = 10;
            yield return request.SendWebRequest();
            IsCreatingAction = false;

            string responseJson = GetResponseText(request);
            if (request.result != UnityWebRequest.Result.Success)
            {
                IsCreatingAction = false;

                if (channel == MotionChannel.Auto)
                {
                    RobotBackendMotionClient backend = ResolveBackend();
                    if (backend != null && backend.HasCredentials)
                    {
                        MarkLocalChannelUnavailable(request.error);
                        SendChargeViaBackend();
                        yield break;
                    }
                }

                FinishGoHome(
                    GoHomeState.Failed,
                    "返回充电桩动作创建失败：" + request.error + FormatResponse(responseJson)
                );
                yield break;
            }

            MoveActionResponse response;
            string parseError;
            if (!TryParseActionResponse(responseJson, out response, out parseError) || response.action_id <= 0)
            {
                FinishGoHome(
                    GoHomeState.Failed,
                    "回充响应无效：" + parseError + FormatResponse(responseJson)
                );
                yield break;
            }

            LastActionId = response.action_id;
            LastActionStatusJson = responseJson;
            SetGoHomeState(GoHomeState.Returning, "正在返回充电桩");
            Debug.Log("返回充电桩动作已创建，action_id=" + LastActionId, this);
        }

        yield return MonitorGoHomeAction(LastActionId);
    }

    private IEnumerator MonitorGoHomeAction(int actionId)
    {
        int consecutiveFailures = 0;
        WaitForSecondsRealtime wait = new WaitForSecondsRealtime(Mathf.Max(0.2f, actionStatusPollInterval));

        while (IsReturningHome && LastActionId == actionId)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(BuildUrl("/api/core/motion/v1/actions/" + actionId)))
            {
                request.SetRequestHeader("Accept", "application/json");
                request.timeout = 10;
                yield return request.SendWebRequest();

                string responseJson = GetResponseText(request);
                if (request.result != UnityWebRequest.Result.Success)
                {
                    consecutiveFailures++;
                    Debug.LogWarning(
                        "查询回充动作状态失败（" + consecutiveFailures + "/" + maxStatusRequestFailures + "）：" +
                        request.error + FormatResponse(responseJson),
                        this
                    );

                    if (consecutiveFailures >= Mathf.Max(1, maxStatusRequestFailures))
                    {
                        FinishGoHome(GoHomeState.Failed, "连续查询回充状态失败，动作实际状态未知");
                        yield break;
                    }
                }
                else
                {
                    consecutiveFailures = 0;
                    LastActionStatusJson = responseJson;
                    MoveActionResponse response;
                    string parseError;
                    if (!TryParseActionResponse(responseJson, out response, out parseError) || response.state == null)
                    {
                        FinishGoHome(
                            GoHomeState.Failed,
                            "无法解析回充动作状态：" + parseError + FormatResponse(responseJson)
                        );
                        yield break;
                    }

                    if (response.state.status == 4)
                    {
                        if (response.state.result == 0)
                        {
                            FinishGoHome(GoHomeState.Succeeded, "机器人已返回充电桩");
                        }
                        else if (response.state.result == -2)
                        {
                            FinishGoHome(GoHomeState.Aborted, "返回充电桩动作已取消");
                        }
                        else
                        {
                            string reason = string.IsNullOrWhiteSpace(response.state.reason)
                                ? "未提供失败原因"
                                : response.state.reason;
                            FinishGoHome(GoHomeState.Failed, "返回充电桩失败：" + reason);
                        }

                        yield break;
                    }

                    SetGoHomeState(
                        GoHomeState.Returning,
                        string.IsNullOrWhiteSpace(response.stage)
                            ? "正在返回充电桩"
                            : "正在返回充电桩：" + response.stage
                    );
                }
            }

            yield return wait;
        }
    }

    private IEnumerator RequestActionStatus(int actionId)
    {
        using (UnityWebRequest request = UnityWebRequest.Get(BuildUrl("/api/core/motion/v1/actions/" + actionId)))
        {
            request.SetRequestHeader("Accept", "application/json");
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("查询机器人动作状态失败：" + request.error + "\n" + request.downloadHandler.text);
                yield break;
            }

            LastActionStatusJson = request.downloadHandler.text;
            Debug.Log("机器人动作状态，action_id=" + actionId + "：" + LastActionStatusJson);
        }
    }

    private string BuildUrl(string path)
    {
        return baseUrl.TrimEnd('/') + path;
    }

    private UnityWebRequest CreateJsonPostRequest(string path, string json)
    {
        UnityWebRequest request = new UnityWebRequest(BuildUrl(path), UnityWebRequest.kHttpVerbPOST);
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        request.SetRequestHeader("Accept", "application/json");
        return request;
    }

    private void FinishGoHome(GoHomeState state, string message)
    {
        IsCreatingAction = false;
        IsReturningHome = false;
        SetGoHomeState(state, message);

        if (state == GoHomeState.Succeeded)
        {
            Debug.Log(message, this);
        }
        else
        {
            Debug.LogWarning(message, this);
        }
    }

    private void SetGoHomeState(GoHomeState state, string message)
    {
        CurrentGoHomeState = state;
        LastGoHomeMessage = message ?? string.Empty;
        GoHomeStateChanged?.Invoke(CurrentGoHomeState, LastGoHomeMessage);
    }

    private static string GetResponseText(UnityWebRequest request)
    {
        return request.downloadHandler == null ? string.Empty : request.downloadHandler.text;
    }

    private static string FormatResponse(string responseJson)
    {
        return string.IsNullOrWhiteSpace(responseJson) ? string.Empty : "\n" + responseJson;
    }

    private static bool TryParseActionResponse(
        string responseJson,
        out MoveActionResponse response,
        out string error)
    {
        response = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(responseJson))
        {
            error = "响应内容为空";
            return false;
        }

        try
        {
            response = JsonUtility.FromJson<MoveActionResponse>(responseJson);
        }
        catch (Exception exception)
        {
            error = "JSON 格式错误（" + exception.Message + "）";
            return false;
        }

        if (response == null)
        {
            error = "JSON 中没有动作数据";
            return false;
        }

        return true;
    }

    [Serializable]
    private class MoveActionRequest
    {
        public string action_name;
        public MoveActionOptions options;
    }

    [Serializable]
    private class MoveActionOptions
    {
        public int direction;
        public int duration;
        public MoveOptions move_options;
    }

    [Serializable]
    private class MoveOptions
    {
        public int mode;
        public string[] flags;
        public float yaw;
        public float acceptable_precision;
        public int fail_retry_count;
        public float speed_ratio;
    }

    [Serializable]
    private class GoHomeActionRequest
    {
        public string action_name;
        public GoHomeActionOptions options;
    }

    [Serializable]
    private class GoHomeActionOptions
    {
        public GoHomeOptions gohome_options;
    }

    [Serializable]
    private class GoHomeOptions
    {
        public string flags;
        public bool back_to_landing;
        public int charging_retry_count;
        public GoHomeMoveOptions move_options;
    }

    [Serializable]
    private class GoHomeMoveOptions
    {
        public int mode;
    }

    [Serializable]
    private class MoveActionResponse
    {
        public int action_id;
        public string action_name;
        public string stage;
        public MoveActionState state;
    }

    [Serializable]
    private class MoveActionState
    {
        public string reason;
        public int result;
        public int status;
    }
}
