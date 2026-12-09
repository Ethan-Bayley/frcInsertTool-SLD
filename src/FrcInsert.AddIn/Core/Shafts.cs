using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>Shaft builder data: hex and round stock cut to any length, with optional tapped / bolted ends.</summary>
    public static class Shafts
    {
        public sealed class Profile
        {
            public string Name;      // shown in the dropdown, e.g. "1/2 in. hex"
            public bool Hex;         // hex (size = across flats) or round (size = diameter)
            public string Size;      // across flats / diameter with its unit, e.g. "0.5 in", "8 mm"
            public string Short;     // for the configuration name / part number, e.g. "1/2 hex"
            public string Thread;    // the end tap and its retaining bolt: a metric screw builder size, e.g. "M6", "M4"
            public double TapDrill, TapDepth;   // mm
        }

        public static readonly IReadOnlyList<Profile> Profiles = new[]
        {
            P("1/2 in. hex", true, "0.5 in", "1/2 hex", "M6", 5.0, 12),
            P("3/8 in. hex", true, "0.375 in", "3/8 hex", "M5", 4.2, 10),
            P("1/2 in. round", false, "0.5 in", "1/2 round", "M6", 5.0, 12),
            P("3/8 in. round", false, "0.375 in", "3/8 round", "M5", 4.2, 10),
            P("1/4 in. round", false, "0.25 in", "1/4 round", "M3", 2.5, 6),
            P("8 mm round", false, "8 mm", "8mm round", "M4", 3.3, 8),
            P("6 mm round", false, "6 mm", "6mm round", "M3", 2.5, 6),
            P("5 mm round", false, "5 mm", "5mm round", "M2.5", 2.05, 5),
            P("4 mm round", false, "4 mm", "4mm round", "M2", 1.6, 4),
        };

        /// <summary>What's on each end of the shaft.</summary>
        public static readonly string[] Ends = { "Plain", "Tapped hole", "Bolt + washer" };
        static readonly string[] EndShort = { "", "T", "B" };

        static Profile P(string name, bool hex, string size, string shortName, string thread, double drill, double depth) =>
            new Profile { Name = name, Hex = hex, Size = size, Short = shortName, Thread = thread, TapDrill = drill, TapDepth = depth };

        /// <summary>
        /// Global variables for a profile: "Type" 1 = hex, 2 = round; "S" = across flats / diameter; the end tap
        /// ("TapD", "TapDepth") and the retaining button-head bolt and flat washer from the screw / washer tables.
        /// </summary>
        public static Dictionary<string, string> Values(Profile p)
        {
            var metric = p.Thread.StartsWith("M");
            string Q(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture) + (metric ? " mm" : " in");
            var screw = (metric ? Screws.Metric : Screws.Inch).First(s => s.Name == p.Thread);
            var washer = (metric ? Nuts.Metric : Nuts.Inch).First(s => s.Name == p.Thread);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Type"] = p.Hex ? "1" : "2",
                ["S"] = p.Size,
                ["TapD"] = Q(p.TapDrill), ["TapDepth"] = Q(p.TapDepth),
                ["HeadD"] = Q(screw.BtnD), ["HeadH"] = Q(screw.BtnH),
                ["WasherOD"] = Q(washer.WasherOD), ["WasherT"] = Q(washer.WasherT),
            };
        }

        /// <summary>End option -> its global variable ("End1" / "End2": 0 plain, 1 tapped, 2 bolt + washer).</summary>
        public static Dictionary<string, string> EndValues(string variable, int index) =>
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [variable] = index.ToString(CultureInfo.InvariantCulture) };

        /// <summary>"1/2 hex x 6 in", or with ends "1/2 hex x 6 in T-B" (also the part number).</summary>
        public static string ConfigurationName(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v.Trim() : "";
            var p = Profiles.FirstOrDefault(x => VariantResolver.Same(x.Name, G("Profile")));
            // always in the length parameter's own unit (inches), so "6 in" and "152.4 mm" are the same configuration
            // whichever unit the boxes show
            var len = Units.TryParse(G("Length"), "in", out var l, out var u) ? $"{VariantResolver.FormatNumber(Units.Convert(l, u, "in"))} in" : G("Length");
            int E(string k) { var i = Array.FindIndex(Ends, e => VariantResolver.Same(e, G(k))); return i < 0 ? 0 : i; }
            int e1 = E("End1"), e2 = E("End2");
            var ends = e1 == 0 && e2 == 0 ? "" : $" {(e1 == 0 ? "P" : EndShort[e1])}-{(e2 == 0 ? "P" : EndShort[e2])}";
            return $"{p?.Short ?? G("Profile")} x {len}{ends}";
        }
    }
}
