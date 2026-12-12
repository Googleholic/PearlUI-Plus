using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>"10 km to miles", "72 f in c". Only what needs no internet, so no currencies: a rate from a table would be wrong.</summary>
internal static class Units
{
    private sealed record Unit(string Kind, string Symbol, double Factor, double Offset = 0);   // value in the base unit = (x + Offset) * Factor

    private static readonly Dictionary<string, Unit> All = Build();

    private static Dictionary<string, Unit> Build()
    {
        var all = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        void Add(string kind, string symbol, double factor, string names, double offset = 0)
        {
            var u = new Unit(kind, symbol, factor, offset);
            foreach (string n in names.Split('|')) all[n] = u;
        }
        Add("length", "mm", 0.001, "mm|millimeter|millimeters|millimetre|millimetres");
        Add("length", "cm", 0.01, "cm|centimeter|centimeters|centimetre|centimetres");
        Add("length", "m", 1, "m|meter|meters|metre|metres");
        Add("length", "km", 1000, "km|kms|kilometer|kilometers|kilometre|kilometres");
        Add("length", "in", 0.0254, "in|inch|inches|\"|″");
        Add("length", "ft", 0.3048, "ft|foot|feet|'|′");
        Add("length", "yd", 0.9144, "yd|yard|yards");
        Add("length", "mi", 1609.344, "mi|mile|miles");
        Add("length", "nmi", 1852, "nmi|nautical mile|nautical miles");
        Add("mass", "mg", 1e-6, "mg|milligram|milligrams");
        Add("mass", "g", 0.001, "g|gram|grams");
        Add("mass", "kg", 1, "kg|kgs|kilo|kilos|kilogram|kilograms");
        Add("mass", "t", 1000, "t|tonne|tonnes");
        Add("mass", "oz", 0.028349523125, "oz|ounce|ounces");
        Add("mass", "lb", 0.45359237, "lb|lbs|pound|pounds");
        Add("mass", "st", 6.35029318, "st|stone");
        Add("temperature", "°C", 1, "c|°c|celsius|degrees c");
        Add("temperature", "°F", 5 / 9.0, "f|°f|fahrenheit|degrees f", -32);
        Add("temperature", "K", 1, "k|kelvin", -273.15);
        Add("volume", "mL", 0.001, "ml|milliliter|milliliters|millilitre|millilitres");
        Add("volume", "L", 1, "l|liter|liters|litre|litres");
        Add("volume", "m³", 1000, "m3|m³|cubic meter|cubic meters|cubic metre|cubic metres");
        Add("volume", "ft³", 28.316846592, "ft3|ft³|cubic foot|cubic feet");
        Add("volume", "US gal", 3.785411784, "gal|gallon|gallons|us gallon|us gallons");
        Add("volume", "UK gal", 4.54609, "uk gallon|uk gallons|imperial gallon|imperial gallons");
        Add("volume", "US cups", 0.2365882365, "us cup|us cups");
        Add("volume", "cups (250 mL)", 0.25, "cup|cups");
        Add("volume", "US fl oz", 0.0295735295625, "fl oz|fluid ounce|fluid ounces");
        Add("area", "mm²", 1e-6, "mm2|mm²|sq mm");
        Add("area", "cm²", 1e-4, "cm2|cm²|sq cm");
        Add("area", "m²", 1, "m2|m²|sqm|sq m|square meter|square meters|square metre|square metres");
        Add("area", "ha", 10000, "ha|hectare|hectares");
        Add("area", "km²", 1e6, "km2|km²|sq km|square kilometer|square kilometers|square kilometre|square kilometres");
        Add("area", "ft²", 0.09290304, "ft2|ft²|sqft|sq ft|square foot|square feet");
        Add("area", "acres", 4046.8564224, "acre|acres");
        Add("speed", "km/h", 1 / 3.6, "km/h|kmh|kph|kmph");
        Add("speed", "mph", 0.44704, "mph");
        Add("speed", "m/s", 1, "m/s|mps");
        Add("speed", "knots", 1852 / 3600.0, "knot|knots|kn|kt");
        Add("time", "ms", 0.001, "ms|millisecond|milliseconds");
        Add("time", "s", 1, "s|sec|secs|second|seconds");
        Add("time", "min", 60, "min|mins|minute|minutes");
        Add("time", "h", 3600, "h|hr|hrs|hour|hours");
        Add("time", "days", 86400, "d|day|days");
        Add("time", "weeks", 604800, "week|weeks");
        Add("data", "B", 1, "byte|bytes");
        Add("data", "KB", 1e3, "kb|kilobyte|kilobytes");
        Add("data", "MB", 1e6, "mb|megabyte|megabytes");
        Add("data", "GB", 1e9, "gb|gigabyte|gigabytes");
        Add("data", "TB", 1e12, "tb|terabyte|terabytes");
        Add("data", "KiB", 1024, "kib");
        Add("data", "MiB", 1048576, "mib");
        Add("data", "GiB", 1073741824, "gib");
        Add("data", "TiB", 1099511627776, "tib");
        Add("pressure", "kPa", 1000, "kpa");
        Add("pressure", "bar", 1e5, "bar");
        Add("pressure", "psi", 6894.757293168, "psi");
        Add("energy", "kJ", 1000, "kj");
        Add("energy", "kcal", 4184, "kcal|calories|cal");
        Add("energy", "kWh", 3.6e6, "kwh");
        Add("power", "kW", 1000, "kw");
        Add("power", "hp", 745.69987158227, "hp|horsepower");
        return all;
    }

    private static readonly Regex Shape = new(@"^\s*(-?[\d][\d,]*(?:\.\d+)?|-?\.\d+)\s*(.+)$", RegexOptions.Compiled);
    private static readonly Regex Joint = new(@"\s+(?:to|in|into|as)\s+|\s*=\s*\??\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The answer ("6.2137 mi") and what was asked ("10 km"), or null when this is not a conversion.</summary>
    public static (string Answer, string Question)? Convert(string query)
    {
        var m = Shape.Match(query);
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return null;
        string rest = m.Groups[2].Value;
        // "in" is also inches: try every place the two units could be parted.
        foreach (Match j in Joint.Matches(rest))
        {
            if (!All.TryGetValue(rest[..j.Index].Trim(), out var from) || !All.TryGetValue(rest[(j.Index + j.Length)..].Trim(), out var to) || from.Kind != to.Kind) continue;
            double value = (n + from.Offset) * from.Factor / to.Factor - to.Offset;
            return ($"{Format(value)} {to.Symbol}", $"{Format(n)} {from.Symbol}");
        }
        return null;
    }

    /// <summary>Four decimals for everyday numbers, and as many as it takes to see anything of a very small one.</summary>
    private static string Format(double v)
    {
        double a = Math.Abs(v);
        if (a == 0) return "0";
        if (a < 0.001 || a >= 1e15) return v.ToString("G5", CultureInfo.CurrentCulture);
        return Math.Round(v, a >= 1000 ? 2 : 4).ToString("#,0.####", CultureInfo.CurrentCulture);
    }
}
