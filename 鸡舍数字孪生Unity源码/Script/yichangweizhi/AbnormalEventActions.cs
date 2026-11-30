using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public class AbnormalEventActions : MonoBehaviour
{
    private const string LocalImageFolder = "AbnormalChickenImages";
    private const string DetailImageCode = "V_865661072114385_20251229-150530-942836_2";
    private const string DetailRobotCode = "865661072114385";
    private const float DetailTemperature = 28.6f;
    private const float DetailHumidity = 59f;
    private const float DetailCo2 = 586f;
    private const float DetailWindSpeed = 1.8f;
    private const float DetailLight = 0f;
    private const float DetailAmmonia = 0.6f;
    private const float DetailPm10 = 0f;
    private const float DetailTsp = 0f;
    private static GameObject currentDetailPanel;
    private static readonly List<GameObject> hiddenOverviewObjects = new List<GameObject>();

    public static string FormatCageCode(int column, int tier, int group)
    {
        return $"C{column:00}-T{tier:00}-G{group:000}";
    }

    public static string FormatChineseCageLocation(int column, int tier, int group)
    {
        return "第" + column + "列 · 第" + tier + "层 · 第" + group + "组";
    }

    public static string FormatEnglishCageLocation(int column, int tier, int group)
    {
        return "Column " + column + " · Tier " + tier + " · Group " + group;
    }

    public static bool TryConvertLegacyCageCode(string code, out string convertedCode, out string englishDescription)
    {
        return TryConvertLegacyCageCode(code, out convertedCode, out englishDescription, out _);
    }

    public static bool TryConvertLegacyCageCode(string code, out string convertedCode, out string englishDescription, out string chineseDescription)
    {
        convertedCode = code;
        englishDescription = string.Empty;
        chineseDescription = string.Empty;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        code = ExtractLegacyCageCode(code);
        string[] parts = code.Split('-');
        if (parts.Length != 3 ||
            !TryParseCodePart(parts[0], 'R', out int column) ||
            !TryParseCodePart(parts[1], 'C', out int group) ||
            !TryParseCodePart(parts[2], 'L', out int tier))
        {
            return false;
        }

        convertedCode = FormatCageCode(column, tier, group);
        englishDescription = FormatEnglishCageLocation(column, tier, group);
        chineseDescription = FormatChineseCageLocation(column, tier, group);
        return true;
    }

    private static bool TryParseCodePart(string part, char prefix, out int value)
    {
        value = 0;
        part = string.IsNullOrWhiteSpace(part) ? string.Empty : part.Trim();
        if (part.Length < 2 || part[0] != prefix)
        {
            return false;
        }

        return int.TryParse(part.Substring(1), out value);
    }

    private static string ExtractLegacyCageCode(string value)
    {
        value = value.Trim();
        int start = value.IndexOf('R');
        if (start < 0)
        {
            return value;
        }

        int end = value.Length;
        for (int i = start; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsWhiteSpace(ch) || ch == '\n' || ch == '\r')
            {
                end = i;
                break;
            }
        }

        return value.Substring(start, end - start);
    }

    private readonly Color detailPanelColor = new Color(0.91f, 0.98f, 0.99f, 0.98f);
    private readonly Color accentColor = new Color(0.91f, 0.23f, 0.20f, 1f);
    private readonly Color bodyColor = new Color(0.20f, 0.34f, 0.38f, 1f);

    private Coroutine highlightRoutine;

    public void LocateIn3D()
    {
        Camera camera = Camera.main;
        if (camera == null)
        {
            Debug.LogWarning("Main camera not found.", this);
            return;
        }

        WebGLCameraController controller = camera.GetComponent<WebGLCameraController>();
        if (controller != null)
        {
            controller.followTarget = false;
            controller.distance = Mathf.Clamp(6f, controller.minDistance, controller.maxDistance);
            controller.FocusOnTarget(transform);
        }
        else
        {
            Vector3 target = transform.position;
            camera.transform.position = target + new Vector3(0f, 3.0f, -5.0f);
            camera.transform.LookAt(target + Vector3.up * 0.35f);
        }

        if (highlightRoutine != null)
        {
            StopCoroutine(highlightRoutine);
        }

        highlightRoutine = StartCoroutine(HighlightMarker());
    }

    public void ShowDetailPanel()
    {
        Debug.Log("Show abnormal detail panel.", this);
        CloseCurrentDetailPanel(true);
        HideOverviewUiForDetail();

        AbnormalMarker marker = GetComponent<AbnormalMarker>();
        Font font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        bool english = PoultryTwinHUDLanguageSwitcher.IsEnglish();
        string occurTime = ResolveOccurTime(marker);

        GameObject canvasObject = new GameObject("AbnormalDetailOverlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasObject.AddComponent<CrispUIEnhancer>();
        currentDetailPanel = canvasObject;

        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.pixelPerfect = true;
        canvas.sortingOrder = 2000;

        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        RectTransform overlayRect = canvasObject.GetComponent<RectTransform>();
        Stretch(overlayRect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        Image dim = CreateImage("DimBackground", overlayRect, new Color(0f, 0f, 0f, 0.45f));
        Stretch(dim.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        GameObject panelObject = new GameObject("AbnormalDetailPanel", typeof(RectTransform));
        panelObject.transform.SetParent(overlayRect, false);
        RectTransform rect = panelObject.GetComponent<RectTransform>();
        Pin(rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1040f, 650f));

        Image background = CreateImage("Background", rect, detailPanelColor);
        Stretch(background.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        Outline outline = background.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0.18f, 0.55f, 0.62f, 0.85f);
        outline.effectDistance = new Vector2(2f, -2f);

        Image accent = CreateImage("Accent", rect, accentColor);
        Stretch(accent.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -8f), Vector2.zero);

        Text title = CreateText("Title", rect, font, 32, accentColor, FontStyle.Bold);
        Pin(title.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(32f, -28f), new Vector2(-170f, 44f));
        title.text = "\u5f02\u5e38\u9e21\u53ea\u8be6\u60c5";
        title.text = "寮傚父楦″彧璇︽儏";

        Button close = CreateButton("CloseButton", rect, font, "鍏抽棴", new Color(0.78f, 0.28f, 0.24f, 1f));
        Pin(close.GetComponent<RectTransform>(), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-32f, -28f), new Vector2(110f, 40f));
        close.GetComponentInChildren<Text>().text = "\u5173\u95ed";
        title.text = "\u5f02\u5e38\u9e21\u53ea\u8be6\u60c5";
        title.text = english ? "Abnormal Chicken Details" : "\u5f02\u5e38\u9e21\u53ea\u8be6\u60c5";
        Text closeLabel = close.GetComponentInChildren<Text>();
        if (closeLabel != null)
        {
            closeLabel.text = english ? "Close" : "\u5173\u95ed";
        }

        close.onClick.AddListener(() =>
        {
            CloseCurrentDetailPanel(true);
        });

        Image infoCard = CreateImage("AbnormalInfoCard", rect, new Color(0.84f, 0.95f, 0.97f, 0.96f));
        Pin(infoCard.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -104f), new Vector2(520f, 310f));
        AddCardOutline(infoCard, new Color(0.33f, 0.63f, 0.70f, 0.70f));

        Text infoTitle = CreateText("AbnormalInfoTitle", infoCard.transform, font, 20, accentColor, FontStyle.Bold);
        Pin(infoTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(24f, -20f), new Vector2(-48f, 30f));
        infoTitle.text = "\u5f02\u5e38\u68c0\u6d4b\u4fe1\u606f";
        infoTitle.text = english ? "Abnormal Detection Info" : "\u5f02\u5e38\u68c0\u6d4b\u4fe1\u606f";

        CreateAbnormalInfoRows(infoCard.transform, font, marker);

        Image photoCard = CreateImage("PhotoCard", rect, new Color(0.84f, 0.95f, 0.97f, 0.96f));
        Pin(photoCard.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-32f, -104f), new Vector2(440f, 310f));
        AddCardOutline(photoCard, new Color(0.33f, 0.63f, 0.70f, 0.70f));

        Text photoTitle = CreateText("PhotoTitle", photoCard.transform, font, 20, bodyColor, FontStyle.Bold);
        Pin(photoTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(22f, -20f), new Vector2(-44f, 28f));
        photoTitle.text = "\u68c0\u6d4b\u56fe\u50cf";
        photoTitle.text = english ? "Detection Image" : "\u68c0\u6d4b\u56fe\u50cf";

        GameObject photoObject = new GameObject("DetailPhoto", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
        photoObject.transform.SetParent(photoCard.transform, false);
        RawImage detailPhoto = photoObject.GetComponent<RawImage>();
        detailPhoto.color = new Color(0.82f, 0.89f, 0.91f, 1f);
        Stretch(detailPhoto.rectTransform, Vector2.zero, Vector2.one, new Vector2(22f, 22f), new Vector2(-22f, -64f));

        Image environmentCard = CreateImage("EnvironmentInfoCard", rect, new Color(0.84f, 0.95f, 0.97f, 0.96f));
        Pin(environmentCard.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -424f), new Vector2(976f, 200f));
        AddCardOutline(environmentCard, new Color(0.33f, 0.63f, 0.70f, 0.70f));

        Text environmentTitle = CreateText("EnvironmentTitle", environmentCard.transform, font, 22, new Color(0.04f, 0.45f, 0.52f, 1f), FontStyle.Bold);
        Pin(environmentTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(28f, -22f), new Vector2(-56f, 34f));
        environmentTitle.text = "\u6240\u5728\u4f4d\u7f6e\u73af\u5883\u4fe1\u606f";
        environmentTitle.text = english ? "Environmental Information at Current Location" : "\u6240\u5728\u4f4d\u7f6e\u73af\u5883\u4fe1\u606f";

        PoultryTwinHUDController.EnvironmentSnapshot environment = GetRobotEnvironmentSnapshot();
        bool environmentRisk = HasEnvironmentRisk(environment);

        Text environmentSource = CreateText("EnvironmentSource", environmentCard.transform, font, 14, bodyColor, FontStyle.Normal);
        Pin(environmentSource.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, -66f), new Vector2(330f, 28f));
        environmentSource.text = "\u6570\u636e\u6765\u6e90  \u673a\u5668\u4eba " + DetailRobotCode;
        environmentSource.text = (english ? "Source  Robot " : "\u6570\u636e\u6765\u6e90  \u673a\u5668\u4eba ") + DetailRobotCode;

        Text environmentTime = CreateText("EnvironmentTime", environmentCard.transform, font, 14, bodyColor, FontStyle.Normal);
        Pin(environmentTime.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(380f, -66f), new Vector2(290f, 28f));
        environmentTime.text = "\u91c7\u96c6\u65f6\u95f4  " + occurTime;
        environmentTime.text = (english ? "Time  " : "\u91c7\u96c6\u65f6\u95f4  ") + occurTime;

        Text environmentState = CreateText("EnvironmentState", environmentCard.transform, font, 14, bodyColor, FontStyle.Bold);
        Pin(environmentState.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(710f, -66f), new Vector2(235f, 28f));
        environmentState.color = environmentRisk ? accentColor : new Color(0.10f, 0.62f, 0.38f, 1f);
        environmentState.text = "\u72b6\u6001  " + (environmentRisk ? "\u5b58\u5728\u73af\u5883\u98ce\u9669" : "\u73af\u5883\u53c2\u6570\u6b63\u5e38");
        environmentState.text = english
            ? "Status  " + (environmentRisk ? "Environmental risk" : "Normal")
            : "\u72b6\u6001  " + (environmentRisk ? "\u5b58\u5728\u73af\u5883\u98ce\u9669" : "\u73af\u5883\u53c2\u6570\u6b63\u5e38");

        CreateEnvironmentMetric(environmentCard.transform, font, 0, english ? "TEMP" : "\u6e29\u5ea6", environment.temperature.ToString("F1") + "\u2103", true);
        CreateEnvironmentMetric(environmentCard.transform, font, 1, english ? "HUMI" : "\u6e7f\u5ea6", environment.humidity.ToString("F0") + "%", true);
        CreateEnvironmentMetric(environmentCard.transform, font, 2, "CO2", environment.co2.ToString("F0") + " ppm", true);
        CreateEnvironmentMetric(environmentCard.transform, font, 3, english ? "NH3" : "\u6c28\u6c14", environment.ammonia.ToString("F1") + " ppm", true);
        CreateEnvironmentMetric(environmentCard.transform, font, 4, english ? "WIND" : "\u98ce\u901f", environment.windSpeed.ToString("F1") + " m/s", false);
        CreateEnvironmentMetric(environmentCard.transform, font, 5, english ? "LIGHT" : "\u5149\u7167", environment.light.ToString("F0") + " lx", false);
        CreateEnvironmentMetric(environmentCard.transform, font, 6, "PM10", environment.pm10.ToString("F0"), false);
        CreateEnvironmentMetric(environmentCard.transform, font, 7, "PM2.5", environment.tsp.ToString("F0"), false);

        Texture2D localTexture = marker == null ? null : LoadLocalImage(marker.imageUrl);
        if (localTexture != null)
        {
            detailPhoto.texture = localTexture;
            detailPhoto.color = Color.white;
        }
        else if (marker != null && !string.IsNullOrWhiteSpace(marker.imageUrl))
        {
            StartCoroutine(LoadDetailImage(marker.imageUrl, detailPhoto));
        }
    }

    private string BuildDetailText(AbnormalMarker marker)
    {
        if (marker == null)
        {
            return "\u672a\u627e\u5230\u5f02\u5e38\u6570\u636e";
        }

        float confidence = marker.abnormalValue <= 1f ? marker.abnormalValue * 100f : marker.abnormalValue;
        string locationCode = string.IsNullOrWhiteSpace(marker.locationCode)
            ? FormatCageCode(marker.row, marker.layer, marker.cage)
            : marker.locationCode;
        string locationDescription = string.IsNullOrWhiteSpace(marker.locationDescription)
            ? FormatChineseCageLocation(marker.row, marker.layer, marker.cage)
            : marker.locationDescription;
        if (TryConvertLegacyCageCode(locationCode, out string convertedLocationCode, out _, out string convertedChineseLocation))
        {
            locationCode = convertedLocationCode;
            locationDescription = convertedChineseLocation;
        }

        return
            "\u5f02\u5e38\u7c7b\u578b  " + Safe(marker.abnormalType, "\u5f02\u5e38") + "\n" +
            "\u7f6e\u4fe1\u5ea6    " + confidence.ToString("F0") + "%\n" +
            "\u53d1\u751f\u65f6\u95f4  " + ResolveOccurTime(marker) + "\n" +
            "\u7b3c\u4f4d\u7f16\u53f7  " + locationCode + "\n" +
            "\u7b3c\u4f4d\u4f4d\u7f6e  " + locationDescription + "\n" +
            "\u56fe\u50cf\u7f16\u53f7  " + DetailImageCode + "\n" +
            "\u673a\u5668\u4eba\u7f16\u53f7  " + DetailRobotCode + "\n" +
            "SLAM      (" + marker.slamX.ToString("F3") + ", " + marker.slamY.ToString("F3") + ")";
    }

    private void CreateAbnormalInfoRows(Transform parent, Font font, AbnormalMarker marker)
    {
        bool english = PoultryTwinHUDLanguageSwitcher.IsEnglish();
        if (marker == null)
        {
            CreateAbnormalInfoRow(parent, font, 0, english ? "Status" : "\u72b6\u6001", english ? "No abnormal data" : "\u672a\u627e\u5230\u5f02\u5e38\u6570\u636e", 17);
            return;
        }

        float confidence = marker.abnormalValue <= 1f ? marker.abnormalValue * 100f : marker.abnormalValue;
        string locationCode = string.IsNullOrWhiteSpace(marker.locationCode)
            ? FormatCageCode(marker.row, marker.layer, marker.cage)
            : marker.locationCode;
        string locationDescription = string.IsNullOrWhiteSpace(marker.locationDescription)
            ? FormatChineseCageLocation(marker.row, marker.layer, marker.cage)
            : marker.locationDescription;
        string convertedEnglishLocation = string.Empty;
        string convertedChineseLocation = string.Empty;
        if (TryConvertLegacyCageCode(locationCode, out string convertedLocationCode, out convertedEnglishLocation, out convertedChineseLocation))
        {
            locationCode = convertedLocationCode;
            locationDescription = convertedChineseLocation;
        }
        if (english)
        {
            if (!string.IsNullOrWhiteSpace(convertedEnglishLocation))
            {
                locationDescription = convertedEnglishLocation;
            }
            else
            {
                locationDescription = FormatEnglishCageLocation(marker.row, marker.layer, marker.cage);
            }
        }

        CreateAbnormalInfoRow(parent, font, 0, english ? "Type" : "\u5f02\u5e38\u7c7b\u578b", english ? ToEnglishAbnormalType(marker.abnormalType) : Safe(marker.abnormalType, "\u5f02\u5e38"), 17);
        CreateAbnormalInfoRow(parent, font, 1, english ? "Confidence" : "\u7f6e\u4fe1\u5ea6", confidence.ToString("F0") + "%", 17);
        CreateAbnormalInfoRow(parent, font, 2, english ? "Time" : "\u53d1\u751f\u65f6\u95f4", ResolveOccurTime(marker), 17);
        CreateAbnormalInfoRow(parent, font, 3, english ? "Cage Code" : "\u7b3c\u4f4d\u7f16\u53f7", locationCode, 17);
        CreateAbnormalInfoRow(parent, font, 4, english ? "Cage Location" : "\u7b3c\u4f4d\u4f4d\u7f6e", locationDescription, 17);
        CreateAbnormalInfoRow(parent, font, 5, english ? "Robot ID" : "\u673a\u5668\u4eba\u7f16\u53f7", DetailRobotCode, 17);
        CreateAbnormalInfoRow(parent, font, 6, "SLAM", "(" + marker.slamX.ToString("F3") + ", " + marker.slamY.ToString("F3") + ")", 17);

        Text imageLabel = CreateText("AbnormalInfoImageLabel", parent, font, 15, new Color(0.28f, 0.45f, 0.50f, 1f), FontStyle.Normal);
        Pin(imageLabel.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -252f), new Vector2(92f, 24f));
        imageLabel.text = english ? "Image ID" : "\u56fe\u50cf\u7f16\u53f7";

        Text imageValue = CreateText("AbnormalInfoImageValue", parent, font, 14, bodyColor, FontStyle.Bold);
        Pin(imageValue.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(126f, -252f), new Vector2(-30f, 24f));
        imageValue.text = DetailImageCode;
    }

    private void CreateAbnormalInfoRow(Transform parent, Font font, int row, string label, string value, int valueSize)
    {
        float y = -64f - row * 28f;

        Text labelText = CreateText("AbnormalInfoLabel_" + row, parent, font, 15, new Color(0.28f, 0.45f, 0.50f, 1f), FontStyle.Normal);
        Pin(labelText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, y), new Vector2(108f, 24f));
        labelText.text = label;

        Text valueText = CreateText("AbnormalInfoValue_" + row, parent, font, valueSize, bodyColor, FontStyle.Normal);
        Pin(valueText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(146f, y), new Vector2(-30f, 24f));
        valueText.text = value;
    }

    private static string ToEnglishAbnormalType(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Abnormal";
        }

        if (value.Contains("\u6b7b\u9e21")) return "Dead";
        if (value.Contains("\u5f20\u5634")) return "Open-mouth";
        if (value.Contains("\u58f0\u97f3")) return "Sound";
        if (value.Contains("\u505c\u4ea7")) return "Stopped laying";
        if (value.Contains("\u7ea2\u5916")) return "Infrared";
        return value;
    }

    private static string ToEnglishCageLocation(string value, int fallbackColumn, int fallbackTier, int fallbackGroup)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Column " + fallbackColumn + " · Tier " + fallbackTier + " · Group " + fallbackGroup;
        }

        return value
            .Replace("\u7b2c", "")
            .Replace("\u5217", " col")
            .Replace("\u5c42", " tier")
            .Replace("\u7ec4", " group");
    }

    private string BuildNearestEnvironmentText()
    {
        PoultryTwinHUDController.EnvironmentSnapshot environment = GetRobotEnvironmentSnapshot();
        bool hasRisk = HasEnvironmentRisk(environment);

        return
            "\u6570\u636e\u6765\u6e90    \u673a\u5668\u4eba " + DetailRobotCode + "        " +
            "\u91c7\u96c6\u65f6\u95f4    " + ResolveOccurTime(GetComponent<AbnormalMarker>()) + "\n" +
            "\u72b6\u6001          " + (hasRisk ? "\u5b58\u5728\u73af\u5883\u98ce\u9669" : "\u73af\u5883\u53c2\u6570\u6b63\u5e38") + "\n" +
            "\u6e29\u5ea6          " + environment.temperature.ToString("F1") + "\u2103        " +
            "\u6e7f\u5ea6 " + environment.humidity.ToString("F1") + "%        " +
            "CO2 " + environment.co2.ToString("F0") + " ppm        " +
            "\u6c28\u6c14 " + environment.ammonia.ToString("F1") + " ppm\n" +
            "\u98ce\u901f          " + environment.windSpeed.ToString("F1") + " m/s        " +
            "\u5149\u7167 " + environment.light.ToString("F0") + " lx        " +
            "PM10 " + environment.pm10.ToString("F0") + "        " +
            "PM2.5 " + environment.tsp.ToString("F0");
    }

    private void CreateEnvironmentMetric(Transform parent, Font font, int index, string label, string value, bool upperRow)
    {
        int column = index % 4;
        int row = upperRow ? 0 : 1;
        float x = 30f + column * 230f;
        float y = -110f - row * 48f;

        Text labelText = CreateText("EnvironmentMetricLabel_" + index, parent, font, 13, new Color(0.26f, 0.42f, 0.46f, 1f), FontStyle.Normal);
        Pin(labelText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(x, y), new Vector2(64f, 22f));
        labelText.text = label;

        Text valueText = CreateText("EnvironmentMetricValue_" + index, parent, font, 18, bodyColor, FontStyle.Bold);
        Pin(valueText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(x + 72f, y + 1f), new Vector2(150f, 24f));
        valueText.text = value;
    }

    private bool HasEnvironmentRisk(PoultryTwinHUDController.EnvironmentSnapshot environment)
    {
        return
            environment.temperature < 18f || environment.temperature > 30f ||
            environment.humidity < 45f || environment.humidity > 75f ||
            environment.co2 > 1500f ||
            environment.ammonia > 15f;
    }

    private PoultryTwinHUDController.EnvironmentSnapshot GetRobotEnvironmentSnapshot()
    {
        return new PoultryTwinHUDController.EnvironmentSnapshot
        {
            temperature = DetailTemperature,
            humidity = DetailHumidity,
            co2 = DetailCo2,
            windSpeed = DetailWindSpeed,
            light = DetailLight,
            ammonia = DetailAmmonia,
            pm10 = DetailPm10,
            tsp = DetailTsp,
            hasData = true
        };
    }

    private static void CloseCurrentDetailPanel(bool restoreOverview)
    {
        if (currentDetailPanel != null)
        {
            if (Application.isPlaying)
            {
                Destroy(currentDetailPanel);
            }
            else
            {
                DestroyImmediate(currentDetailPanel);
            }

            currentDetailPanel = null;
        }

        if (restoreOverview)
        {
            RestoreOverviewUiAfterDetail();
        }
    }

    private static void HideOverviewUiForDetail()
    {
        RestoreOverviewUiAfterDetail();

        Canvas[] canvases = FindObjectsOfType<Canvas>(true);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas == null || !canvas.gameObject.activeInHierarchy)
            {
                continue;
            }

            HideObjectForDetail(canvas.gameObject);
        }

        TextMesh[] textMeshes = FindObjectsOfType<TextMesh>(true);
        for (int i = 0; i < textMeshes.Length; i++)
        {
            TextMesh textMesh = textMeshes[i];
            if (textMesh == null || !textMesh.gameObject.activeInHierarchy)
            {
                continue;
            }

            HideObjectForDetail(textMesh.gameObject);
        }

        AbnormalInfoPanelView[] panels = FindObjectsOfType<AbnormalInfoPanelView>(true);
        for (int i = 0; i < panels.Length; i++)
        {
            AbnormalInfoPanelView panel = panels[i];
            if (panel == null)
            {
                continue;
            }

            HideChildForDetail(panel.transform, "PanelConnector");
        }

        FixedMonitoringPoint[] monitoringPoints = FindObjectsOfType<FixedMonitoringPoint>(true);
        for (int i = 0; i < monitoringPoints.Length; i++)
        {
            FixedMonitoringPoint point = monitoringPoints[i];
            if (point == null || !point.gameObject.activeInHierarchy)
            {
                continue;
            }

            HideObjectForDetail(point.gameObject);
        }
    }

    private static void HideObjectForDetail(GameObject target)
    {
        if (target == null || !target.activeSelf || hiddenOverviewObjects.Contains(target))
        {
            return;
        }

        hiddenOverviewObjects.Add(target);
        target.SetActive(false);
    }

    private static void HideChildForDetail(Transform parent, string childName)
    {
        if (parent == null)
        {
            return;
        }

        Transform child = parent.Find(childName);
        if (child == null || !child.gameObject.activeSelf)
        {
            return;
        }

        HideObjectForDetail(child.gameObject);
    }

    private static void RestoreOverviewUiAfterDetail()
    {
        for (int i = 0; i < hiddenOverviewObjects.Count; i++)
        {
            GameObject item = hiddenOverviewObjects[i];
            if (item != null)
            {
                item.SetActive(true);
            }
        }

        hiddenOverviewObjects.Clear();
    }

    private IEnumerator HighlightMarker()
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        MaterialPropertyBlock block = new MaterialPropertyBlock();

        for (int i = 0; i < 36; i++)
        {
            Color color = i % 2 == 0
                ? new Color(1f, 0.85f, 0.05f, 1f)
                : new Color(0.93f, 0.23f, 0.20f, 1f);

            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null || renderer.GetComponent<TextMesh>() != null)
                {
                    continue;
                }

                renderer.GetPropertyBlock(block);
                block.SetColor("_Color", color);
                block.SetColor("_BaseColor", color);
                renderer.SetPropertyBlock(block);
            }

            yield return new WaitForSeconds(0.12f);
        }

        highlightRoutine = null;
    }

    private static Camera FindUiCamera()
    {
        if (Camera.main != null)
        {
            return Camera.main;
        }

        return FindObjectOfType<Camera>();
    }

    private IEnumerator LoadDetailImage(string url, RawImage target)
    {
        using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(url))
        {
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success || target == null)
            {
                yield break;
            }

            Texture2D texture = DownloadHandlerTexture.GetContent(request);
            if (texture != null)
            {
                target.texture = texture;
                target.color = Color.white;
            }
        }
    }

    private static Texture2D LoadLocalImage(string imageUrl)
    {
        string resourceName = GetLocalResourceName(imageUrl);
        if (string.IsNullOrWhiteSpace(resourceName))
        {
            return null;
        }

        Texture2D texture = LoadTextureFromResources(LocalImageFolder + "/" + resourceName);
        if (texture != null) return texture;

        texture = LoadTextureFromResources(resourceName);
        if (texture != null) return texture;

        Debug.LogWarning("Local abnormal detail image not found in Resources: " + LocalImageFolder + "/" + resourceName + " or " + resourceName);
        return null;
    }

    private static Texture2D LoadTextureFromResources(string path)
    {
        Texture2D texture = Resources.Load<Texture2D>(path);
        if (texture != null)
        {
            return texture;
        }

        Sprite sprite = Resources.Load<Sprite>(path);
        return sprite != null ? sprite.texture : null;
    }

    private static string GetLocalResourceName(string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        string value = imageUrl.Trim();
        if (value.StartsWith("http://") || value.StartsWith("https://"))
        {
            return null;
        }

        if (value.StartsWith("resource://"))
        {
            value = value.Substring("resource://".Length);
        }

        value = value.Replace("\\", "/");
        int slash = value.LastIndexOf('/');
        if (slash >= 0)
        {
            value = value.Substring(slash + 1);
        }

        int dot = value.LastIndexOf('.');
        if (dot > 0)
        {
            value = value.Substring(0, dot);
        }

        return value;
    }

    /// <summary>
    /// 这条异常自己的发生时间：优先用后端下发的 occurTime（AbnormalMarker.occurTime），
    /// 只有缺失或占位符时才退回当前时间。
    ///
    /// 旧实现是一个常量 "2025-12-19 13:34:56"，所有异常卡片、详情弹窗都显示同一个时间，
    /// 看着像数据没接上。改成按事件取值后，每条记录显示各自的真实时间。
    /// </summary>
    private static string ResolveOccurTime(AbnormalMarker marker)
    {
        if (marker != null)
        {
            string value = marker.occurTime;
            if (!string.IsNullOrWhiteSpace(value))
            {
                value = value.Trim();
                if (value != "--" && value != "-" && value != "\u2014")
                {
                    return value;
                }
            }
        }

        return System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private static string Safe(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static Image CreateImage(string objectName, Transform parent, Color color)
    {
        GameObject gameObject = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        gameObject.transform.SetParent(parent, false);
        Image image = gameObject.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static void AddCardOutline(Image image, Color color)
    {
        if (image == null)
        {
            return;
        }

        Outline outline = image.gameObject.AddComponent<Outline>();
        outline.effectColor = color;
        outline.effectDistance = new Vector2(1.5f, -1.5f);
    }

    private static Text CreateText(string objectName, Transform parent, Font font, int fontSize, Color color, FontStyle style)
    {
        GameObject gameObject = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        gameObject.transform.SetParent(parent, false);
        Text text = gameObject.GetComponent<Text>();
        text.font = font;
        text.fontSize = fontSize;
        text.fontStyle = style;
        text.color = color;
        text.alignment = TextAnchor.MiddleLeft;
        text.raycastTarget = false;
        return text;
    }

    private static Button CreateButton(string objectName, Transform parent, Font font, string label, Color color)
    {
        GameObject gameObject = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
        gameObject.transform.SetParent(parent, false);

        Image image = gameObject.GetComponent<Image>();
        image.color = color;

        Button button = gameObject.GetComponent<Button>();
        ColorBlock colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = color * 1.08f;
        colors.pressedColor = color * 0.85f;
        colors.selectedColor = color;
        button.colors = colors;

        Text text = CreateText("Label", gameObject.transform, font, 15, Color.white, FontStyle.Bold);
        text.alignment = TextAnchor.MiddleCenter;
        Stretch(text.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        text.text = label;

        return button;
    }

    private static void Pin(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    private static void Stretch(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
    }
}

