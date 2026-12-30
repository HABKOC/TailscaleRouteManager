using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TailscaleRouteManager.Core;

/// <summary>
/// 极简 JSON 解析器（.NET Framework 4.8 不带 System.Text.Json，这里避免引入 NuGet 依赖）。
/// 解析结果为 Dictionary&lt;string, object&gt; / List&lt;object&gt; / string / bool / double / null。
/// </summary>
public static class Json
{
    public static object Parse(string text)
    {
        var parser = new Parser(text);
        var value = parser.ParseValue();
        parser.SkipWhitespace();
        return value;
    }

    public static IDictionary<string, object> AsObject(object value)
        => value as IDictionary<string, object>;

    public static IList<object> AsArray(object value)
        => value as IList<object>;

    public static string GetString(IDictionary<string, object> obj, string name)
    {
        if (obj == null || !obj.TryGetValue(name, out var value)) return string.Empty;
        return value as string ?? string.Empty;
    }

    public static bool GetBool(IDictionary<string, object> obj, string name)
    {
        if (obj == null || !obj.TryGetValue(name, out var value)) return false;
        return value is bool b && b;
    }

    public static IDictionary<string, object> GetObject(IDictionary<string, object> obj, string name)
    {
        if (obj == null || !obj.TryGetValue(name, out var value)) return null;
        return value as IDictionary<string, object>;
    }

    public static List<string> GetStringArray(IDictionary<string, object> obj, string name)
    {
        var list = new List<string>();
        if (obj == null || !obj.TryGetValue(name, out var value)) return list;
        var array = value as IList<object>;
        if (array == null) return list;
        foreach (var item in array)
        {
            var text = item as string;
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
        }
        return list;
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _index;

        public Parser(string text)
        {
            _text = text ?? string.Empty;
            _index = 0;
        }

        public void SkipWhitespace()
        {
            while (_index < _text.Length && char.IsWhiteSpace(_text[_index])) _index++;
        }

        public object ParseValue()
        {
            SkipWhitespace();
            if (_index >= _text.Length) throw new FormatException("JSON 内容不完整");

            var c = _text[_index];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return ParseString();
                case 't': Expect("true"); return true;
                case 'f': Expect("false"); return false;
                case 'n': Expect("null"); return null;
                default: return ParseNumber();
            }
        }

        private IDictionary<string, object> ParseObject()
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            _index++; // {
            SkipWhitespace();
            if (_index < _text.Length && _text[_index] == '}')
            {
                _index++;
                return result;
            }

            while (true)
            {
                SkipWhitespace();
                var key = ParseString();
                SkipWhitespace();
                if (_index >= _text.Length || _text[_index] != ':') throw new FormatException("JSON 对象缺少冒号");
                _index++;
                result[key] = ParseValue();
                SkipWhitespace();
                if (_index >= _text.Length) throw new FormatException("JSON 对象未结束");
                if (_text[_index] == ',') { _index++; continue; }
                if (_text[_index] == '}') { _index++; break; }
                throw new FormatException("JSON 对象缺少逗号或右括号");
            }
            return result;
        }

        private IList<object> ParseArray()
        {
            var result = new List<object>();
            _index++; // [
            SkipWhitespace();
            if (_index < _text.Length && _text[_index] == ']')
            {
                _index++;
                return result;
            }

            while (true)
            {
                result.Add(ParseValue());
                SkipWhitespace();
                if (_index >= _text.Length) throw new FormatException("JSON 数组未结束");
                if (_text[_index] == ',') { _index++; continue; }
                if (_text[_index] == ']') { _index++; break; }
                throw new FormatException("JSON 数组缺少逗号或右括号");
            }
            return result;
        }

        private string ParseString()
        {
            if (_index >= _text.Length || _text[_index] != '"') throw new FormatException("JSON 字符串缺少引号");
            _index++;
            var sb = new StringBuilder();
            while (_index < _text.Length)
            {
                var c = _text[_index++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }

                if (_index >= _text.Length) break;
                var esc = _text[_index++];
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
                        if (_index + 4 > _text.Length) throw new FormatException("JSON \\u 转义不完整");
                        var hex = _text.Substring(_index, 4);
                        _index += 4;
                        sb.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        break;
                    default: sb.Append(esc); break;
                }
            }
            throw new FormatException("JSON 字符串未结束");
        }

        private object ParseNumber()
        {
            var start = _index;
            while (_index < _text.Length && "-+.eE0123456789".IndexOf(_text[_index]) >= 0) _index++;
            var token = _text.Substring(start, _index - start);
            if (token.Length == 0) throw new FormatException("JSON 中出现无法识别的字符：" + _text[start]);

            if (token.IndexOf('.') < 0 && token.IndexOf('e') < 0 && token.IndexOf('E') < 0)
            {
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return (double)l;
            }
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            throw new FormatException("JSON 数字无效：" + token);
        }

        private void Expect(string literal)
        {
            if (_index + literal.Length > _text.Length
                || string.Compare(_text, _index, literal, 0, literal.Length, StringComparison.Ordinal) != 0)
                throw new FormatException("JSON 关键字无效，应为 " + literal);
            _index += literal.Length;
        }
    }
}
