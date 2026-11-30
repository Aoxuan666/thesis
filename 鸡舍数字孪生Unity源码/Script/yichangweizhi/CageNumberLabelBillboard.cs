using UnityEngine;

/// <summary>
/// 使 TextMesh 编号标签始终朝向相机，避免从鸡笼另一侧观察时文字反向或镜像。
/// 可由 CageHouseGenerator 自动添加到每个 CageLabel_ 对象。
/// </summary>
[ExecuteAlways]
public class CageNumberLabelBillboard : MonoBehaviour
{
    [Tooltip("指定编号文字面向的相机；不设置时自动使用 MainCamera。")]
    public Camera targetCamera;

    [Tooltip("若 TextMesh 的正面模型轴与项目相反，勾选后反转 180°。")]
    public bool invertFacing = false;

    private void LateUpdate()
    {
        UpdateFacing();
    }

    private void Update()
    {
        // 编辑模式下没有 LateUpdate 的某些场景刷新时，也保持更新。
        if (!Application.isPlaying)
        {
            UpdateFacing();
        }
    }

    private void UpdateFacing()
    {
        if (targetCamera == null)
        {
            targetCamera = Camera.main;
        }

        if (targetCamera == null)
        {
            return;
        }

        // 只绕竖直轴旋转，保证编号文字仍保持竖直，避免跟随相机俯仰倾斜。
        Vector3 directionToCamera = targetCamera.transform.position - transform.position;
        directionToCamera.y = 0f;

        if (directionToCamera.sqrMagnitude < 0.000001f)
        {
            return;
        }

        Quaternion rotation = Quaternion.LookRotation(directionToCamera.normalized, Vector3.up);

        if (invertFacing)
        {
            rotation *= Quaternion.Euler(0f, 180f, 0f);
        }

        transform.rotation = rotation;
    }
}
