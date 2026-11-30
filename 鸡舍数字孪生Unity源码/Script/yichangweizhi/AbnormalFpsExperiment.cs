using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.UI;

public class AbnormalFpsExperiment : MonoBehaviour
{
    [Header("实验对象")]
    public AbnormalVisualizer abnormalVisualizer;
    public CageHouseGenerator cageHouseGenerator;

    [Header("异常数量梯度")]
    public int[] abnormalCounts = new int[]
    {
        0, 10, 20, 50, 100, 200, 300, 500
    };

    [Header("每组实验时间")]
    [Tooltip("生成异常球后，等待多久再开始统计 FPS")]
    public float settleSeconds = 2f;

    [Tooltip("每组统计 FPS 的持续时间")]
    public float measureSeconds = 5f;

    [Header("异常位置生成方式")]
    [Tooltip("勾选：异常随机分布在鸡舍各个笼位。不勾选：全部放在同一个笼位")]
    public bool randomPosition = true;

    [Tooltip("randomPosition 不勾选时使用")]
    public int fixedRow = 1;

    [Tooltip("randomPosition 不勾选时使用")]
    public int fixedCage = 3;

    [Tooltip("randomPosition 不勾选时使用")]
    public int fixedLayer = 2;

    [Header("随机种子")]
    public int randomSeed = 20260603;

    [Header("帧率设置")]
    [Tooltip("关闭垂直同步，避免 FPS 被锁在 60")]
    public bool unlockFrameRate = true;

    [Header("输出文件名")]
    public string outputFileName = "abnormal_fps_results.csv";

    [Header("启动设置")]
    public bool runOnStart = false;

    [Header("WebGL 进度显示")]
    [Tooltip("可选：拖入一个 UI Text，用于显示当前测试进度。WebGL 下建议绑定。")]
    public Text progressText;

    [Tooltip("没有绑定 UI Text 时，使用 OnGUI 在左上角显示测试进度。")]
    public bool showRuntimeOverlay = true;

    [Tooltip("测试完成后显示一个按钮，点击后用浏览器打开 CSV 数据。")]
    public bool showOpenCsvButton = true;

    private bool isRunning = false;
    private bool hasResult = false;
    private string progressMessage = "FPS 实验未开始";
    private string resultCsv = string.Empty;

    private void Start()
    {
        if (unlockFrameRate)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }

