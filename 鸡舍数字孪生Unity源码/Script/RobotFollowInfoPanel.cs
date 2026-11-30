using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
public class RobotFollowInfoPanel : MonoBehaviour
{
    private const string DefaultRobotId = "B868892072574743";

    [Header("Binding")]
    public Transform robotRoot;
    public PoultryTwinHUDController hudController;

    [Header("Display")]
    [Tooltip("卡片相对机器人模型顶部中心的偏移。若由 RobotMapLocator 创建，运行时会使用 RobotMapLocator 的偏移值覆盖这里。")]
    public Vector3 worldOffset = new Vector3(0f, 0.45f, 0f);
    public bool anchorToRobotRenderBounds = true;
    public float smoothFollowSpeed = 12f;
    public bool billboardToCamera = true;
    [Tooltip("Keep the panel parallel to the camera image plane so it appears rectangular on screen.")]
    public bool alignWithCameraPlane = true;
    public bool keepPanelUpright = true;
    public float refreshInterval = 0.2f;

    [Header("Style")]
    public Vector2 panelSize = new Vector2(1.25f, 0.74f);
    public float backgroundThickness = 0.025f;
    public Color panelColor = new Color(0.86f, 0.97f, 0.99f, 0.94f);
    public Color metricCardColor = new Color(0.94f, 0.99f, 1.00f, 0.78f);
    public Color alarmMetricCardColor = new Color(1.00f, 0.88f, 0.86f, 0.92f);
    public Color accentColor = new Color(0.09f, 0.52f, 0.62f, 1f);
    public Color normalColor = new Color(0.10f, 0.72f, 0.42f, 1f);
    public Color alarmColor = new Color(0.92f, 0.22f, 0.18f, 1f);
    public Color textColor = new Color(0.03f, 0.12f, 0.16f, 1f);
    public Color subTextColor = new Color(0.20f, 0.34f, 0.38f, 1f);

    private Transform panelRoot;
    private Transform backgroundTransform;
    private Transform accentTransform;
    private Renderer backgroundRenderer;
    private Renderer accentRenderer;
    private readonly Transform[] metricCardTransforms = new Transform[4];
    private readonly Renderer[] metricCardRenderers = new Renderer[4];
    private TextMesh titleText;
    private TextMesh statusText;
    private TextMesh robotText;
    private TextMesh positionText;
    private TextMesh batteryText;
    private TextMesh temperatureText;
    private TextMesh humidityText;
    private TextMesh co2Text;
    private TextMesh ammoniaText;
    private float nextRefreshTime;
    private MaterialPropertyBlock propertyBlock;
    private static Material sharedUnlitMaterial;

    private void OnEnable()
    {
        Camera.onPreCull += HandleCameraPreCull;
        RenderPipelineManager.beginCameraRendering += HandleBeginCameraRendering;
        ResolveReferences();
        BuildIfNeeded();
        ApplyLayout();
        SnapToRobot();
        RefreshNow();
    }

    private void OnDisable()
    {
        Camera.onPreCull -= HandleCameraPreCull;
        RenderPipelineManager.beginCameraRendering -= HandleBeginCameraRendering;
    }

    private void Update()
    {
        ResolveReferences();
        BuildIfNeeded();
        ApplyLayout();
        FollowRobot();
        FaceCamera();

        if (!Application.isPlaying || Time.unscaledTime >= nextRefreshTime)
        {
            RefreshNow();
        }
    }

    [ContextMenu("Refresh Robot Follow Panel")]
    public void RefreshNow()
    {
        nextRefreshTime = Time.unscaledTime + Mathf.Max(0.05f, refreshInterval);
        UpdateTexts();
    }

    private void ResolveReferences()
    {
        if (hudController == null)
        {
            hudController = FindObjectOfType<PoultryTwinHUDController>();
        }

        if (robotRoot == null)
        {
            RobotMapLocator locator = FindObjectOfType<RobotMapLocator>();
            if (locator != null && locator.robotRoot != null)
            {
                robotRoot = locator.robotRoot;
            }
        }

        if (robotRoot == null)
        {
            GameObject robot = GameObject.Find("RobotRoot");
            if (robot != null)
            {
                robotRoot = robot.transform;
            }
        }
    }

