using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FrcInsert.Core
{
    /// <summary>
    /// Length units for number boxes: what a value typed with or without a unit means, and conversions.
    /// "25.4", "25.4mm", "1in", "1 in", "1\"", "1/2in", "1 1/2\"", "2.5cm", "0.1m", "1ft", "3'" and sums like
    /// "19*2", "1in + 5mm" or "(100 - 2*3.5)/2" all work; a number without a unit is in the box's unit.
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

        /// <summary>
        /// Works out what was typed in a box whose unit is <paramref name="boxUnit"/>: a number or a sum with + - * / and
        /// brackets. Returns the value in <paramref name="unit"/>: the one the person typed if they typed exactly one,
        /// else the box's. False when it isn't a sum yet (still being typed), or makes no sense ("2in * 3in", "1/0").
        /// </summary>
        public static bool TryParse(string text, string boxUnit, out double value, out string unit)
        {
            value = 0; unit = Length(boxUnit) ?? boxUnit;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (!new Sum(text, boxUnit).TryRun(out var q)) return false;
            value = q.Value;
            unit = q.Unit ?? unit;
            return true;
        }

        /// <summary>A number in a sum: a length in <see cref="Unit"/>, or a plain number when that is null.</summary>
        struct Quantity
        {
            public double Value;
            public string Unit;
            public Quantity(double value, string unit) { Value = value; Unit = unit; }
            public double In(string unit) => Unit == unit ? Value : Convert(Value, Unit, unit);
        }

        /// <summary>
        /// The calculator behind the number boxes. A plain number times or over a length scales it ("2 * 1in" is 2 in);
        /// added to a length, it is in the box's unit ("1in + 5" in a mm box is 30.4 mm).
        /// </summary>
        sealed class Sum
        {
            static readonly Regex Number = new Regex("\\G(?:(?<whole>\\d+)\\s+(?<top>\\d+)\\s*/\\s*(?<bottom>\\d+)|(?<num>\\d+\\.?\\d*|\\.\\d+))");
            static readonly Regex UnitText = new Regex("\\G(?:mm|cm|m|inches|inch|in|feet|foot|ft|\"|″|''|'|′)(?!(?!x)[a-z])", RegexOptions.IgnoreCase);

            readonly string _s, _box, _boxUnit;
            int _i, _depth;

            public Sum(string text, string boxUnit) { _s = text.Trim(); _box = Length(boxUnit); _boxUnit = (boxUnit ?? "").Trim(); }

            public bool TryRun(out Quantity q)
            {
                if (_s.StartsWith("=")) _i = 1;                  // as in a spreadsheet
                if (!Add(out q)) return false;
                Space();
                return _i == _s.Length && !double.IsNaN(q.Value) && !double.IsInfinity(q.Value);
            }

            void Space() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

            bool Take(string anyOf, out char c)
            {
                Space();
                c = _i < _s.Length ? _s[_i] : '\0';
                if (c == '\0' || anyOf.IndexOf(c) < 0) return false;
                _i++;
                return true;
            }

            bool Add(out Quantity left)
            {
                if (!Multiply(out left)) return false;
                while (Take("+-−", out var op))
                {
                    if (!Multiply(out var right)) return false;
                    var sign = op == '+' ? 1 : -1;
                    if (left.Unit == right.Unit) { left.Value += sign * right.Value; continue; }
                    if (_box == null && (left.Unit == null || right.Unit == null)) return false;      // "5 teeth + 1in"
                    var unit = _box ?? left.Unit;
                    double InBox(Quantity x) => x.Unit == null ? x.Value : x.In(unit);
                    left = new Quantity(InBox(left) + sign * InBox(right), unit);
                }
                return true;
            }

            bool Multiply(out Quantity left)
            {
                if (!Signed(out left)) return false;
                while (Take("*/xX×÷", out var op))
                {
                    if (!Signed(out var right)) return false;
                    if (op != '/' && op != '÷')
                    {
                        if (left.Unit != null && right.Unit != null) return false;                    // an area
                        left = new Quantity(left.Value * right.Value, left.Unit ?? right.Unit);
                    }
                    else if (right.Value == 0) return false;
                    else if (left.Unit != null && right.Unit != null) left = new Quantity(left.In(right.Unit) / right.Value, null);
                    else left = new Quantity(left.Value / right.Value, left.Unit ?? right.Unit);      // "1/2in" is half an inch
                }
                return true;
            }

            bool Signed(out Quantity q)
            {
                var negative = false;
                while (Take("+-−", out var sign)) negative ^= sign != '+';
                if (!Single(out q)) return false;
                if (negative) q.Value = -q.Value;
                return true;
            }

            bool Single(out Quantity q)
            {
                q = default(Quantity);
                if (Take("(", out _))
                {
                    if (++_depth > 50 || !Add(out q) || !Take(")", out _)) return false;
                    _depth--;
                }
                else
                {
                    Space();
                    var m = Number.Match(_s, _i);
                    if (!m.Success) return false;
                    double D(string group) => double.Parse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    if (m.Groups["num"].Success) q.Value = D("num");
                    else if (D("bottom") == 0) return false;
                    else q.Value = D("whole") + D("top") / D("bottom");                                // 1 1/2
                    _i += m.Length;
                }
                Space();
                var u = UnitText.Match(_s, _i);
                if (u.Success)
                {
                    if (q.Unit != null) return false;                                                 // "(1in) mm"
                    q.Unit = Length(u.Value);
                    _i += u.Length;
                }
                else if (_box == null && _boxUnit.Length > 0 && string.Compare(_s, _i, _boxUnit, 0, _boxUnit.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    _i += _boxUnit.Length;                                                            // "45 deg" in a degrees box
                return true;
            }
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

        /// <summary>The same for a box that isn't a length (teeth, degrees): "19*2" -> "38". Null if it isn't a number.</summary>
        public static string NormaliseNumber(string text, string boxUnit)
        {
            if (IsLength(boxUnit) || !TryParse(text, boxUnit, out var v, out var u) || IsLength(u)) return null;
            return (v.ToString("0.######", CultureInfo.InvariantCulture) + " " + boxUnit).Trim();
        }

        /// <summary>"25.4 mm", "1 in": a value for showing in a box.</summary>
        public static string Format(double value, string unit) =>
            value.ToString(Length(unit) == "in" || Length(unit) == "ft" ? "0.####" : "0.###", CultureInfo.InvariantCulture) +
            (string.IsNullOrEmpty(unit) ? "" : " " + unit);
    }
}
