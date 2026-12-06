using System;

namespace Zm910aHostSimulator.Protocol
{
    /// <summary>
    /// ZM910A 视觉工作站与上位机 TCP 通讯协议 v1.1 全量消息类型常量。
    /// 与 NinePointRotationCalibration.Station 保持 100% 一致。
    /// </summary>
    public static class ProtocolMessageTypes
    {
        public const string Hello = "system.hello";
        public const string Heartbeat = "system.heartbeat";
        public const string Acknowledge = "system.ack";
        public const string SystemStatus = "system.status";
        public const string Error = "system.error";

        public const string CalibrationStarted = "calibration.started";
        public const string CalibrationStartedAck = "calibration.started.ack";
        public const string MoveRequest = "calibration.move.request";
        public const string MotionArrived = "motion.arrived";
        public const string MotionFailed = "motion.failed";
        public const string CalibrationCancel = "calibration.cancel";
        public const string CalibrationPointResult = "calibration.point.result";
        public const string CalibrationCompleted = "calibration.completed";

        public const string InspectionTrigger = "inspection.trigger";
        public const string InspectionResult = "inspection.result";

        public const string TeachingSubmit = "teaching.submit";
        public const string TeachingResult = "teaching.result";
        public const string TeachingPoseRequest = "teaching.pose.request";
        public const string TeachingPoseResponse = "teaching.pose.response";

        // 论文仿真联调专用扩展协议（仅论文分支使用，不计入生产主仓）
        public const string SimConfig = "sim.config";
        public const string SimBootstrap = "sim.bootstrap";
        public const string SimCameraFrame = "sim.camera.frame";
        public const string SimCalibrationStart = "sim.calibration.start";
        public const string SimCalibrationTriggerPoint = "sim.calibration.trigger.point";
        public const string SimCalibrationSolve = "sim.calibration.solve";
        public const string SimTeachingPoseQuery = "sim.teaching.pose.query";
        public const string SimTeachingLocate = "sim.teaching.locate";
        public const string SimTeachingClear = "sim.teaching.clear";
        public const string SimAck = "sim.ack";
    }

    /// <summary>
    /// 协议 v1.1 全量标准错误码常量（全大写下划线格式）。
    /// </summary>
    public static class ProtocolErrorCodes
    {
        public const string None = "NONE";

        // system.error
        public const string ProtocolInvalid = "PROTOCOL_INVALID";
        public const string InspectionDisabled = "INSPECTION_DISABLED";
        public const string CameraDisabled = "CAMERA_DISABLED";
        public const string CameraNotConnected = "CAMERA_NOT_CONNECTED";
        public const string CalibrationDisabled = "CALIBRATION_DISABLED";
        public const string Busy = "BUSY";
        public const string DuplicateMessage = "DUPLICATE_MESSAGE";
        public const string MessageTypeUnsupported = "MESSAGE_TYPE_UNSUPPORTED";
        public const string InternalError = "INTERNAL_ERROR";

        // motion.failed
        public const string SoftLimit = "SOFT_LIMIT";
        public const string EmergencyStop = "EMERGENCY_STOP";
        public const string ServoAlarm = "SERVO_ALARM";
        public const string NotInCalibrationMode = "NOT_IN_CALIBRATION_MODE";
        public const string SessionMismatch = "SESSION_MISMATCH";
        public const string SettleTimeout = "SETTLE_TIMEOUT";

        // calibration.completed
        public const string MotionFailed = "MOTION_FAILED";
        public const string Cancelled = "CANCELLED";
        public const string MotionTimeout = "MOTION_TIMEOUT";
        public const string SessionRejected = "SESSION_REJECTED";
        public const string TemplateMissing = "TEMPLATE_MISSING";
        public const string CameraCaptureFailed = "CAMERA_CAPTURE_FAILED";
        public const string MatchFailed = "MATCH_FAILED";
        public const string CalibrationSolveFailed = "CALIBRATION_SOLVE_FAILED";
        public const string Disconnected = "DISCONNECTED";

        // inspection.result
        public const string NoMaterial = "NO_MATERIAL";
        public const string ManualMarkFound = "MANUAL_MARK_FOUND";
        public const string CoordinateMappingFailed = "COORDINATE_MAPPING_FAILED";
        public const string CoordinateNotMapped = "COORDINATE_NOT_MAPPED";
        public const string BoardCountMismatch = "BOARD_COUNT_MISMATCH";

        // teaching.result
        public const string PositioningTemplateMissing = "POSITIONING_TEMPLATE_MISSING";
        public const string TeachingSaveFailed = "TEACHING_SAVE_FAILED";
    }

    /// <summary>吸嘴侧与驱动 R 轴名称映射辅助类。</summary>
    public static class NozzleAxisHelper
    {
        public static string GetAxisR(string nozzle)
        {
            return string.Equals(nozzle, "Right", StringComparison.OrdinalIgnoreCase) ? "R2" : "R1";
        }

        public static string NormalizeNozzle(string nozzleOrAxis)
        {
            if (string.Equals(nozzleOrAxis, "Right", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(nozzleOrAxis, "R2", StringComparison.OrdinalIgnoreCase))
            {
                return "Right";
            }

            return "Left";
        }

        public static string GetDisplayName(string nozzle)
        {
            return string.Equals(nozzle, "Right", StringComparison.OrdinalIgnoreCase)
                ? "右吸嘴 (Right / R2)"
                : "左吸嘴 (Left / R1)";
        }
    }
}
