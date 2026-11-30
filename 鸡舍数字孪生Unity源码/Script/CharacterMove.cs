using System.Collections;
using System.Collections.Generic;
using UnityEngine;
public class CharacterMove : MonoBehaviour
{
    [Header("Rotation Settings")]
    public float snapAngle = 10f; // 每次旋转的角度
    public float rotationSpeed = 5f; // 旋转平滑速度（可选）

    private float targetRotationY; // 目标旋转角度
    private bool isRotating;      // 是否正在旋转

    void Update()
    {
        HandleMovement();
        HandleSnapRotation();
    }

    // W/S 控制移动
    void HandleMovement()
    {
        float moveInput = Input.GetAxis("Vertical");
        Vector3 moveDirection = transform.forward * moveInput;
        transform.Translate(moveDirection * 1f * Time.deltaTime, Space.World);
    }

    // A/D 控制 45 度瞬转（或平滑旋转）
    void HandleSnapRotation()
    {
        // 检测按键按下（确保每次按键只触发一次）
        if (Input.GetKeyDown(KeyCode.A))
        {
            targetRotationY -= snapAngle;
            isRotating = true;
        }
        else if (Input.GetKeyDown(KeyCode.D))
        {
            targetRotationY += snapAngle;
            isRotating = true;
        }

        // 平滑旋转到目标角度
        if (isRotating)
        {
            Quaternion targetRotation = Quaternion.Euler(0, targetRotationY, 0);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotationSpeed * Time.deltaTime);

            // 如果接近目标角度，停止旋转
            if (Quaternion.Angle(transform.rotation, targetRotation) < 0.1f)
            {
                transform.rotation = targetRotation; // 精确对齐
                isRotating = false;
            }
        }
    }

}
