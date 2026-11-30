using System.Collections.Generic;
using System;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
public class PoultryTwinHUDLanguageSwitcher : MonoBehaviour
{
    public enum Language
    {
        Chinese,
        English
    }

    public static Language CurrentLanguage { get; private set; } = Language.Chinese;
    public static event Action<Language> LanguageChanged;

    public Button toggleButton;
    public Text toggleButtonText;

    private readonly Dictionary<string, string> chineseOriginalByPath = new Dictionary<string, string>();
    private PoultryTwinHUDController hud;
    private bool initialized;

    private void Awake()
    {
        Initialize();
        ApplyLanguage(CurrentLanguage);
    }

    private void LateUpdate()
    {
        if (CurrentLanguage == Language.English)
        {
            ApplyEnglishRuntimeText();
        }
    }

    public void Initialize()
    {
        hud = GetComponent<PoultryTwinHUDController>();
        CacheOriginalTexts();

        if (toggleButton != null)
        {
            toggleButton.onClick.RemoveListener(ToggleLanguage);
            toggleButton.onClick.AddListener(ToggleLanguage);
        }

        initialized = true;
    }

    [ContextMenu("Toggle Chinese/English")]
    public void ToggleLanguage()
    {
        ApplyLanguage(CurrentLanguage == Language.Chinese ? Language.English : Language.Chinese);
    }

    public void ApplyLanguage(Language language)
    {
        CurrentLanguage = language;
        AbnormalInfoPanelView.SetGlobalEnglishMode(language == Language.English);
        if (!initialized)
        {
            Initialize();
        }

        if (language == Language.Chinese)
        {
            ApplyChineseLayout();
            SetDropdownLanguage(false);
            RestoreChineseTexts();
            ApplyRobotControlDrawerLanguage(false);
            if (hud != null)
            {
                hud.RefreshVisuals();
            }
        }
        else
        {
            if (hud != null)
            {
                hud.RefreshVisuals();
            }

            ApplyEnglishStaticText();
            ApplyEnglishRuntimeText();
            ApplyEnglishLayout();
            SetDropdownLanguage(true);
            ApplyRobotControlDrawerLanguage(true);
        }

        RefreshToggleButton();
        LanguageChanged?.Invoke(CurrentLanguage);
        RefreshAbnormalInfoPanels();
    }

    private static void RefreshAbnormalInfoPanels()
    {
        AbnormalInfoPanelView[] panels = FindObjectsOfType<AbnormalInfoPanelView>(true);
        for (int i = 0; i < panels.Length; i++)
        {
            if (panels[i] != null)
            {
                panels[i].RefreshLanguage();
            }
        }
    }

