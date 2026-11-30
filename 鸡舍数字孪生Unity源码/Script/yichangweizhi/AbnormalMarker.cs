using UnityEngine;

public class AbnormalMarker : MonoBehaviour
{
    public int abnormalId;
    public string abnormalType;
    public string imageUrl;
    public string fileName;
    public string occurTime;
    public string locationCode;
    public string locationDescription;
    public string robotCode = "RBT-01";
    public float slamX;
    public float slamY;
    public float abnormalValue;

    public int row;
    public int cage;
    public int layer;

    private void OnMouseDown()
    {
        AbnormalEventActions actions = GetComponent<AbnormalEventActions>();
        if (actions != null)
        {
            actions.ShowDetailPanel();
            return;
        }

        Debug.Log(
            $"异常编号：{abnormalId}\n" +
            $"异常类型：{abnormalType}\n" +
            $"异常判定值：{abnormalValue}\n" +
            $"位置：第{row}排，第{cage}笼，第{layer}层\n" +
            $"图片：{fileName}"
        );
    }
}
