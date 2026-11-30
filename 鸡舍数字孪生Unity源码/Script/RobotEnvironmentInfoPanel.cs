using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 机器人头顶环境信息卡片。
/// 跟随机器人移动，读取最近的 FixedMonitoringPoint 数据，只显示环境参数；
/// 任一参数超过阈值时触发报警并高亮异常项。
/// </summary>
[ExecuteAlways]
public class RobotEnvironmentInfoPanel : MonoBehaviour
{
    [Header("绑定")]
    public Transform robotRoot;
    public RobotMapLocator robotMapLocator;
    public FixedMonitoringPointSystem monitoringPointSystem;

    [Header("显示位置")]
    public Vector3 worldOffset = new Vector3(0f, 3.00f, 0f);
    public float smoothFollowSpeed = 12f;
    public bool billboardToCamera = true;

    [Header("环境取值")]
    public bool useNearestMonitoringPoint = true;
    public float refreshInterval = 0.25f;

    [Header("报警阈值")]
    public Vector2 temperatureRange = new Vector2(18f, 28f);
    public Vector2 humidityRange = new Vector2(45f, 70f);
    public float co2Maximum = 1500f;
    public float ammoniaMaximum = 15f;

    [Header("样式")]
    public Vector2 panelSize = new Vector2(8.00f, 3.60f);
    public float backgroundThickness = 0.025f;
    public Color panelColor = new Color(0.86f, 0.97f, 0.99f, 0.94f);
    public Color normalColor = new Color(0.10f, 0.72f, 0.42f, 1f);
    public Color alarmColor = new Color(0.92f, 0.22f, 0.18f, 1f);
    public Color offlineColor = new Color(0.42f, 0.50f, 0.54f, 1f);
    public Color textColor = new Color(0.03f, 0.12f, 0.16f, 1f);
    public Color subTextColor = new Color(0.20f, 0.34f, 0.38f, 1f);

    private Transform panelRoot;
    private Transform backgroundTransform;
    private Transform accentTransform;
    private Renderer backgroundRenderer;
    private Renderer accentRenderer;
    private TextMesh titleText;
    private TextMesh statusText;
    private TextMesh temperatureText;
    private TextMesh humidityText;
    private TextMesh co2Text;
    private TextMesh ammoniaText;
    private TextMesh alarmText;
    private FixedMonitoringPoint[] cachedPoints;
    private FixedMonitoringPoint nearestPoint;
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
        RefreshNow();
        SnapToRobot();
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

