using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TFWR.Cli.GameRunTime.Core
{
    /// <summary>
    /// Minimal JSON reader/writer used by the bridge. The plugin must not depend on
    /// Newtonsoft.Json because the game's managed folder does not ship it.
    /// </summary>
    public static class JsonCodec
    {
        private const int MaxDepth = 64;

        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new JsonCodecException("text is null");
            }

            return new Parser(text).ParseDocument();
        }

        public static string Serialize(object value)
        {
            var builder = new StringBuilder();
            WriteValue(builder, value, 0);
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder builder, object value, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new JsonCodecException("value nesting is too deep");
            }

            if (value == null)
            {
                builder.Append("null");
                return;
            }

            var text = value as string;
            if (text != null)
            {
                WriteString(builder, text);
                return;
            }

            if (value is bool)
            {
                builder.Append((bool)value ? "true" : "false");
                return;
            }

            if (value is char)
            {
                WriteString(builder, value.ToString());
                return;
            }

            if (value is sbyte || value is byte || value is short || value is ushort ||
                value is int || value is uint || value is long || value is ulong)
            {
                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            if (value is float)
            {
                WriteFloatingPoint(builder, (float)value);
                return;
            }

            if (value is double)
            {
                WriteFloatingPoint(builder, (double)value);
                return;
            }

            if (value is decimal)
            {
                builder.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }

            var dateTimeOffset = value as DateTimeOffset?;
            if (dateTimeOffset.HasValue)
            {
                WriteString(builder, dateTimeOffset.Value.ToString("o", CultureInfo.InvariantCulture));
                return;
            }

            if (value is DateTime)
            {
                var dateTime = (DateTime)value;
                var offset = dateTime.Kind == DateTimeKind.Utc
                    ? new DateTimeOffset(dateTime)
                    : new DateTimeOffset(dateTime);
                WriteString(builder, offset.ToString("o", CultureInfo.InvariantCulture));
                return;
            }

            if (value is Guid)
            {
                WriteString(builder, ((Guid)value).ToString("D"));
                return;
            }

            if (value is Enum)
            {
                WriteString(builder, value.ToString());
                return;
            }

            var genericDictionary = value as IDictionary<string, object>;
            if (genericDictionary != null)
            {
                WriteObject(builder, genericDictionary, depth);
                return;
            }

            var dictionary = value as IDictionary;
            if (dictionary != null)
            {
                WriteObject(builder, dictionary, depth);
                return;
            }

            var enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                WriteArray(builder, enumerable, depth);
                return;
            }

            throw new JsonCodecException("unsupported value type: " + value.GetType().FullName);
        }

        private static void WriteFloatingPoint(StringBuilder builder, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new JsonCodecException("NaN and Infinity are not valid JSON numbers");
            }

            builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteObject(StringBuilder builder, IDictionary<string, object> value, int depth)
        {
            builder.Append('{');
            var first = true;
            foreach (var pair in value)
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                WriteString(builder, pair.Key);
                builder.Append(':');
                WriteValue(builder, pair.Value, depth + 1);
            }

            builder.Append('}');
        }

        private static void WriteObject(StringBuilder builder, IDictionary value, int depth)
        {
            builder.Append('{');
            var first = true;
            foreach (DictionaryEntry entry in value)
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                var key = entry.Key as string;
                if (key == null)
                {
                    throw new JsonCodecException("JSON object keys must be strings");
                }

                WriteString(builder, key);
                builder.Append(':');
                WriteValue(builder, entry.Value, depth + 1);
            }

            builder.Append('}');
        }

        private static void WriteArray(StringBuilder builder, IEnumerable value, int depth)
        {
            builder.Append('[');
            var first = true;
            foreach (var item in value)
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                WriteValue(builder, item, depth + 1);
            }

            builder.Append(']');
        }

        private static void WriteString(StringBuilder builder, string value)
        {
            builder.Append('"');
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                switch (c)
                {
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '\b':
                        builder.Append("\\b");
                        break;
                    case '\f':
                        builder.Append("\\f");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            builder.Append("\\u");
                            builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            builder.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _index;

            public Parser(string text)
            {
                _text = text;
            }

            public object ParseDocument()
            {
                if (_text.Length > 0 && _text[0] == '\uFEFF')
                {
                    _index = 1;
                }

                SkipWhitespace();
                if (_index >= _text.Length)
                {
                    throw Error("empty JSON text");
                }

                var value = ParseValue(0);
                SkipWhitespace();
                if (_index != _text.Length)
                {
                    throw Error("unexpected trailing content");
                }

                return value;
            }

            private object ParseValue(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw Error("value nesting is too deep");
                }

                SkipWhitespace();
                if (_index >= _text.Length)
                {
                    throw Error("unexpected end of JSON text");
                }

                var c = _text[_index];
                switch (c)
                {
                    case '{':
                        return ParseObject(depth + 1);
                    case '[':
                        return ParseArray(depth + 1);
                    case '"':
                        return ParseString();
                    case 't':
                        ExpectLiteral("true");
                        return true;
                    case 'f':
                        ExpectLiteral("false");
                        return false;
                    case 'n':
                        ExpectLiteral("null");
                        return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ParseNumber();
                        }

                        throw Error("unexpected character '" + c + "'");
                }
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                _index++; // {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();

                if (Peek('}'))
                {
                    _index++;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (!Peek('"'))
                    {
                        throw Error("expected an object key");
                    }

                    var key = ParseString();
                    SkipWhitespace();
                    if (!Peek(':'))
                    {
                        throw Error("expected ':' after object key");
                    }

                    _index++;
                    var value = ParseValue(depth);
                    if (result.ContainsKey(key))
                    {
                        throw Error("duplicate object key '" + key + "'");
                    }

                    result.Add(key, value);
                    SkipWhitespace();

                    if (Peek('}'))
                    {
                        _index++;
                        return result;
                    }

                    if (!Peek(','))
                    {
                        throw Error("expected ',' or '}' in object");
                    }

                    _index++;
                }
            }

            private List<object> ParseArray(int depth)
            {
                _index++; // [
                var result = new List<object>();
                SkipWhitespace();

                if (Peek(']'))
                {
                    _index++;
                    return result;
                }

                while (true)
                {
                    result.Add(ParseValue(depth));
                    SkipWhitespace();

                    if (Peek(']'))
                    {
                        _index++;
                        return result;
                    }

                    if (!Peek(','))
                    {
                        throw Error("expected ',' or ']' in array");
                    }

                    _index++;
                }
            }

            private string ParseString()
            {
                _index++; // "
                var builder = new StringBuilder();

                while (_index < _text.Length)
                {
                    var c = _text[_index++];
                    if (c == '"')
                    {
                        return builder.ToString();
                    }

                    if (c == '\\')
                    {
                        if (_index >= _text.Length)
                        {
                            throw Error("unterminated escape sequence");
                        }

                        var escape = _text[_index++];
                        switch (escape)
                        {
                            case '"':
                                builder.Append('"');
                                break;
                            case '\\':
                                builder.Append('\\');
                                break;
                            case '/':
                                builder.Append('/');
                                break;
                            case 'b':
                                builder.Append('\b');
                                break;
                            case 'f':
                                builder.Append('\f');
                                break;
                            case 'n':
                                builder.Append('\n');
                                break;
                            case 'r':
                                builder.Append('\r');
                                break;
                            case 't':
                                builder.Append('\t');
                                break;
                            case 'u':
                                builder.Append(ParseUnicodeEscape());
                                break;
                            default:
                                throw Error("invalid escape character '" + escape + "'");
                        }

                        continue;
                    }

                    if (c < 0x20)
                    {
                        throw Error("unescaped control character in string");
                    }

                    builder.Append(c);
                }

                throw Error("unterminated string");
            }

            private char ParseUnicodeEscape()
            {
                if (_index + 4 > _text.Length)
                {
                    throw Error("incomplete unicode escape");
                }

                var value = 0;
                for (var i = 0; i < 4; i++)
                {
                    var c = _text[_index++];
                    var digit = HexValue(c);
                    if (digit < 0)
                    {
                        throw Error("invalid unicode escape");
                    }

                    value = (value << 4) | digit;
                }

                return (char)value;
            }

            private object ParseNumber()
            {
                var start = _index;
                if (Peek('-'))
                {
                    _index++;
                }

                if (_index >= _text.Length)
                {
                    throw Error("incomplete number");
                }

                if (Peek('0'))
                {
                    _index++;
                    if (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        throw Error("leading zero in number");
                    }
                }
                else if (_text[_index] >= '1' && _text[_index] <= '9')
                {
                    while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        _index++;
                    }
                }
                else
                {
                    throw Error("invalid number");
                }

                var isFloatingPoint = false;
                if (Peek('.'))
                {
                    isFloatingPoint = true;
                    _index++;
                    var fractionStart = _index;
                    while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        _index++;
                    }

                    if (_index == fractionStart)
                    {
                        throw Error("missing digits after decimal point");
                    }
                }

                if (Peek('e') || Peek('E'))
                {
                    isFloatingPoint = true;
                    _index++;
                    if (Peek('+') || Peek('-'))
                    {
                        _index++;
                    }

                    var exponentStart = _index;
                    while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        _index++;
                    }

                    if (_index == exponentStart)
                    {
                        throw Error("missing exponent digits");
                    }
                }

                var token = _text.Substring(start, _index - start);
                if (!isFloatingPoint)
                {
                    long integer;
                    if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out integer))
                    {
                        return integer;
                    }
                }

                double number;
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
                    double.IsNaN(number) || double.IsInfinity(number))
                {
                    throw Error("invalid number '" + token + "'");
                }

                return number;
            }

            private void ExpectLiteral(string literal)
            {
                if (_index + literal.Length > _text.Length ||
                    string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
                {
                    throw Error("expected literal '" + literal + "'");
                }

                _index += literal.Length;
            }

            private bool Peek(char expected)
            {
                return _index < _text.Length && _text[_index] == expected;
            }

            private void SkipWhitespace()
            {
                while (_index < _text.Length)
                {
                    var c = _text[_index];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n')
                    {
                        return;
                    }

                    _index++;
                }
            }

            private static int HexValue(char c)
            {
                if (c >= '0' && c <= '9')
                {
                    return c - '0';
                }

                if (c >= 'a' && c <= 'f')
                {
                    return c - 'a' + 10;
                }

                if (c >= 'A' && c <= 'F')
                {
                    return c - 'A' + 10;
                }

                return -1;
            }

            private JsonCodecException Error(string message)
            {
                return new JsonCodecException(message, _index);
            }
        }
    }

    public sealed class JsonCodecException : Exception
    {
        public JsonCodecException(string message)
            : base(message)
        {
            Position = -1;
        }

        public JsonCodecException(string message, int position)
            : base(message + " (at position " + position + ")")
        {
            Position = position;
        }

        public int Position { get; private set; }
    }
}
