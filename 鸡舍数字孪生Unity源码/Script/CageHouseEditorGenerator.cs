using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

public class CageHouseEditorGenerator : MonoBehaviour
{
    public enum CageDirection
    {
        Left,
        Right
    }

    public enum GenerateAxis
    {
        X,
        Z
    }

    // =========================================================
    // Prefab Settings
    // =========================================================

    [Header("Four-Layer Cage Prefabs")]

    [InspectorName("Left Cage Column Prefab")]
    public GameObject cageColumnPrefabL;

    [InspectorName("Right Cage Column Prefab")]
    public GameObject cageColumnPrefabR;


    // =========================================================
    // Poultry House Layout
    // rowCount = cage column count
    // columnCount = cage group count
    // layerCount = tier count
    // =========================================================

    [Header("Poultry House Layout")]

    [InspectorName("Cage Row Count")]
    [Min(1)]
    public int rowCount = 7;

    [InspectorName("Cage Groups per Row")]
    [Min(1)]
    public int columnCount = 63;

    [InspectorName("Cage Tier Count")]
    [Min(1)]
    public int layerCount = 4;


    // =========================================================
    // Generation Direction
    // =========================================================

    [Header("Generation Direction")]

    [InspectorName("Cage Group Generation Axis")]
    public GenerateAxis columnAxis = GenerateAxis.Z;

    [InspectorName("Reverse Cage Group Direction")]
    public bool reverseColumnDirection = false;

    [InspectorName("Reverse Cage Column Direction")]
    public bool reverseRowDirection = false;


    // =========================================================
    // Cage Group Spacing
    // columnSpacing controls the interval between cage groups
    // along the longitudinal direction of the poultry house.
    // =========================================================

    [Header("Cage Group Spacing")]

    [Tooltip("Distance between adjacent cage groups along the generation axis, in metres.")]
    [InspectorName("Cage Group Center Spacing (m)")]
    [Min(0f)]
    public float columnSpacing = 1f;


    // =========================================================
    // Cage Column Center Spacing
    // rowCenterSpacings controls the center-to-center distance
    // between adjacent cage columns.
    // =========================================================

    [Header("Cage Column Center Spacing")]

    [Tooltip(
        "Recommended. When enabled, the center-to-center distance " +
        "between adjacent cage columns is controlled by the array below."
    )]
    [InspectorName("Use Cage Column Center Spacings")]
    public bool useRowCenterSpacings = true;

    [Tooltip(
        "Center-to-center distance between adjacent cage columns. " +
        "Element 0 represents Cage Column 1 to Cage Column 2."
    )]
    [InspectorName("Cage Column Center Spacings (m)")]
    public float[] rowCenterSpacings = new float[]
    {
        3.3f,
        3.3f,
        3.3f,
        3.3f,
        3.3f,
        3.3f
    };


    // =========================================================
    // Legacy Column Width and Aisle Gap Settings
    // These settings are retained for compatibility.
    // =========================================================

    [Header("Legacy Column Width and Aisle Gap Settings")]

    [Tooltip(
        "Legacy option. When enabled, the distance between cage columns " +
        "is calculated using Cage Column Frame Width plus Aisle Gaps."
    )]
    [InspectorName("Use Aisle Gaps")]
    public bool useRowGaps = false;

    [Tooltip(
        "Width of one cage-column frame when Use Aisle Gaps is enabled."
    )]
    [InspectorName("Cage Column Frame Width (m)")]
    [Min(0f)]
    public float rowFrameWidth = 1.8f;

    [Tooltip(
        "Default center spacing used when neither the center-spacing array " +
        "nor aisle-gap calculation is enabled."
    )]
    [InspectorName("Default Cage Column Spacing (m)")]
    [Min(0f)]
    public float rowSpacing = 3.3f;

    [Tooltip(
        "Clear distance between adjacent cage columns. " +
        "Element 0 represents Cage Column 1 to Cage Column 2."
    )]
    [InspectorName("Aisle Gaps (m)")]
    public float[] rowGaps = new float[]
    {
        0f,
        1f,
        0f,
        1f,
        0f,
        1f
    };


    // =========================================================
    // Start Position
    // =========================================================

