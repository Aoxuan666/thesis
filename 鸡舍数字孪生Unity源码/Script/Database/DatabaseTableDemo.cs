using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 通用表查询的最小示例：进 Play 就查一次配置里的某个 id，把结果打到 Console，
/// 可选地把前几行写到一个 Text 上，用来确认「Unity → 后端 → 数据库」整条链路是通的。
///
/// 验证完链路后可以把这个组件删掉，或直接把 Query 调用挪到自己的业务脚本里。
/// </summary>
public class DatabaseTableDemo : MonoBehaviour
{
    [Tooltip("留空会自动在场景里找（包括未激活对象）。")]
    public DatabaseTableClient client;

    [Tooltip("对应 Resources/DatabaseQueryConfig.json 里 queries[].id")]
    public string queryId = "dict";

    [Tooltip("可选：把查询结果写到这个 Text 上，方便在画面里直接看。")]
    public Text outputText;

    [Tooltip("最多显示多少行。")]
    public int maxLines = 8;

    private void Start()
    {
        if (client == null)
        {
            client = FindObjectOfType<DatabaseTableClient>(true);
        }

        if (client == null)
        {
            Debug.LogWarning("[数据库示例] 场景里没有 DatabaseTableClient，先挂一个。", this);
            return;
        }

        QueryNow();
    }

    [ContextMenu("Query Now")]
    public void QueryNow()
    {
        if (client == null)
        {
            client = FindObjectOfType<DatabaseTableClient>(true);
        }

        if (client == null)
        {
            return;
        }

        client.Query(queryId, OnQueryDone);
    }

    private void OnQueryDone(TableQueryResult result)
    {
        if (result == null)
        {
            return;
        }

        if (!result.success)
        {
            if (outputText != null)
            {
                outputText.text = "查询失败：" + result.error;
            }

            return;
        }

        StringBuilder builder = new StringBuilder();
        builder.Append(result.table).Append("  共 ").Append(result.total).Append(" 条，当前 ")
            .Append(result.RowCount).Append(" 行");

        int limit = Mathf.Min(result.RowCount, Mathf.Max(1, maxLines));
        for (int i = 0; i < limit; i++)
        {
            builder.Append('\n').Append((i + 1).ToString()).Append(". ").Append(result.rows[i].ToLine());
        }

        string text = builder.ToString();
        Debug.Log("[数据库示例] " + text, this);

        if (outputText != null)
        {
            outputText.text = text;
        }
    }
}
