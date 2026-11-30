using System.Globalization;
using System.Text;

/// <summary>
/// 嵌入式命令参数解析工具。
///
/// 为什么不用 JsonUtility：Unity 的 JsonUtility 只支持「字段类型完全匹配」的 DTO，
/// 而宿主页面发来的命令是扁平的、字段随 action 变化的（move 带 direction，
/// switchCamera 带 index）。每个 action 都写一个 DTO 类会让扩展变得很重。
///
/// 这里实现一个只读的按 key 取值解析器：扫描 JSON 文本，定位顶层 key 对应的值切片，
/// 再按需转换。不做完整 DOM 构建，所以没有额外分配，也不依赖反射。
/// </summary>
public static class WebBridgeJson
{
    /// <summary>取字符串值，支持转义。取不到返回 defaultValue。</summary>
    public static string GetString(string json, string key, string defaultValue = "")
    {
        string raw = GetRaw(json, key);
        if (raw == null)
        {
            return defaultValue;
        }

        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[raw.Length - 1] == '"')
        {
            return Unescape(raw.Substring(1, raw.Length - 2));
        }

        return raw;
    }

    /// <summary>取数值。字符串形式的数字（"12.5"）也能转。</summary>
    public static float GetFloat(string json, string key, float defaultValue = 0f)
    {
        string raw = GetRaw(json, key);
        if (raw == null)
        {
            return defaultValue;
        }

        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"')
        {
            raw = raw.Trim('"');
        }

        float value;
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return value;
        }

        return defaultValue;
    }

    /// <summary>取整数。true/false 也会转成 1/0，方便前端偷懒。</summary>
    public static int GetInt(string json, string key, int defaultValue = 0)
    {
        string raw = GetRaw(json, key);
        if (raw == null)
        {
            return defaultValue;
        }

        raw = raw.Trim();

        // 前端从 input 取值或做了 JSON.stringify 时经常传成 "2" 这种字符串数字，
        // 这里统一脱掉引号，避免静默变成默认值。
        if (raw.Length >= 2 && raw[0] == '"' && raw[raw.Length - 1] == '"')
        {
            raw = raw.Substring(1, raw.Length - 2).Trim();
        }

        raw = raw.ToLowerInvariant();
        if (raw == "true") return 1;
        if (raw == "false") return 0;

        int intValue;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out intValue))
        {
            return intValue;
        }

        float floatValue;
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out floatValue))
        {
            return (int)floatValue;
        }

        return defaultValue;
    }

    /// <summary>取布尔。字符串 "true"/"1"/"on" 都算真，字符串 "false" 算假。</summary>
    public static bool GetBool(string json, string key, bool defaultValue = false)
    {
        string raw = GetRaw(json, key);
        if (raw == null)
        {
            return defaultValue;
        }

        raw = raw.Trim().Trim('"').ToLowerInvariant();
        if (raw == "true" || raw == "1" || raw == "yes" || raw == "on") return true;
        if (raw == "false" || raw == "0" || raw == "no" || raw == "off") return false;
        return defaultValue;
    }

    public static bool HasKey(string json, string key)
    {
        return GetRaw(json, key) != null;
    }

    /// <summary>
    /// 取顶层 key 对应的原始 JSON 切片（对象/数组/字符串/数字原样返回）。
    /// 前端可以发 "payload": {"temperature": 24.3, ...}，这里拿到完整对象文本。
    /// </summary>
    public static string GetRaw(string json, string key)
    {
        if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
        {
            return null;
        }

        int index = 0;
        int length = json.Length;

        SkipWhitespace(json, ref index);
        if (index >= length || json[index] != '{')
        {
            return null;
        }

        index++;

        while (index < length)
        {
            SkipWhitespace(json, ref index);
            if (index >= length) break;

            if (json[index] == '}')
            {
                break;
            }

            if (json[index] == ',')
            {
                index++;
                continue;
            }

            if (json[index] != '"')
            {
                // 结构不合法，放弃解析。
                return null;
            }

            int keyStart = index + 1;
            index++;
            while (index < length)
            {
                if (json[index] == '\\') { index += 2; continue; }
                if (json[index] == '"') break;
                index++;
            }

            if (index >= length) return null;

            string currentKey = Unescape(json.Substring(keyStart, index - keyStart));
            index++;

            SkipWhitespace(json, ref index);
            if (index >= length || json[index] != ':')
            {
                return null;
            }

            index++;
            SkipWhitespace(json, ref index);

            int valueStart = index;
            SkipValue(json, ref index);
            if (index <= valueStart)
            {
                return null;
            }

            if (string.Equals(currentKey, key, System.StringComparison.OrdinalIgnoreCase))
            {
                return json.Substring(valueStart, index - valueStart);
            }
        }

        return null;
    }

    /// <summary>
    /// 把 "payload": [{...},{...}] 这类数组拆成单个对象字符串列表。
    /// 用于一次推送多个监测点。
    /// </summary>
    public static System.Collections.Generic.List<string> GetObjectArray(string json, string key)
    {
        System.Collections.Generic.List<string> result =
            new System.Collections.Generic.List<string>();

        string raw = GetRaw(json, key);
        if (string.IsNullOrEmpty(raw))
        {
            return result;
        }

        raw = raw.Trim();
        if (raw.Length < 2 || raw[0] != '[')
        {
            // 传的是单个对象，也一并兼容。
            if (raw.Length >= 2 && raw[0] == '{')
            {
                result.Add(raw);
            }

            return result;
        }

        int index = 1;
        int length = raw.Length;

        while (index < length)
        {
            SkipWhitespace(raw, ref index);
            if (index >= length || raw[index] == ']')
            {
                break;
            }

            if (raw[index] == ',')
            {
                index++;
                continue;
            }

            int start = index;
            SkipValue(raw, ref index);
            if (index > start)
            {
                result.Add(raw.Substring(start, index - start));
            }
        }

        return result;
    }

    private static void SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length)
        {
            char c = text[index];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
            {
                index++;
                continue;
            }

            break;
        }
    }

    /// <summary>跳过一整个 JSON 值，index 停在值的后一个字符。</summary>
    private static void SkipValue(string text, ref int index)
    {
        int length = text.Length;
        if (index >= length)
        {
            return;
        }

        char c = text[index];

        if (c == '"')
        {
            index++;
            while (index < length)
            {
                if (text[index] == '\\') { index += 2; continue; }
                if (text[index] == '"') { index++; return; }
                index++;
            }

            return;
        }

        if (c == '{' || c == '[')
        {
            int depth = 0;
            while (index < length)
            {
                char current = text[index];

                if (current == '"')
                {
                    index++;
                    while (index < length)
                    {
                        if (text[index] == '\\') { index += 2; continue; }
                        if (text[index] == '"') { index++; break; }
                        index++;
                    }

                    continue;
                }

                if (current == '{' || current == '[')
                {
                    depth++;
                    index++;
                    continue;
                }

                if (current == '}' || current == ']')
                {
                    depth--;
                    index++;
                    if (depth <= 0)
                    {
                        return;
                    }

                    continue;
                }

                index++;
            }

            return;
        }

        // 数字、true、false、null：读到分隔符为止。
        while (index < length)
        {
            char current = text[index];
            if (current == ',' || current == '}' || current == ']' ||
                current == ' ' || current == '\t' || current == '\n' || current == '\r')
            {
                return;
            }

            index++;
        }
    }

    /// <summary>处理 JSON 字符串转义，包含 \uXXXX。</summary>
    private static string Unescape(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('\\') < 0)
        {
            return text;
        }

        StringBuilder builder = new StringBuilder(text.Length);
        int index = 0;

        while (index < text.Length)
        {
            char c = text[index];

            if (c != '\\' || index + 1 >= text.Length)
            {
                builder.Append(c);
                index++;
                continue;
            }

            char next = text[index + 1];
            index += 2;

            switch (next)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    if (index + 4 <= text.Length)
                    {
                        int code;
                        if (int.TryParse(
                                text.Substring(index, 4),
                                NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture,
                                out code))
                        {
                            builder.Append((char)code);
                            index += 4;
                        }
                        else
                        {
                            builder.Append('u');
                        }
                    }
                    else
                    {
                        builder.Append('u');
                    }

                    break;

                default:
                    // 未知转义：原样保留，避免吞字符。
                    builder.Append('\\');
                    builder.Append(next);
                    break;
            }
        }

        return builder.ToString();
    }
}
