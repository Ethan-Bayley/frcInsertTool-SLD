using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>One screw size: shank and the three head styles. Millimetres for metric, inches for inch.</summary>
    public sealed class ScrewSize
    {
        public string Name;                 // "M3", "#10-32", "1/4-20"
        public double D;                    // nominal diameter
        public double CapD, CapH, CapHex;   // socket head cap screw (ISO 4762 / ASME B18.3)
        public double BtnD, BtnH, BtnHex;   // button head (ISO 7380 / ASME B18.3)
        public double FlatD, FlatHex;       // flat head countersunk (ISO 10642 90° / ASME 82°)
    }

    /// <summary>
    /// Screw builder data. Nominal catalogue sizes (good for CAD, not for checking tolerances).
    /// Two built-in parts use it: "Screw (metric)" and "Screw (inch)".
    /// </summary>
    public static class Screws
    {
        public static readonly string[] Types = { "Socket head (SHCS)", "Button head (BHCS)", "Countersunk (FHCS)" };
        static readonly string[] Abbr = { "SHCS", "BHCS", "FHCS" };

        public static readonly IReadOnlyList<ScrewSize> Metric = new[]
        {
            S("M2",   2,   3.8, 2,   1.5,  3.5, 1.3,  1.3, 4.4,   1.3),
            S("M2.5", 2.5, 4.5, 2.5, 2,    4.7, 1.5,  1.5, 5.5,   1.5),
            S("M3",   3,   5.5, 3,   2.5,  5.7, 1.65, 2,   6.72,  2),
            S("M4",   4,   7,   4,   3,    7.6, 2.2,  2.5, 8.96,  2.5),
            S("M5",   5,   8.5, 5,   4,    9.5, 2.75, 3,   11.2,  3),
            S("M6",   6,   10,  6,   5,    10.5, 3.3, 4,   13.44, 4),
            S("M8",   8,   13,  8,   6,    14,  4.4,  5,   17.92, 5),
        };

        public static readonly IReadOnlyList<ScrewSize> Inch = new[]
        {
            S("#4-40",   0.112,  0.183,  0.112,  0.09375,  0.213, 0.064, 0.0625,   0.225, 0.0625),
            S("#6-32",   0.138,  0.226,  0.138,  0.109375, 0.262, 0.075, 0.078125, 0.279, 0.078125),
            S("#8-32",   0.164,  0.270,  0.164,  0.140625, 0.312, 0.087, 0.09375,  0.332, 0.09375),
            S("#10-24",  0.190,  0.312,  0.190,  0.15625,  0.348, 0.096, 0.125,    0.385, 0.125),
            S("#10-32",  0.190,  0.312,  0.190,  0.15625,  0.348, 0.096, 0.125,    0.385, 0.125),
            S("1/4-20",  0.25,   0.375,  0.25,   0.1875,   0.437, 0.132, 0.15625,  0.507, 0.15625),
            S("5/16-18", 0.3125, 0.469,  0.3125, 0.25,     0.547, 0.161, 0.1875,   0.635, 0.1875),
            S("3/8-16",  0.375,  0.5625, 0.375,  0.3125,   0.656, 0.190, 0.21875,  0.762, 0.21875),
        };

        static ScrewSize S(string n, double d, double cd, double ch, double cx, double bd, double bh, double bx, double fd, double fx) =>
            new ScrewSize { Name = n, D = d, CapD = cd, CapH = ch, CapHex = cx, BtnD = bd, BtnH = bh, BtnHex = bx, FlatD = fd, FlatHex = fx };

        /// <summary>Countersink half angle: 45° (ISO 90°) metric, 41° (82°) inch.</summary>
        public static double CountersinkHalfAngle(bool metric) => metric ? 45 : 41;

        /// <summary>Flat head height so the cone meets the shank exactly.</summary>
        public static double FlatHeadHeight(ScrewSize s, bool metric) =>
            (s.FlatD - s.D) / 2 / Math.Tan(CountersinkHalfAngle(metric) * Math.PI / 180);

        /// <summary>Global variable values for a size, e.g. {"D": "3 mm", "CapD": "5.5 mm", ...}.</summary>
        public static Dictionary<string, string> Values(ScrewSize s, bool metric)
        {
            string Q(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture) + (metric ? " mm" : " in");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["D"] = Q(s.D),
                ["CapD"] = Q(s.CapD), ["CapH"] = Q(s.CapH), ["CapHex"] = Q(s.CapHex),
                ["BtnD"] = Q(s.BtnD), ["BtnH"] = Q(s.BtnH), ["BtnHex"] = Q(s.BtnHex),
                ["FlatD"] = Q(s.FlatD), ["FlatH"] = Q(FlatHeadHeight(s, metric)), ["FlatHex"] = Q(s.FlatHex),
            };
        }

        /// <summary>"M3x10 SHCS" / "#10-32 x 0.5 BHCS".</summary>
        public static string ConfigurationName(IDictionary<string, string> sel, bool metric)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v.Trim() : "";
            var type = Array.FindIndex(Types, t => VariantResolver.Same(t, G("Type")));
            var abbr = type >= 0 ? Abbr[type] : "SHCS";
            // screw lengths are named in the screw's own unit (M3x10, #10-32 x 0.5) whatever unit was typed
            var native = metric ? "mm" : "in";
            var len = Units.TryParse(G("Length"), native, out var l, out var lu) ? VariantResolver.FormatNumber(Units.Convert(l, lu, native)) : G("Length");
            return metric ? $"{G("Size")}x{len} {abbr}" : $"{G("Size")} x {len} {abbr}";
        }
    }
}
