using System;
using System.Collections.Generic;
using System.Globalization;

namespace NinePointRotationCalibration.Station.Models
{
    /// <summary>
    /// 论文仿真联调专用 TCP 通讯协议扩展消息类型（仅用于论文仓库分支，不计入生产主仓）。
    /// 在保留原有 v1.1 全量标准报文的基础上，新增全链路模拟程序触发与模拟图像调度指令。
    /// </summary>
    public static class SimProtocolMessageTypes
    {
        /// <summary>配置仿真资源包根目录、远端切换视觉工作站模块开关/相机在线状态或标定步距。</summary>
        public const string SimConfig = "sim.config";

        /// <summary>使用 ResourcePack 参考图通过真实 HALCON 引擎一键建模（左/右标定模板 + PCB 定位模板 + 检测参数），或重置标定/示教/模板状态。</summary>
        public const string SimBootstrap = "sim.bootstrap";

        /// <summary>向虚拟模拟相机推送指定模拟图像并在视觉工作站主视口即时刷新预览。</summary>
        public const string SimCameraFrame = "sim.camera.frame";

        /// <summary>由模拟程序主动发起视觉工作站的 14 点标定会话（触发视觉下发标准 calibration.started）。</summary>
        public const string SimCalibrationStart = "sim.calibration.start";

        /// <summary>由模拟程序主动触发单个标定点：视觉调用指定模拟图 -> 真实 HALCON 定位 -> 回传 calibration.point.result。</summary>
        public const string SimCalibrationTriggerPoint = "sim.calibration.trigger.point";

        /// <summary>由模拟程序主动触发视觉执行 9+5 标定求解并落盘 -> 回传 calibration.completed。</summary>
        public const string SimCalibrationSolve = "sim.calibration.solve";

        /// <summary>由模拟程序通知视觉工作站发起「记录轴坐标」实时查轴请求（触发视觉下发标准 teaching.pose.request）。</summary>
        public const string SimTeachingPoseQuery = "sim.teaching.pose.query";

        /// <summary>由模拟程序触发示教步骤 2「模板匹配定位」：视觉调用指定模拟图 -> 真实 HALCON 多板定位合并保存 -> 回传 teaching.result。</summary>
        public const string SimTeachingLocate = "sim.teaching.locate";

        /// <summary>由模拟程序清除指定侧或双侧示教数据，便于测试重新示教与未示教边界。</summary>
        public const string SimTeachingClear = "sim.teaching.clear";

        /// <summary>视觉工作站对 sim.* 控制指令的统一确认应答（携带完整状态与当前模拟图回显）。</summary>
        public const string SimAck = "sim.ack";
    }

    /// <summary>
    /// 随 TCP 协议报文携带的模拟图像调度指令。
    /// 模拟程序在每次触发（标定 / 示教 / 检测 / 相机切图）时可附带此字段，视觉工作站据此精确调用对应模拟图并交由真实 HALCON 解析。
    /// </summary>
    public sealed class SimulationImageDirective
    {
        public string ImageKey { get; set; }
        public string RelativePath { get; set; }
        public string FullPath { get; set; }
        public string Label { get; set; }
        /// <summary>可选故障注入类型：BLANK_IMAGE / CAMERA_CAPTURE_FAILED / CAMERA_TIMEOUT。</summary>
        public string InjectFault { get; set; }

        public bool HasAnyDirective
        {
            get
            {
                return !string.IsNullOrWhiteSpace(ImageKey) ||
                       !string.IsNullOrWhiteSpace(RelativePath) ||
                       !string.IsNullOrWhiteSpace(FullPath) ||
                       !string.IsNullOrWhiteSpace(InjectFault);
            }
        }

        public static SimulationImageDirective FromProtocolData(IDictionary<string, object> data)
        {
            if (data == null) return null;

            string key = ProtocolValue.String(data, "simImageKey", string.Empty).Trim();
            string rel = ProtocolValue.String(data, "simImagePath", string.Empty).Trim();
            string full = ProtocolValue.String(data, "simImageFullPath", string.Empty).Trim();
            string label = ProtocolValue.String(data, "simImageLabel", string.Empty).Trim();
            string fault = ProtocolValue.String(data, "simInjectFault", string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(key) &&
                string.IsNullOrWhiteSpace(rel) &&
                string.IsNullOrWhiteSpace(full) &&
                string.IsNullOrWhiteSpace(fault))
            {
                return null;
            }

            return new SimulationImageDirective
            {
                ImageKey = key,
                RelativePath = rel,
                FullPath = full,
                Label = label,
                InjectFault = fault
            };
        }

        public static SimulationImageDirective ForKey(string key, string label = null)
        {
            return new SimulationImageDirective
            {
                ImageKey = key ?? string.Empty,
                Label = label ?? string.Empty
            };
        }

        public override string ToString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "key='{0}', path='{1}', full='{2}', fault='{3}'",
                ImageKey ?? string.Empty,
                RelativePath ?? string.Empty,
                FullPath ?? string.Empty,
                InjectFault ?? string.Empty);
        }
    }

    /// <summary>模拟相机最近一次实际采图调用的追踪元信息（用于回显到协议响应中验证调用链路）。</summary>
    public sealed class SimulatedCameraFrameMeta
    {
        public string ImageKey { get; set; }
        public string RelativePath { get; set; }
        public string FullPath { get; set; }
        public string Label { get; set; }
        public string SourceContext { get; set; }
        public long Sequence { get; set; }
        public DateTime CapturedAtUtc { get; set; }

        public string DisplayPath
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(RelativePath)) return RelativePath;
                if (!string.IsNullOrWhiteSpace(FullPath)) return FullPath;
                return ImageKey ?? string.Empty;
            }
        }
    }
}