    private void BuildIfNeeded()
    {
        if (panelRoot != null)
        {
            return;
        }

        GameObject root = new GameObject("RobotFollowInfoPanel");
        root.transform.SetParent(transform, false);
        panelRoot = root.transform;

        GameObject background = GameObject.CreatePrimitive(PrimitiveType.Cube);
        background.name = "Background";
        background.transform.SetParent(panelRoot, false);
        backgroundTransform = background.transform;
        backgroundRenderer = background.GetComponent<Renderer>();
        RemoveCollider(background);

        GameObject accent = GameObject.CreatePrimitive(PrimitiveType.Cube);
        accent.name = "StateAccent";
        accent.transform.SetParent(panelRoot, false);
        accentTransform = accent.transform;
        accentRenderer = accent.GetComponent<Renderer>();
        RemoveCollider(accent);

        for (int i = 0; i < metricCardTransforms.Length; i++)
        {
            GameObject metricCard = GameObject.CreatePrimitive(PrimitiveType.Cube);
            metricCard.name = "MetricCard_" + i;
            metricCard.transform.SetParent(panelRoot, false);
            metricCardTransforms[i] = metricCard.transform;
            metricCardRenderers[i] = metricCard.GetComponent<Renderer>();
            RemoveCollider(metricCard);
        }

        titleText = CreateText("Title", TextAnchor.UpperLeft, accentColor, TextAlignment.Left);
        statusText = CreateText("Status", TextAnchor.UpperRight, normalColor, TextAlignment.Right);
        robotText = CreateText("RobotInfo", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        positionText = CreateText("PositionInfo", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        batteryText = CreateText("BatteryInfo", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        temperatureText = CreateText("Temperature", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        humidityText = CreateText("Humidity", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        co2Text = CreateText("CO2", TextAnchor.UpperLeft, textColor, TextAlignment.Left);
        ammoniaText = CreateText("Ammonia", TextAnchor.UpperLeft, textColor, TextAlignment.Left);

        SetRendererColor(backgroundRenderer, panelColor);
        SetRendererColor(accentRenderer, normalColor);
        for (int i = 0; i < metricCardRenderers.Length; i++)
        {
            SetRendererColor(metricCardRenderers[i], metricCardColor);
        }
    }

    private TextMesh CreateText(string objectName, TextAnchor anchor, Color color, TextAlignment alignment)
    {
        GameObject textObject = new GameObject(objectName);
        textObject.transform.SetParent(panelRoot, false);

        TextMesh textMesh = textObject.AddComponent<TextMesh>();
        textMesh.fontSize = 48;
        textMesh.anchor = anchor;
        textMesh.alignment = alignment;
        textMesh.color = color;
        return textMesh;
    }

    private void ApplyLayout()
    {
        if (panelRoot == null || backgroundTransform == null || accentTransform == null)
        {
            return;
        }

        backgroundTransform.localScale = new Vector3(panelSize.x, panelSize.y, backgroundThickness);
        accentTransform.localPosition = new Vector3(0f, panelSize.y * 0.5f - 0.018f, -0.02f);
        accentTransform.localScale = new Vector3(panelSize.x, 0.030f, backgroundThickness * 1.35f);

        float left = -panelSize.x * 0.5f + 0.075f;
        float right = panelSize.x * 0.5f - 0.075f;
        float top = panelSize.y * 0.5f - 0.070f;

        SetTextLayout(titleText, new Vector3(left, top, -0.05f), 0.012f);
        SetTextLayout(statusText, new Vector3(right, top, -0.05f), 0.010f);
        SetTextLayout(robotText, new Vector3(left, top - 0.105f, -0.05f), 0.0087f);
        SetTextLayout(positionText, new Vector3(left, top - 0.195f, -0.05f), 0.0087f);
        SetTextLayout(batteryText, new Vector3(left, top - 0.285f, -0.05f), 0.0087f);

        float cardWidth = (panelSize.x - 0.19f) * 0.5f;
        float cardHeight = 0.135f;
        float cardLeftX = -panelSize.x * 0.25f + 0.032f;
        float cardRightX = panelSize.x * 0.25f - 0.032f;
        float cardTopY = top - 0.440f;
        float cardBottomY = top - 0.595f;

        SetMetricCardLayout(0, new Vector3(cardLeftX, cardTopY, -0.035f), new Vector3(cardWidth, cardHeight, backgroundThickness * 0.85f));
        SetMetricCardLayout(1, new Vector3(cardRightX, cardTopY, -0.035f), new Vector3(cardWidth, cardHeight, backgroundThickness * 0.85f));
        SetMetricCardLayout(2, new Vector3(cardLeftX, cardBottomY, -0.035f), new Vector3(cardWidth, cardHeight, backgroundThickness * 0.85f));
        SetMetricCardLayout(3, new Vector3(cardRightX, cardBottomY, -0.035f), new Vector3(cardWidth, cardHeight, backgroundThickness * 0.85f));

        float cardTextLeftOffset = cardWidth * 0.5f - 0.030f;
        SetTextLayout(temperatureText, new Vector3(cardLeftX - cardTextLeftOffset, cardTopY + 0.040f, -0.055f), 0.0076f);
        SetTextLayout(humidityText, new Vector3(cardRightX - cardTextLeftOffset, cardTopY + 0.040f, -0.055f), 0.0076f);
        SetTextLayout(co2Text, new Vector3(cardLeftX - cardTextLeftOffset, cardBottomY + 0.040f, -0.055f), 0.0076f);
        SetTextLayout(ammoniaText, new Vector3(cardRightX - cardTextLeftOffset, cardBottomY + 0.040f, -0.055f), 0.0076f);
    }

    private void SetMetricCardLayout(int index, Vector3 localPosition, Vector3 localScale)
    {
        if (index < 0 || index >= metricCardTransforms.Length || metricCardTransforms[index] == null)
        {
            return;
        }

        metricCardTransforms[index].localPosition = localPosition;
        metricCardTransforms[index].localScale = localScale;
    }

    private void SetTextLayout(TextMesh textMesh, Vector3 localPosition, float characterSize)
    {
        if (textMesh == null)
        {
            return;
        }

        textMesh.transform.localPosition = localPosition;
        textMesh.characterSize = characterSize;
    }

    private void FollowRobot()
    {
        if (panelRoot == null || robotRoot == null)
        {
            return;
        }

        Vector3 targetPosition = GetTargetPosition();
        if (!Application.isPlaying || smoothFollowSpeed <= 0f)
        {
            panelRoot.position = targetPosition;
            return;
        }

        panelRoot.position = Vector3.Lerp(
            panelRoot.position,
            targetPosition,
            1f - Mathf.Exp(-smoothFollowSpeed * Time.deltaTime)
        );
    }

    private void SnapToRobot()
    {
        if (panelRoot != null && robotRoot != null)
        {
            panelRoot.position = GetTargetPosition();
        }
    }

    private Vector3 GetTargetPosition()
    {
        if (robotRoot == null)
        {
            return worldOffset;
        }

        if (!anchorToRobotRenderBounds || !TryGetRobotRenderBounds(out Bounds bounds))
        {
            return robotRoot.position + worldOffset;
        }

        Vector3 topCenter = new Vector3(bounds.center.x, bounds.max.y, bounds.center.z);
        return topCenter + worldOffset;
    }

    private bool TryGetRobotRenderBounds(out Bounds bounds)
    {
        bounds = default;

        if (robotRoot == null)
        {
            return false;
        }

        Renderer[] renderers = robotRoot.GetComponentsInChildren<Renderer>(true);
        bool hasBounds = false;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled)
            {
                continue;
            }

            if (panelRoot != null && renderer.transform.IsChildOf(panelRoot))
            {
                continue;
            }

            if (renderer.GetComponentInParent<RobotFollowInfoPanel>() != null)
            {
                continue;
            }

            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        return hasBounds;
    }

    private void FaceCamera()
    {
        if (!billboardToCamera || panelRoot == null)
        {
            return;
        }

        Camera activeCamera = ResolveDefaultFacingCamera();

        if (activeCamera == null)
        {
            return;
        }

        FaceCamera(activeCamera);
    }

    private void HandleCameraPreCull(Camera camera)
    {
        FaceCameraForRendering(camera);
    }

    private void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        FaceCameraForRendering(camera);
    }

    private void FaceCameraForRendering(Camera camera)
    {
        if (!billboardToCamera || panelRoot == null || camera == null || !camera.isActiveAndEnabled)
        {
            return;
        }

        if (camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection)
        {
            return;
        }

        FaceCamera(camera);
    }

    private Camera ResolveDefaultFacingCamera()
    {
#if UNITY_EDITOR
        UnityEditor.SceneView sceneView = UnityEditor.SceneView.lastActiveSceneView;
        if (sceneView != null && sceneView.camera != null)
        {
            return sceneView.camera;
        }
#endif

        Camera mainCamera = Camera.main;
        if (mainCamera != null && mainCamera.isActiveAndEnabled)
        {
            return mainCamera;
        }

        Camera[] cameras = FindObjectsOfType<Camera>();
        Camera bestCamera = null;
        float bestDepth = float.MinValue;
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera candidate = cameras[i];
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.cameraType != CameraType.Game)
            {
                continue;
            }

            if (candidate.depth >= bestDepth)
            {
                bestDepth = candidate.depth;
                bestCamera = candidate;
            }
        }

        return bestCamera;
    }

    private void FaceCamera(Camera activeCamera)
    {
        if (activeCamera == null || panelRoot == null)
        {
            return;
        }

        if (alignWithCameraPlane)
        {
            panelRoot.rotation = Quaternion.LookRotation(
                activeCamera.transform.forward,
                activeCamera.transform.up);
            return;
        }

        Vector3 directionToCamera = activeCamera.transform.position - panelRoot.position;
        if (keepPanelUpright)
        {
            directionToCamera.y = 0f;
        }

        if (directionToCamera.sqrMagnitude < 0.0001f)
        {
            return;
        }

        panelRoot.rotation = Quaternion.LookRotation(-directionToCamera.normalized, Vector3.up);
    }

    private void UpdateTexts()
    {
        PoultryTwinHUDController.RobotSnapshot robot = GetRobotSnapshot();
        PoultryTwinHUDController.EnvironmentSnapshot environment = GetEnvironmentSnapshot();
        bool badTemperature = environment.temperature < 18f || environment.temperature > 30f;
        bool badHumidity = environment.humidity < 45f || environment.humidity > 75f;
        bool badCo2 = environment.co2 > 1500f;
        bool badAmmonia = environment.ammonia > 15f;
        bool environmentRisk = badTemperature || badHumidity || badCo2 || badAmmonia;
        bool robotOk = robot.battery > 20;
        bool normal = robotOk && !environmentRisk;
        bool english = PoultryTwinHUDLanguageSwitcher.IsEnglish();

        titleText.text = english ? "Robot Status" : "\u673a\u5668\u4eba\u72b6\u6001";
        statusText.text = english
            ? (normal ? "Normal" : "Alarm")
            : (normal ? "\u6b63\u5e38" : "\u544a\u8b66");
        statusText.color = normal ? normalColor : alarmColor;
        SetRendererColor(accentRenderer, normal ? normalColor : alarmColor);

        robotText.text = "ID  " + SafeRobotId(robot.robotId);

        positionText.text =
            "POS  X " + robot.x.ToString("F2") +
            "   Y " + robot.y.ToString("F2");

        batteryText.text =
            "BAT  " + robot.battery + "%  " +
            (robot.chargeStatus
                ? (english ? "Charging" : "\u5145\u7535\u4e2d")
                : (english ? "Not charging" : "\u672a\u5145\u7535"));
        batteryText.color = robotOk ? textColor : alarmColor;

        temperatureText.text = (english ? "TEMP" : "\u6e29\u5ea6") + "\n" + environment.temperature.ToString("F1") + "\u2103";
        humidityText.text = (english ? "HUMI" : "\u6e7f\u5ea6") + "\n" + environment.humidity.ToString("F0") + "%";
        co2Text.text = "CO2\n" + environment.co2.ToString("F0") + " ppm";
        ammoniaText.text = (english ? "NH3" : "\u6c28\u6c14") + "\n" + environment.ammonia.ToString("F1") + " ppm";

        SetMetricAlarmState(0, temperatureText, badTemperature);
        SetMetricAlarmState(1, humidityText, badHumidity);
        SetMetricAlarmState(2, co2Text, badCo2);
        SetMetricAlarmState(3, ammoniaText, badAmmonia);
    }

    private PoultryTwinHUDController.RobotSnapshot GetRobotSnapshot()
    {
        if (hudController != null && hudController.TryGetLatestRobot(out PoultryTwinHUDController.RobotSnapshot snapshot))
        {
            return snapshot;
        }

        Vector3 position = robotRoot == null ? Vector3.zero : robotRoot.position;
        return new PoultryTwinHUDController.RobotSnapshot
        {
            robotId = DefaultRobotId,
            taskState = "\u5de1\u68c0\u4e2d",
            inspectionState = "\u81ea\u52a8\u5de1\u68c0",
            x = position.x,
            y = position.z,
            heading = robotRoot == null ? 0f : robotRoot.eulerAngles.y,
            speed = 0f,
            liftPosition = 0,
            battery = 100,
            chargeStatus = false,
            cameraNormal = true,
            relayNormal = true,
            hasData = true
        };
    }

    private PoultryTwinHUDController.EnvironmentSnapshot GetEnvironmentSnapshot()
    {
        if (hudController != null && hudController.TryGetLatestEnvironment(out PoultryTwinHUDController.EnvironmentSnapshot snapshot))
        {
            return snapshot;
        }

        return new PoultryTwinHUDController.EnvironmentSnapshot
        {
            temperature = 28.6f,
            humidity = 59f,
            co2 = 586f,
            windSpeed = 1.8f,
            light = 0f,
            ammonia = 0.6f,
            pm10 = 0f,
            tsp = 0f,
            hasData = true
        };
    }

    private void SetMetricAlarmState(int index, TextMesh metricText, bool alarm)
    {
        if (metricText != null)
        {
            metricText.color = alarm ? alarmColor : textColor;
        }

        if (index >= 0 && index < metricCardRenderers.Length)
        {
            SetRendererColor(
                metricCardRenderers[index],
                alarm ? alarmMetricCardColor : metricCardColor
            );
        }
    }

    private void SetRendererColor(Renderer target, Color color)
    {
        if (target == null)
        {
            return;
        }

        ApplyUnlitMaterial(target);
        if (propertyBlock == null)
        {
            propertyBlock = new MaterialPropertyBlock();
        }

        target.GetPropertyBlock(propertyBlock);
        propertyBlock.SetColor("_Color", color);
        propertyBlock.SetColor("_BaseColor", color);
        target.SetPropertyBlock(propertyBlock);
    }

    private static void ApplyUnlitMaterial(Renderer target)
    {
        if (sharedUnlitMaterial == null)
        {
            Shader shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            }

            if (shader == null)
            {
                return;
            }

            sharedUnlitMaterial = new Material(shader)
            {
                name = "RobotFollowInfoPanel_Unlit",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        target.sharedMaterial = sharedUnlitMaterial;
    }

    private static void RemoveCollider(GameObject target)
    {
        Collider collider = target.GetComponent<Collider>();
        if (collider == null)
        {
            return;
        }

        if (Application.isPlaying)
        {
            Destroy(collider);
        }
        else
        {
            DestroyImmediate(collider);
        }
    }

    private static string Safe(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string SafeRobotId(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "R001")
        {
            return DefaultRobotId;
        }

        return value;
    }
}
