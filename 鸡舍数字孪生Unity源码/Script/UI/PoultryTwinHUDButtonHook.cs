using UnityEngine;
using UnityEngine.EventSystems;

public enum PoultryTwinHUDActionType
{
    ResetView,
    FollowRobot,
    Overview,
    ToggleUI,
    ShowAlarmList,
    ToggleAbnormalList,
    ToggleEnvironmentTrend,
    ToggleRobotControl,
    ToggleFullscreen,
    StartInspectionApi,
    StopInspectionApi,
    ExportAbnormalExcel
}

/// <summary>
/// 让自动生成的按钮在保存场景、重新打开项目后仍能保持可点击。
/// </summary>
public class PoultryTwinHUDButtonHook : MonoBehaviour, IPointerClickHandler
{
    public PoultryTwinHUDActions actions;
    public PoultryTwinHUDActionType actionType;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (actions == null)
        {
            actions = GetComponentInParent<PoultryTwinHUDActions>();
        }

        if (actions == null)
        {
            return;
        }

        switch (actionType)
        {
            case PoultryTwinHUDActionType.ResetView:
                actions.ResetView();
                break;
            case PoultryTwinHUDActionType.FollowRobot:
                actions.FollowRobot();
                break;
            case PoultryTwinHUDActionType.Overview:
                actions.Overview();
                break;
            case PoultryTwinHUDActionType.ToggleUI:
                actions.ToggleSidePanels();
                break;
            case PoultryTwinHUDActionType.ShowAlarmList:
                actions.ShowAlarmList();
                break;
            case PoultryTwinHUDActionType.ToggleAbnormalList:
                actions.ToggleAbnormalList();
                break;
            case PoultryTwinHUDActionType.ToggleEnvironmentTrend:
                actions.ToggleEnvironmentTrend();
                break;
            case PoultryTwinHUDActionType.ToggleRobotControl:
                actions.ToggleRobotControl();
                break;
            case PoultryTwinHUDActionType.ToggleFullscreen:
                actions.ToggleFullscreen();
                break;
            case PoultryTwinHUDActionType.StartInspectionApi:
                actions.StartInspectionApi();
                break;
            case PoultryTwinHUDActionType.StopInspectionApi:
                actions.StopInspectionApi();
                break;
            case PoultryTwinHUDActionType.ExportAbnormalExcel:
                actions.ExportAbnormalExcel();
                break;
        }
    }
}
