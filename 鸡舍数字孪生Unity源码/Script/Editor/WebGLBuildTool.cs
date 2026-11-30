#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// WebGL 一键构建工具。
///
/// 解决的是一串「不配置就报错、但报错信息又看不懂」的问题：
///   1. productName 带空格 -> 构建出来的 loader 叫 "My project.loader.js"，
///      URL 里带空格，很多静态服务器直接 404，而且很难联想到是名字的问题。
///   2. 内存默认 16MB -> 这个场景有大量模型和 UI，加载到一半会 abort。
///   3. 压缩格式和服务器不匹配 -> .wasm 拉不下来，页面一直转圈。
///   4. 模板没选 -> 用的是 Unity 默认模板，带 logo、有 footer，嵌进后台很难看。
///
/// 所以这里把这些设置统一收敛到一次点击，并且构建完直接输出到前端工程目录里。
/// </summary>
public static class WebGLBuildTool
{
    private const string TargetProductName = "PoultryTwin";
    private const string TemplateName = "PROJECT:PoultryTwin";
    private const int RecommendedMemoryMb = 512;
    private const int MinMemoryMb = 128;

    /// <summary>
    /// 自动挑构建场景时的优先级。这个项目的主场景是「论文」，放第一位。
    /// 换项目改这个数组即可。
    /// </summary>
    private static readonly string[] SceneNamePriority = { "论文", "主场景", "Main", "参赛" };

    /// <summary>前端工程里存放 Unity 产物的目录：unity0602/web-integration/public/unity</summary>
    private static string OutputDirectory
    {
        get
        {
            // Application.dataPath = <项目根>/Assets，往上一级是项目根，再往上一级是 unity0602
            DirectoryInfo projectRoot = Directory.GetParent(Application.dataPath);
            DirectoryInfo repoRoot = projectRoot == null ? null : projectRoot.Parent;

            string baseDir;
            if (repoRoot != null)
            {
                baseDir = repoRoot.FullName;
            }
            else if (projectRoot != null)
            {
                baseDir = projectRoot.FullName;
            }
            else
            {
                baseDir = Application.dataPath;
            }

            return Path.Combine(baseDir, "web-integration", "public", "unity");
        }
    }

    /// <summary>
    /// 旧产物备份目录。构建前把现有产物整体挪到这里，构建成功再删、失败再挪回来。
    ///
    /// 为什么不用「构建到临时目录再改名」：Unity WebGL 构建时**产物文件名跟着输出目录名走**，
    /// 构建到 unity_building 会得到 unity_building.loader.js / unity_building.data，
    /// index.html 里的引用也跟着变成这个前缀，名字会一直脏下去。
    /// 所以必须始终构建到正式目录 unity，靠「先备份、后回滚」来保证失败不丢产物。
    /// </summary>
    private static string BackupDirectory
    {
        get { return OutputDirectory + "_backup"; }
    }

    // ==================================================================
    // 菜单
    // ==================================================================