        if (runOnStart)
        {
            RunExperiment();
        }
    }

    [ContextMenu("Run FPS Experiment")]
    public void RunExperiment()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("FPS 实验需要在 Play 模式下运行。");
            return;
        }

        if (isRunning)
        {
            Debug.LogWarning("实验正在运行中。");
            return;
        }

        hasResult = false;
        resultCsv = string.Empty;
        SetProgress("FPS 实验准备开始...");
        StartCoroutine(RunExperimentCoroutine());
    }

    private IEnumerator RunExperimentCoroutine()
    {
        isRunning = true;

        if (abnormalVisualizer == null)
        {
            Debug.LogError("请绑定 AbnormalVisualizer。");
            isRunning = false;
            yield break;
        }

        if (cageHouseGenerator == null)
        {
            cageHouseGenerator = abnormalVisualizer.cageHouseGenerator;
        }

        if (cageHouseGenerator == null)
        {
            Debug.LogError("请绑定 CageHouseGenerator。");
            isRunning = false;
            yield break;
        }

        List<string> csvLines = new List<string>();
        csvLines.Add("abnormal_count,avg_fps,min_fps,max_fps,frame_count,measure_seconds,memory_mb");

        Debug.Log("开始异常数量-FPS实验。");
        SetProgress("开始异常数量-FPS 实验");

        for (int groupIndex = 0; groupIndex < abnormalCounts.Length; groupIndex++)
        {
            int count = abnormalCounts[groupIndex];
            abnormalVisualizer.ClearMarkers();
            SetProgress($"第 {groupIndex + 1}/{abnormalCounts.Length} 组：清理旧异常，准备生成 {count} 只异常鸡");

            yield return null;

            Resources.UnloadUnusedAssets();
            GC.Collect();

            yield return new WaitForSecondsRealtime(1f);

            if (count > 0)
            {
                string json = BuildAbnormalJson(count);
                abnormalVisualizer.ReceiveAbnormalChickenResponse(json);
            }

            Debug.Log($"已生成异常数量：{count}，等待稳定 {settleSeconds} 秒。");
            SetProgress($"第 {groupIndex + 1}/{abnormalCounts.Length} 组：已生成 {count} 只，等待稳定 {settleSeconds:F1}s");

            yield return new WaitForSecondsRealtime(settleSeconds);

            float startTime = Time.realtimeSinceStartup;
            float elapsed = 0f;

            int frameCount = 0;
            float minFps = float.MaxValue;
            float maxFps = 0f;

            while (elapsed < measureSeconds)
            {
                float dt = Time.unscaledDeltaTime;

                if (dt > 0f)
                {
                    float currentFps = 1f / dt;

                    if (currentFps < minFps)
                    {
                        minFps = currentFps;
                    }

                    if (currentFps > maxFps)
                    {
                        maxFps = currentFps;
                    }
                }

                frameCount++;
                elapsed = Time.realtimeSinceStartup - startTime;

                float avgNow = frameCount / Mathf.Max(elapsed, 0.0001f);
                SetProgress(
                    $"第 {groupIndex + 1}/{abnormalCounts.Length} 组：{count} 只异常鸡\n" +
                    $"采集中 {elapsed:F1}/{measureSeconds:F1}s，当前平均 FPS {avgNow:F2}"
                );

                yield return null;
            }

            float avgFps = frameCount / Mathf.Max(elapsed, 0.0001f);
            float memoryMb = Profiler.GetTotalAllocatedMemoryLong() / 1024f / 1024f;

            string line =
                $"{count}," +
                $"{avgFps:F2}," +
                $"{minFps:F2}," +
                $"{maxFps:F2}," +
                $"{frameCount}," +
                $"{elapsed:F2}," +
                $"{memoryMb:F2}";

            csvLines.Add(line);

            Debug.Log(
                $"异常数量={count}, " +
                $"平均FPS={avgFps:F2}, " +
                $"最低FPS={minFps:F2}, " +
                $"最高FPS={maxFps:F2}, " +
                $"内存={memoryMb:F2} MB"
            );

            SetProgress(
                $"第 {groupIndex + 1}/{abnormalCounts.Length} 组完成：{count} 只异常鸡\n" +
                $"平均 FPS {avgFps:F2}，最低 {minFps:F2}，最高 {maxFps:F2}"
            );
        }

        abnormalVisualizer.ClearMarkers();

        string outputPath = Path.Combine(Application.persistentDataPath, outputFileName);
        resultCsv = string.Join("\n", csvLines);
        File.WriteAllLines(outputPath, csvLines, Encoding.UTF8);

        Debug.Log("FPS 实验完成，结果已保存到：" + outputPath);
        Debug.Log("FPS 实验 CSV：\n" + resultCsv);

        isRunning = false;
        hasResult = true;
        SetProgress(
            "FPS 实验完成\n" +
            "结果已生成：" + outputFileName + "\n" +
            "WebGL 下可点击左上角按钮打开 CSV 数据，或查看浏览器 Console。"
        );
    }

    private void SetProgress(string message)
    {
        progressMessage = message;

        if (progressText != null)
        {
            progressText.text = message;
        }
    }

    private void OnGUI()
    {
        if (!showRuntimeOverlay)
        {
            return;
        }

        GUI.Box(new Rect(12f, 12f, 420f, hasResult ? 132f : 92f), string.Empty);
        GUI.Label(new Rect(24f, 22f, 396f, 76f), progressMessage);

        if (hasResult && showOpenCsvButton)
        {
            if (GUI.Button(new Rect(24f, 102f, 180f, 28f), "打开 CSV 数据"))
            {
                OpenResultCsvDataUrl();
            }
        }
    }

    public void OpenResultCsvDataUrl()
    {
        if (string.IsNullOrEmpty(resultCsv))
        {
            Debug.LogWarning("FPS 实验结果为空，请先运行实验。");
            return;
        }

        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(resultCsv));
        Application.OpenURL("data:text/csv;charset=utf-8;base64," + base64);
    }

    private string BuildAbnormalJson(int count)
    {
        System.Random random = new System.Random(randomSeed);

        int maxRow = Mathf.Max(1, cageHouseGenerator.rowCount);
        int maxCage = Mathf.Max(1, cageHouseGenerator.columnCount);
        int maxLayer = Mathf.Max(1, cageHouseGenerator.layerCount);

        StringBuilder sb = new StringBuilder();

        sb.Append("{ \"data\": [");

        for (int i = 0; i < count; i++)
        {
            int row;
            int cage;
            int layer;

            if (randomPosition)
            {
                row = random.Next(1, maxRow + 1);
                cage = random.Next(1, maxCage + 1);
                layer = random.Next(1, maxLayer + 1);
            }
            else
            {
                row = fixedRow;
                cage = fixedCage;
                layer = fixedLayer;
            }

            int abnormalId = 100000 + i;

            sb.Append("{");
            sb.Append($"\"abnormalId\": {abnormalId},");
            sb.Append("\"abnormalType\": \"死鸡异常\",");
            sb.Append("\"imageUrl\": \"\",");
            sb.Append($"\"fileName\": \"test_{i + 1}.jpg\",");
            sb.Append($"\"abnormalValue\": {0.8f + (i % 20) * 0.005f:F3},");
            sb.Append($"\"mapX\": {1.0f + i * 0.001f:F3},");
            sb.Append($"\"mapY\": {2.0f + i * 0.001f:F3},");
            sb.Append($"\"row\": {row},");
            sb.Append($"\"cage\": {cage},");
            sb.Append($"\"layer\": {layer}");
            sb.Append("}");

            if (i < count - 1)
            {
                sb.Append(",");
            }
        }

        sb.Append("] }");

        return sb.ToString();
    }
}
