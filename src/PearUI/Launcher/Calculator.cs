using System.Globalization;

namespace PearUI.Launcher;

/// <summary>Sums typed into search: + - * / % ^ and brackets, also with x, × and ÷. Plain C# so the tests can link it.</summary>
internal static class Calculator
{
    private const string Signs = "+-*/%^x×÷";
    private const int Deepest = 100;   // brackets and signs in each other

    /// <summary>The answer as it is shown, or null when it is not a sum.</summary>
    public static string TryCalculate(string text)
    {
        if (text == null || text.Length > 500 || !text.Any(char.IsAsciiDigit) || !text.Any(Signs.Contains)) return null;
        if (text.Any(c => !(char.IsAsciiDigit(c) || char.IsWhiteSpace(c) || c is '.' or ',' or '(' or ')' || Signs.Contains(c)))) return null;
        string sum = text.Replace('×', '*').Replace('x', '*').Replace('÷', '/').Replace(",", "");
        int at = 0;
        if (Sum(sum, ref at, 0) is not { } value) return null;
        Skip(sum, ref at);
        if (at < sum.Length || double.IsNaN(value) || double.IsInfinity(value)) return null;
        value = Math.Round(value, 10);
        if (value == 0) value = 0;   // not "-0"
        return value.ToString("#,0.##########", CultureInfo.CurrentCulture);
    }

    private static void Skip(string s, ref int at) { while (at < s.Length && char.IsWhiteSpace(s[at])) at++; }

    private static bool Take(string s, ref int at, char c)
    {
        Skip(s, ref at);
        if (at >= s.Length || s[at] != c) return false;
        at++;
        return true;
    }

    private static double? Sum(string s, ref int at, int deep)
    {
        var left = Product(s, ref at, deep);
        while (left != null)
        {
            if (Take(s, ref at, '+')) left += Product(s, ref at, deep);
            else if (Take(s, ref at, '-')) left -= Product(s, ref at, deep);
            else break;
        }
        return left;
    }

    private static double? Product(string s, ref int at, int deep)
    {
        var left = Signed(s, ref at, deep);
        while (left != null)
        {
            if (Take(s, ref at, '*')) left *= Signed(s, ref at, deep);
            else if (Take(s, ref at, '/')) left /= Signed(s, ref at, deep);
            else if (Take(s, ref at, '%')) left %= Signed(s, ref at, deep);   // what is left over
            else break;
        }
        return left;
    }

    /// <summary>A sign in front goes with the whole power: -2^2 is -4.</summary>
    private static double? Signed(string s, ref int at, int deep)
    {
        if (deep > Deepest) return null;
        if (Take(s, ref at, '-')) return -Signed(s, ref at, deep + 1);
        if (Take(s, ref at, '+')) return Signed(s, ref at, deep + 1);
        var left = Number(s, ref at, deep);
        // From the right: 2^3^2 is 2^9.
        if (left != null && Take(s, ref at, '^')) return Signed(s, ref at, deep + 1) is { } power ? Math.Pow(left.Value, power) : null;
        return left;
    }

    private static double? Number(string s, ref int at, int deep)
    {
        if (Take(s, ref at, '('))
        {
            var inside = Sum(s, ref at, deep + 1);
            return inside != null && Take(s, ref at, ')') ? inside : null;
        }
        int from = at;
        while (at < s.Length && (char.IsAsciiDigit(s[at]) || s[at] == '.')) at++;
        return double.TryParse(s.AsSpan(from, at - from), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) ? value : null;
    }
}
