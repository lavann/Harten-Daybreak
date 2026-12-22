using System;

namespace Daybreak;

internal static class ShellCalculatorChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        static ShellCalculator Keys(string input)
        {
            var calculator = new ShellCalculator();
            foreach (char key in input) calculator.Press(key.ToString());
            return calculator;
        }
        expect(new ShellCalculator() is { Display: "0", Expression: "", HasError: false }, "new calculator starts clear");
        expect(Keys("24+18=").Display == "42" && Keys("51-80=").Display == "-29", "addition and signed subtraction");
        expect(Keys("7*6=").Display == "42" && Keys("9/4=").Display == "2.25", "keyboard multiply and divide");
        expect(Keys("7×6÷2−3=").Display == "18", "keypad symbols and chained operations");
        expect(Keys("0.1+0.2=").Display == "0.3", "decimal arithmetic without binary rounding");
        expect(Keys(".5+,25=").Display == "0.75", "both decimal input keys work");
        expect(Keys("0003.0.50").Display == "3.050", "single decimal separator and entered precision");
        expect(Keys("2+3*4=").Display == "20", "four-function immediate execution");
        expect(Keys("7+*3=").Display == "21", "replace an operator before the next operand");
        expect(Keys("5+==").Display == "15" && Keys("2*3==").Display == "18", "repeat the last operation");
        expect(Keys("±3×±2=").Display == "6" && Keys("7±+1=").Display == "-6", "negative entry on either side");
        expect(Keys("12+39⌫=").Display == "15" && Keys("±8⌫").Display == "0", "backspace edits only the current entry");
        expect(Keys("1/4=⌫").Display == "0.25", "backspace leaves the result intact");
        expect(Keys("1+3=±*2=").Display == "-8", "negate a result and continue");
        expect(Keys("4+6=12=").Display == "12", "a new number resets repeated equals");
        expect(Keys("4+6=C") is { Display: "0", Expression: "" }, "clear resets the calculation");
        var entry = Keys("13+52");
        entry.Press("CE");
        expect(entry.Display == "0" && entry.Expression == "13 +", "clear entry retains pending operator");
        entry.Press("8");
        entry.Press("=");
        expect(entry.Display == "21" && entry.Expression == "13 + 8 =", "continue after clearing an operand");
        expect(Keys("7/0=") is { HasError: true, Display: "Cannot divide by zero" }, "divide by zero is recoverable");
        expect(Keys("7/0=5+3=") is { HasError: false, Display: "8" }, "new entry clears an error");
        expect(Keys("79228162514264337593543950335+1=") is { HasError: true, Display: "Number too large" },
            "arithmetic overflow is handled");
        expect(Keys(new string('9', 29)).HasError, "reject the first out-of-range digit");
        expect(Keys("0." + new string('0', 28) + "1").HasError, "reject fractions that would round away");
        expect(Keys("12noise+3=").Display == "15", "unrecognised keys are inert");
    }
}
