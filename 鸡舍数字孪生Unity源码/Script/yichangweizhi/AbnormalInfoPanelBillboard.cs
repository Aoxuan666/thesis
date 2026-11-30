using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
public class AbnormalInfoPanelBillboard : MonoBehaviour
{
    private void OnEnable()
    {
        Camera.onPreCull += HandleCameraPreCull;
        RenderPipelineManager.beginCameraRendering += HandleBeginCameraRendering;
    }

    private void OnDisable()
    {
        Camera.onPreCull -= HandleCameraPreCull;
        RenderPipelineManager.beginCameraRendering -= HandleBeginCameraRendering;
    }

    private void LateUpdate()
    {
#if UNITY_EDITOR
        UnityEditor.SceneView sceneView = UnityEditor.SceneView.lastActiveSceneView;
        if (sceneView != null && sceneView.camera != null)
        {
            FaceCamera(sceneView.camera);
            return;
        }
#endif

        FaceCamera(GetRuntimeCamera());
    }

    private void HandleCameraPreCull(Camera camera)
    {
        if (IsDisplayCamera(camera))
        {
            FaceCamera(camera);
        }
    }

    private void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        if (IsDisplayCamera(camera))
        {
            FaceCamera(camera);
        }
    }

    private static bool IsDisplayCamera(Camera camera)
    {
        return camera != null &&
               camera.isActiveAndEnabled &&
               (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
    }

    private Camera GetRuntimeCamera()
    {
        Camera mainCamera = Camera.main;
        if (mainCamera != null && mainCamera.isActiveAndEnabled)
        {
            return mainCamera;
        }

        Canvas canvas = GetComponent<Canvas>();
        if (canvas != null && canvas.worldCamera != null && canvas.worldCamera.isActiveAndEnabled)
        {
            return canvas.worldCamera;
        }

        return null;
    }

    private void FaceCamera(Camera camera)
    {
        if (camera == null) return;
        transform.rotation = camera.transform.rotation;
    }
}