    [MenuItem("Tools/数字孪生/检查 WebGL 构建配置", false, 10)]
    public static void CheckSettings()
    {
        List<string> problems = CollectProblems();

        if (problems.Count == 0)
        {
            EditorUtility.DisplayDialog(
                "WebGL 配置检查",
                "没有发现阻塞性问题，可以直接构建。\n\n输出目录：\n" + OutputDirectory +
                "\n\n" + DescribeExistingBuild(),
                "好");
            return;
        }

        string message = "发现 " + problems.Count + " 个问题：\n\n" + string.Join("\n\n", problems);
        bool fix = EditorUtility.DisplayDialog(
            "WebGL 配置检查",
            message + "\n\n要现在自动修复吗？",
            "自动修复",
            "只看不改");

        if (fix)
        {
            ApplyRecommendedSettings();

            // 修完再查一遍，如实汇报，避免「点了修复却还是同一个问题」来回循环。
            List<string> remaining = CollectProblems();
            string sceneList = string.Join("\n", GetBuildScenes());

            if (remaining.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "已修复",
                    "配置已调整完毕。\n\n构建场景：\n" + sceneList +
                    "\n\n如果这个场景不是你要的，去 File → Build Settings 里增减。\n" +
                    "确认无误后执行「一键构建 WebGL 到前端目录」。",
                    "好");
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "部分修复",
                    "能自动处理的项目已改好，还剩 " + remaining.Count + " 项需要手动确认：\n\n" +
                    string.Join("\n\n", remaining),
                    "好");
            }
        }
    }

    [MenuItem("Tools/数字孪生/一键构建 WebGL 到前端目录", false, 11)]
    public static void Build()
    {
        if (!TrySwitchToWebGL())
        {
            return;
        }

        List<string> problems = CollectProblems();
        if (problems.Count > 0)
        {
            bool proceed = EditorUtility.DisplayDialog(
                "构建前检查",
                "还有 " + problems.Count + " 个问题未处理：\n\n" +
                string.Join("\n\n", problems) +
                "\n\n是否先自动修复再构建？",
                "修复并构建",
                "取消");

            if (!proceed)
            {
                return;
            }

            ApplyRecommendedSettings();
        }

        string[] scenes = GetBuildScenes();
        if (scenes.Length == 0 && FixBuildScenes())
        {
            scenes = GetBuildScenes();
        }

        if (scenes.Length == 0)
        {
            EditorUtility.DisplayDialog(
                "没有可构建的场景",
                "Assets 目录下没找到任何 .unity 场景文件。\n\n请先 File → New Scene 建一个场景并保存。",
                "好");
            return;
        }

        // 构建前把旧产物整体挪到备份目录（同盘符 Move，瞬时完成）。
        // 失败时再挪回来，所以「构建失败就把能跑的版本删了」这个问题不会发生。
        if (!EditorUtility.DisplayDialog(
            "确认构建",
            DescribeExistingBuild() +
            "\n\n构建耗时一般 10~30 分钟，期间不要关闭 Unity，也不要打开本地预览服务。" +
            "\n（旧版本会先备份，构建失败会自动还原。）",
            "开始构建",
            "取消"))
        {
            return;
        }

        bool hasBackup = false;

        if (Directory.Exists(OutputDirectory))
        {
            TryDeleteDirectory(BackupDirectory);

            try
            {
                Directory.Move(OutputDirectory, BackupDirectory);
                hasBackup = true;
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(
                    "无法备份旧产物",
                    "旧目录可能正被本地静态服务器或浏览器占用，挪不动：\n" + e.Message +
                    "\n\n请先关掉本地预览服务（python -m http.server 等）再重试。" +
                    "\n旧版本没有被改动。",
                    "好");
                return;
            }
        }

        Directory.CreateDirectory(OutputDirectory);

        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = OutputDirectory,
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        };

        Debug.Log("[WebGLBuildTool] 开始构建，输出到：" + OutputDirectory);
        Debug.Log("[WebGLBuildTool] 场景：\n  " + string.Join("\n  ", scenes));

        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary summary = report.summary;

        if (summary.result != BuildResult.Succeeded)
        {
            // 清掉半成品，把备份挪回来，恢复到构建前的状态。
            TryDeleteDirectory(OutputDirectory);

            bool restored = false;
            if (hasBackup)
            {
                try
                {
                    Directory.Move(BackupDirectory, OutputDirectory);
                    restored = true;
                }
                catch (Exception e)
                {
                    Debug.LogError("[WebGLBuildTool] 旧版本还原失败：" + e.Message);
                }
            }

            EditorUtility.DisplayDialog(
                "构建失败",
                "结果：" + summary.result + "\n错误数：" + summary.totalErrors +
                "\n\n" +
                (restored
                    ? "已自动还原上一个版本，/unity/index.html 仍然可以访问。"
                    : (hasBackup
                        ? "旧版本在：" + BackupDirectory + "，自动还原失败，请手动改名成 unity。"
                        : "之前没有可用的产物，需要修好后重新构建。")) +
                "\n\n请查看 Console 里的第一条报错。",
                "好");
            return;
        }

        // 成功了才真正丢掉备份。
        if (hasBackup)
        {
            TryDeleteDirectory(BackupDirectory);
        }

        long sizeBytes = GetDirectorySize(OutputDirectory);
        string summaryText =
            "构建成功\n\n" +
            "输出目录：\n" + OutputDirectory + "\n\n" +
            "耗时：" + summary.totalTime.TotalSeconds.ToString("F1") + " 秒\n" +
            "产物大小：" + FormatSize(sizeBytes) + "\n" +
            "场景数：" + scenes.Length + "\n\n" +
            "前端引用路径：/unity/index.html";

        Debug.Log("[WebGLBuildTool] " + summaryText);
        EditorUtility.DisplayDialog("构建完成", summaryText, "好");

        EditorUtility.RevealInFinder(OutputDirectory);
    }

    [MenuItem("Tools/数字孪生/打开前端 unity 产物目录", false, 12)]
    public static void RevealOutput()
    {
        if (!Directory.Exists(OutputDirectory))
        {
            Directory.CreateDirectory(OutputDirectory);
        }

        EditorUtility.RevealInFinder(OutputDirectory);
    }

    // ==================================================================
    // 配置检查与修复
    // ==================================================================

    private static List<string> CollectProblems()
    {
        List<string> problems = new List<string>();

        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
        {
            problems.Add("当前 Unity 没有安装 WebGL 构建支持。请在 Unity Hub 里给这个版本 Add Modules → WebGL Build Support。");
        }

        string productName = PlayerSettings.productName;
        if (productName != TargetProductName)
        {
            problems.Add(
                "productName 当前是「" + productName + "」。" +
                (productName.Any(char.IsWhiteSpace)
                    ? "里面有空格，构建出的文件名会带空格，静态服务器上很容易 404。"
                    : "建议统一为「" + TargetProductName + "」，与前端配置保持一致。"));
        }

        if (PlayerSettings.WebGL.memorySize < MinMemoryMb)
        {
            problems.Add(
                "WebGL 内存只有 " + PlayerSettings.WebGL.memorySize + "MB。" +
                "这个场景模型和 UI 都比较多，过低会在加载中 abort。建议 " + RecommendedMemoryMb + "MB。");
        }

        if (PlayerSettings.WebGL.template != TemplateName)
        {
            problems.Add(
                "当前使用的是「" + PlayerSettings.WebGL.template + "」模板。" +
                "项目自带 PoultryTwin 模板（已去掉 logo/footer、内置宿主通信转发），建议切换。");
        }

        if (PlayerSettings.WebGL.compressionFormat != WebGLCompressionFormat.Disabled &&
            !PlayerSettings.WebGL.decompressionFallback)
        {
            problems.Add(
                "开启了 " + PlayerSettings.WebGL.compressionFormat + " 压缩但关闭了 Decompression Fallback。" +
                "如果服务器没配 Content-Encoding，.wasm 会加载失败。要么关压缩，要么打开 Fallback。");
        }

        if (!PlayerSettings.runInBackground)
        {
            problems.Add(
                "Player Settings 的 Run In Background 没开。" +
                "嵌在后台页面的标签页切换后，场景会暂停，回来时位姿会跳变。建议开启。");
        }

        if (GetBuildScenes().Length == 0)
        {
            problems.Add(
                "Build Settings 里没有勾选任何场景。点「自动修复」会自动勾选 " +
                "Assets 下名字含「" + SceneNamePriority[0] + "」的场景。");
        }

        return problems;
    }

    private static void ApplyRecommendedSettings()
    {
        PlayerSettings.productName = TargetProductName;

        PlayerSettings.WebGL.memorySize = RecommendedMemoryMb;
        PlayerSettings.WebGL.template = TemplateName;
        PlayerSettings.WebGL.dataCaching = true;

        // 开发期默认关压缩：不依赖服务器响应头，npx serve / vite preview 都能直接跑。
        // 上线要压体积时，把这里改成 Brotli 并打开 Fallback，同时配好 nginx。
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
        PlayerSettings.WebGL.decompressionFallback = true;

        // 生产环境建议开，但开发期开着会让 .js 体积翻倍，先在压缩开关那边统一处理。
        PlayerSettings.WebGL.nameFilesAsHashes = false;

        PlayerSettings.runInBackground = true;

        // 场景列表必须单独处理：它不是 PlayerSettings，漏掉这一项就会出现
        // 「检查一直报『没有勾选任何场景』、点自动修复也修不掉」的死循环。
        FixBuildScenes();

        AssetDatabase.SaveAssets();
        Debug.Log("[WebGLBuildTool] 已应用推荐配置。");
    }

    /// <summary>
    /// 保证 Build Settings 里至少有一个勾选的场景。返回是否成功。
    /// </summary>
    private static bool FixBuildScenes()
    {
        EditorBuildSettingsScene[] current = EditorBuildSettings.scenes;

        // 1. 已经有勾选的，不动。
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] != null && current[i].enabled && !string.IsNullOrEmpty(current[i].path))
            {
                return true;
            }
        }

        // 2. 列表里有条目但一个都没勾：勾上第一个，保留原有顺序，不重建列表。
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == null || string.IsNullOrEmpty(current[i].path))
            {
                continue;
            }

            current[i].enabled = true;
            EditorBuildSettings.scenes = current;
            Debug.Log("[WebGLBuildTool] 已勾选场景：" + current[i].path);
            return true;
        }

        // 3. 列表是空的：从项目里挑一个最像主场景的。
        string picked = FindPreferredScene();
        if (string.IsNullOrEmpty(picked))
        {
            return false;
        }

        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(picked, true) };
        Debug.Log("[WebGLBuildTool] 已写入构建场景：" + picked);
        return true;
    }

    private static string FindPreferredScene()
    {
        string[] guids = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" });
        List<string> paths = new List<string>();

        for (int i = 0; i < guids.Length; i++)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[i]);
            if (!string.IsNullOrEmpty(path) &&
                path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(path);
            }
        }

        if (paths.Count == 0)
        {
            return null;
        }

        // 先按名字优先级挑，避免把 SampleScene 之类的空场景塞进构建。
        for (int i = 0; i < SceneNamePriority.Length; i++)
        {
            string keyword = SceneNamePriority[i];
            for (int j = 0; j < paths.Count; j++)
            {
                if (paths[j].IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return paths[j];
                }
            }
        }

        // 都匹配不上时，用当前正打开的那个场景。
        UnityEngine.SceneManagement.Scene active =
            UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (!string.IsNullOrEmpty(active.path) && paths.Contains(active.path))
        {
            return active.path;
        }

        return paths[0];
    }

    private static bool TrySwitchToWebGL()
    {
        if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL)
        {
            return true;
        }

        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
        {
            EditorUtility.DisplayDialog(
                "缺少 WebGL 支持",
                "当前 Unity 版本没有安装 WebGL Build Support。\n\n" +
                "打开 Unity Hub → 安装 → 对应版本右侧齿轮 → Add Modules → 勾选 WebGL Build Support。",
                "好");
            return false;
        }

        bool switched = EditorUtility.DisplayDialog(
            "切换构建平台",
            "当前平台不是 WebGL，切换需要重新导入资源，可能要几分钟。要继续吗？",
            "切换",
            "取消");

        if (!switched)
        {
            return false;
        }

        return EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WebGL, BuildTarget.WebGL);
    }

    private static string[] GetBuildScenes()
    {
        return EditorBuildSettings.scenes
            .Where(scene => scene.enabled && !string.IsNullOrEmpty(scene.path))
            .Select(scene => scene.path)
            .ToArray();
    }

    private static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }

        return Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length);
    }

    /// <summary>
    /// 描述正式目录里现有的产物，让用户清楚「再构建一次会覆盖掉什么」。
    /// </summary>
    private static string DescribeExistingBuild()
    {
        string indexPath = Path.Combine(OutputDirectory, "index.html");
        if (!File.Exists(indexPath))
        {
            return "当前正式目录为空（还没有可用的构建产物）。";
        }

        return "当前正式目录已有产物：" +
               FormatSize(GetDirectorySize(OutputDirectory)) +
               "，构建于 " + File.GetLastWriteTime(indexPath).ToString("yyyy/MM/dd HH:mm") +
               "。\n重新构建会替换它（旧版本先备份，构建失败自动还原）。";
    }

    /// <summary>
    /// 删除目录。浏览器或编辑器预览可能占着文件（Windows 会抛 IOException），
    /// 这种情况重试几次；实在删不掉也不让整个构建流程中断。
    /// </summary>
    private static bool TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return true;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(path, true);
                return true;
            }
            catch (Exception e)
            {
                if (attempt == 2)
                {
                    Debug.LogWarning("[WebGLBuildTool] 删除目录失败：" + path + "\n" + e.Message);
                    return false;
                }

                System.Threading.Thread.Sleep(300);
            }
        }

        return false;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes + " B";
        }

        if (bytes < 1024 * 1024)
        {
            return (bytes / 1024.0).ToString("F1") + " KB";
        }

        return (bytes / (1024.0 * 1024.0)).ToString("F1") + " MB";
    }
}
#endif
