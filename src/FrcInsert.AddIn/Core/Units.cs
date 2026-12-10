using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FrcInsert.Core
{
    /// <summary>
    /// Length units for number boxes: what a value typed with or without a unit means, and conversions.
    /// "25.4", "25.4mm", "1in", "1 in", "1\"", "1/2in", "1 1/2\"", "2.5cm", "0.1m", "1ft", "3'" and sums like
    /// "1in + 5mm" all work; a number without a unit is in the box's unit.
    /// </summary>
    public static class Units
    {
        /// <summary>The unit number boxes show by default: "mm" (metric, the default) or "in". Set from Settings.</summary>
        public static string Preferred { get; set; } = "mm";

        public static bool PreferMetric => !string.Equals(Preferred, "in", StringComparison.OrdinalIgnoreCase);

        /// <summary>Canonical length unit ("mm", "cm", "m", "in", "ft") or null if <paramref name="unit"/> isn't a length.</summary>
        public static string Length(string unit)
        {
            switch ((unit ?? "").Trim().ToLowerInvariant())
            {
                case "mm": case "millimeter": case "millimeters": case "millimetre": case "millimetres": return "mm";
                case "cm": case "centimeter": case "centimetre": return "cm";
                case "m": case "meter": case "meters": case "metre": case "metres": return "m";
                case "in": case "inch": case "inches": case "\"": case "″": case "''": return "in";
                case "ft": case "foot": case "feet": case "'": case "′": return "ft";
                default: return null;
            }
        }

        public static bool IsLength(string unit) => Length(unit) != null;

        static double MetresPer(string unit)
        {
            switch (Length(unit))
            {
                case "mm": return 0.001;
                case "cm": return 0.01;
                case "m": return 1;
                case "in": return 0.0254;
                case "ft": return 0.3048;
                default: throw new ArgumentException($"'{unit}' isn't a length unit");
            }
        }

        public static double Convert(double value, string from, string to) => value * MetresPer(from) / MetresPer(to);

        // one term: a number (1, 1.5, .5, 1/2, 1 1/2) and an optional unit
        static readonly Regex Term = new Regex(
            "^\\s*(?<num>(?:\\d+\\s+\\d+/\\d+)|(?:\\d+/\\d+)|(?:\\d*\\.?\\d+))\\s*(?<unit>mm|cm|m|in|inch|inches|ft|feet|foot|\"|″|''|'|′)?\\s*$",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// Parses a length typed in a box whose unit is <paramref name="boxUnit"/>. Returns the value in
        /// <paramref name="unit"/>: the one the person typed if they typed exactly one, else the box's.
        /// </summary>
        public static bool TryParse(string text, string boxUnit, out double value, out string unit)
        {
            value = 0; unit = Length(boxUnit) ?? boxUnit;
            if (string.IsNullOrWhiteSpace(text)) return false;
            // split "1in + 5mm - 2mm" into signed terms
            var terms = Regex.Split(text.Trim(), "(?<=[0-9a-zA-Z\"'′″])\\s*(?=[+-])");
            double metres = 0;
            string onlyUnit = null;
            var mixed = false;
            foreach (var raw in terms)
            {
                var t = raw.Trim();
                var sign = 1.0;
                if (t.StartsWith("+")) t = t.Substring(1);
                else if (t.StartsWith("-")) { sign = -1; t = t.Substring(1); }
                var m = Term.Match(t);
                if (!m.Success || !TryNumber(m.Groups["num"].Value, out var n)) return false;
                var u = m.Groups["unit"].Success ? Length(m.Groups["unit"].Value) : null;
                if (u == null && !IsLength(boxUnit))
                {
                    if (terms.Length > 1) return false;   // sums only make sense for lengths
                    value = sign * n;
                    return true;
                }
                var termUnit = u ?? Length(boxUnit);
                if (onlyUnit == null) onlyUnit = termUnit; else if (onlyUnit != termUnit) mixed = true;
                metres += sign * n * MetresPer(termUnit);
            }
            unit = !mixed && onlyUnit != null ? onlyUnit : Length(boxUnit) ?? "mm";
            value = metres / MetresPer(unit);
            return true;
        }

        static bool TryNumber(string s, out double v)
        {
            s = s.Trim();
            var mixed = Regex.Match(s, "^(\\d+)\\s+(\\d+)/(\\d+)$");
            if (mixed.Success)
            {
                v = double.Parse(mixed.Groups[1].Value, CultureInfo.InvariantCulture) +
                    double.Parse(mixed.Groups[2].Value, CultureInfo.InvariantCulture) / double.Parse(mixed.Groups[3].Value, CultureInfo.InvariantCulture);
                return true;
            }
            var frac = Regex.Match(s, "^(\\d+)/(\\d+)$");
            if (frac.Success)
            {
                var d = double.Parse(frac.Groups[2].Value, CultureInfo.InvariantCulture);
                v = d == 0 ? 0 : double.Parse(frac.Groups[1].Value, CultureInfo.InvariantCulture) / d;
                return d != 0;
            }
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        /// <summary>
        /// What a length box holds, as one value: "1in" -> "1 in", "25" in a mm box -> "25 mm", a sum like "1in + 5" in a
        /// mm box -> "30.4 mm". Null when it isn't a length yet (still being typed). Everything that reads the box
        /// (preview, insert, tidy on leaving) then agrees on what a bare number in a sum means.
        /// </summary>
        public static string Normalise(string text, string boxUnit)
        {
            if (!IsLength(boxUnit) || !TryParse(text, boxUnit, out var v, out var u)) return null;
            return v.ToString("0.######", CultureInfo.InvariantCulture) + " " + u;
        }

        /// <summary>"25.4 mm", "1 in": a value for showing in a box.</summary>
        public static string Format(double value, string unit) =>
            value.ToString(Length(unit) == "in" || Length(unit) == "ft" ? "0.####" : "0.###", CultureInfo.InvariantCulture) +
            (string.IsNullOrEmpty(unit) ? "" : " " + unit);
    }
}
