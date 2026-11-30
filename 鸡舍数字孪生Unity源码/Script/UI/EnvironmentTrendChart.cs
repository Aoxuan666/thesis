using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 使用普通 Unity UI Graphic 绘制温度与湿度的双折线趋势图。
/// 红线：温度；蓝线：湿度。两条线分别按各自历史范围自适应显示。
/// </summary>
[AddComponentMenu("UI/Environment Trend Chart")]
public class EnvironmentTrendChart : MaskableGraphic
{
    public enum DisplayMode { Both, Temperature, Humidity, Custom }

    [Header("曲线样式")]
    public Color temperatureColor = new Color(0.91f, 0.29f, 0.22f, 1f);
    public Color humidityColor = new Color(0.10f, 0.46f, 0.88f, 1f);
    public Color co2Color = new Color(0.13f, 0.62f, 0.55f, 1f);
    public Color ammoniaColor = new Color(0.95f, 0.58f, 0.10f, 1f);
    public Color gridColor = new Color(0.25f, 0.54f, 0.58f, 0.30f);
    [Range(1f, 8f)] public float lineWidth = 3.2f;
    [Range(2, 8)] public int horizontalGridCount = 4;
    public DisplayMode displayMode = DisplayMode.Both;

    private readonly List<float> temperatures = new List<float>();
    private readonly List<float> humidities = new List<float>();
    private readonly List<float> customValues = new List<float>();
    private readonly List<float> co2Values = new List<float>();
    private readonly List<float> ammoniaValues = new List<float>();
    private Color customColor = Color.white;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
        color = Color.white;
    }

    public void SetData(IList<float> temperatureValues, IList<float> humidityValues)
    {
        temperatures.Clear();
        humidities.Clear();

        if (temperatureValues != null)
        {
            for (int i = 0; i < temperatureValues.Count; i++)
            {
                temperatures.Add(temperatureValues[i]);
            }
        }

        if (humidityValues != null)
        {
            for (int i = 0; i < humidityValues.Count; i++)
            {
                humidities.Add(humidityValues[i]);
            }
        }

        SetVerticesDirty();
    }

    public bool TryGetDisplayRanges(out float temperatureMin, out float temperatureMax, out float humidityMin, out float humidityMax)
    {
        temperatureMin = temperatureMax = humidityMin = humidityMax = 0f;
        if (temperatures.Count == 0 || humidities.Count == 0)
        {
            return false;
        }

        GetRange(temperatures, out temperatureMin, out temperatureMax, 0.4f);
        GetRange(humidities, out humidityMin, out humidityMax, 2.0f);
        return true;
    }

    public void SetDisplayMode(DisplayMode mode)
    {
        displayMode = mode;
        SetVerticesDirty();
    }

    public void SetSingleSeries(IList<float> values, Color seriesColor)
    {
        customValues.Clear();
        if (values != null)
        {
            for (int i = 0; i < values.Count; i++) customValues.Add(values[i]);
        }
        customColor = seriesColor;
        displayMode = DisplayMode.Custom;
        SetVerticesDirty();
    }

    public void SetAdditionalSeries(IList<float> co2History, IList<float> ammoniaHistory)
    {
        co2Values.Clear();
        ammoniaValues.Clear();
        if (co2History != null)
        {
            for (int i = 0; i < co2History.Count; i++) co2Values.Add(co2History[i]);
        }
        if (ammoniaHistory != null)
        {
            for (int i = 0; i < ammoniaHistory.Count; i++) ammoniaValues.Add(ammoniaHistory[i]);
        }
        SetVerticesDirty();
    }

    public bool TryGetSelectedRange(out float min, out float max)
    {
        min = max = 0f;
        if (displayMode == DisplayMode.Custom)
        {
            if (customValues.Count == 0) return false;
            GetRange(customValues, out min, out max, 0.1f);
            return true;
        }
        List<float> values = displayMode == DisplayMode.Humidity ? humidities : temperatures;
        if (values.Count == 0) return false;
        GetRange(values, out min, out max, displayMode == DisplayMode.Humidity ? 2f : 0.4f);
        return true;
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();

        Rect rect = rectTransform.rect;
        float left = rect.xMin + 5f;
        float right = rect.xMax - 5f;
        float bottom = rect.yMin + 4f;
        float top = rect.yMax - 4f;

        int grid = Mathf.Max(2, horizontalGridCount);
        for (int i = 0; i < grid; i++)
        {
            float t = grid <= 1 ? 0f : i / (float)(grid - 1);
            float y = Mathf.Lerp(bottom, top, t);
            AddLine(vh, new Vector2(left, y), new Vector2(right, y), 0.75f, gridColor);
        }

        int count = Mathf.Min(temperatures.Count, humidities.Count);
        if (displayMode == DisplayMode.Custom)
        {
            DrawSingleSeries(vh, customValues, customColor, left, right, bottom, top);
            return;
        }
        if (count < 2)
        {
            return;
        }

        GetRange(temperatures, out float tempMin, out float tempMax, 0.4f);
        GetRange(humidities, out float humMin, out float humMax, 2.0f);

        Vector2 previousTemp = Vector2.zero;
        Vector2 previousHumidity = Vector2.zero;
        for (int i = 0; i < count; i++)
        {
            float x = Mathf.Lerp(left, right, i / (float)(count - 1));
            float ty = Mathf.Lerp(bottom, top, Mathf.InverseLerp(tempMin, tempMax, temperatures[i]));
            float hy = Mathf.Lerp(bottom, top, Mathf.InverseLerp(humMin, humMax, humidities[i]));

            Vector2 tempPoint = new Vector2(x, ty);
            Vector2 humidityPoint = new Vector2(x, hy);

            if (i > 0)
            {
                if (displayMode != DisplayMode.Humidity) AddLine(vh, previousTemp, tempPoint, lineWidth, temperatureColor);
                if (displayMode != DisplayMode.Temperature) AddLine(vh, previousHumidity, humidityPoint, lineWidth, humidityColor);
            }

            if (displayMode != DisplayMode.Humidity) AddDot(vh, tempPoint, lineWidth + 1.2f, temperatureColor);
            if (displayMode != DisplayMode.Temperature) AddDot(vh, humidityPoint, lineWidth + 1.2f, humidityColor);
            previousTemp = tempPoint;
            previousHumidity = humidityPoint;
        }

        if (displayMode == DisplayMode.Both)
        {
            DrawSingleSeries(vh, co2Values, co2Color, left, right, bottom, top);
            DrawSingleSeries(vh, ammoniaValues, ammoniaColor, left, right, bottom, top);
        }
    }

    private void DrawSingleSeries(VertexHelper vh, List<float> values, Color seriesColor, float left, float right, float bottom, float top)
    {
        if (values.Count < 2) return;
        GetRange(values, out float min, out float max, 0.1f);
        Vector2 previous = Vector2.zero;
        for (int i = 0; i < values.Count; i++)
        {
            float x = Mathf.Lerp(left, right, i / (float)(values.Count - 1));
            float y = Mathf.Lerp(bottom, top, Mathf.InverseLerp(min, max, values[i]));
            Vector2 point = new Vector2(x, y);
            if (i > 0) AddLine(vh, previous, point, lineWidth, seriesColor);
            AddDot(vh, point, lineWidth + 1.2f, seriesColor);
            previous = point;
        }
    }

    private static void GetRange(List<float> values, out float min, out float max, float minimumSpan)
    {
        min = values[0];
        max = values[0];
        for (int i = 1; i < values.Count; i++)
        {
            min = Mathf.Min(min, values[i]);
            max = Mathf.Max(max, values[i]);
        }

        float span = max - min;
        if (span < minimumSpan)
        {
            float middle = (min + max) * 0.5f;
            min = middle - minimumSpan * 0.5f;
            max = middle + minimumSpan * 0.5f;
        }
        else
        {
            float padding = span * 0.15f;
            min -= padding;
            max += padding;
        }
    }

    private static void AddLine(VertexHelper vh, Vector2 start, Vector2 end, float width, Color lineColor)
    {
        Vector2 direction = end - start;
        if (direction.sqrMagnitude < 0.0001f)
        {
            return;
        }

        direction.Normalize();
        Vector2 normal = new Vector2(-direction.y, direction.x) * (width * 0.5f);
        int index = vh.currentVertCount;

        AddVertex(vh, start - normal, lineColor);
        AddVertex(vh, start + normal, lineColor);
        AddVertex(vh, end + normal, lineColor);
        AddVertex(vh, end - normal, lineColor);

        vh.AddTriangle(index, index + 1, index + 2);
        vh.AddTriangle(index, index + 2, index + 3);
    }

    private static void AddDot(VertexHelper vh, Vector2 center, float diameter, Color dotColor)
    {
        float radius = diameter * 0.5f;
        int index = vh.currentVertCount;
        AddVertex(vh, new Vector2(center.x - radius, center.y - radius), dotColor);
        AddVertex(vh, new Vector2(center.x - radius, center.y + radius), dotColor);
        AddVertex(vh, new Vector2(center.x + radius, center.y + radius), dotColor);
        AddVertex(vh, new Vector2(center.x + radius, center.y - radius), dotColor);
        vh.AddTriangle(index, index + 1, index + 2);
        vh.AddTriangle(index, index + 2, index + 3);
    }

    private static void AddVertex(VertexHelper vh, Vector2 position, Color vertexColor)
    {
        UIVertex vertex = UIVertex.simpleVert;
        vertex.position = position;
        vertex.color = vertexColor;
        vh.AddVert(vertex);
    }
}
