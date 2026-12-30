using System.Globalization;
using System.Text;

namespace DesktopWidgets.Core.Search;

public readonly record struct ExpressionEvaluationResult(
    double Value,
    string FormattedDisplay,
    string CopyText);

/// <summary>
/// Pure offline recursive-descent arithmetic expression evaluator.
/// Supports +, -, *, /, %, right-associative ^, parentheses, unary signs,
/// common math functions, constants (pi, e), and Chinese full-width operators.
/// Bare numbers or bare identifiers do not trigger calculation.
/// </summary>
public static class ExpressionEvaluator
{
    private const int MaxInputLength = 256;
    private const int MaxRecursionDepth = 64;

    public static bool TryEvaluate(string? input, out ExpressionEvaluationResult result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var normalized = NormalizeFullWidth(input.Trim());
        if (normalized.Length == 0 || normalized.Length > MaxInputLength) return false;

        var parser = new Parser(normalized);
        if (!parser.TryParse(out var value) || !parser.HasCalculation) return false;
        if (!double.IsFinite(value)) return false;

        var cleaned = CleanFloatingPoint(value);
        if (!double.IsFinite(cleaned)) return false;

        var copyText = FormatCopyText(cleaned);
        var displayText = FormatDisplayText(cleaned, copyText);
        result = new ExpressionEvaluationResult(cleaned, displayText, copyText);
        return true;
    }