    [Header("Start Position")]

    [InspectorName("Start Position")]
    public Vector3 startPosition = new Vector3(-19.4f, 0f, 34f);


    // =========================================================
    // Cage Orientation
    // Element 0 corresponds to Cage Column 1.
    // =========================================================

    [Header("Cage Orientation by Column")]

    [Tooltip(
        "Defines the cage orientation of each cage column. " +
        "Element 0 corresponds to Cage Column 1."
    )]
    [InspectorName("Cage Row Prefab Orientations")]
    public CageDirection[] rowDirections = new CageDirection[]
    {
        CageDirection.Left,
        CageDirection.Right,
        CageDirection.Left,
        CageDirection.Left,
        CageDirection.Right,
        CageDirection.Left,
        CageDirection.Right
    };


    // =========================================================
    // Semantic Anchor Settings
    // =========================================================

    [Header("Semantic Anchor Settings")]

    [InspectorName("Anchor Template Prefix")]
    public string anchorTemplatePrefix = "AnchorTemplate_F";


    // =========================================================
    // Generated Object Settings
    // =========================================================

    [Header("Generated Object Settings")]

    [InspectorName("Generated Root Name")]
    public string generatedRootName = "GeneratedChickenHouse";


    // The internal dictionary still uses the original Anchor key format.
    // This is retained to preserve compatibility with existing functions.
    private readonly Dictionary<string, Transform> anchorDict =
        new Dictionary<string, Transform>();


    private void Awake()
    {
        RebuildAnchorDictionaryFromScene();
    }


    // =========================================================
    // Generate Poultry House
    // =========================================================

    [ContextMenu("生成鸡舍")]
    public void GenerateHouse()
    {
        if (cageColumnPrefabL == null || cageColumnPrefabR == null)
        {
            Debug.LogError(
                "请先拖入 CageColumn_4Layer_L 和 " +
                "CageColumn_4Layer_R 两个 Prefab。"
            );
            return;
        }

        if (rowCount <= 0 || columnCount <= 0 || layerCount <= 0)
        {
            Debug.LogError(
                "rowCount、columnCount、layerCount 必须大于 0。"
            );
            return;
        }

        ClearHouse();
        anchorDict.Clear();

        GameObject root = new GameObject(generatedRootName);

        root.transform.SetParent(transform);
        root.transform.localPosition = Vector3.zero;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one;

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            Undo.RegisterCreatedObjectUndo(
                root,
                "Create Chicken House Root"
            );
        }
#endif

        int anchorCount = 0;

        // row represents the cage-column index: 1–7.
        for (int row = 1; row <= rowCount; row++)
        {
            GameObject rowRoot =
                new GameObject($"Row_{row:00}");

            rowRoot.transform.SetParent(root.transform);
            rowRoot.transform.localPosition = Vector3.zero;
            rowRoot.transform.localRotation = Quaternion.identity;
            rowRoot.transform.localScale = Vector3.one;

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Undo.RegisterCreatedObjectUndo(
                    rowRoot,
                    "Create Chicken House Row"
                );
            }
#endif

            GameObject prefab = GetPrefabByRow(row);

            // col represents the cage-group index: 1–63.
            for (int col = 1; col <= columnCount; col++)
            {
                Vector3 position =
                    GetColumnPosition(row, col);

                GameObject columnObj =
                    CreatePrefabInstance(
                        prefab,
                        position,
                        rowRoot.transform
                    );

                if (columnObj == null)
                {
                    continue;
                }

                /*
                 * Keep the original internal object naming convention
                 * to avoid affecting existing lookup functions.
                 */
                columnObj.name =
                    $"Column_R{row:00}_C{col:000}";

                anchorCount +=
                    RegisterAnchors(
                        columnObj.transform,
                        row,
                        col
                    );
            }
        }

        Debug.Log(
            $"鸡舍生成完成：{rowCount} 排 × " +
            $"{columnCount} 列，Anchor 数量：{anchorCount}"
        );

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            EditorUtility.SetDirty(gameObject);
            EditorSceneManager.MarkSceneDirty(
                gameObject.scene
            );
        }
