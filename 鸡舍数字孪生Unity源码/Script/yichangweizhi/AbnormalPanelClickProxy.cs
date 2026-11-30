using UnityEngine;

public class AbnormalPanelClickProxy : MonoBehaviour
{
    public AbnormalEventActions target;

    private void OnMouseDown()
    {
        OpenDetail();
    }

    private void OnMouseUpAsButton()
    {
        OpenDetail();
    }

    private void OpenDetail()
    {
        if (target == null)
        {
            target = GetComponentInParent<AbnormalEventActions>();
        }

        if (target == null)
        {
            Debug.LogWarning("Abnormal detail click target is missing.", this);
            return;
        }

        Debug.Log("Abnormal detail opened by 3D click proxy.", this);
        target.ShowDetailPanel();
    }
}
