using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// 场景内的机器人手动控制器。
/// 挂到机器人根节点后，可用 WASD/方向键移动，并实时提供世界坐标。
/// </summary>
public class RobotSceneController : MonoBehaviour
{
    [Serializable]
    public class PositionChangedEvent : UnityEvent<Vector3> { }

    [Header("移动控制")]
    [Min(0f)] public float moveSpeed = 0.25f;
    [Min(0f)] public float turnSpeed = 120f;
    public bool moveRelativeToRobot = true;

    [Header("坐标显示（可选）")]
    public Text coordinateText;
    public string coordinatePrefix = "机器人坐标";
    public int decimalPlaces = 2;

    [Header("坐标变化事件")]
    public PositionChangedEvent onPositionChanged = new PositionChangedEvent();

    public Vector3 WorldPosition => transform.position;
    public Vector2 GroundPosition => new Vector2(transform.position.x, transform.position.z);

    private Vector3 lastPosition;

    private void OnEnable()
    {
        lastPosition = transform.position;
        PublishPosition(true);
    }

    private void Update()
    {
        HandleKeyboardInput();
        PublishPosition(false);
    }

    private void HandleKeyboardInput()
    {
        float forward = Input.GetAxisRaw("Vertical");
        float turn = Input.GetAxisRaw("Horizontal");

        if (Mathf.Abs(turn) > 0.001f)
        {
            transform.Rotate(Vector3.up, turn * turnSpeed * Time.deltaTime, Space.Self);
        }

        if (Mathf.Abs(forward) <= 0.001f)
        {
            return;
        }

        Vector3 direction = moveRelativeToRobot ? transform.forward : Vector3.forward;
        direction.y = 0f;
        transform.position += direction.normalized * (forward * moveSpeed * Time.deltaTime);
    }

    /// <summary>供 UI 按钮或其他脚本控制机器人，forward/turn 范围建议为 -1 到 1。</summary>
    public void Move(float forward, float turn)
    {
        transform.Rotate(Vector3.up, turn * turnSpeed * Time.deltaTime, Space.Self);
        Vector3 direction = moveRelativeToRobot ? transform.forward : Vector3.forward;
        direction.y = 0f;
        transform.position += direction.normalized * (forward * moveSpeed * Time.deltaTime);
        PublishPosition(false);
    }

    /// <summary>直接设置机器人世界坐标，并立即刷新坐标显示。</summary>
    public void SetWorldPosition(Vector3 position)
    {
        transform.position = position;
        PublishPosition(true);
    }

    private void PublishPosition(bool force)
    {
        Vector3 current = transform.position;
        if (!force && (current - lastPosition).sqrMagnitude < 0.000001f)
        {
            return;
        }

        lastPosition = current;
        if (coordinateText != null)
        {
            string format = "F" + Mathf.Clamp(decimalPlaces, 0, 6);
            coordinateText.text = coordinatePrefix + "  X: " + current.x.ToString(format)
                + "  Y: " + current.y.ToString(format)
                + "  Z: " + current.z.ToString(format);
        }

        onPositionChanged.Invoke(current);
    }
}
