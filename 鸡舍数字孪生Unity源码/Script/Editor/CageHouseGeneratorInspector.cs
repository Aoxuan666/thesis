#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(CageHouseGenerator))]
public class CageHouseGeneratorInspector : Editor
{
    private static readonly string[] CageDirectionLabels = { "Left", "Right" };

    public override void OnInspectorGUI()
    {
        serializedObject.Update();

        SerializedProperty property = serializedObject.GetIterator();
        bool enterChildren = true;

        while (property.NextVisible(enterChildren))
        {
            enterChildren = false;

            using (new EditorGUI.DisabledScope(property.name == "m_Script"))
            {
                GUIContent label = GetInspectorLabel(property);
                if (property.isArray && property.propertyType != SerializedPropertyType.String)
                {
                    DrawArrayProperty(property, label ?? new GUIContent(property.displayName, property.tooltip));
                }
                else if (label == null)
                {
                    EditorGUILayout.PropertyField(property, true);
                }
                else
                {
                    EditorGUILayout.PropertyField(property, label, true);
                }
            }
        }

        serializedObject.ApplyModifiedProperties();
    }

    private static void DrawArrayProperty(SerializedProperty property, GUIContent label)
    {
        property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, label, true);
        if (!property.isExpanded)
        {
            return;
        }

        EditorGUI.indentLevel++;
        property.arraySize = Mathf.Max(0, EditorGUILayout.IntField("Size", property.arraySize));

        for (int i = 0; i < property.arraySize; i++)
        {
            SerializedProperty element = property.GetArrayElementAtIndex(i);
            GUIContent elementLabel = new GUIContent("Element " + i);

            if (property.name == "rowDirections")
            {
                element.enumValueIndex = EditorGUILayout.Popup(
                    elementLabel,
                    element.enumValueIndex,
                    CageDirectionLabels);
            }
            else
            {
                EditorGUILayout.PropertyField(element, elementLabel, true);
            }
        }

        EditorGUI.indentLevel--;
    }

    private static GUIContent GetInspectorLabel(SerializedProperty property)
    {
        string label;

        switch (property.name)
        {
            case "m_Script":
                label = "Script";
                break;
            case "cageColumnPrefabL":
                label = "Left Cage Column Prefab";
                break;
            case "cageColumnPrefabR":
                label = "Right Cage Column Prefab";
                break;
            case "rowCount":
                label = "Cage Column Count";
                break;
            case "columnCount":
                label = "Cage Group Count";
                break;
            case "layerCount":
                label = "Tier Count";
                break;
            case "columnAxis":
                label = "Cage Group Generation Axis";
                break;
            case "reverseColumnDirection":
                label = "Reverse Cage Group Direction";
                break;
            case "reverseRowDirection":
                label = "Reverse Cage Column Direction";
                break;
            case "columnSpacing":
                label = "Cage Group Spacing (m)";
                break;
            case "useRowCenterSpacings":
                label = "Use Cage Column Center Spacings";
                break;
            case "rowCenterSpacings":
                label = "Cage Column Center Spacings (m)";
                break;
            case "useRowGaps":
                label = "Use Aisle Gaps";
                break;
            case "rowFrameWidth":
                label = "Cage Column Frame Width (m)";
                break;
            case "rowSpacing":
                label = "Cage Column Center Spacing (m)";
                break;
            case "rowGaps":
                label = "Aisle Gaps (m)";
                break;
            case "startPosition":
                label = "Start Position";
                break;
            case "rowDirections":
                label = "Cage Column Prefab Orientations";
                break;
            default:
                return null;
        }

        return new GUIContent(label, property.tooltip);
    }
}
#endif
