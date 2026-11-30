using UnityEngine;

/// <summary>
/// 桥接层的自动挂载器。
///
/// 目的：嵌进 Web 后台时，Unity 工程这边不需要手动往场景里拖任何组件，
/// 打开有 HUD 的场景就会自动带上桥接能力。这样「把项目交给别人部署」
/// 这一步不会因为漏挂组件而失败。
///
/// 判断条件：场景里有 PoultryTwinHUDController 才挂。
/// 其它场景（例如 SampleScene 或者只做模型预览的场景）保持原样不受影响。
/// </summary>
public static class WebBridgeBootstrap
{
    public const string ConfigResourcePath = "WebBridgeConfig";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoCreate()
    {
        if (Object.FindObjectOfType<PoultryTwinWebBridge>() != null)
        {
            return;
        }

        // 不是数字孪生场景，不插手。
        if (Object.FindObjectOfType<PoultryTwinHUDController>() == null)
        {
            return;
        }

        WebBridgeSettings settings = LoadSettings();

        if (settings != null && !settings.enabled)
        {
            Debug.Log("[WebBridge] WebBridgeConfig.json 里 enabled=false，跳过挂载。");
            return;
        }

        GameObject host = new GameObject(PoultryTwinWebBridge.BridgeObjectName);
        PoultryTwinWebBridge bridge = host.AddComponent<PoultryTwinWebBridge>();

        if (settings != null)
        {
            bridge.ApplySettings(settings);
        }

        if (settings == null || settings.logOnStart)
        {
            Debug.Log("[WebBridge] 已自动挂载桥接层。宿主调用方式：" +
                      "SendMessage('" + PoultryTwinWebBridge.BridgeObjectName + "', 'HandleCommand', json)");
        }
    }

    /// <summary>读取 Resources/WebBridgeConfig.json。文件不存在时返回 null，走组件默认值。</summary>
    public static WebBridgeSettings LoadSettings()
    {
        TextAsset asset = Resources.Load<TextAsset>(ConfigResourcePath);
        if (asset == null || string.IsNullOrEmpty(asset.text))
        {
            return null;
        }

        try
        {
            WebBridgeSettings settings = JsonUtility.FromJson<WebBridgeSettings>(asset.text);
            if (settings == null)
            {
                Debug.LogWarning("[WebBridge] 配置文件解析结果为空，使用默认配置。");
                return null;
            }

            return settings;
        }
        catch (System.Exception exception)
        {
            Debug.LogError("[WebBridge] 解析 WebBridgeConfig.json 失败：" + exception.Message);
            return null;
        }
    }
}
