using UnityEngine;

public class FixedMonitoringPointClick : MonoBehaviour
{
    public FixedMonitoringPoint target;

    private void OnMouseDown()
    {
        if (target != null) target.ToggleExpanded();
    }
}
