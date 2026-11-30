using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;

public class AbnormalInfoPanelView : MonoBehaviour
{
    private const float CanvasScale = 0.004f;
    private const string LocalImageFolder = "AbnormalChickenImages";
    private static bool hasForcedLanguageMode;
    private static bool forcedEnglishMode;

    private readonly Color panelColor = new Color(0.91f, 0.98f, 0.99f, 0.96f);
    private readonly Color accentColor = new Color(0.91f, 0.23f, 0.20f, 1f);
    private readonly Color titleColor = new Color(0.08f, 0.21f, 0.26f, 1f);
    private readonly Color bodyColor = new Color(0.20f, 0.34f, 0.38f, 1f);

    private RectTransform panelRect;
    private RawImage photo;
    private Text titleText;
    private Text confidenceText;
    private Text locationText;
    private Text timeText;
    private Button locateButton;
    private Button detailButton;
    private LineRenderer connector;
    private Coroutine imageRoutine;
    private Vector3 desiredPanelPosition;
    private bool hasDesiredPanelPosition;
    private Vector3 requestedPanelPosition;
    private AbnormalEventActions actions;
    private float lastFallbackClickTime = -999f;
    private string currentAbnormalType;
    private float currentConfidence;
    private string currentLocation;
    private string currentOccurTime;
    private bool lastEnglishState;

    [Min(0f)]
    public float maxConnectorLength = 0f;

    public static void SetGlobalEnglishMode(bool english)
    {
        hasForcedLanguageMode = true;
        forcedEnglishMode = english;

        AbnormalInfoPanelView[] panels = FindObjectsOfType<AbnormalInfoPanelView>(true);
        for (int i = 0; i < panels.Length; i++)
        {
            if (panels[i] != null)
            {
                panels[i].RefreshLanguage();
            }
        }
    }

    private void OnEnable()
    {
        PoultryTwinHUDLanguageSwitcher.LanguageChanged += HandleLanguageChanged;
        ApplyLanguageText();
    }

    private void OnDisable()
    {
        PoultryTwinHUDLanguageSwitcher.LanguageChanged -= HandleLanguageChanged;
    }

    private void HandleLanguageChanged(PoultryTwinHUDLanguageSwitcher.Language language)
    {
        ApplyLanguageText();
    }

    public void Initialize(string abnormalType, float confidence, string location, string occurTime, string imageUrl, Vector3 panelWorldPosition)
    {
        desiredPanelPosition = panelWorldPosition;
        hasDesiredPanelPosition = true;
        requestedPanelPosition = LimitPanelDistance(desiredPanelPosition);
        currentAbnormalType = abnormalType;
        currentConfidence = confidence;
        currentLocation = location;
        currentOccurTime = occurTime;
        BuildIfNeeded();
        ApplyLanguageText();

        Texture2D localTexture = LoadLocalImage(imageUrl);
        if (localTexture != null)
        {
            photo.texture = localTexture;
            photo.color = Color.white;
        }
        else if (Application.isPlaying)
        {
            if (imageRoutine != null) StopCoroutine(imageRoutine);
            if (!string.IsNullOrWhiteSpace(imageUrl)) imageRoutine = StartCoroutine(LoadImage(imageUrl));
            photo.color = string.IsNullOrWhiteSpace(imageUrl)
                ? new Color(0.82f, 0.89f, 0.91f, 1f)
                : Color.white;
        }
        else
        {
            photo.color = string.IsNullOrWhiteSpace(imageUrl)
                ? new Color(0.82f, 0.89f, 0.91f, 1f)
                : Color.white;
        }
    }

    public void SetConnectorLengthLimit(float length)
    {
        maxConnectorLength = Mathf.Max(0f, length);

        if (!hasDesiredPanelPosition)
        {
            if (panelRect == null)
            {
                return;
            }

            desiredPanelPosition = panelRect.position;
            hasDesiredPanelPosition = true;
        }

        requestedPanelPosition = LimitPanelDistance(desiredPanelPosition);

        if (panelRect != null)
        {
            panelRect.position = requestedPanelPosition;
            UpdateConnector();
        }
    }

