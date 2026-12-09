using System;
using System.Collections.Generic;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>Shaft builder data: hex and round stock cut to any length.</summary>
    public static class Shafts
    {
        public sealed class Profile
        {
            public string Name;      // shown in the dropdown, e.g. "1/2 in. hex"
            public bool Hex;         // hex (size = across flats) or round (size = diameter)
            public string Size;      // across flats / diameter with its unit, e.g. "0.5 in", "8 mm"
            public string Short;     // for the configuration name / part number, e.g. "1/2 hex"
        }

        public static readonly IReadOnlyList<Profile> Profiles = new[]
        {
            P("1/2 in. hex", true, "0.5 in", "1/2 hex"),
            P("3/8 in. hex", true, "0.375 in", "3/8 hex"),
            P("1/2 in. round", false, "0.5 in", "1/2 round"),
            P("3/8 in. round", false, "0.375 in", "3/8 round"),
            P("1/4 in. round", false, "0.25 in", "1/4 round"),
            P("8 mm round", false, "8 mm", "8mm round"),
            P("6 mm round", false, "6 mm", "6mm round"),
            P("5 mm round", false, "5 mm", "5mm round"),
            P("4 mm round", false, "4 mm", "4mm round"),
        };

        static Profile P(string name, bool hex, string size, string shortName) =>
            new Profile { Name = name, Hex = hex, Size = size, Short = shortName };

        /// <summary>Global variables for a profile: "Type" 1 = hex, 2 = round; "S" = across flats / diameter.</summary>
        public static Dictionary<string, string> Values(Profile p) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Type"] = p.Hex ? "1" : "2",
            ["S"] = p.Size,
        };

        /// <summary>"1/2 hex x 6 in" (also the part number).</summary>
        public static string ConfigurationName(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v.Trim() : "";
            var p = Profiles.FirstOrDefault(x => VariantResolver.Same(x.Name, G("Profile")));
            // the length in the unit it was typed in: "1/2 hex x 6 in", "8mm round x 150 mm"
            var len = Units.TryParse(G("Length"), "in", out var l, out var u) ? $"{VariantResolver.FormatNumber(l)} {u}" : G("Length");
            return $"{p?.Short ?? G("Profile")} x {len}";
        }
    }
}
