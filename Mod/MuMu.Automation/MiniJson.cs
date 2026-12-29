using System.Text;

namespace MuMu.Automation;

/// <summary>A JSON number kept as raw text so the action layer can parse it explicitly.</summary>
internal readonly struct JsonNumber
{
    internal JsonNumber(string raw)
    {
        Raw = raw;
    }

    internal string Raw { get; }
}

/// <summary>
/// Minimal strict JSON parser for IPC commands. It is deliberately small and uses only the
/// trimmed BCL subset available to the game runtime (no System.Text.Json, no System.Linq).
/// Objects become <c>Dictionary&lt;string, object?&gt;</c>, arrays become
/// <c>List&lt;object?&gt;</c>, numbers become <see cref="JsonNumber"/>.
/// </summary>
internal static class MiniJson
{
    internal const int MaxLength = 32 * 1024;
    internal const int MaxDepth = 8;

    internal static bool TryParse(string? text, out object? value, out string error)
    {
        value = null;
        error = "";
        if (text == null)
        {
            error = "null document";
            return false;
        }
        if (text.Length > MaxLength)
        {
            error = "document too large";
            return false;
        }

        var parser = new Parser(text);
        try
        {
            parser.SkipWhitespace();
            if (parser.AtEnd)
            {
                error = "empty document";
                return false;
            }
            value = parser.ParseValue(0);
            parser.SkipWhitespace();
            if (!parser.AtEnd)
            {
                error = "trailing content";
                value = null;
                return false;
            }
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            value = null;
            return false;
        }
    }