    private static string NormalizeFullWidth(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(ch switch
            {
                >= '０' and <= '９' => (char)('0' + (ch - '０')),
                '＋' => '+',
                '－' or '−' => '-',
                '×' or '＊' => '*',
                '÷' or '／' => '/',
                '％' => '%',
                '＾' => '^',
                '（' => '(',
                '）' => ')',
                '．' => '.',
                '，' => ',',
                '　' => ' ',
                _ => ch
            });
        }
        return sb.ToString();
    }

    private static double CleanFloatingPoint(double value)
    {
        if (Math.Abs(value) < 1e-13) return 0.0;
        var g12 = value.ToString("G12", CultureInfo.InvariantCulture);
        return double.TryParse(g12, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? (parsed == 0.0 ? 0.0 : parsed)
            : value;
    }

    private static string FormatCopyText(double value)
    {
        if (Math.Abs(value) >= 1e15 || (Math.Abs(value) > 0 && Math.Abs(value) < 1e-6))
        {
            return value.ToString("G12", CultureInfo.InvariantCulture);
        }

        try
        {
            var dec = (decimal)value;
            var text = dec.ToString("0.############", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }
        catch
        {
            return value.ToString("G12", CultureInfo.InvariantCulture);
        }
    }

    private static string FormatDisplayText(double value, string copyText)
    {
        if (copyText.Contains('E') || copyText.Contains('e'))
        {
            return copyText;
        }

        try
        {
            var dec = (decimal)value;
            var text = dec.ToString("#,##0.############", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }
        catch
        {
            return copyText;
        }
    }

    private ref struct Parser(string text)
    {
        private readonly string _text = text;
        private int _pos = 0;
        private int _depth = 0;
        public bool HasCalculation { get; private set; }

        public bool TryParse(out double value)
        {
            value = 0;
            if (!TryParseExpression(out value)) return false;
            SkipSpaces();
            return _pos == _text.Length;
        }

        private bool TryParseExpression(out double value)
        {
            if (!EnterDepth()) { value = 0; return false; }
            try
            {
                if (!TryParseTerm(out value)) return false;
                while (true)
                {
                    SkipSpaces();
                    if (_pos >= _text.Length) break;
                    var op = _text[_pos];
                    if (op is not ('+' or '-')) break;
                    _pos++;
                    HasCalculation = true;
                    if (!TryParseTerm(out var rhs)) return false;
                    value = op == '+' ? value + rhs : value - rhs;
                }
                return true;
            }
            finally
            {
                _depth--;
            }
        }

        private bool TryParseTerm(out double value)
        {
            if (!TryParseUnary(out value)) return false;
            while (true)
            {
                SkipSpaces();
                if (_pos >= _text.Length) break;
                var op = _text[_pos];
                if (op is not ('*' or '/' or '%')) break;
                _pos++;
                HasCalculation = true;
                if (!TryParseUnary(out var rhs)) return false;
                if ((op == '/' || op == '%') && Math.Abs(rhs) < 1e-15)
                {
                    return false;
                }
                value = op switch
                {
                    '*' => value * rhs,
                    '/' => value / rhs,
                    _ => value % rhs
                };
            }
            return true;
        }

        private bool TryParseUnary(out double value)
        {
            if (!EnterDepth()) { value = 0; return false; }
            try
            {
                SkipSpaces();
                if (_pos < _text.Length && _text[_pos] is '+' or '-')
                {
                    var op = _text[_pos++];
                    if (!TryParseUnary(out var inner))
                    {
                        value = 0;
                        return false;
                    }
                    value = op == '-' ? -inner : inner;
                    return true;
                }

                return TryParsePower(out value);
            }
            finally
            {
                _depth--;
            }
        }

        private bool TryParsePower(out double value)
        {
            if (!TryParsePrimary(out value)) return false;
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == '^')
            {
                _pos++;
                HasCalculation = true;
                if (!TryParseUnary(out var exp)) return false;
                value = Math.Pow(value, exp);
            }
            return true;
        }

        private bool TryParsePrimary(out double value)
        {
            value = 0;
            SkipSpaces();
            if (_pos >= _text.Length) return false;

            var ch = _text[_pos];
            if (ch == '(')
            {
                _pos++;
                if (!TryParseExpression(out value)) return false;
                SkipSpaces();
                if (_pos >= _text.Length || _text[_pos] != ')') return false;
                _pos++;
                return true;
            }

            if (char.IsDigit(ch) || ch == '.')
            {
                return TryParseNumber(out value);
            }

            if (char.IsLetter(ch))
            {
                return TryParseIdentifier(out value);
            }

            return false;
        }

        private bool TryParseNumber(out double value)
        {
            var start = _pos;
            var sawDot = false;
            var sawDigit = false;
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (char.IsDigit(c))
                {
                    sawDigit = true;
                    _pos++;
                }
                else if (c == '.' && !sawDot)
                {
                    sawDot = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (!sawDigit)
            {
                value = 0;
                return false;
            }

            var slice = _text.AsSpan(start, _pos - start);
            return double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private bool TryParseIdentifier(out double value)
        {
            value = 0;
            var start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
            {
                _pos++;
            }

            var ident = _text.Substring(start, _pos - start).ToLowerInvariant();
            SkipSpaces();

            if (_pos < _text.Length && _text[_pos] == '(')
            {
                _pos++;
                if (!TryParseExpression(out var arg1)) return false;

                double? arg2 = null;
                SkipSpaces();
                if (_pos < _text.Length && _text[_pos] == ',')
                {
                    _pos++;
                    if (!TryParseExpression(out var second)) return false;
                    arg2 = second;
                }

                SkipSpaces();
                if (_pos >= _text.Length || _text[_pos] != ')') return false;
                _pos++;
                HasCalculation = true;

                return TryEvaluateFunction(ident, arg1, arg2, out value);
            }

            if (ident == "pi")
            {
                value = Math.PI;
                return true;
            }
            if (ident == "e")
            {
                value = Math.E;
                return true;
            }

            return false;
        }

        private static bool TryEvaluateFunction(string name, double a, double? b, out double result)
        {
            result = 0;
            if (b.HasValue && name != "round") return false;

            switch (name)
            {
                case "sqrt":
                    if (a < 0) return false;
                    result = Math.Sqrt(a);
                    return true;
                case "abs":
                    result = Math.Abs(a);
                    return true;
                case "round":
                    if (b.HasValue)
                    {
                        var digits = (int)Math.Round(b.Value);
                        if (digits < 0 || digits > 12) return false;
                        result = Math.Round(a, digits, MidpointRounding.AwayFromZero);
                        return true;
                    }
                    result = Math.Round(a, MidpointRounding.AwayFromZero);
                    return true;
                case "floor":
                    result = Math.Floor(a);
                    return true;
                case "ceil":
                    result = Math.Ceiling(a);
                    return true;
                case "sin":
                    result = Math.Sin(a);
                    return true;
                case "cos":
                    result = Math.Cos(a);
                    return true;
                case "tan":
                    result = Math.Tan(a);
                    return true;
                case "ln":
                    if (a <= 0) return false;
                    result = Math.Log(a);
                    return true;
                case "log":
                case "log10":
                    if (a <= 0) return false;
                    result = Math.Log10(a);
                    return true;
                default:
                    return false;
            }
        }

        private bool EnterDepth()
        {
            _depth++;
            return _depth <= MaxRecursionDepth;
        }

        private void SkipSpaces()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }
    }
}
