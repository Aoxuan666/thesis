using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 根据 RobotRoot 平滑后的实际显示位置绘制实时路线。
/// 路线在 LateUpdate 中采样，确保读取到的是本帧已经更新后的机器人位置。
/// </summary>
public class RobotRealtimeRouteByTransform : MonoBehaviour
{
    [Header("跟踪目标")]
    public Transform robotRoot;

    [Header("路线")]
    public LineRenderer lineRenderer;

    [Header("显示参数")]
    public float lineHeight = 0.25f;
    public float lineWidth = 0.12f;

    [Tooltip("机器人至少移动多少 Unity 单位才记录一个轨迹点。1 Unity 单位 = 1 m 时建议 0.05。")]
    public float minRecordDistance = 0.05f;

    [Tooltip("最多保留多少个轨迹点。")]
    public int maxPointCount = 5000;

    [Tooltip("相邻采样点超过此距离，通常代表重定位、首帧对齐或地图跳点；此时清空旧路线，避免画出横穿鸡舍的直线。")]
    public float resetRouteDistance = 2.0f;

    [Header("开关")]
    public bool recordOnPlay = true;

    private readonly List<Vector3> points = new List<Vector3>();

    private void Awake()
    {
        if (lineRenderer == null)
        {
            lineRenderer = GetComponent<LineRenderer>();
        }

        if (lineRenderer != null)
        {
            lineRenderer.useWorldSpace = true;
            lineRenderer.loop = false;
            lineRenderer.positionCount = 0;
            lineRenderer.startWidth = lineWidth;
            lineRenderer.endWidth = lineWidth;
        }
    }

    /// <summary>
    /// 在 RobotMapLocator 的 Update 执行完后再记录位置。
    /// </summary>
    private void LateUpdate()
    {
        if (!recordOnPlay)
        {
            return;
        }

        TryRecordPoint();
    }

    private void TryRecordPoint()
    {
        if (robotRoot == null || lineRenderer == null)
        {
            return;
        }

        Vector3 point = robotRoot.position;
        point.y += lineHeight;

        if (points.Count > 0)
        {
            float distance = Vector3.Distance(points[points.Count - 1], point);

            if (distance > resetRouteDistance)
            {
                ClearRoute();
            }
            else if (distance < minRecordDistance)
            {
                return;
            }
        }

        points.Add(point);

        if (points.Count > maxPointCount)
        {
            points.RemoveAt(0);
            RefreshLine();
            return;
        }

        lineRenderer.positionCount = points.Count;
        lineRenderer.SetPosition(points.Count - 1, point);
    }

    private void RefreshLine()
    {
        if (lineRenderer == null)
        {
            return;
        }

        lineRenderer.positionCount = points.Count;

        if (points.Count > 0)
        {
            lineRenderer.SetPositions(points.ToArray());
        }
    }

    [ContextMenu("Clear Route")]
    public void ClearRoute()
    {
        points.Clear();

        if (lineRenderer != null)
        {
            lineRenderer.positionCount = 0;
        }
    }
}
