using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>Shaft builder data: hex and round stock of any size, cut to any length, with optional tapped / bolted ends.</summary>
    public static class Shafts
    {
        public const string Hex = "Hex", Round = "Round";
        public const double MinSize = 1, MaxSize = 150;      // mm

        public sealed class Profile
        {
            public bool IsHex;       // hex (size = across flats) or round (size = diameter)
            public double Size;      // across flats / diameter, mm
            public string Short;     // for the configuration name / part number, e.g. "1/2 hex", "8mm round"
            public bool Inch;        // an inch size (1/2, 3/8 ...): the length in its name is in inches too
            public string Thread;    // the end tap and its retaining bolt: a metric screw builder size, e.g. "M6", "M4"
            public double TapDrill, TapDepth;   // mm
        }

        /// <summary>Sizes offered in the box's list; any other can be typed.</summary>
        public static List<string> CommonSizes(bool hex) => hex
            ? new List<string> { "1/4 in", "5/16 in", "3/8 in", "1/2 in", "3/4 in", "5 mm", "6 mm", "8 mm", "10 mm", "12 mm" }
            : new List<string> { "1/4 in", "3/8 in", "1/2 in", "3/4 in", "1 in", "3 mm", "4 mm", "5 mm", "6 mm", "8 mm", "10 mm", "12 mm", "16 mm" };

        /// <summary>What's on each end of the shaft.</summary>
        public static readonly string[] Ends = { "Plain", "Tapped hole", "Bolt + washer" };
        static readonly string[] EndShort = { "", "T", "B" };

        // the biggest end thread that leaves a sensible wall: shaft size from (mm), thread, tap drill, tap depth
        static readonly (double from, string thread, double drill, double depth)[] Taps =
        {
            (12, "M6", 5.0, 12), (9, "M5", 4.2, 10), (7.5, "M4", 3.3, 8), (5.9, "M3", 2.5, 6), (4.9, "M2.5", 2.05, 5), (0, "M2", 1.6, 4),
        };
        /// <summary>Thinner shafts than this (mm) can't have a tapped end.</summary>
        public const double MinTapped = 3;

        public static Profile Make(bool hex, double mm)
        {
            var tap = Taps.First(t => mm >= t.from);
            var name = SizeName(mm, out var inch);
            return new Profile
            {
                IsHex = hex, Size = mm, Inch = inch, Short = name + (hex ? " hex" : " round"),
                Thread = tap.thread, TapDrill = tap.drill, TapDepth = tap.depth,
            };
        }

        /// <summary>The shaft a selection describes, or null while its size isn't a number.</summary>
        public static Profile From(IDictionary<string, string> sel)
        {
            if (!sel.TryGetValue("Shape", out var shape) || !sel.TryGetValue("Size", out var s)) return null;
            if (!Units.TryParse(s, "mm", out var v, out var u)) return null;
            var mm = Units.Convert(v, u, "mm");
            return mm > 0 ? Make(VariantResolver.Same(shape, Hex), mm) : null;
        }

        /// <summary>12.7 -> "1/2", 25.4 -> "1in", 8 -> "8mm": the same name whichever unit it was typed in.</summary>
        static string SizeName(double mm, out bool inch)
        {
            var n = (int)Math.Round(mm / 25.4 * 64);             // in 64ths of an inch
            inch = n > 0 && Math.Abs(n / 64.0 * 25.4 - mm) < 0.002;
            if (!inch) return mm.ToString("0.###", CultureInfo.InvariantCulture) + "mm";
            int whole = n / 64, num = n % 64, den = 64;
            if (num == 0) return whole + "in";
            while (num % 2 == 0) { num /= 2; den /= 2; }
            return whole == 0 ? $"{num}/{den}" : $"{whole}-{num}/{den}in";
        }

        /// <summary>
        /// Global variables that follow from the size: the end tap ("TapD", "TapDepth") and the retaining button-head
        /// bolt and flat washer from the screw / washer tables.
        /// </summary>
        public static Dictionary<string, string> EndSizes(Profile p)
        {
            string Q(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture) + " mm";
            var screw = Screws.Metric.First(s => s.Name == p.Thread);
            var washer = Nuts.Metric.First(s => s.Name == p.Thread);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TapD"] = Q(p.TapDrill), ["TapDepth"] = Q(p.TapDepth),
                ["HeadD"] = Q(screw.BtnD), ["HeadH"] = Q(screw.BtnH),
                ["WasherOD"] = Q(washer.WasherOD), ["WasherT"] = Q(washer.WasherT),
            };
        }

        /// <summary>End option -> its global variable ("End1" / "End2": 0 plain, 1 tapped, 2 bolt + washer).</summary>
        public static Dictionary<string, string> EndValues(string variable, int index) =>
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [variable] = index.ToString(CultureInfo.InvariantCulture) };

        static int End(IDictionary<string, string> sel, string key) =>
            Math.Max(0, Array.FindIndex(Ends, e => sel.TryGetValue(key, out var v) && VariantResolver.Same(e, v)));

        public static string Validate(IDictionary<string, string> sel)
        {
            var p = From(sel);
            return p != null && p.Size < MinTapped - 1e-9 && (End(sel, "End1") > 0 || End(sel, "End2") > 0)
                ? $"A {p.Short} shaft is too thin for a tapped end: set both ends to Plain." : null;
        }

        /// <summary>"1/2 hex x 6 in", "8mm round x 123 mm", or with ends "1/2 hex x 6 in T-B" (also the part number).</summary>
        public static string ConfigurationName(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v.Trim() : "";
            var p = From(sel);
            // in the unit the shaft's size is in, whichever unit was typed, so "6 in" and "152.4 mm" of 1/2 hex are the
            // same configuration and an 8 mm shaft reads in mm
            var unit = p?.Inch == false ? "mm" : "in";
            var len = Units.TryParse(G("Length"), "in", out var l, out var u) ? $"{VariantResolver.FormatNumber(Units.Convert(l, u, unit))} {unit}" : G("Length");
            int e1 = End(sel, "End1"), e2 = End(sel, "End2");
            var ends = e1 == 0 && e2 == 0 ? "" : $" {(e1 == 0 ? "P" : EndShort[e1])}-{(e2 == 0 ? "P" : EndShort[e2])}";
            return $"{p?.Short ?? G("Size")} x {len}{ends}";
        }

        /// <summary>Values saved in a component when shape and size were one list ("Profile": "1/2 in. hex", "8 mm round").</summary>
        public static void Upgrade(IDictionary<string, string> values)
        {
            if (!values.TryGetValue("Profile", out var old)) return;
            values.Remove("Profile");
            var hex = old.EndsWith("hex", StringComparison.OrdinalIgnoreCase);
            values["Shape"] = hex ? Hex : Round;
            values["Size"] = old.Replace("hex", "").Replace("round", "").Replace(".", "").Trim();
        }
    }
}
