using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// WebGL 轨道相机：左键旋转、Shift+左键或中键平移、滚轮缩放。
/// 支持可选的机器人跟随视角。
/// </summary>
public class WebGLCameraController : MonoBehaviour
{
    [Header("观察中心")]
    public Transform target;

    [Header("距离设置")]
    public float distance = 25f;
    public float minDistance = 5f;
    public float maxDistance = 80f;

    [Header("旋转设置")]
    public float rotateSpeed = 0.2f;
    public float minPitch = 10f;
    public float maxPitch = 80f;

    [Header("平移设置")]
    public float panSpeed = 0.01f;

    [Header("缩放设置")]
    public float zoomSpeed = 5f;

    [Header("跟随")]
    [Tooltip("开启后，观察中心持续跟随 target；默认关闭，便于查看整个鸡舍。")]
    public bool followTarget = false;

    [Tooltip("跟随 target 时，对观察中心附加的世界坐标偏移。")]
    public Vector3 followOffset = Vector3.zero;

    [Tooltip("相机观察中心追随 target 的平滑速度。")]
    public float followSpeed = 5f;

    private float yaw;
    private float pitch;
    private Vector3 targetPosition;
    private Vector3 lastMousePosition;

    private void Start()
    {
        Vector3 euler = transform.eulerAngles;
        yaw = euler.y;
        pitch = euler.x;

        if (target != null)
        {
            targetPosition = target.position + followOffset;
        }
        else
        {
            targetPosition = transform.position + transform.forward * distance;
        }

        UpdateCameraPosition();
    }

    private void Update()
    {
        UpdateFollowTarget();

        // 鼠标在 UI 面板上时，仅禁止相机输入；跟随和相机位置更新仍可进行。
        bool pointerOverUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

        if (!pointerOverUi)
        {
            HandleMouseInput();
            HandleTouchInput();
        }

        UpdateCameraPosition();
    }

    private void UpdateFollowTarget()
    {
        if (!followTarget || target == null)
        {
            return;
        }

        Vector3 desiredTargetPosition = target.position + followOffset;
        targetPosition = Vector3.Lerp(
            targetPosition,
            desiredTargetPosition,
            followSpeed * Time.deltaTime
        );
    }

    private void HandleMouseInput()
    {
        float scroll = Input.mouseScrollDelta.y;

        if (Mathf.Abs(scroll) > 0.01f)
        {
            distance -= scroll * zoomSpeed;
            distance = Mathf.Clamp(distance, minDistance, maxDistance);
        }

        if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(2))
        {
            lastMousePosition = Input.mousePosition;
        }

        if (Input.GetMouseButton(0) && !Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift))
        {
            Vector3 delta = Input.mousePosition - lastMousePosition;
            lastMousePosition = Input.mousePosition;

            yaw += delta.x * rotateSpeed;
            pitch -= delta.y * rotateSpeed;
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        }

        if ((Input.GetMouseButton(0) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) ||
            Input.GetMouseButton(2))
        {
            Vector3 delta = Input.mousePosition - lastMousePosition;
            lastMousePosition = Input.mousePosition;

            PanCamera(delta);
        }
    }

    private void HandleTouchInput()
    {
        if (Input.touchCount == 1)
        {
            Touch touch = Input.GetTouch(0);

            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(touch.fingerId))
            {
                return;
            }

            if (touch.phase == TouchPhase.Moved)
            {
                Vector2 delta = touch.deltaPosition;
                yaw += delta.x * rotateSpeed;
                pitch -= delta.y * rotateSpeed;
                pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            }
        }

        if (Input.touchCount == 2)
        {
            Touch touch0 = Input.GetTouch(0);
            Touch touch1 = Input.GetTouch(1);

            Vector2 touch0Previous = touch0.position - touch0.deltaPosition;
            Vector2 touch1Previous = touch1.position - touch1.deltaPosition;

            float previousDistance = Vector2.Distance(touch0Previous, touch1Previous);
            float currentDistance = Vector2.Distance(touch0.position, touch1.position);
            float deltaDistance = currentDistance - previousDistance;

            distance -= deltaDistance * 0.02f;
            distance = Mathf.Clamp(distance, minDistance, maxDistance);
        }
    }

    /// <summary>
    /// 平移始终沿地面 X-Z 平面进行，不使用相机自身 up，避免俯视角下把观察中心拖到空中或地下。
    /// </summary>
    private void PanCamera(Vector3 delta)
    {
        float factor = panSpeed * distance;

        Vector3 flatForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        Vector3 flatRight = Vector3.Cross(Vector3.up, flatForward).normalized;

        targetPosition -= flatRight * delta.x * factor;
        targetPosition -= flatForward * delta.y * factor;
    }

    private void UpdateCameraPosition()
    {
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 offset = rotation * new Vector3(0f, 0f, -distance);

        transform.position = targetPosition + offset;
        transform.rotation = rotation;
    }

    public void FocusOnTarget(Transform newTarget)
    {
        if (newTarget == null)
        {
            return;
        }

        target = newTarget;
        targetPosition = target.position + followOffset;
        UpdateCameraPosition();
    }
}
