using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AbnormalVisualizer))]
public class AbnormalExcelExporter : MonoBehaviour
{
    [Header("Data Source")]
    [SerializeField] private AbnormalVisualizer abnormalVisualizer;
    [SerializeField] private CageHouseGenerator cageHouseGenerator;

    [Header("Fallback Layout")]
    [Min(1)] [SerializeField] private int fallbackRowCount = 3;
    [Min(1)] [SerializeField] private int fallbackCageCount = 10;
    [Min(1)] [SerializeField] private int fallbackTierCount = 4;

    [Header("Export")]
    [SerializeField] private string fileNamePrefix = "Abnormal_Chicken_Map";

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void DownloadExcelFile(byte[] data, int length, string fileName);
#endif

    private void Reset()
    {
        ResolveReferences();
    }

    private void Awake()
    {
        ResolveReferences();
    }

    [ContextMenu("Export Current Abnormal Map")]
    public void ExportCurrentAbnormalMap()
    {
        ResolveReferences();

        if (abnormalVisualizer == null)
        {
            Debug.LogError("[AbnormalExcelExporter] AbnormalVisualizer is not assigned.", this);
            return;
        }

        List<AbnormalVisualizer.AbnormalItem> source =
            abnormalVisualizer.GetAbnormalItemsSnapshot();

        if (source.Count == 0)
        {
            Debug.LogWarning("[AbnormalExcelExporter] No abnormal records to export.", this);
            return;
        }

        int rowCount = cageHouseGenerator != null
            ? Mathf.Max(1, cageHouseGenerator.rowCount)
            : Mathf.Max(1, fallbackRowCount);
        int cageCount = cageHouseGenerator != null
            ? Mathf.Max(1, cageHouseGenerator.columnCount)
            : Mathf.Max(1, fallbackCageCount);
        int tierCount = cageHouseGenerator != null
            ? Mathf.Max(1, cageHouseGenerator.layerCount)
            : Mathf.Max(1, fallbackTierCount);

        Dictionary<string, HashSet<string>> locationsByType =
            BuildDeduplicatedLocations(source, rowCount, cageCount, tierCount);

        if (locationsByType.Count == 0)
        {
            Debug.LogWarning(
                "[AbnormalExcelExporter] No valid row/cage/tier records are inside the current layout.",
                this
            );
            return;
        }

        string xml = BuildWorkbookXml(
            locationsByType,
            rowCount,
            cageCount,
            tierCount
        );
        byte[] bytes = new UTF8Encoding(true).GetBytes(xml);
        string fileName = fileNamePrefix + "_" +
                          DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xls";

#if UNITY_WEBGL && !UNITY_EDITOR
        DownloadExcelFile(bytes, bytes.Length, fileName);
        Debug.Log("[AbnormalExcelExporter] Browser download started: " + fileName, this);
#else
        string path = Path.Combine(Application.persistentDataPath, fileName);
        File.WriteAllBytes(path, bytes);
        Debug.Log("[AbnormalExcelExporter] Excel exported to: " + path, this);
#endif
    }

    private void ResolveReferences()
    {
        if (abnormalVisualizer == null)
        {
            abnormalVisualizer = GetComponent<AbnormalVisualizer>();
        }

        if (abnormalVisualizer == null)
        {
            abnormalVisualizer = FindObjectOfType<AbnormalVisualizer>();
        }

        if (cageHouseGenerator == null && abnormalVisualizer != null)
        {
            cageHouseGenerator = abnormalVisualizer.cageHouseGenerator;
        }

        if (cageHouseGenerator == null)
        {
            cageHouseGenerator = FindObjectOfType<CageHouseGenerator>();
        }
    }

    private static Dictionary<string, HashSet<string>> BuildDeduplicatedLocations(
        List<AbnormalVisualizer.AbnormalItem> source,
        int rowCount,
        int cageCount,
        int tierCount)
    {
        Dictionary<string, HashSet<string>> result =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < source.Count; i++)
        {
            AbnormalVisualizer.AbnormalItem item = source[i];
            if (item == null ||
                item.row < 1 || item.row > rowCount ||
                item.cage < 1 || item.cage > cageCount ||
                item.layer < 1 || item.layer > tierCount)
            {
                continue;
            }

            string type = string.IsNullOrWhiteSpace(item.abnormalType)
                ? "Unknown Abnormality"
                : item.abnormalType.Trim();
            string locationKey = MakeLocationKey(item.row, item.cage, item.layer);

            if (!result.TryGetValue(type, out HashSet<string> locations))
            {
                locations = new HashSet<string>(StringComparer.Ordinal);
                result.Add(type, locations);
            }

            locations.Add(locationKey);
        }

