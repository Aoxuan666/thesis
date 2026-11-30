using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;

public class WebGLFirstLoadTimeReporter : MonoBehaviour
{
    [Tooltip("Show load time text on screen.")]
    public bool showOverlay = true;

    [Tooltip("How long the overlay stays visible.")]
    public float overlaySeconds = 12f;

    [Tooltip("Wait this many frames before reporting, so the first scene has rendered at least once.")]
    public int waitFrames = 2;

    private string message = "";
    private float hideAt = -1f;

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern double WebGLLoadTime_GetPageSeconds();
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureReporter()
    {
        if (FindObjectOfType<WebGLFirstLoadTimeReporter>() != null)
        {
            return;
        }

        GameObject reporter = new GameObject("WebGLFirstLoadTimeReporter");
        reporter.AddComponent<WebGLFirstLoadTimeReporter>();
    }

    private IEnumerator Start()
    {
        int frames = Mathf.Max(0, waitFrames);
        for (int i = 0; i < frames; i++)
        {
            yield return null;
        }

        float unityRuntimeSeconds = Time.realtimeSinceStartup;
#if UNITY_WEBGL && !UNITY_EDITOR
        double pageSeconds = WebGLLoadTime_GetPageSeconds();
        message = "WebGL first load: " + pageSeconds.ToString("F2") + " s"
            + " | Unity runtime: " + unityRuntimeSeconds.ToString("F2") + " s";
        Debug.Log("WebGL first load time from page navigation to Unity first rendered frames: " + pageSeconds.ToString("F3") + " s");
#else
        message = "Unity first scene ready: " + unityRuntimeSeconds.ToString("F2") + " s";
#endif
        hideAt = Time.unscaledTime + Mathf.Max(0f, overlaySeconds);
        Debug.Log(message);
    }

    private void OnGUI()
    {
        if (!showOverlay || string.IsNullOrEmpty(message) || Time.unscaledTime > hideAt)
        {
            return;
        }

        GUI.Box(new Rect(12f, 12f, 520f, 34f), message);
    }
}
