using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>
    /// Nut and washer builder data, for the same sizes as the screw builder. Hex nuts: ISO 4032 (metric) and
    /// ASME B18.6.3 / B18.2.2 (inch); flat washers: ISO 7089 (metric) and SAE (inch). Units: mm or inches.
    /// </summary>
    public static class Nuts
    {
        public sealed class NutSize
        {
            public string Name;                  // same names as Screws ("M3", "#10-32")
            public double D;                     // nominal (nut hole; threads aren't modelled)
            public double NutAF, NutH;           // hex nut across flats, height
            public double WasherID, WasherOD, WasherT;
        }

        public static readonly string[] Types = { "Hex nut", "Flat washer" };

        static NutSize S(string name, double d, double af, double h, double wid, double wod, double wt) =>
            new NutSize { Name = name, D = d, NutAF = af, NutH = h, WasherID = wid, WasherOD = wod, WasherT = wt };

        public static readonly IReadOnlyList<NutSize> Metric = new[]
        {
            S("M2", 2, 4, 1.6, 2.2, 5, 0.3),
            S("M2.5", 2.5, 5, 2, 2.7, 6, 0.5),
            S("M3", 3, 5.5, 2.4, 3.2, 7, 0.5),
            S("M4", 4, 7, 3.2, 4.3, 9, 0.8),
            S("M5", 5, 8, 4.7, 5.3, 10, 1),
            S("M6", 6, 10, 5.2, 6.4, 12, 1.6),
            S("M8", 8, 13, 6.8, 8.4, 16, 1.6),
        };

        public static readonly IReadOnlyList<NutSize> Inch = new[]
        {
            S("#4-40", 0.112, 0.25, 0.094, 0.125, 0.312, 0.032),
            S("#6-32", 0.138, 0.3125, 0.109, 0.156, 0.375, 0.049),
            S("#8-32", 0.164, 0.344, 0.125, 0.188, 0.438, 0.049),
            S("#10-24", 0.19, 0.375, 0.125, 0.219, 0.5, 0.049),
            S("#10-32", 0.19, 0.375, 0.125, 0.219, 0.5, 0.049),
            S("1/4-20", 0.25, 0.4375, 0.219, 0.281, 0.625, 0.065),
            S("5/16-18", 0.3125, 0.5, 0.266, 0.344, 0.688, 0.065),
            S("3/8-16", 0.375, 0.5625, 0.328, 0.406, 0.812, 0.065),
        };

        /// <summary>Global variables for a size.</summary>
        public static Dictionary<string, string> Values(NutSize s, bool metric)
        {
            string Q(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture) + (metric ? " mm" : " in");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["D"] = Q(s.D), ["NutAF"] = Q(s.NutAF), ["NutH"] = Q(s.NutH),
                ["WID"] = Q(s.WasherID), ["WOD"] = Q(s.WasherOD), ["WT"] = Q(s.WasherT),
            };
        }

        /// <summary>"M3 hex nut" / "#10-32 hex nut" / "M3 flat washer" / "#10 flat washer" (washers have no thread).</summary>
        public static string ConfigurationName(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v.Trim() : "";
            var washer = VariantResolver.Same(G("Type"), Types[1]);
            var size = G("Size");
            if (washer && size.StartsWith("#")) size = size.Split('-')[0];         // "#10-32" -> "#10"
            else if (washer && size.Contains("-")) size = size.Split('-')[0];      // "1/4-20" -> "1/4"
            return $"{size} {(washer ? "flat washer" : "hex nut")}";
        }

        public static IEnumerable<string> Names(bool metric) => (metric ? Metric : Inch).Select(s => s.Name);
    }
}
