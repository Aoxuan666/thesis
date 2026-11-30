using UnityEngine;
using UnityEngine.UI;

/// <summary>自动把其层级下新增的旧版 Text 升级为清晰的 SDF 显示。</summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class CrispUIEnhancer : MonoBehaviour
{
    [Min(0.1f)] public float rescanInterval = 0.5f;
    private float nextScanTime;

    private void OnEnable()
    {
        EnhanceNow();
    }

    private void LateUpdate()
    {
        if (Time.realtimeSinceStartup < nextScanTime) return;
        EnhanceNow();
    }

    [ContextMenu("刷新高清字体")]
    public void EnhanceNow()
    {
        nextScanTime = Time.realtimeSinceStartup + Mathf.Max(0.1f, rescanInterval);
        Text[] texts = GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            if (texts[i] != null && texts[i].GetComponent<CrispTextOverlay>() == null)
            {
                texts[i].gameObject.AddComponent<CrispTextOverlay>();
            }
        }
    }
}
