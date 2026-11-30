using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public class RobotLocalPoseClient : MonoBehaviour
{
    [SerializeField] private string poseUrl = "http://192.168.12.1:1448/api/core/slam/v1/localization/pose";
    [SerializeField] private float pollingInterval = 0.15f;
    [SerializeField] private RobotMapLocator locator;

    private Coroutine pollingCoroutine;
    private bool requestInFlight;
    private RobotOpenApiClient statusClient;
    private float lastSuccessfulPoseTime = -10f;
    private bool hasLastPose;

    public void Configure(RobotMapLocator targetLocator)
    {
        locator = targetLocator;
    }

    private void Start()
    {
        ResolveReferences();
        StartPolling();
    }

    private void OnEnable()
    {
        if (!Application.isPlaying) return;
        ResolveReferences();
        StartPolling();
    }

    private void ResolveReferences()
    {
        if (locator == null) locator = FindObjectOfType<RobotMapLocator>();
        if (statusClient == null) statusClient = GetComponent<RobotOpenApiClient>();
    }

    private void StartPolling()
    {
        if (pollingCoroutine == null && locator != null)
        {
            pollingCoroutine = StartCoroutine(PollingLoop());
        }
    }

    private IEnumerator PollingLoop()
    {
        WaitForSeconds wait = new WaitForSeconds(pollingInterval);
        while (true)
        {
            yield return RequestPose();
            yield return wait;
        }
    }

    private IEnumerator RequestPose()
    {
        if (requestInFlight || locator == null) yield break;
        requestInFlight = true;

        using (UnityWebRequest request = UnityWebRequest.Get(poseUrl))
        {
            request.timeout = 2;
            request.SetRequestHeader("Accept", "application/json");
            yield return request.SendWebRequest();

            if (request.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    LocalPose pose = JsonUtility.FromJson<LocalPose>(request.downloadHandler.text);
                    if (!hasLastPose)
                    {
                        locator.SetRobotPoseInstant(pose.x, pose.y, pose.yaw, true);
                        hasLastPose = true;
                    }
                    else
                    {
                        locator.UpdateRobotPoseLowLatency(pose.x, pose.y, pose.yaw, 0.12f);
                    }
                    lastSuccessfulPoseTime = Time.unscaledTime;
                    if (statusClient != null) statusClient.updateLocatorFromStatusApi = false;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("机器人本机位姿解析失败：" + exception.Message);
                }
            }
            else if (statusClient != null && Time.unscaledTime - lastSuccessfulPoseTime > 1f)
            {
                statusClient.updateLocatorFromStatusApi = true;
            }

            requestInFlight = false;
        }
    }

    private void OnDisable()
    {
        if (pollingCoroutine != null)
        {
            StopCoroutine(pollingCoroutine);
            pollingCoroutine = null;
        }
        requestInFlight = false;
    }

    [Serializable]
    private class LocalPose
    {
        public float x;
        public float y;
        public float z;
        public float yaw;
        public float pitch;
        public float roll;
    }
}
