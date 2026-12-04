using System;
using System.IO;
using System.Windows.Forms;
using Zm910aHostSimulator.Forms;
using Zm910aHostSimulator.Simulation;

namespace Zm910aHostSimulator
{
    /// <summary>
    /// ZM910A 上位机全链路模拟器入口。
    /// 支持正常启动 WinForms 交互界面，也支持命令行参数 "--generate-pack [outputDir]" 静默生成图像资源包。
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0 &&
                string.Equals(args[0], "--generate-pack", StringComparison.OrdinalIgnoreCase))
            {
                string outputDir = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
                    ? args[1]
                    : VirtualCameraFeedBridge.ResolveDefaultResourcePackDirectory();
                SimulationScenarioConfig config = SimulationScenarioConfig.CreateDefault();
                ResourcePackSummary summary = ResourcePackGenerator.GenerateAll(outputDir, config);
                Console.WriteLine("Resource pack generated at: " + Path.GetFullPath(outputDir));
                Console.WriteLine("Total images: " + summary.TotalImageCount);
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