#endif
    }


    // =========================================================
    // Clear Generated Poultry House
    // =========================================================

    [ContextMenu("清除鸡舍")]
    public void ClearHouse()
    {
        Transform oldRoot =
            transform.Find(generatedRootName);

        if (oldRoot != null)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Undo.DestroyObjectImmediate(
                    oldRoot.gameObject
                );
            }
            else
            {
                Destroy(oldRoot.gameObject);
            }
#else
            Destroy(oldRoot.gameObject);
#endif
        }

        anchorDict.Clear();

        Debug.Log("鸡舍已清除。");

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            EditorUtility.SetDirty(gameObject);
            EditorSceneManager.MarkSceneDirty(
                gameObject.scene
            );
        }
#endif
    }


    // =========================================================
    // Create Prefab Instance
    // =========================================================

    private GameObject CreatePrefabInstance(
        GameObject prefab,
        Vector3 position,
        Transform parent
    )
    {
        if (prefab == null)
        {
            Debug.LogError(
                "Prefab 为空，无法生成。"
            );
            return null;
        }

        GameObject obj;

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            obj = PrefabUtility.InstantiatePrefab(
                prefab,
                parent
            ) as GameObject;

            if (obj == null)
            {
                Debug.LogError(
                    "PrefabUtility 实例化失败：" +
                    prefab.name
                );
                return null;
            }

            Undo.RegisterCreatedObjectUndo(
                obj,
                "Create Cage Column"
            );
        }
        else
        {
            obj = Instantiate(
                prefab,
                position,
                Quaternion.identity,
                parent
            );
        }
#else
        obj = Instantiate(
            prefab,
            position,
            Quaternion.identity,
            parent
        );
