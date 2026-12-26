using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TerracottaClient.Core
{
    public enum JsonKind { Null, Bool, Number, String, Array, Object }

    /// <summary>
    /// 极简 JSON 读写实现（避免引入第三方依赖，保证单文件输出）。
    /// </summary>
    public sealed class JsonValue
    {
        public JsonKind Kind = JsonKind.Null;
        public bool BoolValue;
        public double NumberValue;
        public string StringValue;
        public List<JsonValue> Array;
        public Dictionary<string, JsonValue> Object;

        public static readonly JsonValue Null = new JsonValue { Kind = JsonKind.Null };

        public JsonValue this[string key]
        {
            get
            {
                JsonValue v;
                if (Object != null && key != null && Object.TryGetValue(key, out v)) return v;
                return Null;
            }
        }

        public JsonValue this[int index]
        {
            get
            {
                if (Array != null && index >= 0 && index < Array.Count) return Array[index];
                return Null;
            }
        }

        public int Count { get { return Array != null ? Array.Count : (Object != null ? Object.Count : 0); } }

        public string AsString(string fallback = null)
        {
            switch (Kind)
            {
                case JsonKind.String: return StringValue;
                case JsonKind.Number: return NumberValue.ToString(CultureInfo.InvariantCulture);
                case JsonKind.Bool: return BoolValue ? "true" : "false";
                default: return fallback;
            }
        }

        public int AsInt(int fallback = 0)
        {
            if (Kind == JsonKind.Number) return (int)Math.Round(NumberValue);
            double d;
            if (Kind == JsonKind.String && double.TryParse(StringValue, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
                return (int)Math.Round(d);
            return fallback;
        }

        public double AsDouble(double fallback = 0)
        {
            if (Kind == JsonKind.Number) return NumberValue;
            double d;
            if (Kind == JsonKind.String && double.TryParse(StringValue, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
                return d;
            return fallback;
        }

        public bool AsBool(bool fallback = false)
        {
            if (Kind == JsonKind.Bool) return BoolValue;
            if (Kind == JsonKind.Number) return Math.Abs(NumberValue) > double.Epsilon;
            if (Kind == JsonKind.String)
            {
                if (string.Equals(StringValue, "true", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(StringValue, "false", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return fallback;
        }

        public IEnumerable<JsonValue> Items()
        {
            if (Array == null) yield break;
            foreach (var item in Array) yield return item;
        }

        // ---------------- parser ----------------

        public static JsonValue Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return Null;
            var p = new Parser(text);
            var value = p.ParseValue();
            p.SkipWhitespace();
            return value;
        }

        public static bool TryParse(string text, out JsonValue value)
        {
            try
            {
                value = Parse(text);
                return true;
            }
            catch
            {
                value = Null;
                return false;
            }
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) { _s = s; _i = 0; }

            public void SkipWhitespace()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            private char Peek()
            {
                if (_i >= _s.Length) throw new FormatException("unexpected end of json");
                return _s[_i];
            }

            public JsonValue ParseValue()
            {
                SkipWhitespace();
                char c = Peek();
                switch (c)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return new JsonValue { Kind = JsonKind.String, StringValue = ParseString() };
                    case 't': Expect("true"); return new JsonValue { Kind = JsonKind.Bool, BoolValue = true };
                    case 'f': Expect("false"); return new JsonValue { Kind = JsonKind.Bool, BoolValue = false };
                    case 'n': Expect("null"); return new JsonValue { Kind = JsonKind.Null };
                    default: return ParseNumber();
                }
            }

            private void Expect(string literal)
            {
                if (_i + literal.Length > _s.Length || string.CompareOrdinal(_s, _i, literal, 0, literal.Length) != 0)
                    throw new FormatException("invalid json literal");
                _i += literal.Length;
            }

            private JsonValue ParseObject()
            {
                var obj = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
                _i++; // {
                SkipWhitespace();
                if (Peek() == '}') { _i++; return new JsonValue { Kind = JsonKind.Object, Object = obj }; }
                while (true)
                {
                    SkipWhitespace();
                    string key = ParseString();
                    SkipWhitespace();
                    if (Peek() != ':') throw new FormatException("expected ':'");
                    _i++;
                    obj[key] = ParseValue();
                    SkipWhitespace();
                    char c = Peek();
                    _i++;
                    if (c == '}') break;
                    if (c != ',') throw new FormatException("expected ',' or '}'");
                }
                return new JsonValue { Kind = JsonKind.Object, Object = obj };
            }

            private JsonValue ParseArray()
            {
                var arr = new List<JsonValue>();
                _i++; // [
                SkipWhitespace();
                if (Peek() == ']') { _i++; return new JsonValue { Kind = JsonKind.Array, Array = arr }; }
                while (true)
                {
                    arr.Add(ParseValue());
                    SkipWhitespace();
                    char c = Peek();
                    _i++;
                    if (c == ']') break;
                    if (c != ',') throw new FormatException("expected ',' or ']'");
                }
                return new JsonValue { Kind = JsonKind.Array, Array = arr };
            }

            private string ParseString()
            {
                if (Peek() != '"') throw new FormatException("expected string");
                _i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (_i >= _s.Length) throw new FormatException("unterminated string");
                    char c = _s[_i++];
                    if (c == '"') break;
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_i >= _s.Length) throw new FormatException("bad escape");
                    char e = _s[_i++];
                    switch (e)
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
                            if (_i + 4 > _s.Length) throw new FormatException("bad unicode escape");
                            int cp = Convert.ToInt32(_s.Substring(_i, 4), 16);
                            _i += 4;
                            sb.Append((char)cp);
                            break;
                        default: throw new FormatException("bad escape");
                    }
                }
                return sb.ToString();
            }

            private JsonValue ParseNumber()
            {
                int start = _i;
                if (_i < _s.Length && (_s[_i] == '-' || _s[_i] == '+')) _i++;
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (char.IsDigit(c) || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') _i++;
                    else break;
                }
                string raw = _s.Substring(start, _i - start);
                double d;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    throw new FormatException("invalid number: " + raw);
                return new JsonValue { Kind = JsonKind.Number, NumberValue = d };
            }
        }
    }

    /// <summary>把简单对象（字典 / 列表 / 字符串 / 数值 / 布尔）序列化为 JSON 文本。</summary>
    public static class JsonWriter
    {
        public static string Serialize(object value, bool indent = true)
        {
            var sb = new StringBuilder();
            Write(sb, value, indent, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object value, bool indent, int depth)
        {
            if (value == null) { sb.Append("null"); return; }

            if (value is string) { WriteString(sb, (string)value); return; }
            if (value is bool) { sb.Append(((bool)value) ? "true" : "false"); return; }
            if (value is int || value is long || value is short || value is byte)
            {
                sb.Append(Convert.ToInt64(value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is double || value is float || value is decimal)
            {
                double d = Convert.ToDouble(value);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            var dict = value as System.Collections.IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (System.Collections.DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    if (indent) sb.Append(' ');
                    Write(sb, entry.Value, indent, depth + 1);
                }
                if (!first) NewLine(sb, indent, depth);
                sb.Append('}');
                return;
            }

            var list = value as System.Collections.IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    Write(sb, item, indent, depth + 1);
                }
                if (!first) NewLine(sb, indent, depth);
                sb.Append(']');
                return;
            }

            WriteString(sb, value.ToString());
        }

        private static void NewLine(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
