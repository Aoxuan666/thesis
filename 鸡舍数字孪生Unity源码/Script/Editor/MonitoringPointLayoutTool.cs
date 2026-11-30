#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 监测点布局工具。
///
/// 自动布局只保证「大概落在鸡舍范围内」，具体压在哪条走道上还是得人看一眼。
/// 这个窗口把四个点在 Scene 视图里变成可拖拽的手柄，拖完一键写回
/// Resources/MonitoringPointConfig.json，运行时按手填坐标摆放。
/// </summary>
public class MonitoringPointLayoutTool : EditorWindow
{
    private const string ConfigAssetPath = "Assets/Resources/MonitoringPointConfig.json";

    private static readonly List<FixedMonitoringPoint> cachedPoints = new List<FixedMonitoringPoint>();

    private Vector2 scroll;
    private bool showAutoLayout = true;

    [MenuItem("Tools/数字孪生/监测点布局工具")]
    public static void Open()
    {
        MonitoringPointLayoutTool window = GetWindow<MonitoringPointLayoutTool>("监测点布局");
        window.minSize = new Vector2(380f, 360f);
        window.Show();
    }

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGui;
        RefreshPoints();
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGui;
        cachedPoints.Clear();
    }

    private void OnFocus()
    {
        RefreshPoints();
    }

    #region Scene 视图拖拽

    private static void OnSceneGui(SceneView view)
    {
        if (cachedPoints.Count == 0)
        {
            RefreshPoints();
        }

        for (int i = 0; i < cachedPoints.Count; i++)
        {
            FixedMonitoringPoint point = cachedPoints[i];
            if (point == null)
            {
                continue;
            }

            Transform pointTransform = point.transform;
            Vector3 position = pointTransform.position;

            Handles.color = new Color(0.10f, 0.72f, 0.42f, 1f);
            Handles.Label(position + Vector3.up * 1.2f, point.pointId + "  " + point.displayName);

            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(position, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(pointTransform, "移动监测点 " + point.pointId);
                pointTransform.position = moved;
                EditorUtility.SetDirty(pointTransform);
                SceneView.RepaintAll();
            }
        }
    }

    #endregion

    #region 窗口界面

    private void OnGUI()
    {
        EditorGUILayout.HelpBox(
            "① 在 Scene 视图里拖动四个手柄，把点位摆到走道上方。\n" +
            "② 点「保存为手填坐标」，坐标会写进 Resources/MonitoringPointConfig.json。\n" +
            "③ 重新构建（或 Play）后，运行时直接按手填坐标摆放，不再自动算。",
            MessageType.Info);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("刷新点位列表", GUILayout.Height(24f)))
            {
                RefreshPoints();
            }

            if (GUILayout.Button("在场景里选中监测点系统", GUILayout.Height(24f)))
            {
                FixedMonitoringPointSystem system = FindSystem();
                if (system != null)
                {
                    Selection.activeGameObject = system.gameObject;
                }
            }
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("当前点位（" + cachedPoints.Count + " 个）", EditorStyles.boldLabel);

        scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.MinHeight(120f));
        for (int i = 0; i < cachedPoints.Count; i++)
        {
            FixedMonitoringPoint point = cachedPoints[i];
            if (point == null)
            {
                continue;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(point.pointId, GUILayout.Width(44f));
                EditorGUILayout.LabelField(point.displayName, GUILayout.Width(90f));
                EditorGUILayout.SelectableLabel(
                    point.transform.localPosition.ToString("F2"),
                    GUILayout.Height(18f));
            }
        }

        EditorGUILayout.EndScrollView();

        EditorGUILayout.Space();

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("保存为手填坐标（写回配置）", GUILayout.Height(30f)))
            {
                SaveToConfig(true);
            }

            if (GUILayout.Button("恢复自动布局", GUILayout.Height(30f)))
            {
                SaveToConfig(false);
            }
        }

        EditorGUILayout.Space();
        showAutoLayout = EditorGUILayout.Foldout(showAutoLayout, "自动布局参数（点开可微调）");
        if (showAutoLayout)
        {
            FixedMonitoringPointSystem system = FindSystem();
            if (system == null)
            {
                EditorGUILayout.HelpBox("场景里没找到 FixedMonitoringPointSystem。", MessageType.Warning);
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                system.houseBoundsSource = (Transform)EditorGUILayout.ObjectField(
                    "鸡舍参考对象", system.houseBoundsSource, typeof(Transform), true);
                system.pointHeight = EditorGUILayout.FloatField("点位离地高度（米）", system.pointHeight);
                system.sideEdgeMargin = EditorGUILayout.FloatField("左右离墙（米）", system.sideEdgeMargin);
                system.frontBackEdgeMargin = EditorGUILayout.FloatField("前后离墙（米）", system.frontBackEdgeMargin);
                system.cardVisualScale = EditorGUILayout.FloatField("卡片缩放", system.cardVisualScale);

                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(system, "修改监测点布局参数");
                    EditorUtility.SetDirty(system);
                }

                if (GUILayout.Button("按当前参数重新自动布局", GUILayout.Height(26f)))
                {
                    Undo.RegisterFullObjectHierarchyUndo(system.gameObject, "重新自动布局");
                    system.GeneratePoints();
                    RefreshPoints();
                    SceneView.RepaintAll();
                }
            }
        }
    }

    #endregion

    #region 数据

    private static void RefreshPoints()
    {
        cachedPoints.Clear();

        FixedMonitoringPointSystem system = FindSystem();
        if (system == null)
        {
            return;
        }

        FixedMonitoringPoint[] found = system.GetComponentsInChildren<FixedMonitoringPoint>(true);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] != null)
            {
                cachedPoints.Add(found[i]);
            }
        }

        cachedPoints.Sort(delegate (FixedMonitoringPoint a, FixedMonitoringPoint b)
        {
            return string.CompareOrdinal(a.pointId, b.pointId);
        });
    }

    private static FixedMonitoringPointSystem FindSystem()
    {
        return Object.FindObjectOfType<FixedMonitoringPointSystem>(true);
    }

    /// <summary>
    /// 把手上的坐标写回配置文件。useManual=true 时记录当前坐标；false 时清掉手填标记。
    /// </summary>
    private static void SaveToConfig(bool useManual)
    {
        if (!File.Exists(ConfigAssetPath))
        {
            EditorUtility.DisplayDialog("找不到配置", "缺少文件：" + ConfigAssetPath, "知道了");
            return;
        }

        MonitoringPointSettings settings =
            JsonUtility.FromJson<MonitoringPointSettings>(File.ReadAllText(ConfigAssetPath));

        if (settings == null)
        {
            settings = new MonitoringPointSettings();
        }

        FixedMonitoringPointSystem system = FindSystem();
        if (system == null)
        {
            EditorUtility.DisplayDialog("找不到监测点系统", "场景里没有 FixedMonitoringPointSystem。", "知道了");
            return;
        }

        if (settings.points == null || settings.points.Count == 0)
        {
            settings.points = system.ResolveDefinitions();
        }

        int written = 0;
        for (int i = 0; i < settings.points.Count; i++)
        {
            MonitorPointDefinition definition = settings.points[i];
            if (definition == null)
            {
                continue;
            }

            if (!useManual)
            {
                definition.useManualPosition = false;
                definition.manualPosition = Vector3.zero;
                continue;
            }

            FixedMonitoringPoint point = FindPoint(definition.pointId);
            if (point == null)
            {
                continue;
            }

            definition.useManualPosition = true;
            definition.manualPosition = point.transform.localPosition;
            written++;
        }

        // 自动模式要把宿主也归零，否则手填坐标叠上宿主位移会整体偏。
        if (!useManual && system != null)
        {
            system.transform.localPosition = Vector3.zero;
            system.transform.localRotation = Quaternion.identity;
            system.transform.localScale = Vector3.one;
            EditorUtility.SetDirty(system);
        }

        File.WriteAllText(ConfigAssetPath, JsonUtility.ToJson(settings, true));
        AssetDatabase.ImportAsset(ConfigAssetPath);
        AssetDatabase.Refresh();

        if (useManual)
        {
            Debug.Log("[监测点布局] 已把 " + written + " 个点位写成手填坐标：" + ConfigAssetPath);
        }
        else
        {
            Debug.Log("[监测点布局] 已清除手填坐标，恢复自动布局：" + ConfigAssetPath);
        }
    }

    private static FixedMonitoringPoint FindPoint(string pointId)
    {
        for (int i = 0; i < cachedPoints.Count; i++)
        {
            if (cachedPoints[i] != null && cachedPoints[i].pointId == pointId)
            {
                return cachedPoints[i];
            }
        }

        RefreshPoints();
        for (int i = 0; i < cachedPoints.Count; i++)
        {
            if (cachedPoints[i] != null && cachedPoints[i].pointId == pointId)
            {
                return cachedPoints[i];
            }
        }

        return null;
    }

    #endregion
}
#endif