#endif

        obj.transform.position = position;
        obj.transform.rotation = Quaternion.identity;

        /*
         * Do not set:
         *
         * obj.transform.localScale = Vector3.one;
         *
         * Otherwise, the original scale stored in the Prefab
         * would be overwritten.
         */

        return obj;
    }


    // =========================================================
    // Select Left or Right Cage Prefab
    // =========================================================

    private GameObject GetPrefabByRow(int row)
    {
        int index = row - 1;

        if (
            rowDirections == null ||
            index >= rowDirections.Length
        )
        {
            Debug.LogWarning(
                $"第 {row} 排没有配置方向，" +
                "默认使用 Right。"
            );

            return cageColumnPrefabR;
        }

        return rowDirections[index] ==
               CageDirection.Left
            ? cageColumnPrefabL
            : cageColumnPrefabR;
    }


    // =========================================================
    // Calculate Cage-Group Position
    // =========================================================

    private Vector3 GetColumnPosition(
        int row,
        int col
    )
    {
        /*
         * col is the cage-group index.
         * row is the cage-column index.
         */
        float columnOffset =
            (col - 1) * columnSpacing;

        float rowOffset =
            GetRowOffset(row);

        if (reverseColumnDirection)
        {
            columnOffset = -columnOffset;
        }

        if (reverseRowDirection)
        {
            rowOffset = -rowOffset;
        }

        Vector3 position = startPosition;

        if (columnAxis == GenerateAxis.X)
        {
            position.x += columnOffset;
            position.z += rowOffset;
        }
        else
        {
            position.z += columnOffset;
            position.x += rowOffset;
        }

        return position;
    }


    // =========================================================
    // Calculate Cage-Column Offset
    // =========================================================

    private float GetRowOffset(int row)
    {
        if (row <= 1)
        {
            return 0f;
        }

        /*
         * Recommended mode:
         * directly accumulate the configured center spacing
         * between adjacent cage columns.
         */
        if (useRowCenterSpacings)
        {
            float offset = 0f;

            for (int i = 0; i < row - 1; i++)
            {
                float spacing = rowSpacing;

                if (
                    rowCenterSpacings != null &&
                    i < rowCenterSpacings.Length
                )
                {
                    spacing = rowCenterSpacings[i];
                }
                else
                {
                    Debug.LogWarning(
                        $"rowCenterSpacings 缺少 " +
                        $"Element {i}，默认使用 " +
                        $"rowSpacing = {rowSpacing}"
                    );
                }

                offset += spacing;
            }

            return offset;
        }

        /*
         * Legacy mode:
         * cage-column width plus clear aisle gap.
         */
        if (useRowGaps)
        {
            float offset = 0f;

            for (int i = 0; i < row - 1; i++)
            {
                float gap = 0f;

                if (
                    rowGaps != null &&
                    i < rowGaps.Length
                )
                {
                    gap = rowGaps[i];
                }
                else
                {
                    Debug.LogWarning(
                        $"rowGaps 缺少 Element {i}，" +
                        "默认按 0 米处理。"
                    );
                }

                offset += rowFrameWidth + gap;
            }

            return offset;
        }

        /*
         * Fallback mode:
         * fixed center spacing.
         */
        return (row - 1) * rowSpacing;
    }


    // =========================================================
    // Register Semantic Anchors
    // =========================================================

    private int RegisterAnchors(
        Transform columnTransform,
        int row,
        int col
    )
    {
        if (columnTransform == null)
        {
            return 0;
        }

        int count = 0;

        for (
            int layer = 1;
            layer <= layerCount;
            layer++
        )
        {
            string templateName =
                $"{anchorTemplatePrefix}{layer:00}";

            Transform anchor =
                columnTransform.Find(templateName);

            if (anchor == null)
            {
                Debug.LogWarning(
                    $"{columnTransform.name} " +
                    $"缺少 {templateName}"
                );
                continue;
            }

            /*
             * Keep the original internal Anchor key.
             * Do not change this format unless the whole data
             * and lookup chain is migrated simultaneously.
             */
            string key =
                GetAnchorKey(row, col, layer);

            anchor.name = key;
            anchorDict[key] = anchor;

            count++;
        }

        return count;
    }


    // =========================================================
    // Rebuild Anchor Dictionary
    // =========================================================

    [ContextMenu("重建 Anchor 字典")]
    public void RebuildAnchorDictionaryFromScene()
    {
        anchorDict.Clear();

        Transform root =
            transform.Find(generatedRootName);

        if (root == null)
        {
            return;
        }

        Transform[] allChildren =
            root.GetComponentsInChildren<Transform>(
                true
            );

        foreach (Transform child in allChildren)
        {
            /*
             * Keep compatibility with the original Anchor names.
             */
            if (child.name.StartsWith("Anchor_R"))
            {
                anchorDict[child.name] = child;
            }
        }

        Debug.Log(
            $"Anchor 字典重建完成，数量：" +
            $"{anchorDict.Count}"
        );
    }


    // =========================================================
    // Get Anchor
    // =========================================================

    public Transform GetAnchor(
        int row,
        int col,
        int layer
    )
    {
        string key =
            GetAnchorKey(row, col, layer);

        if (
            anchorDict.TryGetValue(
                key,
                out Transform anchor
            )
        )
        {
            return anchor;
        }

        RebuildAnchorDictionaryFromScene();

        if (
            anchorDict.TryGetValue(
                key,
                out anchor
            )
        )
        {
            return anchor;
        }

        Debug.LogWarning(
            "未找到 Anchor：" + key
        );

        return null;
    }


    // =========================================================
    // Check Whether Anchor Exists
    // =========================================================

    public bool HasAnchor(
        int row,
        int col,
        int layer
    )
    {
        string key =
            GetAnchorKey(row, col, layer);

        if (anchorDict.ContainsKey(key))
        {
            return true;
        }

        RebuildAnchorDictionaryFromScene();

        return anchorDict.ContainsKey(key);
    }


    // =========================================================
    // Get Anchor Count
    // =========================================================

    public int GetAnchorCount()
    {
        if (anchorDict.Count == 0)
        {
            RebuildAnchorDictionaryFromScene();
        }

        return anchorDict.Count;
    }


    // =========================================================
    // Original Internal Anchor Key
    // =========================================================

    public string GetAnchorKey(
        int row,
        int col,
        int layer
    )
    {
        /*
         * This format is retained for existing Anchor queries:
         *
         * Anchor_R01_C001_F01
         *
         * row   = cage column index
         * col   = cage group index
         * layer = tier index
         */
        return
            $"Anchor_R{row:00}_" +
            $"C{col:000}_" +
            $"F{layer:00}";
    }
}