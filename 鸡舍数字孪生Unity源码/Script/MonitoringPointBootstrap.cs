using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 监测点系统的运行时看护。
///
/// 场景里 FixedMonitoringPointsGameObject 被整体关闭、组件 m_Enabled 也被关掉时，
/// Awake / OnEnable 一个都不会执行，配置里定义的 4 个点位就永远不会生成，
/// 屏幕上一个卡片都看不到，而且编辑器里不会有任何报错提示。
///
/// 这类「对象被关掉」的问题没法靠配置文件绕过，所以在场景加载后统一拉起来一次。
/// </summary>
public static class MonitoringPointBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void ActivateDormantSystem()
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject[] roots = scene.GetRootGameObjects();

        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == null)
            {
                continue;
            }

            // includeInactive = true，否则找不到处于关闭状态的宿主对象。
            FixedMonitoringPointSystem system =
                roots[i].GetComponentInChildren<FixedMonitoringPointSystem>(true);

            if (system == null)
            {
                continue;
            }

            if (!system.gameObject.activeSelf)
            {
                Debug.LogWarning(
                    "[监测点系统] 宿主对象「" + system.gameObject.name +
                    "」在场景里是关闭的，点位不会生成，已自动激活。",
                    system);
                system.gameObject.SetActive(true);
            }

            if (!system.enabled)
            {
                system.enabled = true;
                Debug.Log("[监测点系统] 组件原本被禁用，已启用。", system);
            }

            return;
        }

        Debug.LogWarning(
            "[监测点系统] 当前场景没有找到 FixedMonitoringPointSystem，不会有任何监测点卡片。");
    }
}