        return result;
    }

    private static string BuildWorkbookXml(
        Dictionary<string, HashSet<string>> locationsByType,
        int rowCount,
        int cageCount,
        int tierCount)
    {
        StringBuilder xml = new StringBuilder(128 * 1024);
        xml.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        xml.Append("<?mso-application progid=\"Excel.Sheet\"?>");
        xml.Append("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" ");
        xml.Append("xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">");
        AppendStyles(xml);

        HashSet<string> usedSheetNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, HashSet<string>> entry in locationsByType)
        {
            string sheetName = MakeUniqueSheetName(entry.Key, usedSheetNames);
            xml.Append("<Worksheet ss:Name=\"").Append(EscapeXml(sheetName)).Append("\">");
            xml.Append("<Table>");
            xml.Append("<Column ss:Width=\"72\"/>");

            for (int cage = 1; cage <= cageCount; cage++)
            {
                xml.Append("<Column ss:Width=\"58\"/>");
            }

            xml.Append("<Row>");
            AppendCell(xml, "Header", "Row / Tier");
            for (int cage = 1; cage <= cageCount; cage++)
            {
                AppendCell(xml, "Header", "Cage " + cage);
            }
            xml.Append("</Row>");

            for (int row = 1; row <= rowCount; row++)
            {
                for (int tier = tierCount; tier >= 1; tier--)
                {
                    xml.Append("<Row ss:Height=\"24\">");
                    AppendCell(xml, "RowHeader", "Row " + row + " / Tier " + tier);

                    for (int cage = 1; cage <= cageCount; cage++)
                    {
                        bool abnormal = entry.Value.Contains(
                            MakeLocationKey(row, cage, tier)
                        );
                        string label = "R" + row + "-C" + cage + "-T" + tier;
                        AppendCell(xml, abnormal ? "Abnormal" : "Normal", label);
                    }

                    xml.Append("</Row>");
                }

                if (row < rowCount)
                {
                    xml.Append("<Row ss:Height=\"8\"/>");
                }
            }

            xml.Append("</Table>");
            xml.Append("<WorksheetOptions xmlns=\"urn:schemas-microsoft-com:office:excel\">");
            xml.Append("<FreezePanes/><FrozenNoSplit/><SplitHorizontal>1</SplitHorizontal>");
            xml.Append("<TopRowBottomPane>1</TopRowBottomPane>");
            xml.Append("</WorksheetOptions>");
            xml.Append("</Worksheet>");
        }

        xml.Append("</Workbook>");
        return xml.ToString();
    }

    private static void AppendStyles(StringBuilder xml)
    {
        const string border =
            "<Borders>" +
            "<Border ss:Position=\"Bottom\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\"/>" +
            "<Border ss:Position=\"Left\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\"/>" +
            "<Border ss:Position=\"Right\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\"/>" +
            "<Border ss:Position=\"Top\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\"/>" +
            "</Borders>";

        xml.Append("<Styles>");
        xml.Append("<Style ss:ID=\"Header\"><Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
        xml.Append("<Font ss:Bold=\"1\"/><Interior ss:Color=\"#D9EAF7\" ss:Pattern=\"Solid\"/>");
        xml.Append(border).Append("</Style>");
        xml.Append("<Style ss:ID=\"RowHeader\"><Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
        xml.Append("<Font ss:Bold=\"1\"/><Interior ss:Color=\"#EEF3F7\" ss:Pattern=\"Solid\"/>");
        xml.Append(border).Append("</Style>");
        xml.Append("<Style ss:ID=\"Normal\"><Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
        xml.Append(border).Append("</Style>");
        xml.Append("<Style ss:ID=\"Abnormal\"><Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
        xml.Append("<Font ss:Bold=\"1\" ss:Color=\"#FFFFFF\"/>");
        xml.Append("<Interior ss:Color=\"#E53935\" ss:Pattern=\"Solid\"/>");
        xml.Append(border).Append("</Style>");
        xml.Append("</Styles>");
    }

    private static void AppendCell(StringBuilder xml, string styleId, string value)
    {
        xml.Append("<Cell ss:StyleID=\"").Append(styleId).Append("\">");
        xml.Append("<Data ss:Type=\"String\">").Append(EscapeXml(value)).Append("</Data>");
        xml.Append("</Cell>");
    }

    private static string MakeLocationKey(int row, int cage, int tier)
    {
        return row + "|" + cage + "|" + tier;
    }

    private static string MakeUniqueSheetName(string source, HashSet<string> usedNames)
    {
        char[] invalid = { '\\', '/', '?', '*', '[', ']', ':' };
        string name = string.IsNullOrWhiteSpace(source) ? "Unknown" : source.Trim();

        for (int i = 0; i < invalid.Length; i++)
        {
            name = name.Replace(invalid[i], '_');
        }

        if (name.Length > 31)
        {
            name = name.Substring(0, 31);
        }

        string baseName = name;
        int suffix = 2;
        while (usedNames.Contains(name))
        {
            string suffixText = "_" + suffix;
            int maxBaseLength = 31 - suffixText.Length;
            name = baseName.Substring(0, Mathf.Min(baseName.Length, maxBaseLength)) +
                   suffixText;
            suffix++;
        }

        usedNames.Add(name);
        return name;
    }

    private static string EscapeXml(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;");
    }
}