        if (Application.isPlaying)
        {
            if (Time.unscaledTime >= nextRefreshTime)
            {
                RefreshNow();
            }
        }
        else
        {
            RefreshNow();
        }
    }

    [ContextMenu("立即刷新机器人环境信息")]
    public void RefreshNow()
    {
        nextRefreshTime = Time.unscaledTime + Mathf.Max(0.05f, refreshInterval);
        RefreshPointCacheIfNeeded();
        nearestPoint = useNearestMonitoringPoint ? FindNearestPoint() : null;
        UpdateTexts();
    }

    private void ResolveReferences()
    {
        if (robotMapLocator == null)
        {
            robotMapLocator = FindObjectOfType<RobotMapLocator>();
        }

        if (robotRoot == null && robotMapLocator != null)
        {
            robotRoot = robotMapLocator.robotRoot;
        }

        if (robotRoot == null && transform.parent != null)
        {
            robotRoot = transform.parent;
        }

        if (robotRoot == null)
        {
            robotRoot = transform;
        }

        if (monitoringPointSystem == null)
        {
            monitoringPointSystem = FindObjectOfType<FixedMonitoringPointSystem>();
        }

        if (monitoringPointSystem != null)
        {
            temperatureRange = monitoringPointSystem.temperatureRange;
            humidityRange = monitoringPointSystem.humidityRange;
            co2Maximum = monitoringPointSystem.co2Maximum;
            ammoniaMaximum = monitoringPointSystem.ammoniaMaximum;
        }
    }

    private void BuildIfNeeded()
    {
        if (panelRoot != null)
        {
            return;
        }

        GameObject root = new GameObject("RobotEnvironmentInfoPanel");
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

        titleText = CreateText("Title", TextAnchor.UpperLeft, textColor);
        statusText = CreateText("Status", TextAnchor.UpperRight, normalColor);
        temperatureText = CreateText("Temperature", TextAnchor.UpperLeft, textColor);
        humidityText = CreateText("Humidity", TextAnchor.UpperLeft, textColor);
        co2Text = CreateText("CO2", TextAnchor.UpperLeft, textColor);
        ammoniaText = CreateText("Ammonia", TextAnchor.UpperLeft, textColor);
        alarmText = CreateText("Alarm", TextAnchor.UpperLeft, subTextColor);

        SetRendererColor(backgroundRenderer, panelColor);
        SetRendererColor(accentRenderer, normalColor);
    }

    private TextMesh CreateText(string objectName, TextAnchor anchor, Color color)
    {
        GameObject textObject = new GameObject(objectName);
        textObject.transform.SetParent(panelRoot, false);

        TextMesh textMesh = textObject.AddComponent<TextMesh>();
        textMesh.fontSize = 48;
        textMesh.anchor = anchor;
        textMesh.alignment = anchor == TextAnchor.UpperRight ? TextAlignment.Right : TextAlignment.Left;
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
        accentTransform.localPosition = new Vector3(0f, panelSize.y * 0.5f - 0.065f, -0.02f);
        accentTransform.localScale = new Vector3(panelSize.x, 0.10f, backgroundThickness * 1.35f);

        float left = -panelSize.x * 0.5f + 0.38f;
        float right = panelSize.x * 0.5f - 0.38f;
        float columnRight = -0.10f;
        float top = panelSize.y * 0.5f - 0.40f;

        SetTextLayout(titleText, new Vector3(left, top, -0.04f), 0.090f);
        SetTextLayout(statusText, new Vector3(right, top, -0.04f), 0.078f);
        SetTextLayout(temperatureText, new Vector3(left, top - 0.92f, -0.04f), 0.074f);
        SetTextLayout(humidityText, new Vector3(columnRight, top - 0.92f, -0.04f), 0.074f);
        SetTextLayout(co2Text, new Vector3(left, top - 1.72f, -0.04f), 0.074f);
        SetTextLayout(ammoniaText, new Vector3(columnRight, top - 1.72f, -0.04f), 0.074f);
        SetTextLayout(alarmText, new Vector3(left, -panelSize.y * 0.5f + 0.45f, -0.04f), 0.070f);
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

        Vector3 targetPosition = robotRoot.position + worldOffset;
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
            panelRoot.position = robotRoot.position + worldOffset;
        }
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

        if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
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
        return mainCamera != null && mainCamera.isActiveAndEnabled ? mainCamera : null;
    }

    private void FaceCamera(Camera activeCamera)
    {
        if (activeCamera == null || panelRoot == null)
        {
            return;
        }

        panelRoot.rotation = activeCamera.transform.rotation * Quaternion.Euler(0f, 180f, 0f);
    }

    private void RefreshPointCacheIfNeeded()
    {
        if (cachedPoints != null && cachedPoints.Length > 0)
        {
            return;
        }

        if (monitoringPointSystem != null)
        {
            cachedPoints = monitoringPointSystem.GetComponentsInChildren<FixedMonitoringPoint>(true);
        }

        if (cachedPoints == null || cachedPoints.Length == 0)
        {
            cachedPoints = FindObjectsOfType<FixedMonitoringPoint>(true);
        }
    }

    private FixedMonitoringPoint FindNearestPoint()
    {
        if (robotRoot == null || cachedPoints == null || cachedPoints.Length == 0)
        {
            return null;
        }

        FixedMonitoringPoint bestPoint = null;
        float bestDistance = float.MaxValue;
        Vector3 robotPosition = robotRoot.position;

        for (int i = 0; i < cachedPoints.Length; i++)
        {
            FixedMonitoringPoint point = cachedPoints[i];
            if (point == null || !point.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 delta = point.transform.position - robotPosition;
            delta.y = 0f;
            float distance = delta.sqrMagnitude;

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestPoint = point;
            }
        }

        return bestPoint;
    }

    private void UpdateTexts()
    {
        if (titleText == null)
        {
            return;
        }

        titleText.text = "环境信息";

        if (robotRoot == null)
        {
            statusText.text = "未绑定";
            SetEmptyValues("RobotRoot 未绑定");
            SetRendererColor(accentRenderer, offlineColor);
            statusText.color = offlineColor;
            return;
        }

        if (nearestPoint == null)
        {
            statusText.text = "无数据";
            SetEmptyValues("等待环境数据");
            SetRendererColor(accentRenderer, offlineColor);
            statusText.color = offlineColor;
            return;
        }

        if (!nearestPoint.hasData)
        {
            statusText.text = "等待";
            SetEmptyValues("等待环境数据");
            SetRendererColor(accentRenderer, offlineColor);
            statusText.color = offlineColor;
            return;
        }

        bool badTemperature = nearestPoint.temperature < temperatureRange.x || nearestPoint.temperature > temperatureRange.y;
        bool badHumidity = nearestPoint.humidity < humidityRange.x || nearestPoint.humidity > humidityRange.y;
        bool badCo2 = nearestPoint.co2 > co2Maximum;
        bool badAmmonia = nearestPoint.ammonia > ammoniaMaximum;
        bool hasAlarm = badTemperature || badHumidity || badCo2 || badAmmonia;

        statusText.text = hasAlarm ? "报警" : "正常";
        statusText.color = hasAlarm ? alarmColor : normalColor;
        SetRendererColor(accentRenderer, hasAlarm ? alarmColor : normalColor);

        temperatureText.text = "温度 " + nearestPoint.temperature.ToString("F1") + "℃";
        humidityText.text = "湿度 " + nearestPoint.humidity.ToString("F1") + "%";
        co2Text.text = "CO₂ " + nearestPoint.co2.ToString("F0") + " ppm";
        ammoniaText.text = "氨气 " + nearestPoint.ammonia.ToString("F1") + " ppm";

        temperatureText.color = badTemperature ? alarmColor : textColor;
        humidityText.color = badHumidity ? alarmColor : textColor;
        co2Text.color = badCo2 ? alarmColor : textColor;
        ammoniaText.color = badAmmonia ? alarmColor : textColor;

        alarmText.color = hasAlarm ? alarmColor : subTextColor;
        alarmText.text = hasAlarm
            ? BuildAlarmText(badTemperature, badHumidity, badCo2, badAmmonia)
            : "环境参数正常";
    }

    private void SetEmptyValues(string message)
    {
        temperatureText.text = "温度 --";
        humidityText.text = "湿度 --";
        co2Text.text = "CO₂ --";
        ammoniaText.text = "氨气 --";
        temperatureText.color = textColor;
        humidityText.color = textColor;
        co2Text.color = textColor;
        ammoniaText.color = textColor;
        alarmText.color = subTextColor;
        alarmText.text = message;
    }

    private string BuildAlarmText(bool badTemperature, bool badHumidity, bool badCo2, bool badAmmonia)
    {
        string text = "报警：";
        bool hasPrevious = false;
        AppendAlarm(ref text, ref hasPrevious, badTemperature, "温度");
        AppendAlarm(ref text, ref hasPrevious, badHumidity, "湿度");
        AppendAlarm(ref text, ref hasPrevious, badCo2, "CO₂");
        AppendAlarm(ref text, ref hasPrevious, badAmmonia, "氨气");
        return text;
    }

    private void AppendAlarm(ref string text, ref bool hasPrevious, bool active, string label)
    {
        if (!active)
        {
            return;
        }

        if (hasPrevious)
        {
            text += "、";
        }

        text += label;
        hasPrevious = true;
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
                name = "RobotEnvironmentPanel_Unlit",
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
}
