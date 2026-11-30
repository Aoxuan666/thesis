using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

[ExecuteAlways]
public class SceneMeshStatsReporter : MonoBehaviour
{
    [System.Serializable]
    public class MeshObjectStats
    {
        public string objectPath;
        public string meshName;
        public int vertexCount;
        public int triangleCount;
        public bool activeInHierarchy;
    }

    [Header("统计范围")]
    [Tooltip("为空时统计当前激活场景。指定后只统计这个根节点下面的物体。")]
    public Transform root;

    [Tooltip("是否统计未激活物体。")]
    public bool includeInactive = true;

    [Tooltip("是否忽略 TextMesh 这类文字网格。")]
    public bool ignoreTextMesh = true;

    [Tooltip("开启后，同一个 Mesh 资源只统计一次。关闭后，每个实例都会计入，适合评估实际场景复杂度。")]
    public bool countSharedMeshOnlyOnce = false;

    [Header("显示")]
    public bool refreshOnStart = true;
    public bool showOverlay = false;
    public int topObjectCount = 10;
    public KeyCode refreshKey = KeyCode.F8;

    [Header("统计结果")]
    public int gameObjectCount;
    public int meshRendererCount;
    public int skinnedMeshRendererCount;
    public int meshInstanceCount;
    public int uniqueMeshCount;
    public long vertexCount;
    public long triangleCount;
    public string summaryText;

    public readonly List<MeshObjectStats> topObjects = new List<MeshObjectStats>();

    private readonly List<MeshObjectStats> allObjects = new List<MeshObjectStats>();
    private readonly HashSet<Mesh> countedMeshes = new HashSet<Mesh>();
    private Vector2 scroll;

    private void OnEnable()
    {
        showOverlay = false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        showOverlay = false;
    }
#endif

    private void Start()
    {
        if (refreshOnStart)
        {
            RefreshStats();
        }
    }

    private void Update()
    {
        if (Application.isPlaying && Input.GetKeyDown(refreshKey))
        {
            RefreshStats();
        }
    }

    [ContextMenu("刷新场景面数统计")]
    public void RefreshStats()
    {
        ResetStats();

        if (root != null)
        {
            CollectFromRoot(root);
        }
        else
        {
            Scene scene = SceneManager.GetActiveScene();
            GameObject[] roots = scene.GetRootGameObjects();

            for (int i = 0; i < roots.Length; i++)
            {
                CollectFromRoot(roots[i].transform);
            }
        }

        uniqueMeshCount = countedMeshes.Count;
        BuildTopObjects();
        BuildSummaryText();

        Debug.Log(summaryText, this);
    }

    [ContextMenu("打印 Top 物体明细")]
    public void PrintTopObjects()
    {
        if (string.IsNullOrEmpty(summaryText))
        {
            RefreshStats();
        }

        StringBuilder builder = new StringBuilder();
        builder.AppendLine(summaryText);
        builder.AppendLine("Top Mesh Objects:");

        for (int i = 0; i < topObjects.Count; i++)
        {
            MeshObjectStats item = topObjects[i];
            builder.Append(i + 1).Append(". ")
                .Append(item.objectPath)
                .Append(" | Mesh=").Append(item.meshName)
                .Append(" | V=").Append(item.vertexCount)
                .Append(" | Tris=").Append(item.triangleCount)
                .Append(" | Active=").Append(item.activeInHierarchy)
                .AppendLine();
        }

        Debug.Log(builder.ToString(), this);
    }

    private void ResetStats()
    {
        gameObjectCount = 0;
        meshRendererCount = 0;
        skinnedMeshRendererCount = 0;
        meshInstanceCount = 0;
        uniqueMeshCount = 0;
        vertexCount = 0;
        triangleCount = 0;
        summaryText = string.Empty;

        allObjects.Clear();
        topObjects.Clear();
        countedMeshes.Clear();
    }

    private void CollectFromRoot(Transform targetRoot)
    {
        if (targetRoot == null)
        {
            return;
        }

        Transform[] transforms = targetRoot.GetComponentsInChildren<Transform>(includeInactive);
        gameObjectCount += transforms.Length;

        MeshFilter[] meshFilters = targetRoot.GetComponentsInChildren<MeshFilter>(includeInactive);
        for (int i = 0; i < meshFilters.Length; i++)
        {
            MeshFilter filter = meshFilters[i];
            if (filter == null)
            {
                continue;
            }

            if (ignoreTextMesh && filter.GetComponent<TextMesh>() != null)
            {
                continue;
            }

            MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null)
            {
                continue;
            }

            meshRendererCount++;
            AddMesh(filter.sharedMesh, filter.transform, renderer.enabled);
        }

        SkinnedMeshRenderer[] skinnedRenderers = targetRoot.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive);
        for (int i = 0; i < skinnedRenderers.Length; i++)
        {
            SkinnedMeshRenderer renderer = skinnedRenderers[i];
            if (renderer == null)
            {
                continue;
            }

            skinnedMeshRendererCount++;
            AddMesh(renderer.sharedMesh, renderer.transform, renderer.enabled);
        }
    }

    private void AddMesh(Mesh mesh, Transform owner, bool rendererEnabled)
    {
        if (mesh == null || owner == null)
        {
            return;
        }

        meshInstanceCount++;

        if (countSharedMeshOnlyOnce && countedMeshes.Contains(mesh))
        {
            return;
        }

        countedMeshes.Add(mesh);

        int meshVertexCount = mesh.vertexCount;
        int meshTriangleCount = GetTriangleCount(mesh);

        vertexCount += meshVertexCount;
        triangleCount += meshTriangleCount;

        MeshObjectStats stats = new MeshObjectStats
        {
            objectPath = GetPath(owner),
            meshName = mesh.name,
            vertexCount = meshVertexCount,
            triangleCount = meshTriangleCount,
            activeInHierarchy = owner.gameObject.activeInHierarchy && rendererEnabled
        };

        allObjects.Add(stats);
    }

    private static int GetTriangleCount(Mesh mesh)
    {
        int count = 0;

        for (int i = 0; i < mesh.subMeshCount; i++)
        {
            count += (int)mesh.GetIndexCount(i) / 3;
        }

        return count;
    }

    private void BuildTopObjects()
    {
        allObjects.Sort((a, b) => b.triangleCount.CompareTo(a.triangleCount));

        int count = Mathf.Min(Mathf.Max(0, topObjectCount), allObjects.Count);
        for (int i = 0; i < count; i++)
        {
            topObjects.Add(allObjects[i]);
        }
    }

    private void BuildSummaryText()
    {
        summaryText =
            "Scene Mesh Stats\n" +
            "Root: " + (root == null ? SceneManager.GetActiveScene().name : GetPath(root)) + "\n" +
            "GameObjects: " + gameObjectCount + "\n" +
            "MeshRenderers: " + meshRendererCount + "\n" +
            "SkinnedMeshRenderers: " + skinnedMeshRendererCount + "\n" +
            "Mesh Instances: " + meshInstanceCount + "\n" +
            "Unique Mesh Assets: " + uniqueMeshCount + "\n" +
            "Vertices: " + FormatNumber(vertexCount) + "\n" +
            "Triangles: " + FormatNumber(triangleCount);
    }

    private static string GetPath(Transform target)
    {
        if (target == null)
        {
            return string.Empty;
        }

        Stack<string> names = new Stack<string>();
        Transform current = target;

        while (current != null)
        {
            names.Push(current.name);
            current = current.parent;
        }

        return string.Join("/", names.ToArray());
    }

    private static string FormatNumber(long value)
    {
        return value.ToString("N0");
    }

    private void OnGUI()
    {
    }
}
