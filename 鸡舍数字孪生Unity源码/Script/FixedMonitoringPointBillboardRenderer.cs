using UnityEngine;

public class FixedMonitoringPointBillboardRenderer : MonoBehaviour
{
    public FixedMonitoringPointBillboard target;

    private void OnWillRenderObject()
    {
        if (target != null && Camera.current != null)
        {
            target.FaceCamera(Camera.current);
        }
    }
}