    private void CacheOriginalTexts()
    {
        Text[] texts = GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            Text text = texts[i];
            if (text == null)
            {
                continue;
            }

            string path = GetPath(text.transform);
            if (!chineseOriginalByPath.ContainsKey(path))
            {
                chineseOriginalByPath.Add(path, text.text);
            }
        }
    }

    private void RestoreChineseTexts()
    {
        Text[] texts = GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            Text text = texts[i];
            if (text == null)
            {
                continue;
            }

            if (chineseOriginalByPath.TryGetValue(GetPath(text.transform), out string chinese))
            {
                text.text = chinese;
            }
        }
    }

    private void ApplyEnglishStaticText()
    {
        Text[] texts = GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            Text text = texts[i];
            if (text == null)
            {
                continue;
            }

            if (TryGetEnglishStaticText(text, out string english))
            {
                text.text = english;
            }
        }
    }

    private void ApplyEnglishRuntimeText()
    {
        if (hud == null)
        {
            hud = GetComponent<PoultryTwinHUDController>();
        }

        if (hud == null)
        {
            return;
        }

        if (hud.TryGetLatestRobot(out PoultryTwinHUDController.RobotSnapshot robot))
        {
            SetText(hud.taskStateText, "Task: <b>" + ToEnglishState(robot.taskState) + "</b>");
            SetText(hud.robotIdText, "Robot: " + Safe(robot.robotId));
            SetStatusValue(hud.deviceStatusValueTexts, 2, ToEnglishState(robot.inspectionState), IsInspecting(robot.inspectionState));
            SetText(hud.liftPositionText, "Lift " + robot.liftPosition);
            SetText(hud.batteryPercentText, "Charging: " + (robot.chargeStatus ? "Yes" : "No") + "\nBattery: " + robot.battery + "%");
            SetText(hud.chargeStateText, Dot(robot.chargeStatus) + (robot.chargeStatus ? " Charging" : " Not charging"));
        }

        if (hud.TryGetLatestEnvironment(out PoultryTwinHUDController.EnvironmentSnapshot env))
        {
            if (hud.environmentPrimaryText != null)
            {
                hud.environmentPrimaryText.text =
                    "TEMP     <b>" + env.temperature.ToString("F1") + " C</b>\n" +
                    "HUMI     <b>" + env.humidity.ToString("F1") + " %</b>\n" +
                    "CO2      <b>" + env.co2.ToString("F0") + " ppm</b>\n" +
                    "NH3      <b>" + env.ammonia.ToString("F1") + " ppm</b>";
            }

            if (hud.environmentSecondaryText != null)
            {
                hud.environmentSecondaryText.text =
                    "WIND     <b>" + env.windSpeed.ToString("F1") + " m/s</b>\n" +
                    "LIGHT    <b>" + env.light.ToString("F0") + " lx</b>\n" +
                    "PM10     <b>" + env.pm10.ToString("F0") + " ug/m3</b>\n" +
                    "PM2.5    <b>" + env.tsp.ToString("F0") + " ug/m3</b>";
            }

            if (hud.environmentTrendLegendTexts != null && hud.environmentTrendLegendTexts.Length >= 4)
            {
                SetText(hud.environmentTrendLegendTexts[0], Dot(true) + " TEMP " + env.temperature.ToString("F1") + "C");
                SetText(hud.environmentTrendLegendTexts[1], Dot(true) + " HUMI " + env.humidity.ToString("F1") + "%");
                SetText(hud.environmentTrendLegendTexts[2], Dot(true) + " CO2 " + env.co2.ToString("F0"));
                SetText(hud.environmentTrendLegendTexts[3], Dot(true) + " NH3 " + env.ammonia.ToString("F1"));
            }
        }

        int total = ParseInt(hud.deadCountText) + ParseInt(hud.openMouthCountText) + ParseInt(hud.soundCountText) + ParseInt(hud.infraredCountText);
        SetText(hud.alarmBadgeText, "Alarm (" + total + ")");

        if (hud.durationText != null)
        {
            hud.durationText.text = "Runtime: " + ExtractLastTime(hud.durationText.text);
        }

        if (hud.taskIdText != null)
        {
            hud.taskIdText.text = "Task ID: " + ExtractTaskId(hud.taskIdText.text);
        }

        RefreshToggleButton();
    }

    private bool TryGetEnglishStaticText(Text text, out string english)
    {
        english = null;
        Transform textTransform = text.transform;
        string name = textTransform.name;
        string parentName = textTransform.parent != null ? textTransform.parent.name : string.Empty;
        string grandParentName = textTransform.parent != null && textTransform.parent.parent != null ? textTransform.parent.parent.name : string.Empty;

        switch (name)
        {
            case "SystemTitleText": english = "Broiler House Digital Twin Monitoring Platform"; return true;
            case "DeviceTitle": english = "Device Status"; return true;
            case "PositionTitle": english = "Position"; return true;
            case "PowerTitle": english = "Power"; return true;
            case "AirTitle": english = "Air Environment"; return true;
            case "AuxiliaryTitle": english = "Particles & Lighting"; return true;
            case "TrendTitle": english = "Environmental Trends"; return true;
            case "ExpandHint": english = "Click to enlarge"; return true;
            case "AbnormalTitle": english = "Abnormal Filter"; return true;
            case "SceneFilterHint": english = "Filtered result highlights 3D scene markers"; return true;
            case "ControlTitle": english = "Patrol Control"; return true;
            case "ControlState": english = Dot(true) + " API stopped"; return true;
            case "SampleHint": english = "Last 30 min"; return true;
            case "PreviewText": english = Dot(true) + " ROBOT VISION\n<color=#D5E8EC>Video signal standby</color>"; return true;
        }

        if (parentName == "LeftPanel" && name == "PanelTitle")
        {
            english = "Robot Status";
            return true;
        }

        if (parentName == "RightPanel" && name == "PanelTitle")
        {
            english = "Environment";
            return true;
        }

        if (name == "Text")
        {
            switch (parentName)
            {
                case "LanguageToggleButton": english = CurrentLanguage == Language.Chinese ? "EN" : "CN"; return true;
                case "ResetViewButton": english = "Reset View"; return true;
                case "FollowRobotButton": english = "Follow Robot"; return true;
                case "OverviewButton": english = "Overview"; return true;
                case "HideHUDButton": english = "Hide UI"; return true;
                case "AbnormalListButton": english = "Abnormal List"; return true;
                case "FullscreenButton": english = "Fullscreen"; return true;
                case "LocateFilteredAbnormalButton": english = "Locate"; return true;
                case "ViewAbnormalListButton": english = "View List"; return true;
                case "OpenRobotControlButton": english = "Open Console >"; return true;
                case "StartInspectionApiButton": english = "Start"; return true;
                case "StopInspectionApiButton": english = "Stop"; return true;
                case "ExportAbnormalExcelButton": english = "Export Excel"; return true;
                case "AlarmButton": english = "Alarm"; return true;
            }
        }

        if (name == "Label")
        {
            if (grandParentName == "DeviceStatusCard")
            {
                int index = textTransform.parent.GetSiblingIndex();
                english = index <= 1 ? "Camera" : (index == 2 ? "Relay" : "Inspection");
                return true;
            }

            if (grandParentName == "PositionCard")
            {
                int index = textTransform.parent.GetSiblingIndex();
                english = index == 1 ? "X" : (index == 2 ? "Y" : (index == 3 ? "Heading" : "Speed"));
                return true;
            }

            if (grandParentName == "AirEnvironmentCard")
            {
                int index = textTransform.parent.GetSiblingIndex();
                english = index <= 2 ? "TEMP" : (index == 3 ? "HUMI" : (index == 4 ? "CO2" : "NH3"));
                return true;
            }

            if (grandParentName == "AuxiliaryEnvironmentCard")
            {
                int index = textTransform.parent.GetSiblingIndex();
                english = index <= 1 ? "WIND" : (index == 2 ? "LIGHT" : (index == 3 ? "PM10" : "PM2.5"));
                return true;
            }

            switch (parentName)
            {
                case "DeadStat": english = "Dead"; return true;
                case "OpenMouthStat": english = "Open-mouth"; return true;
                case "SoundStat": english = "Sound"; return true;
                case "InfraredStat": english = "Stopped laying"; return true;
                case "TotalStat": english = "Total"; return true;
            }
        }

        return false;
    }

    private void RefreshToggleButton()
    {
        if (toggleButtonText != null)
        {
            toggleButtonText.text = CurrentLanguage == Language.Chinese ? "EN" : "CN";
        }
    }

    private void ApplyEnglishLayout()
    {
        Text title = FindText("SystemTitleText");
        SetTextLayout(title, 26, new Vector2(720f, 42f), HorizontalWrapMode.Overflow);

        RectTransform taskBar = FindRect("TaskStatusBar");
        SetRect(taskBar, null, new Vector2(920f, 42f));
        SetTextLayout(hud != null ? hud.taskStateText : null, 15, new Vector2(178f, 30f), HorizontalWrapMode.Overflow, new Vector2(24f, 0f));
        SetTextLayout(hud != null ? hud.taskIdText : null, 14, new Vector2(250f, 30f), HorizontalWrapMode.Overflow, new Vector2(212f, 0f));
        SetTextLayout(hud != null ? hud.robotIdText : null, 12, new Vector2(255f, 36f), HorizontalWrapMode.Overflow, new Vector2(474f, -1f));
        SetTextLayout(hud != null ? hud.durationText : null, 14, new Vector2(170f, 30f), HorizontalWrapMode.Overflow, new Vector2(740f, 0f));

        SetPanelTitle("LeftPanel", 21, new Vector2(230f, 30f));
        SetPanelTitle("RightPanel", 21, new Vector2(230f, 30f));
        SetTextLayout(FindText("AbnormalTitle"), 17, new Vector2(280f, 24f), HorizontalWrapMode.Overflow);
        SetTextLayout(FindText("SceneFilterHint"), 10, new Vector2(280f, 18f), HorizontalWrapMode.Overflow);
        SetTextLayout(FindText("ControlTitle"), 15, new Vector2(145f, 24f), HorizontalWrapMode.Overflow);
        SetTextLayout(FindText("SampleHint"), 9, null, HorizontalWrapMode.Overflow);

        ShrinkLabelsIn("DeviceStatusCard", 11);
        ShrinkLabelsIn("PositionCard", 9);
        ShrinkLabelsIn("AirEnvironmentCard", 9);
        ShrinkLabelsIn("AuxiliaryEnvironmentCard", 9);
    }

    private void ApplyChineseLayout()
    {
        Text title = FindText("SystemTitleText");
        SetTextLayout(title, 30, new Vector2(560f, 42f), HorizontalWrapMode.Wrap);

        RectTransform taskBar = FindRect("TaskStatusBar");
        SetRect(taskBar, null, new Vector2(780f, 42f));
        SetTextLayout(hud != null ? hud.taskStateText : null, 16, new Vector2(170f, 30f), HorizontalWrapMode.Wrap, new Vector2(24f, 0f));
        SetTextLayout(hud != null ? hud.taskIdText : null, 15, new Vector2(245f, 30f), HorizontalWrapMode.Wrap, new Vector2(205f, 0f));
        SetTextLayout(hud != null ? hud.robotIdText : null, 15, new Vector2(125f, 30f), HorizontalWrapMode.Wrap, new Vector2(465f, 0f));
        SetTextLayout(hud != null ? hud.durationText : null, 15, new Vector2(160f, 30f), HorizontalWrapMode.Wrap, new Vector2(600f, 0f));

        SetPanelTitle("LeftPanel", 22, new Vector2(220f, 30f));
        SetPanelTitle("RightPanel", 22, new Vector2(200f, 30f));
        SetTextLayout(FindText("AbnormalTitle"), 18, new Vector2(320f, 24f), HorizontalWrapMode.Wrap);
        SetTextLayout(FindText("SceneFilterHint"), 11, new Vector2(250f, 18f), HorizontalWrapMode.Wrap);
        SetTextLayout(FindText("ControlTitle"), 17, new Vector2(120f, 24f), HorizontalWrapMode.Wrap);
        SetTextLayout(FindText("SampleHint"), 11, null, HorizontalWrapMode.Wrap);

        ShrinkLabelsIn("DeviceStatusCard", 12);
        ShrinkLabelsIn("PositionCard", 10);
        ShrinkLabelsIn("AirEnvironmentCard", 10);
        ShrinkLabelsIn("AuxiliaryEnvironmentCard", 10);
    }

    private void SetDropdownLanguage(bool english)
    {
        Transform target = transform.Find("BottomPanel/AbnormalTypeDropdown");
        Dropdown dropdown = target != null ? target.GetComponent<Dropdown>() : null;
        if (dropdown == null)
        {
            return;
        }

        string[] labels = english
            ? new[] { "All", "Dead", "Open-mouth", "Sound", "Stopped laying" }
            : new[] { "全部异常", "死鸡异常", "张嘴异常", "声音异常", "停产异常" };

        int value = dropdown.value;
        dropdown.options.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            dropdown.options.Add(new Dropdown.OptionData(labels[i]));
        }

        dropdown.value = Mathf.Clamp(value, 0, dropdown.options.Count - 1);
        if (dropdown.captionText != null)
        {
            dropdown.captionText.text = labels[dropdown.value];
        }
    }

    private void ApplyRobotControlDrawerLanguage(bool english)
    {
        Transform drawer = transform.Find("RobotControlDrawer");
        if (drawer == null)
        {
            return;
        }

        if (!english)
        {
            return;
        }

        SetChildText(drawer, "Title", "Robot Control", 20, HorizontalWrapMode.Overflow);
        SetChildText(drawer, "ModeTitle", "Mode", 15, HorizontalWrapMode.Overflow);
        SetChildText(drawer, "MoveTitle", "Movement", 15, HorizontalWrapMode.Overflow);
        SetChildText(drawer, "RotateTitle", "Turn & Task", 15, HorizontalWrapMode.Overflow);
        SetChildText(drawer, "Hint", "Manual mode: hold to move, release to stop", 10, HorizontalWrapMode.Overflow);

        SetButtonText(drawer, "CloseButton", "x", 18);
        SetButtonText(drawer, "SwitchRobotButton", "Switch", 14);
        SetButtonTextAt(drawer, new Vector2(86f, -153f), "* Auto", 14);
        SetButtonTextAt(drawer, new Vector2(238f, -153f), "Manual", 14);
        SetButtonTextAt(drawer, new Vector2(86f, -448f), "Turn Left", 13);
        SetButtonTextAt(drawer, new Vector2(238f, -448f), "Turn Right", 13);
        SetButtonTextAt(drawer, new Vector2(86f, -494f), "Return", 13);
        SetButtonTextAt(drawer, new Vector2(238f, -494f), "Emergency", 13);

        Dropdown robotDropdown = drawer.Find("RobotIdDropdown") != null ? drawer.Find("RobotIdDropdown").GetComponent<Dropdown>() : null;
        if (robotDropdown != null)
        {
            for (int i = 0; i < robotDropdown.options.Count; i++)
            {
                string option = robotDropdown.options[i].text;
                if (string.IsNullOrWhiteSpace(option) || option.Length < 4 || option.Contains("..."))
                {
                    robotDropdown.options[i].text = "Searching robot...";
                }
            }

            if (robotDropdown.captionText != null && robotDropdown.options.Count > 0)
            {
                robotDropdown.captionText.text = robotDropdown.options[Mathf.Clamp(robotDropdown.value, 0, robotDropdown.options.Count - 1)].text;
                robotDropdown.captionText.fontSize = 13;
                robotDropdown.captionText.horizontalOverflow = HorizontalWrapMode.Overflow;
            }
        }
    }

    private static void SetChildText(Transform parent, string childName, string value, int fontSize, HorizontalWrapMode wrap)
    {
        Transform child = parent.Find(childName);
        Text text = child != null ? child.GetComponent<Text>() : null;
        if (text == null)
        {
            return;
        }

        text.text = value;
        text.fontSize = fontSize;
        text.horizontalOverflow = wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
    }

    private static void SetButtonText(Transform parent, string buttonName, string value, int fontSize)
    {
        Transform button = parent.Find(buttonName);
        if (button == null)
        {
            return;
        }

        Text text = button.GetComponentInChildren<Text>(true);
        if (text == null)
        {
            return;
        }

        text.text = value;
        text.fontSize = fontSize;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Truncate;
    }

    private static void SetButtonTextAt(Transform parent, Vector2 anchoredPosition, string value, int fontSize)
    {
        Button[] buttons = parent.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            RectTransform rect = buttons[i].GetComponent<RectTransform>();
            if (rect == null)
            {
                continue;
            }

            if (Mathf.Abs(rect.anchoredPosition.x - anchoredPosition.x) > 1f ||
                Mathf.Abs(rect.anchoredPosition.y - anchoredPosition.y) > 1f)
            {
                continue;
            }

            Text text = buttons[i].GetComponentInChildren<Text>(true);
            if (text == null)
            {
                return;
            }

            text.text = value;
            text.fontSize = fontSize;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return;
        }
    }

    private void SetPanelTitle(string panelName, int fontSize, Vector2 size)
    {
        Transform panel = transform.Find(panelName);
        if (panel == null)
        {
            return;
        }

        Text title = panel.Find("PanelTitle") != null ? panel.Find("PanelTitle").GetComponent<Text>() : null;
        SetTextLayout(title, fontSize, size, HorizontalWrapMode.Overflow);
    }

    private void ShrinkLabelsIn(string rootName, int fontSize)
    {
        Transform root = FindChildRecursive(transform, rootName);
        if (root == null)
        {
            return;
        }

        Text[] texts = root.GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            if (texts[i] != null && texts[i].name == "Label")
            {
                texts[i].fontSize = fontSize;
                texts[i].horizontalOverflow = HorizontalWrapMode.Overflow;
            }
        }
    }

    private Text FindText(string objectName)
    {
        Transform child = FindChildRecursive(transform, objectName);
        return child != null ? child.GetComponent<Text>() : null;
    }

    private RectTransform FindRect(string objectName)
    {
        Transform child = FindChildRecursive(transform, objectName);
        return child != null ? child.GetComponent<RectTransform>() : null;
    }

    private static Transform FindChildRecursive(Transform root, string objectName)
    {
        if (root == null)
        {
            return null;
        }

        if (root.name == objectName)
        {
            return root;
        }

        for (int i = 0; i < root.childCount; i++)
        {
            Transform result = FindChildRecursive(root.GetChild(i), objectName);
            if (result != null)
            {
                return result;
            }
        }

        return null;
    }

    private static void SetTextLayout(Text text, int fontSize, Vector2? size, HorizontalWrapMode wrap, Vector2? anchoredPosition = null)
    {
        if (text == null)
        {
            return;
        }

        text.fontSize = fontSize;
        text.horizontalOverflow = wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        SetRect(text.rectTransform, anchoredPosition, size);
    }

    private static void SetRect(RectTransform rect, Vector2? anchoredPosition, Vector2? size)
    {
        if (rect == null)
        {
            return;
        }

        if (anchoredPosition.HasValue)
        {
            rect.anchoredPosition = anchoredPosition.Value;
        }

        if (size.HasValue)
        {
            rect.sizeDelta = size.Value;
        }
    }

    private static void SetText(Text target, string value)
    {
        if (target != null)
        {
            target.text = value;
        }
    }

    private static void SetStatusValue(Text[] targets, int index, string value, bool normal)
    {
        if (targets == null || index < 0 || index >= targets.Length || targets[index] == null)
        {
            return;
        }

        targets[index].text = value;
        targets[index].color = normal ? new Color(0.04f, 0.47f, 0.28f, 1f) : new Color(0.78f, 0.16f, 0.14f, 1f);
    }

    private static string Dot(bool normal)
    {
        return normal ? "<color=#1AAE70>*</color>" : "<color=#E84A4A>*</color>";
    }

    private static bool IsInspecting(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string lower = value.ToLowerInvariant();
        return !lower.Contains("idle") &&
               !lower.Contains("charg") &&
               !lower.Contains("offline") &&
               !lower.Contains("离线");
    }

    private static string ToEnglishState(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "--";
        }

        string lower = value.ToLowerInvariant();
        if (lower.Contains("offline") || lower.Contains("离线")) return "Offline";
        if (lower.Contains("charging")) return "Charging";
        if (lower.Contains("idle")) return "Idle";
        if (lower.Contains("connect")) return "Connected";
        if (lower.Contains("complete") || lower.Contains("finish")) return "Inspection completed";
        if (lower.Contains("task")) return "Task running";
        return "In inspection";
    }

    private static string Safe(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "--" : value;
    }

    private static int ParseInt(Text text)
    {
        if (text == null || string.IsNullOrWhiteSpace(text.text))
        {
            return 0;
        }

        int value;
        return int.TryParse(text.text.Trim(), out value) ? value : 0;
    }

    private static string ExtractLastTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 8)
        {
            return "00:00:00";
        }

        return value.Substring(value.Length - 8);
    }

    private static string ExtractTaskId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "--";
        }

        value = value.Trim();
        int index = value.IndexOf("TASK_", System.StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            return value.Substring(index);
        }

        int asciiColon = value.LastIndexOf(':');
        int fullWidthColon = value.LastIndexOf('：');
        index = Mathf.Max(asciiColon, fullWidthColon);
        if (index >= 0 && index + 1 < value.Length)
        {
            return value.Substring(index + 1).Trim();
        }

        return value
            .Replace("Task ID", string.Empty)
            .Replace("任务ID", string.Empty)
            .Trim(' ', ':', '：');
    }

    private static string GetPath(Transform transform)
    {
        if (transform == null)
        {
            return string.Empty;
        }

        Stack<string> names = new Stack<string>();
        Transform current = transform;
        while (current != null)
        {
            names.Push(current.name);
            current = current.parent;
        }

        return string.Join("/", names.ToArray());
    }

    public static bool IsEnglish()
    {
        return CurrentLanguage == Language.English;
    }
}