    internal static bool TryParseLong(string? raw, out long value)
    {
        value = 0;
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var text = raw!;
        var i = 0;
        var negative = false;
        if (text[i] == '-')
        {
            negative = true;
            i++;
        }
        else if (text[i] == '+')
        {
            i++;
        }
        if (i >= text.Length)
        {
            return false;
        }

        long result = 0;
        var digits = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c < '0' || c > '9')
            {
                return false;
            }
            if (result > 922337203685477580L)
            {
                return false;
            }
            result = result * 10 + (c - '0');
            if (result < 0)
            {
                return false;
            }
            digits++;
            i++;
        }
        if (digits == 0)
        {
            return false;
        }
        value = negative ? -result : result;
        return true;
    }

    internal static bool TryParseDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var text = raw!;
        var i = 0;
        var negative = false;
        if (text[i] == '-')
        {
            negative = true;
            i++;
        }
        else if (text[i] == '+')
        {
            i++;
        }

        double result = 0;
        var digits = 0;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9')
        {
            result = result * 10 + (text[i] - '0');
            digits++;
            i++;
        }
        if (i < text.Length && text[i] == '.')
        {
            i++;
            var scale = 0.1;
            var fracDigits = 0;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9')
            {
                result += (text[i] - '0') * scale;
                scale *= 0.1;
                fracDigits++;
                i++;
            }
            if (fracDigits == 0)
            {
                return false;
            }
        }
        if (digits == 0)
        {
            return false;
        }

        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            var expNegative = false;
            if (i < text.Length && (text[i] == '+' || text[i] == '-'))
            {
                expNegative = text[i] == '-';
                i++;
            }
            var exp = 0;
            var expDigits = 0;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9')
            {
                if (exp < 1000)
                {
                    exp = exp * 10 + (text[i] - '0');
                }
                expDigits++;
                i++;
            }
            if (expDigits == 0)
            {
                return false;
            }
            while (exp > 0)
            {
                result = expNegative ? result / 10.0 : result * 10.0;
                exp--;
            }
        }

        if (i != text.Length)
        {
            return false;
        }
        value = negative ? -result : result;
        return true;
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _offset;

        internal Parser(string text)
        {
            _text = text;
        }

        internal bool AtEnd => _offset >= _text.Length;

        internal void SkipWhitespace()
        {
            while (_offset < _text.Length)
            {
                var c = _text[_offset];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    _offset++;
                }
                else
                {
                    break;
                }
            }
        }

        internal object? ParseValue(int depth)
        {
            if (depth > MaxDepth)
            {
                throw new FormatException("nesting too deep");
            }
            if (AtEnd)
            {
                throw new FormatException("unexpected end");
            }
            var c = _text[_offset];
            if (c == '{')
            {
                return ParseObject(depth);
            }
            if (c == '[')
            {
                return ParseArray(depth);
            }
            if (c == '"')
            {
                return ParseString();
            }
            if (c == 't')
            {
                Expect("true");
                return true;
            }
            if (c == 'f')
            {
                Expect("false");
                return false;
            }
            if (c == 'n')
            {
                Expect("null");
                return null;
            }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                return ParseNumber();
            }
            throw new FormatException("unexpected character");
        }

        private void Expect(string literal)
        {
            if (_offset + literal.Length > _text.Length)
            {
                throw new FormatException("unexpected end");
            }
            for (var i = 0; i < literal.Length; i++)
            {
                if (_text[_offset + i] != literal[i])
                {
                    throw new FormatException("invalid literal");
                }
            }
            _offset += literal.Length;
        }

        private Dictionary<string, object?> ParseObject(int depth)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            _offset++;
            SkipWhitespace();
            if (!AtEnd && _text[_offset] == '}')
            {
                _offset++;
                return result;
            }
            while (true)
            {
                SkipWhitespace();
                if (AtEnd || _text[_offset] != '"')
                {
                    throw new FormatException("object key must be a string");
                }
                var key = ParseString();
                if (result.ContainsKey(key))
                {
                    throw new FormatException("duplicate key");
                }
                SkipWhitespace();
                if (AtEnd || _text[_offset] != ':')
                {
                    throw new FormatException("expected colon");
                }
                _offset++;
                SkipWhitespace();
                var value = ParseValue(depth + 1);
                result.Add(key, value);
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated object");
                }
                if (_text[_offset] == ',')
                {
                    _offset++;
                    continue;
                }
                if (_text[_offset] == '}')
                {
                    _offset++;
                    return result;
                }
                throw new FormatException("expected comma or closing brace");
            }
        }

        private List<object?> ParseArray(int depth)
        {
            var result = new List<object?>();
            _offset++;
            SkipWhitespace();
            if (!AtEnd && _text[_offset] == ']')
            {
                _offset++;
                return result;
            }
            while (true)
            {
                SkipWhitespace();
                result.Add(ParseValue(depth + 1));
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated array");
                }
                if (_text[_offset] == ',')
                {
                    _offset++;
                    continue;
                }
                if (_text[_offset] == ']')
                {
                    _offset++;
                    return result;
                }
                throw new FormatException("expected comma or closing bracket");
            }
        }

        private string ParseString()
        {
            _offset++;
            var sb = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw new FormatException("unterminated string");
                }
                var c = _text[_offset];
                if (c == '"')
                {
                    _offset++;
                    return sb.ToString();
                }
                if (c == '\\')
                {
                    _offset++;
                    if (AtEnd)
                    {
                        throw new FormatException("unterminated escape");
                    }
                    var esc = _text[_offset];
                    _offset++;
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
                            sb.Append(ParseUnicode());
                            break;
                        default:
                            throw new FormatException("invalid escape");
                    }
                    continue;
                }
                if (c < 0x20)
                {
                    throw new FormatException("unescaped control character");
                }
                sb.Append(c);
                _offset++;
            }
        }

        private char ParseUnicode()
        {
            if (_offset + 4 > _text.Length)
            {
                throw new FormatException("truncated unicode escape");
            }
            var value = 0;
            for (var i = 0; i < 4; i++)
            {
                var c = _text[_offset + i];
                int digit;
                if (c >= '0' && c <= '9') digit = c - '0';
                else if (c >= 'a' && c <= 'f') digit = c - 'a' + 10;
                else if (c >= 'A' && c <= 'F') digit = c - 'A' + 10;
                else throw new FormatException("invalid unicode escape");
                value = (value << 4) + digit;
            }
            _offset += 4;
            return (char)value;
        }

        private JsonNumber ParseNumber()
        {
            var start = _offset;
            if (!AtEnd && _text[_offset] == '-')
            {
                _offset++;
            }
            if (AtEnd || _text[_offset] < '0' || _text[_offset] > '9')
            {
                throw new FormatException("invalid number");
            }
            if (_text[_offset] == '0')
            {
                _offset++;
            }
            else
            {
                while (!AtEnd && _text[_offset] >= '0' && _text[_offset] <= '9')
                {
                    _offset++;
                }
            }
            if (!AtEnd && _text[_offset] == '.')
            {
                _offset++;
                var frac = 0;
                while (!AtEnd && _text[_offset] >= '0' && _text[_offset] <= '9')
                {
                    _offset++;
                    frac++;
                }
                if (frac == 0)
                {
                    throw new FormatException("invalid fraction");
                }
            }
            if (!AtEnd && (_text[_offset] == 'e' || _text[_offset] == 'E'))
            {
                _offset++;
                if (!AtEnd && (_text[_offset] == '+' || _text[_offset] == '-'))
                {
                    _offset++;
                }
                var exp = 0;
                while (!AtEnd && _text[_offset] >= '0' && _text[_offset] <= '9')
                {
                    _offset++;
                    exp++;
                }
                if (exp == 0)
                {
                    throw new FormatException("invalid exponent");
                }
            }
            return new JsonNumber(_text.Substring(start, _offset - start));
        }
    }
}

/// <summary>Small JSON output helpers; culture-independent for game numbers.</summary>
internal static class JsonText
{
    internal static string Quote(string? text)
    {
        if (text == null)
        {
            return "null";
        }
        var sb = new StringBuilder(text.Length + 8);
        sb.Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u00");
                        sb.Append(Hex((c >> 4) & 0xF));
                        sb.Append(Hex(c & 0xF));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    internal static string FormatNumber(double value)
    {
        // JSON has no NaN/Infinity; report null instead of emitting invalid JSON.
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "null";
        }
        var negative = value < 0;
        var abs = negative ? -value : value;
        if (abs > 1000000000.0)
        {
            return "0";
        }
        var scaled = (long)(abs * 100.0 + 0.5);
        var whole = scaled / 100;
        var frac = scaled % 100;
        var sb = new StringBuilder(16);
        if (negative && (whole != 0 || frac != 0))
        {
            sb.Append('-');
        }
        sb.Append(whole.ToString());
        if (frac != 0)
        {
            sb.Append('.');
            if (frac < 10)
            {
                sb.Append('0');
            }
            sb.Append(frac.ToString());
        }
        return sb.ToString();
    }

    internal static string Bool(bool value) => value ? "true" : "false";

    private static char Hex(int value)
    {
        return (char)(value < 10 ? ('0' + value) : ('a' + (value - 10)));
    }
}
