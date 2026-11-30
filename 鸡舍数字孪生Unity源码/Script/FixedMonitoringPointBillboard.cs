using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
public class FixedMonitoringPointBillboard : MonoBehaviour
{
    private Camera targetCamera;
    private FixedMonitoringPoint monitoringPoint;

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
        if (!Application.isPlaying)
        {
            UnityEditor.SceneView sceneView = UnityEditor.SceneView.lastActiveSceneView;
            targetCamera = sceneView == null ? Camera.main : sceneView.camera;
            FaceCamera(targetCamera);
        }
#endif
    }

    private void HandleCameraPreCull(Camera camera)
    {
        if (Application.isPlaying) FaceCamera(camera);
    }

    private void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        if (Application.isPlaying) FaceCamera(camera);
    }

    public void FaceCamera(Camera camera)
    {
        if (camera == null) return;
        targetCamera = camera;
        if (monitoringPoint == null) monitoringPoint = GetComponentInParent<FixedMonitoringPoint>();

        transform.rotation = camera.transform.rotation;
        if (monitoringPoint != null)
        {
            monitoringPoint.UpdateLabelForDistance(
                Vector3.Distance(camera.transform.position, monitoringPoint.transform.position));
        }
    }
}
