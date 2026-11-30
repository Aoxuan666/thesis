using System;
using UnityEngine;

/// <summary>
/// 多相机切换器。
///
/// 原来的实现只有 Z 键轮切，且切换方法是 private，
/// 外部脚本（例如 Web 桥接层）没法调用。这里补上公开接口，
/// 让「网页上点一下切到俯视相机」成为可能。
///
/// 保持 cameras 数组字段名不变，场景里已经拖好的引用不会丢。
/// </summary>
public class CameraSwitcher : MonoBehaviour
{
    [Tooltip("按顺序排列的相机，索引 0 会在开始时启用。")]
    public Camera[] cameras;

    [Tooltip("允许用 Z 键在编辑器/独立播放时轮切相机。WebGL 嵌入时建议关掉，避免和宿主页面快捷键冲突。")]
    public bool enableKeyboardShortcut = true;

    [Tooltip("切换时通知 Web 桥接层（如果场景里有的话）。")]
    public bool notifyWebBridge = true;

    private int currentCameraIndex;

    /// <summary>相机切换后触发：(索引, 相机名)。</summary>
    public event Action<int, string> onCameraChanged;

    public int CurrentIndex
    {
        get { return currentCameraIndex; }
    }

    public int Count
    {
        get { return cameras == null ? 0 : cameras.Length; }
    }

    private void Start()
    {
        if (cameras == null || cameras.Length == 0)
        {
            Debug.LogWarning("[CameraSwitcher] Inspector 里没有配置相机数组。", this);
            return;
        }

        // 原逻辑只保证索引 0 启用，其它全关。这里做同样的初始化，
        // 但如果某台相机本来就是唯一启用的，保留它，避免把场景里手调的状态冲掉。
        int activeIndex = FindExistingActiveIndex();
        if (activeIndex < 0)
        {
            activeIndex = 0;
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] != null)
                {
                    cameras[i].enabled = i == 0;
                }
            }
        }

        currentCameraIndex = activeIndex;
    }

    private void Update()
    {
        if (!enableKeyboardShortcut)
        {
            return;
        }

        if (Input.GetKeyDown(KeyCode.Z))
        {
            SwitchNext();
        }
    }

    /// <summary>切到指定索引。返回是否切换成功。</summary>
    public bool SwitchTo(int index)
    {
        if (cameras == null || cameras.Length == 0)
        {
            return false;
        }

        if (index < 0 || index >= cameras.Length || cameras[index] == null)
        {
            return false;
        }

        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null)
            {
                cameras[i].enabled = i == index;
            }
        }

        currentCameraIndex = index;
        NotifyChanged();
        return true;
    }

    /// <summary>按名字切换（忽略大小写）。</summary>
    public bool SwitchToName(string cameraName)
    {
        if (cameras == null || string.IsNullOrEmpty(cameraName))
        {
            return false;
        }

        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null &&
                string.Equals(cameras[i].name, cameraName, StringComparison.OrdinalIgnoreCase))
            {
                return SwitchTo(i);
            }
        }

        return false;
    }

    /// <summary>切到下一台（循环）。</summary>
    public void SwitchNext()
    {
        if (cameras == null || cameras.Length == 0)
        {
            return;
        }

        int next = currentCameraIndex;
        for (int step = 1; step <= cameras.Length; step++)
        {
            int candidate = (currentCameraIndex + step) % cameras.Length;
            if (cameras[candidate] != null)
            {
                next = candidate;
                break;
            }
        }

        SwitchTo(next);
    }

    public string GetCurrentCameraName()
    {
        if (cameras == null || currentCameraIndex < 0 || currentCameraIndex >= cameras.Length)
        {
            return "";
        }

        Camera camera = cameras[currentCameraIndex];
        return camera != null ? camera.name : "";
    }

    private int FindExistingActiveIndex()
    {
        int activeCount = 0;
        int activeIndex = -1;

        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null && cameras[i].enabled)
            {
                activeCount++;
                activeIndex = i;
            }
        }

        // 只有恰好一台开着才认为场景已经配置好了。
        return activeCount == 1 ? activeIndex : -1;
    }

    private void NotifyChanged()
    {
        string cameraName = GetCurrentCameraName();
        Debug.Log("[CameraSwitcher] 切换到相机：" + cameraName);

        Action<int, string> handler = onCameraChanged;
        if (handler != null)
        {
            handler(currentCameraIndex, cameraName);
        }

        if (notifyWebBridge && PoultryTwinWebBridge.Instance != null)
        {
            PoultryTwinWebBridge.Instance.SendCameraChanged(currentCameraIndex, cameraName);
        }
    }
}
