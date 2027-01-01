using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace EasyCdMp3.Core
{
    public enum JsonValueType
    {
        Null = 0,
        Boolean = 1,
        Number = 2,
        String = 3,
        Array = 4,
        Object = 5
    }

    public sealed class JsonValue
    {
        public JsonValue(JsonValueType type)
        {
            Type = type;
        }

        public JsonValueType Type { get; set; }
        public bool BoolValue { get; set; }
        public double NumberValue { get; set; }
        public string StringValue { get; set; }
        public List<JsonValue> ArrayValue { get; set; }
        public Dictionary<string, JsonValue> ObjectValue { get; set; }

        public static JsonValue Null()
        {
            return new JsonValue(JsonValueType.Null);
        }

        public static JsonValue FromBool(bool value)
        {
            JsonValue v = new JsonValue(JsonValueType.Boolean);
            v.BoolValue = value;
            return v;
        }

        public static JsonValue FromNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new AppException(AppErrorCode.InvalidJson, "Non-finite number is not valid JSON.");
            }
            JsonValue v = new JsonValue(JsonValueType.Number);
            v.NumberValue = value;
            return v;
        }

        public static JsonValue FromString(string value)
        {
            if (value == null)
            {
                return Null();
            }
            JsonValue v = new JsonValue(JsonValueType.String);
            v.StringValue = value;
            return v;
        }

        public static JsonValue FromArray(List<JsonValue> items)
        {
            JsonValue v = new JsonValue(JsonValueType.Array);
            v.ArrayValue = items ?? new List<JsonValue>();
            return v;
        }

        public static JsonValue FromObject(Dictionary<string, JsonValue> properties)
        {
            JsonValue v = new JsonValue(JsonValueType.Object);
            v.ObjectValue = properties ?? new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            return v;
        }

        public JsonValue GetProperty(string key)
        {
            if (Type != JsonValueType.Object || ObjectValue == null || key == null)
            {
                return null;
            }
            JsonValue val;
            if (ObjectValue.TryGetValue(key, out val))
            {
                return val;
            }
            return null;
        }

        public string GetString(string key)
        {
            JsonValue val = GetProperty(key);
            if (val != null && val.Type == JsonValueType.String)
            {
                return val.StringValue;
            }
            return null;
        }

        public int? GetInt32(string key)
        {
            JsonValue val = GetProperty(key);
            if (val != null && val.Type == JsonValueType.Number)
            {
                double n = val.NumberValue;
                if (!double.IsNaN(n) && !double.IsInfinity(n) && Math.Floor(n) == n && n >= int.MinValue && n <= int.MaxValue)
                {
                    return (int)n;
                }
            }
            return null;
        }

        public List<JsonValue> GetArray(string key)
        {
            JsonValue val = GetProperty(key);
            if (val != null && val.Type == JsonValueType.Array)
            {
                return val.ArrayValue;
            }
            return null;
        }

        public JsonValue GetObject(string key)
        {
            JsonValue val = GetProperty(key);
            if (val != null && val.Type == JsonValueType.Object)
            {
                return val;
            }
            return null;
        }
    }

    public static class MiniJsonParser
    {
        public const int MaxInputBytes = 2 * 1024 * 1024;
        public const int MaxNestingDepth = 32;
        public const int MaxElementCount = 10000;

        public static JsonValue Parse(byte[] utf8Bytes)
        {
            if (utf8Bytes == null)
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON input bytes are null.");
            }
            if (utf8Bytes.Length > MaxInputBytes)
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON input exceeds 2 MB limit.");
            }

            string text = Encoding.UTF8.GetString(utf8Bytes);
            // 先頭 UTF-8 BOM が含まれていた場合は除去
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1);
            }
            return ParseCore(text);
        }

        public static JsonValue Parse(string jsonText)
        {
            if (jsonText == null)
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON input text is null.");
            }

            int byteCount = Encoding.UTF8.GetByteCount(jsonText);
            if (byteCount > MaxInputBytes)
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON input exceeds 2 MB limit.");
            }

            if (jsonText.Length > 0 && jsonText[0] == '\uFEFF')
            {
                jsonText = jsonText.Substring(1);
            }
            return ParseCore(jsonText);
        }

        private static JsonValue ParseCore(string jsonText)
        {
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON input is empty.");
            }

            ParserState state = new ParserState(jsonText);
            JsonValue root = state.ParseValue(0);
            state.SkipWhitespace();
            if (!state.IsEnd)
            {
                throw new AppException(AppErrorCode.InvalidJson, "Unexpected trailing characters in JSON.");
            }
            return root;
        }

        public static string Serialize(JsonValue value)
        {
            if (value == null)
            {
                return "null";
            }

            StringBuilder sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, JsonValue value, int depth)
        {
            if (depth > MaxNestingDepth)
            {
                throw new AppException(AppErrorCode.InvalidJson, "JSON nesting depth exceeded during serialization.");
            }

            if (value == null || value.Type == JsonValueType.Null)
            {
                sb.Append("null");
                return;
            }

            switch (value.Type)
            {
                case JsonValueType.Boolean:
                    sb.Append(value.BoolValue ? "true" : "false");
                    break;
                case JsonValueType.Number:
                    if (double.IsNaN(value.NumberValue) || double.IsInfinity(value.NumberValue))
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Non-finite number cannot be serialized.");
                    }
                    sb.Append(value.NumberValue.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case JsonValueType.String:
                    WriteEscapedString(sb, value.StringValue ?? string.Empty);
                    break;
                case JsonValueType.Array:
                    sb.Append('[');
                    if (value.ArrayValue != null)
                    {
                        for (int i = 0; i < value.ArrayValue.Count; i++)
                        {
                            if (i > 0)
                            {
                                sb.Append(',');
                            }
                            WriteValue(sb, value.ArrayValue[i], depth + 1);
                        }
                    }
                    sb.Append(']');
                    break;
                case JsonValueType.Object:
                    sb.Append('{');
                    if (value.ObjectValue != null)
                    {
                        bool first = true;
                        foreach (KeyValuePair<string, JsonValue> pair in value.ObjectValue)
                        {
                            if (!first)
                            {
                                sb.Append(',');
                            }
                            first = false;
                            WriteEscapedString(sb, pair.Key);
                            sb.Append(':');
                            WriteValue(sb, pair.Value, depth + 1);
                        }
                    }
                    sb.Append('}');
                    break;
                default:
                    throw new AppException(AppErrorCode.InvalidJson, "Unknown JSON value type.");
            }
        }

        private static void WriteEscapedString(StringBuilder sb, string text)
        {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch <= 0x1F)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class ParserState
        {
            private readonly string _text;
            private int _pos;
            private int _elementCount;

            public ParserState(string text)
            {
                _text = text;
                _pos = 0;
                _elementCount = 0;
            }

            public bool IsEnd
            {
                get { return _pos >= _text.Length; }
            }

            public void SkipWhitespace()
            {
                while (_pos < _text.Length)
                {
                    char ch = _text[_pos];
                    if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n')
                    {
                        _pos++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            private void IncrementElementCount()
            {
                _elementCount++;
                if (_elementCount > MaxElementCount)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "JSON element count exceeds limit.");
                }
            }

            public JsonValue ParseValue(int depth)
            {
                SkipWhitespace();
                if (IsEnd)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Unexpected end of JSON input.");
                }

                char ch = _text[_pos];
                if (ch == '{')
                {
                    return ParseObject(depth + 1);
                }
                if (ch == '[')
                {
                    return ParseArray(depth + 1);
                }
                if (ch == '"')
                {
                    return JsonValue.FromString(ParseString());
                }
                if (ch == 't')
                {
                    ExpectLiteral("true");
                    return JsonValue.FromBool(true);
                }
                if (ch == 'f')
                {
                    ExpectLiteral("false");
                    return JsonValue.FromBool(false);
                }
                if (ch == 'n')
                {
                    ExpectLiteral("null");
                    return JsonValue.Null();
                }
                if (ch == '-' || (ch >= '0' && ch <= '9'))
                {
                    return JsonValue.FromNumber(ParseNumber());
                }

                throw new AppException(AppErrorCode.InvalidJson, "Unexpected token in JSON.");
            }

            private JsonValue ParseObject(int depth)
            {
                if (depth > MaxNestingDepth)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "JSON nesting depth exceeds limit.");
                }

                _pos++; // '{'
                Dictionary<string, JsonValue> obj = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!IsEnd && _text[_pos] == '}')
                {
                    _pos++;
                    return JsonValue.FromObject(obj);
                }

                while (true)
                {
                    SkipWhitespace();
                    if (IsEnd || _text[_pos] != '"')
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Expected object property key string.");
                    }

                    string key = ParseString();
                    SkipWhitespace();
                    if (IsEnd || _text[_pos] != ':')
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Expected ':' after object key.");
                    }
                    _pos++;

                    IncrementElementCount();
                    JsonValue val = ParseValue(depth);
                    obj[key] = val;

                    SkipWhitespace();
                    if (IsEnd)
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Unterminated JSON object.");
                    }

                    char sep = _text[_pos];
                    if (sep == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (sep == '}')
                    {
                        _pos++;
                        return JsonValue.FromObject(obj);
                    }
                    throw new AppException(AppErrorCode.InvalidJson, "Expected ',' or '}' in JSON object.");
                }
            }

            private JsonValue ParseArray(int depth)
            {
                if (depth > MaxNestingDepth)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "JSON nesting depth exceeds limit.");
                }

                _pos++; // '['
                List<JsonValue> list = new List<JsonValue>();
                SkipWhitespace();
                if (!IsEnd && _text[_pos] == ']')
                {
                    _pos++;
                    return JsonValue.FromArray(list);
                }

                while (true)
                {
                    IncrementElementCount();
                    JsonValue val = ParseValue(depth);
                    list.Add(val);

                    SkipWhitespace();
                    if (IsEnd)
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Unterminated JSON array.");
                    }

                    char sep = _text[_pos];
                    if (sep == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (sep == ']')
                    {
                        _pos++;
                        return JsonValue.FromArray(list);
                    }
                    throw new AppException(AppErrorCode.InvalidJson, "Expected ',' or ']' in JSON array.");
                }
            }

            private string ParseString()
            {
                if (IsEnd || _text[_pos] != '"')
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Expected '\"'.");
                }
                _pos++;

                StringBuilder sb = new StringBuilder();
                while (!IsEnd)
                {
                    char ch = _text[_pos++];
                    if (ch == '"')
                    {
                        return sb.ToString();
                    }
                    if (ch <= 0x1F)
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Unescaped control character in JSON string.");
                    }
                    if (ch == '\\')
                    {
                        if (IsEnd)
                        {
                            throw new AppException(AppErrorCode.InvalidJson, "Unterminated escape sequence.");
                        }
                        char esc = _text[_pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                char codeUnit = ParseHex4();
                                if (char.IsHighSurrogate(codeUnit))
                                {
                                    if (_pos + 2 > _text.Length || _text[_pos] != '\\' || _text[_pos + 1] != 'u')
                                    {
                                        throw new AppException(AppErrorCode.InvalidJson, "Unpaired high surrogate in JSON string.");
                                    }
                                    _pos += 2;
                                    char low = ParseHex4();
                                    if (!char.IsLowSurrogate(low))
                                    {
                                        throw new AppException(AppErrorCode.InvalidJson, "Invalid low surrogate in JSON string.");
                                    }
                                    sb.Append(codeUnit);
                                    sb.Append(low);
                                }
                                else if (char.IsLowSurrogate(codeUnit))
                                {
                                    throw new AppException(AppErrorCode.InvalidJson, "Unpaired low surrogate in JSON string.");
                                }
                                else
                                {
                                    sb.Append(codeUnit);
                                }
                                break;
                            default:
                                throw new AppException(AppErrorCode.InvalidJson, "Invalid JSON escape sequence.");
                        }
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }

                throw new AppException(AppErrorCode.InvalidJson, "Unterminated JSON string.");
            }

            private char ParseHex4()
            {
                if (_pos + 4 > _text.Length)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Incomplete \\u escape sequence.");
                }

                int value = 0;
                for (int i = 0; i < 4; i++)
                {
                    char h = _text[_pos++];
                    value <<= 4;
                    if (h >= '0' && h <= '9')
                    {
                        value |= (h - '0');
                    }
                    else if (h >= 'a' && h <= 'f')
                    {
                        value |= (h - 'a' + 10);
                    }
                    else if (h >= 'A' && h <= 'F')
                    {
                        value |= (h - 'A' + 10);
                    }
                    else
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Invalid hex digit in \\u escape.");
                    }
                }
                return (char)value;
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (!IsEnd && _text[_pos] == '-')
                {
                    _pos++;
                }

                if (IsEnd)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Invalid JSON number.");
                }

                if (_text[_pos] == '0')
                {
                    _pos++;
                }
                else if (_text[_pos] >= '1' && _text[_pos] <= '9')
                {
                    while (!IsEnd && _text[_pos] >= '0' && _text[_pos] <= '9')
                    {
                        _pos++;
                    }
                }
                else
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Invalid JSON number format.");
                }

                if (!IsEnd && _text[_pos] == '.')
                {
                    _pos++;
                    if (IsEnd || _text[_pos] < '0' || _text[_pos] > '9')
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Invalid fraction in JSON number.");
                    }
                    while (!IsEnd && _text[_pos] >= '0' && _text[_pos] <= '9')
                    {
                        _pos++;
                    }
                }

                if (!IsEnd && (_text[_pos] == 'e' || _text[_pos] == 'E'))
                {
                    _pos++;
                    if (!IsEnd && (_text[_pos] == '+' || _text[_pos] == '-'))
                    {
                        _pos++;
                    }
                    if (IsEnd || _text[_pos] < '0' || _text[_pos] > '9')
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Invalid exponent in JSON number.");
                    }
                    while (!IsEnd && _text[_pos] >= '0' && _text[_pos] <= '9')
                    {
                        _pos++;
                    }
                }

                string token = _text.Substring(start, _pos - start);
                double parsed;
                if (!double.TryParse(
                    token,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                    CultureInfo.InvariantCulture,
                    out parsed)
                    || double.IsNaN(parsed)
                    || double.IsInfinity(parsed))
                {
                    throw new AppException(AppErrorCode.InvalidJson, "JSON number out of range.");
                }

                return parsed;
            }

            private void ExpectLiteral(string literal)
            {
                if (_pos + literal.Length > _text.Length)
                {
                    throw new AppException(AppErrorCode.InvalidJson, "Unexpected end of JSON literal.");
                }
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_text[_pos + i] != literal[i])
                    {
                        throw new AppException(AppErrorCode.InvalidJson, "Invalid JSON literal.");
                    }
                }
                _pos += literal.Length;
            }
        }
    }
}