    private void BuildIfNeeded()
    {
        if (panelRect != null) return;

        DisableLegacyVisual("InfoPanelCanvas");
        DisableLegacyVisual("LineRoot");

        Font font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        EnsureEventSystem();
        GameObject canvasObject = new GameObject("AbnormalInfoPanel", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasObject.AddComponent<CrispUIEnhancer>();
        canvasObject.transform.SetParent(transform, false);
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = FindUiCamera();
        canvas.sortingOrder = 20;
        CanvasScaler canvasScaler = canvasObject.GetComponent<CanvasScaler>();
        canvasScaler.dynamicPixelsPerUnit = 24f;
        canvasScaler.referencePixelsPerUnit = 100f;
        canvasObject.AddComponent<AbnormalInfoPanelBillboard>();
        panelRect = canvasObject.GetComponent<RectTransform>();
        panelRect.sizeDelta = new Vector2(320f, 170f);
        Vector3 parentScale = transform.lossyScale;
        panelRect.localScale = new Vector3(
            SafeDivide(CanvasScale, parentScale.x),
            SafeDivide(CanvasScale, parentScale.y),
            SafeDivide(CanvasScale, parentScale.z)
        );
        panelRect.position = requestedPanelPosition;
        panelRect.rotation = Quaternion.identity;

        Image background = CreateImage("Background", panelRect, panelColor);
        Stretch(background.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        Outline outline = background.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0.18f, 0.55f, 0.62f, 0.85f);
        outline.effectDistance = new Vector2(2f, -2f);

        Image accent = CreateImage("AlertAccent", panelRect, accentColor);
        Stretch(accent.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -6f), Vector2.zero);

        GameObject photoObject = new GameObject("Photo", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
        photoObject.transform.SetParent(panelRect, false);
        photo = photoObject.GetComponent<RawImage>();
        photo.color = Color.white;
        Pin(photo.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(12f, 10f), new Vector2(100f, 94f));

        titleText = CreateText("AbnormalType", panelRect, font, 20, accentColor, FontStyle.Bold);
        Pin(titleText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(124f, -13f), new Vector2(-132f, 28f));
        confidenceText = CreateText("Confidence", panelRect, font, 15, titleColor, FontStyle.Bold);
        Pin(confidenceText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(124f, -43f), new Vector2(-132f, 22f));
        locationText = CreateText("Location", panelRect, font, 13, bodyColor, FontStyle.Normal);
        locationText.verticalOverflow = VerticalWrapMode.Overflow;
        Pin(locationText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(124f, -68f), new Vector2(-132f, 40f));
        timeText = CreateText("OccurTime", panelRect, font, 13, bodyColor, FontStyle.Normal);
        Pin(timeText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(124f, -106f), new Vector2(-132f, 20f));

        actions = GetComponent<AbnormalEventActions>();
        if (actions == null)
        {
            actions = gameObject.AddComponent<AbnormalEventActions>();
        }

        BoxCollider clickCollider = canvasObject.AddComponent<BoxCollider>();
        clickCollider.center = Vector3.zero;
        clickCollider.size = new Vector3(320f, 170f, 8f);
        clickCollider.isTrigger = false;

        AbnormalPanelClickProxy clickProxy = canvasObject.AddComponent<AbnormalPanelClickProxy>();
        clickProxy.target = actions;

        background.raycastTarget = true;
        Button cardButton = background.gameObject.AddComponent<Button>();
        cardButton.transition = Selectable.Transition.None;
        cardButton.onClick.AddListener(actions.ShowDetailPanel);

        locateButton = CreateButton("Locate3DButton", panelRect, font, "涓夌淮瀹氫綅", accentColor);
        Pin(locateButton.GetComponent<RectTransform>(), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(124f, 14f), new Vector2(82f, 26f));
        locateButton.onClick.AddListener(actions.LocateIn3D);

        detailButton = CreateButton("DetailButton", panelRect, font, "鏌ョ湅璇︽儏", new Color(0.28f, 0.43f, 0.49f, 1f));
        Pin(detailButton.GetComponent<RectTransform>(), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(214f, 14f), new Vector2(82f, 26f));
        detailButton.onClick.AddListener(actions.ShowDetailPanel);

        CreateConnector();
    }

    private void CreateConnector()
    {
        GameObject lineObject = new GameObject("PanelConnector");
        lineObject.transform.SetParent(transform, false);
        connector = lineObject.AddComponent<LineRenderer>();
        connector.useWorldSpace = true;
        connector.positionCount = 2;
        connector.startWidth = 0.012f;
        connector.endWidth = 0.006f;
        connector.startColor = accentColor;
        connector.endColor = new Color(accentColor.r, accentColor.g, accentColor.b, 0.65f);
        Shader shader = Shader.Find("Sprites/Default");
        if (shader != null) connector.sharedMaterial = new Material(shader);
        UpdateConnector();
    }

    private void LateUpdate()
    {
        ApplyLanguageText();
        UpdateConnector();
        HandleFallbackPanelClick();
    }

    private void HandleFallbackPanelClick()
    {
        if (!Application.isPlaying || panelRect == null || actions == null)
        {
            return;
        }

        if (!Input.GetMouseButtonDown(0))
        {
            return;
        }

        Camera uiCamera = FindUiCamera();
        if (!RectTransformUtility.RectangleContainsScreenPoint(panelRect, Input.mousePosition, uiCamera))
        {
            return;
        }

        if (Time.unscaledTime - lastFallbackClickTime < 0.2f)
        {
            return;
        }

        lastFallbackClickTime = Time.unscaledTime;
        Debug.Log("Abnormal panel clicked by fallback hit test.", this);
        actions.ShowDetailPanel();
    }

    private void UpdateConnector()
    {
        if (connector == null || panelRect == null) return;

        Vector3 markerCenter = GetMarkerWorldCenter();
        Vector3 panelCenter = panelRect.position;
        Vector3 towardPanel = panelCenter - markerCenter;
        if (towardPanel.sqrMagnitude < 0.0001f)
        {
            connector.enabled = false;
            return;
        }

        connector.enabled = true;
        Vector3 panelDirection = towardPanel;
        // 鍗＄墖涓栫晫瀹藉害绾︿负 430 * 0.004 = 1.72锛岀粓鐐硅惤鍦ㄥ崱鐗囬潬杩戝紓甯搁浮鐨勪竴渚ц竟缂樸€?        //Vector3 horizontalTowardPanel = towardPanel;
        panelDirection.y = 0f;
        if (panelDirection.sqrMagnitude < 0.0001f)
        {
            panelDirection = towardPanel;
        }

        Vector3 panelEdge = panelCenter - panelDirection.normalized * 0.64f;

        connector.SetPosition(0, markerCenter);
        connector.SetPosition(1, panelEdge);
    }

    private Vector3 LimitPanelDistance(Vector3 desiredPanelPosition)
    {
        if (maxConnectorLength <= 0f)
        {
            return desiredPanelPosition;
        }

        const float panelHalfWidth = 0.64f;
        Vector3 markerCenter = GetMarkerWorldCenter();
        Vector3 horizontalOffset = desiredPanelPosition - markerCenter;
        horizontalOffset.y = 0f;

        float maxPanelCenterDistance = panelHalfWidth + maxConnectorLength;

        if (horizontalOffset.sqrMagnitude <= maxPanelCenterDistance * maxPanelCenterDistance)
        {
            return desiredPanelPosition;
        }

        Vector3 limitedPosition = markerCenter + horizontalOffset.normalized * maxPanelCenterDistance;
        limitedPosition.y = desiredPanelPosition.y;
        return limitedPosition;
    }

    private void ApplyLanguageText()
    {
        if (titleText == null || confidenceText == null || locationText == null || timeText == null)
        {
            return;
        }

        bool english = IsEnglishMode();
        lastEnglishState = english;
        float percent = currentConfidence <= 1f ? currentConfidence * 100f : currentConfidence;

        if (english)
        {
            // 英文世界空间卡片使用纯黑正文，避免蓝灰色文字在浅色背景和远景中发虚。
            confidenceText.color = Color.black;
            locationText.color = Color.black;
            timeText.color = Color.black;
            titleText.text = ToEnglishAbnormalType(currentAbnormalType);
            titleText.fontSize = 18;
            confidenceText.text = "Conf.  " + percent.ToString("F0") + "%";
            locationText.text = string.IsNullOrWhiteSpace(currentLocation) ? "Cage: --\n--" : ToEnglishLocation(currentLocation);
            timeText.text = "Time  " + (string.IsNullOrWhiteSpace(currentOccurTime) ? "--" : currentOccurTime);
            SetButtonLabel(locateButton, "Locate");
            SetButtonLabel(detailButton, "Details");
            return;
        }

        confidenceText.color = titleColor;
        locationText.color = bodyColor;
        timeText.color = bodyColor;
        titleText.text = string.IsNullOrWhiteSpace(currentAbnormalType) ? "\u5f02\u5e38\u544a\u8b66" : currentAbnormalType;
        titleText.fontSize = 20;
        confidenceText.text = "\u7f6e\u4fe1\u5ea6  " + percent.ToString("F0") + "%";
        locationText.text = string.IsNullOrWhiteSpace(currentLocation) ? "\u7b3c\u4f4d\uff1a--\n--" : ToChineseLocation(currentLocation);
        timeText.text = "\u53d1\u751f\u65f6\u95f4  " + (string.IsNullOrWhiteSpace(currentOccurTime) ? "--" : currentOccurTime);
        SetButtonLabel(locateButton, "\u4e09\u7ef4\u5b9a\u4f4d");
        SetButtonLabel(detailButton, "\u67e5\u770b\u8be6\u60c5");
    }

    public void RefreshLanguage()
    {
        ApplyLanguageText();
    }

    private static bool IsEnglishMode()
    {
        if (hasForcedLanguageMode && forcedEnglishMode)
        {
            return true;
        }

        if (PoultryTwinHUDLanguageSwitcher.IsEnglish())
        {
            return true;
        }

        Text[] texts = Resources.FindObjectsOfTypeAll<Text>();
        for (int i = 0; i < texts.Length; i++)
        {
            Text text = texts[i];
            if (text == null || text.transform == null)
            {
                continue;
            }

            string value = text.text == null ? string.Empty : text.text.Trim();
            if (value == "CN" && HasAncestorNamed(text.transform, "LanguageToggleButton"))
            {
                return true;
            }

            if (value.Contains("Broiler House Digital Twin") || value.Contains("Digital Twin Monitoring Platform"))
            {
                return true;
            }
        }

        if (HasTmpEnglishTitle())
        {
            return true;
        }

        return false;
    }

    private static bool HasTmpEnglishTitle()
    {
        System.Type tmpTextType = System.Type.GetType("TMPro.TMP_Text, Unity.TextMeshPro");
        if (tmpTextType == null)
        {
            return false;
        }

        System.Reflection.PropertyInfo textProperty = tmpTextType.GetProperty("text");
        if (textProperty == null)
        {
            return false;
        }

        Object[] objects = Resources.FindObjectsOfTypeAll(tmpTextType);
        for (int i = 0; i < objects.Length; i++)
        {
            Object obj = objects[i];
            if (obj == null)
            {
                continue;
            }

            string value = textProperty.GetValue(obj, null) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            value = value.Trim();
            if (value == "CN" || value.Contains("Broiler House Digital Twin") || value.Contains("Digital Twin Monitoring Platform"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAncestorNamed(Transform transform, string objectName)
    {
        Transform current = transform;
        while (current != null)
        {
            if (current.name == objectName)
            {
                return true;
            }

            current = current.parent;
        }

        return false;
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

    private static string ToEnglishLocation(string value)
    {
        if (TryBuildCageDisplayFromAnyLocation(value, out string normalizedCode, out _, out string normalizedEnglish))
        {
            return "Cage: " + normalizedCode + "\n" + normalizedEnglish;
        }

        if (AbnormalEventActions.TryConvertLegacyCageCode(value, out string convertedCode, out string englishDescription, out _))
        {
            return "Cage: " + convertedCode + "\n" + englishDescription;
        }

        if (TryExtractFormattedCageCode(value, out string formattedCode, out string formattedEnglishDescription))
        {
            return "Cage: " + formattedCode + "\n" + formattedEnglishDescription;
        }

        return value
            .Replace("\u7b3c\u4f4d\uff1a", "Cage: ")
            .Replace("\u7b3c\u4f4d:", "Cage: ")
            .Replace("\u7b2c", "")
            .Replace("\u6392", " row")
            .Replace("\u5217", " col")
            .Replace("\u5c42", " tier")
            .Replace("\u7ec4", " group");
    }

    private static bool TryBuildCageDisplayFromAnyLocation(string value, out string cageCode, out string chineseDescription, out string englishDescription)
    {
        cageCode = string.Empty;
        chineseDescription = string.Empty;
        englishDescription = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        System.Text.RegularExpressions.Match legacy = System.Text.RegularExpressions.Regex.Match(
            value,
            @"R\s*(\d+)\s*-\s*C\s*(\d+)\s*-\s*L\s*(\d+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        );
        if (legacy.Success)
        {
            int column = int.Parse(legacy.Groups[1].Value);
            int group = int.Parse(legacy.Groups[2].Value);
            int tier = int.Parse(legacy.Groups[3].Value);
            return BuildCageDisplay(column, tier, group, out cageCode, out chineseDescription, out englishDescription);
        }

        System.Text.RegularExpressions.Match formatted = System.Text.RegularExpressions.Regex.Match(
            value,
            @"C\s*(\d+)\s*-\s*T\s*(\d+)\s*-\s*G\s*(\d+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        );
        if (formatted.Success)
        {
            int column = int.Parse(formatted.Groups[1].Value);
            int tier = int.Parse(formatted.Groups[2].Value);
            int group = int.Parse(formatted.Groups[3].Value);
            return BuildCageDisplay(column, tier, group, out cageCode, out chineseDescription, out englishDescription);
        }

        System.Text.RegularExpressions.Match english = System.Text.RegularExpressions.Regex.Match(
            value,
            @"(\d+)\s*row.*?(\d+)\s*col.*?(\d+)\s*(?:layer|tier)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
        );
        if (english.Success)
        {
            int group = int.Parse(english.Groups[1].Value);
            int column = int.Parse(english.Groups[2].Value);
            int tier = int.Parse(english.Groups[3].Value);
            return BuildCageDisplay(column, tier, group, out cageCode, out chineseDescription, out englishDescription);
        }

        return false;
    }

    private static bool BuildCageDisplay(int column, int tier, int group, out string cageCode, out string chineseDescription, out string englishDescription)
    {
        cageCode = AbnormalEventActions.FormatCageCode(column, tier, group);
        chineseDescription = AbnormalEventActions.FormatChineseCageLocation(column, tier, group);
        englishDescription = AbnormalEventActions.FormatEnglishCageLocation(column, tier, group);
        return true;
    }

    private static bool TryExtractFormattedCageCode(string value, out string formattedCode, out string englishDescription)
    {
        formattedCode = string.Empty;
        englishDescription = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        int start = -1;
        for (int index = 0; index < value.Length - 1; index++)
        {
            if (value[index] == 'C' && char.IsDigit(value[index + 1]))
            {
                start = index;
                break;
            }
        }

        if (start < 0)
        {
            return false;
        }

        int end = value.Length;
        for (int index = start; index < value.Length; index++)
        {
            char ch = value[index];
            if (char.IsWhiteSpace(ch) || ch == '\n' || ch == '\r')
            {
                end = index;
                break;
            }
        }

        string candidate = value.Substring(start, end - start).Trim();
        string[] parts = candidate.Split('-');
        if (parts.Length != 3 ||
            !TryParseFormattedCodePart(parts[0], 'C', out int column) ||
            !TryParseFormattedCodePart(parts[1], 'T', out int tier) ||
            !TryParseFormattedCodePart(parts[2], 'G', out int group))
        {
            return false;
        }

        formattedCode = AbnormalEventActions.FormatCageCode(column, tier, group);
        englishDescription = AbnormalEventActions.FormatEnglishCageLocation(column, tier, group);
        return true;
    }

    private static bool TryParseFormattedCodePart(string part, char prefix, out int value)
    {
        value = 0;
        part = string.IsNullOrWhiteSpace(part) ? string.Empty : part.Trim();
        if (part.Length < 2 || part[0] != prefix)
        {
            return false;
        }

        return int.TryParse(part.Substring(1), out value);
    }

    private static string ToChineseLocation(string value)
    {
        if (TryBuildCageDisplayFromAnyLocation(value, out string normalizedCode, out string normalizedChinese, out _))
        {
            return "\u7b3c\u4f4d\uff1a" + normalizedCode + "\n" + normalizedChinese;
        }

        if (AbnormalEventActions.TryConvertLegacyCageCode(value, out string convertedCode, out _, out string chineseDescription))
        {
            return "\u7b3c\u4f4d\uff1a" + convertedCode + "\n" + chineseDescription;
        }

        return value;
    }

    private static void SetButtonLabel(Button button, string label)
    {
        if (button == null)
        {
            return;
        }

        Text text = button.GetComponentInChildren<Text>(true);
        if (text != null)
        {
            text.text = label;
        }
    }

    private Vector3 GetMarkerWorldCenter()
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        bool initialized = false;
        Bounds bounds = new Bounds(transform.position, Vector3.zero);
        for (int index = 0; index < renderers.Length; index++)
        {
            Renderer renderer = renderers[index];
            if (renderer == null || !renderer.enabled || renderer == connector) continue;
            if (!initialized)
            {
                bounds = renderer.bounds;
                initialized = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }
        return initialized ? bounds.center : transform.position;
    }

    private static float SafeDivide(float value, float divisor)
    {
        return Mathf.Abs(divisor) < 0.0001f ? value : value / Mathf.Abs(divisor);
    }

    private static Camera FindUiCamera()
    {
        if (Camera.main != null)
        {
            return Camera.main;
        }

        return FindObjectOfType<Camera>();
    }

    private IEnumerator LoadImage(string url)
    {
        Debug.Log("Loading abnormal image: " + url, this);
        using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(url))
        {
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("Failed to load abnormal image: " + request.error + "\nURL: " + url, this);
                imageRoutine = null;
                yield break;
            }

            Texture2D loadedTexture = DownloadHandlerTexture.GetContent(request);
            if (loadedTexture == null)
            {
                Debug.LogError("Abnormal image request succeeded, but no texture was decoded. URL: " + url, this);
                imageRoutine = null;
                yield break;
            }

            photo.texture = loadedTexture;
            photo.color = Color.white;
            Debug.Log(
                "Loaded abnormal image: " + loadedTexture.width + "x" + loadedTexture.height + "\nURL: " + url,
                this
            );
        }
        imageRoutine = null;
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

        Debug.LogWarning("Local abnormal image not found in Resources: " + LocalImageFolder + "/" + resourceName + " or " + resourceName);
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

    private void DisableLegacyVisual(string objectName)
    {
        Transform[] children = GetComponentsInChildren<Transform>(true);
        for (int index = 0; index < children.Length; index++)
        {
            if (children[index] != transform && children[index].name == objectName)
            {
                children[index].gameObject.SetActive(false);
            }
        }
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

        Text text = CreateText("Label", gameObject.transform, font, 13, Color.white, FontStyle.Bold);
        text.alignment = TextAnchor.MiddleCenter;
        Stretch(text.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        text.text = label;

        return button;
    }

    private static void EnsureEventSystem()
    {
        if (EventSystem.current != null)
        {
            EventSystem.current.gameObject.SetActive(true);
            EventSystem.current.enabled = true;
            StandaloneInputModule currentInput = EventSystem.current.GetComponent<StandaloneInputModule>();
            if (currentInput == null)
            {
                currentInput = EventSystem.current.gameObject.AddComponent<StandaloneInputModule>();
            }

            currentInput.enabled = true;
            return;
        }

        EventSystem existing = FindObjectOfType<EventSystem>(true);
        if (existing != null)
        {
            existing.gameObject.SetActive(true);
            existing.enabled = true;
            StandaloneInputModule existingInput = existing.GetComponent<StandaloneInputModule>();
            if (existingInput == null)
            {
                existingInput = existing.gameObject.AddComponent<StandaloneInputModule>();
            }

            existingInput.enabled = true;
            return;
        }

        GameObject eventSystemObject = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        eventSystemObject.hideFlags = HideFlags.None;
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

