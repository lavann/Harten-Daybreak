using System;
using System.Globalization;

namespace Daybreak;

// Immediate execution, like a four-function desk calculator. The input string
// preserves a decimal separator and trailing zeroes until the value is used.
internal sealed class ShellCalculator
{
    private static readonly CultureInfo Numeric = CultureInfo.InvariantCulture;
    private const NumberStyles Input = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
    private decimal _left;
    private string? _pending;
    private (string Operation, decimal Right)? _repeat;
    private bool _fresh = true;

    internal string Display { get; private set; } = "0";
    internal string Expression { get; private set; } = "";
    internal bool HasError { get; private set; }

    private static string Format(decimal number) => number.ToString("0.############################", Numeric);
    private decimal Value => decimal.Parse(Display, Input, Numeric);

    internal void Press(string key)
    {
        key = key switch { "/" => "÷", "*" => "×", "-" => "−", "," => ".", _ => key };
        if (key == "C" || (HasError && key is "CE" or "⌫")) { Clear(); return; }
        if (key == "." || (key.Length == 1 && char.IsAsciiDigit(key[0])))
        {
            if (HasError) Clear();
            Enter(key);
            return;
        }
        if (HasError) return;

        try
        {
            switch (key)
            {
                case "CE":
                    Display = "0";
                    _repeat = null;
                    if (_pending == null) Expression = "";
                    _fresh = false;
                    break;
                case "⌫" when !_fresh:
                    Display = Display[..^1];
                    if (Display is "" or "-") Display = "0";
                    break;
                case "±":
                    if (_pending == null && _fresh && Expression.Length > 0)
                    {
                        Display = Format(-Value);
                        Expression = "";
                        _repeat = null;
                        break;
                    }
                    if (_fresh) Display = "0";
                    Display = Display.StartsWith('-') ? Display[1..] : "-" + Display;
                    _fresh = false;
                    break;
                case "+" or "−" or "×" or "÷":
                    if (_pending == null) _left = Value;
                    else if (!_fresh) _left = Evaluate(_left, _pending, Value);
                    Display = Format(_left);
                    _pending = key;
                    Expression = $"{Display} {key}";
                    _repeat = null;
                    _fresh = true;
                    break;
                case "=":
                    if (_pending != null) _repeat = (_pending, Value);
                    else _left = Value;
                    if (_repeat is { } last)
                    {
                        Expression = $"{Format(_left)} {last.Operation} {Format(last.Right)} =";
                        Display = Format(Evaluate(_left, last.Operation, last.Right));
                    }
                    else
                    {
                        Display = Format(_left);
                        Expression = $"{Display} =";
                    }
                    _pending = null;
                    _fresh = true;
                    break;
            }
        }
        catch (DivideByZeroException) { Fail("Cannot divide by zero"); }
        catch (OverflowException) { Fail("Number too large"); }
    }

    private void Enter(string key)
    {
        if (_fresh)
        {
            Display = "0";
            _fresh = false;
            if (_pending == null) Expression = "";
        }
        _repeat = null;
        if (key == "." && Display.Contains('.')) return;
        string next = key != "." && Display is "0" or "-0" ? Display[..^1] + key : Display + key;
        // decimal.TryParse can round excess digits. Only show inputs represented exactly.
        string canonical = next.Contains('.') ? next.TrimEnd('0').TrimEnd('.') : next;
        if (next.Length > 31 || !decimal.TryParse(next, Input, Numeric, out var number) ||
            Format(number) != (canonical == "-0" ? "0" : canonical))
        {
            Fail("Too many digits");
            return;
        }
        Display = next;
    }

    private static decimal Evaluate(decimal a, string operation, decimal b) => operation switch
    {
        "+" => a + b, "−" => a - b, "×" => a * b, "÷" => a / b,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private void Fail(string message)
    {
        Clear();
        Display = message;
        HasError = true;
    }

    private void Clear()
    {
        _left = 0;
        _pending = null;
        _repeat = null;
        _fresh = true;
        HasError = false;
        Display = "0";
        Expression = "";
    }
}
