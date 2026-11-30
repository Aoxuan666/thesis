using UnityEngine;

public class CageColumnAnchorAutoSetup : MonoBehaviour
{
    [Header("模型根节点")]
    public Transform modelRoot;

    [Header("Anchor 父节点，不填则默认当前物体")]
    public Transform anchorRoot;

    [Header("Anchor 名称前缀")]
    public string anchorPrefix = "AnchorTemplate_F";

    [Header("层数")]
    public int layerCount = 4;

    [Header("是否最下面是 F01")]
    public bool bottomIsF01 = true;

    [Header("Anchor 在模型包围盒 X 方向的位置，0 左，0.5 中，1 右")]
    [Range(0f, 1f)]
    public float normalizedX = 0.5f;

    [Header("Anchor 在模型包围盒 Z 方向的位置，0 后，0.5 中，1 前")]
    [Range(0f, 1f)]
    public float normalizedZ = 0.5f;

    [Header("上下预留比例，避免贴边")]
    [Range(0f, 0.3f)]
    public float verticalPaddingRate = 0.08f;

    [Header("整体偏移，用来把 Anchor 推到笼子外侧，避免穿模")]
    public Vector3 localOffset = Vector3.zero;

    [ContextMenu("Auto Setup Anchors")]
    public void AutoSetupAnchors()
    {
        if (modelRoot == null)
        {
            modelRoot = transform.Find("Model");
        }

        if (modelRoot == null)
        {
            Debug.LogError($"{name} 没有找到 Model，请手动指定 modelRoot。");
            return;
        }

        if (anchorRoot == null)
        {
            anchorRoot = transform;
        }

        if (!TryGetLocalBounds(modelRoot, out Bounds localBounds))
        {
            Debug.LogError($"{name} 的 Model 下没有 Renderer，无法计算包围盒。");
            return;
        }

        float x = Mathf.Lerp(localBounds.min.x, localBounds.max.x, normalizedX);
        float z = Mathf.Lerp(localBounds.min.z, localBounds.max.z, normalizedZ);

        float height = localBounds.size.y;
        float yStart = localBounds.min.y + height * verticalPaddingRate;
        float yEnd = localBounds.max.y - height * verticalPaddingRate;

        for (int i = 1; i <= layerCount; i++)
        {
            float t = layerCount <= 1 ? 0.5f : (i - 1f) / (layerCount - 1f);

            if (!bottomIsF01)
            {
                t = 1f - t;
            }

            float y = Mathf.Lerp(yStart, yEnd, t);

            string anchorName = $"{anchorPrefix}{i:00}";
            Transform anchor = FindChildRecursive(transform, anchorName);

            if (anchor == null)
            {
                GameObject anchorObj = new GameObject(anchorName);
                anchor = anchorObj.transform;
                anchor.SetParent(anchorRoot, false);
            }

            Vector3 localPos = new Vector3(x, y, z) + localOffset;

            anchor.name = anchorName;
            anchor.SetParent(anchorRoot, true);
            anchor.position = transform.TransformPoint(localPos);
            anchor.rotation = transform.rotation;
            anchor.localScale = Vector3.one;

            Debug.Log($"{name} -> {anchorName} 标定完成，本地位置：{transform.InverseTransformPoint(anchor.position)}");
        }

        Debug.Log($"{name} Anchor 自动标定完成。");
    }

    private bool TryGetLocalBounds(Transform root, out Bounds localBounds)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>();

        localBounds = new Bounds(Vector3.zero, Vector3.zero);

        if (renderers == null || renderers.Length == 0)
        {
            return false;
        }

        bool hasBounds = false;

        foreach (Renderer renderer in renderers)
        {
            Bounds worldBounds = renderer.bounds;

            Vector3 min = worldBounds.min;
            Vector3 max = worldBounds.max;

            Vector3[] points = new Vector3[8]
            {
                new Vector3(min.x, min.y, min.z),
                new Vector3(min.x, min.y, max.z),
                new Vector3(min.x, max.y, min.z),
                new Vector3(min.x, max.y, max.z),
                new Vector3(max.x, min.y, min.z),
                new Vector3(max.x, min.y, max.z),
                new Vector3(max.x, max.y, min.z),
                new Vector3(max.x, max.y, max.z)
            };

            foreach (Vector3 point in points)
            {
                Vector3 localPoint = transform.InverseTransformPoint(point);

                if (!hasBounds)
                {
                    localBounds = new Bounds(localPoint, Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    localBounds.Encapsulate(localPoint);
                }
            }
        }

        return hasBounds;
    }

    private Transform FindChildRecursive(Transform parent, string targetName)
    {
        foreach (Transform child in parent)
        {
            if (child.name == targetName)
            {
                return child;
            }

            Transform result = FindChildRecursive(child, targetName);

            if (result != null)
            {
                return result;
            }
        }

        return null;
    }
}