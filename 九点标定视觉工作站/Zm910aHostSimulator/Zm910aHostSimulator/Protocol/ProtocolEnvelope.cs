using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace Zm910aHostSimulator.Protocol
{
    /// <summary>
    /// 协议 v1.1 统一消息包络（version / messageId / correlationId / type / timestampUtc / data）。
    /// </summary>
    public sealed class ProtocolEnvelope
    {
        public ProtocolEnvelope()
        {
            Version = "1.1";
            Data = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public string Version { get; set; }
        public string MessageId { get; set; }
        public string CorrelationId { get; set; }
        public string Type { get; set; }
        public string TimestampUtc { get; set; }
        public Dictionary<string, object> Data { get; set; }

        public static ProtocolEnvelope Create(string type, string correlationId = null, string customMessageId = null)
        {
            return new ProtocolEnvelope
            {
                Version = "1.1",
                MessageId = string.IsNullOrWhiteSpace(customMessageId)
                    ? Guid.NewGuid().ToString("N")
                    : customMessageId,
                CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId,
                Type = type,
                TimestampUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
                Data = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            };
        }
    }

    /// <summary>
    /// 数值规范化与字典字段安全读取辅助类。
    /// 遵循协议 v1.1 §2.4 数值精度与 -0.0 归零规则。
    /// </summary>
    public static class ProtocolDataHelper
    {
        public static double Round1(double value)
        {
            double rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
            return rounded == 0.0 ? 0.0 : rounded;
        }

        public static double Round2(double value)
        {
            double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
            return rounded == 0.0 ? 0.0 : rounded;
        }

        public static double Round3(double value)
        {
            double rounded = Math.Round(value, 3, MidpointRounding.AwayFromZero);
            return rounded == 0.0 ? 0.0 : rounded;
        }

        public static double Round6(double value)
        {
            double rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);
            return rounded == 0.0 ? 0.0 : rounded;
        }

        public static string GetString(IDictionary<string, object> data, string key, string fallback = "")
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null) return fallback;
            return Convert.ToString(data[key], CultureInfo.InvariantCulture) ?? fallback;
        }

        public static bool GetBool(IDictionary<string, object> data, string key, bool fallback = false)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null) return fallback;
            object raw = data[key];
            if (raw is bool) return (bool)raw;
            bool parsed;
            return bool.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }

        public static int GetInt(IDictionary<string, object> data, string key, int fallback = 0)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null) return fallback;
            object raw = data[key];
            try
            {
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        public static double GetDouble(IDictionary<string, object> data, string key, double fallback = 0.0)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null) return fallback;
            object raw = data[key];
            try
            {
                return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        public static bool TryDouble(IDictionary<string, object> data, string key, out double value)
        {
            value = 0.0;
            if (data == null || !data.ContainsKey(key) || data[key] == null) return false;
            try
            {
                value = Convert.ToDouble(data[key], CultureInfo.InvariantCulture);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        public static List<Dictionary<string, object>> GetObjectList(IDictionary<string, object> data, string key)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            if (data == null || !data.ContainsKey(key) || data[key] == null) return result;
            IEnumerable sequence = data[key] as IEnumerable;
            if (sequence == null || data[key] is string) return result;
            foreach (object item in sequence)
            {
                IDictionary<string, object> dict = item as IDictionary<string, object>;
                if (dict != null)
                {
                    result.Add(new Dictionary<string, object>(dict, StringComparer.OrdinalIgnoreCase));
                }
            }
            return result;
        }
    }

    /// <summary>
    /// 严格 UTF-8（无 BOM）JSON 编解码与 Pretty-Print 格式化器。
    /// </summary>
    public static class ProtocolJsonCodec
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 4 * 1024 * 1024,
                RecursionLimit = 128
            };
        }

        public static byte[] Serialize(ProtocolEnvelope envelope)
        {
            return StrictUtf8.GetBytes(SerializeToString(envelope));
        }

        public static string SerializeToString(ProtocolEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            Dictionary<string, object> wire = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", string.IsNullOrWhiteSpace(envelope.Version) ? "1.1" : envelope.Version },
                { "messageId", envelope.MessageId ?? string.Empty },
                { "correlationId", string.IsNullOrWhiteSpace(envelope.CorrelationId) ? null : envelope.CorrelationId },
                { "type", envelope.Type ?? string.Empty },
                { "timestampUtc", envelope.TimestampUtc ?? DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture) },
                { "data", envelope.Data ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) }
            };
            return CreateSerializer().Serialize(wire);
        }

        public static ProtocolEnvelope Deserialize(byte[] payload)
        {
            if (payload == null || payload.Length == 0)
                throw new InvalidOperationException("Empty TCP JSON payload.");
            string json = StrictUtf8.GetString(payload);
            return Deserialize(json);
        }

        public static ProtocolEnvelope Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("Empty JSON text.");
            object parsed = CreateSerializer().DeserializeObject(json);
            IDictionary<string, object> root = parsed as IDictionary<string, object>;
            if (root == null)
                throw new InvalidOperationException("Protocol JSON root must be an object.");

            Dictionary<string, object> caseInsensitiveRoot =
                new Dictionary<string, object>(root, StringComparer.OrdinalIgnoreCase);

            ProtocolEnvelope envelope = new ProtocolEnvelope
            {
                Version = ProtocolDataHelper.GetString(caseInsensitiveRoot, "version", "1.1"),
                MessageId = ProtocolDataHelper.GetString(caseInsensitiveRoot, "messageId", string.Empty),
                CorrelationId = caseInsensitiveRoot.ContainsKey("correlationId") && caseInsensitiveRoot["correlationId"] != null
                    ? Convert.ToString(caseInsensitiveRoot["correlationId"], CultureInfo.InvariantCulture)
                    : null,
                Type = ProtocolDataHelper.GetString(caseInsensitiveRoot, "type", string.Empty),
                TimestampUtc = ProtocolDataHelper.GetString(caseInsensitiveRoot, "timestampUtc", string.Empty),
                Data = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            };

            object rawData;
            if (caseInsensitiveRoot.TryGetValue("data", out rawData) && rawData is IDictionary<string, object>)
            {
                envelope.Data = NormalizeDictionary((IDictionary<string, object>)rawData);
            }

            return envelope;
        }

        private static Dictionary<string, object> NormalizeDictionary(IDictionary<string, object> source)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> pair in source)
            {
                copy[pair.Key] = NormalizeValue(pair.Value);
            }
            return copy;
        }

        private static object NormalizeValue(object value)
        {
            if (value == null) return null;
            IDictionary<string, object> dict = value as IDictionary<string, object>;
            if (dict != null) return NormalizeDictionary(dict);
            object[] array = value as object[];
            if (array != null)
            {
                List<object> list = new List<object>(array.Length);
                foreach (object item in array) list.Add(NormalizeValue(item));
                return list;
            }
            return value;
        }

        /// <summary>将紧凑 JSON 文本美化缩进，便于界面协议检查器阅读。</summary>
        public static string FormatPrettyJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return string.Empty;
            StringBuilder sb = new StringBuilder(json.Length * 2);
            int indent = 0;
            bool inString = false;
            bool escaped = false;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inString = true;
                        sb.Append(ch);
                        break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (i + 1 < json.Length && json[i + 1] != '}' && json[i + 1] != ']')
                        {
                            sb.AppendLine();
                            indent++;
                            sb.Append(' ', indent * 2);
                        }
                        break;
                    case '}':
                    case ']':
                        if (i > 0 && json[i - 1] != '{' && json[i - 1] != '[')
                        {
                            sb.AppendLine();
                            indent = Math.Max(0, indent - 1);
                            sb.Append(' ', indent * 2);
                        }
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    case ' ':
                    case '\r':
                    case '\n':
                    case '\t':
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }

            return sb.ToString();
        }
    }
}
