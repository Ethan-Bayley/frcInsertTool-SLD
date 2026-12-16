using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FrcInsert.Core
{
    /// <summary>What a search finds and which option it means: shared by the panel and the command-line tool.</summary>
    public static class PartSearch
    {
        static string[] Words(string text) =>
            (text ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Parts that contain every word, builders that the text fills in first, then by name.</summary>
        public static List<CatalogPart> Find(IEnumerable<CatalogPart> parts, string text) =>
            parts.Where(p => Matches(p, text))
                 .OrderBy(p => p.Builtin != null && Builder(p, text) != null ? 0 : 1)
                 .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

        public static bool Matches(CatalogPart p, string text)
        {
            var s = p.SearchText;
            return Words(text).All(s.Contains) || Builder(p, text) != null;
        }

        /// <summary>
        /// The option that best matches the search ("x60" in a page of Kraken parts, "24t" in a pulley table), so
        /// opening or inserting a result picks it instead of the first option. Null when the search says nothing about it.
        /// </summary>
        public static IDictionary<string, string> Selection(CatalogPart p, string text)
        {
            var builder = Builder(p, text);
            if (builder != null) return builder;
            var words = Words(text);
            if (words.Length == 0 || p.Mode != PartMode.Variants || p.Variants.Count < 2) return null;
            CatalogVariant best = null;
            var bestScore = 0;
            foreach (var v in p.Variants)
            {
                var s = string.Join(" ", v.Values.Values.Concat(new[] { v.PartNo ?? "" })).ToLowerInvariant();
                var score = words.Count(s.Contains);
                if (score > bestScore) { best = v; bestScore = score; }
            }
            return best == null ? null : new Dictionary<string, string>(best.Values, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A bearing code ("6205ZZ") or metric screw ("M5x12") typed in search: that builder, already filled in.</summary>
        static IDictionary<string, string> Builder(CatalogPart p, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length < 2 || p.Builtin == null) return null;
            if (p.Builtin == "bearing")
            {
                var m = Bearings.Parse(text);
                return m == null ? null : Bearings.ToSelection(m.Spec, m.Code);
            }
            if (p.Builtin == "screw-metric")
            {
                var m = Regex.Match(text, "^(M\\d+(?:\\.\\d+)?)\\s*[x×]\\s*(\\d+(?:\\.\\d+)?)$", RegexOptions.IgnoreCase);
                var size = m.Success ? p.Parameters.FirstOrDefault(x => x.Key == "Size")?.Options
                    .FirstOrDefault(o => o.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) : null;
                if (size == null) return null;
                var sel = VariantResolver.DefaultSelection(p);
                sel["Size"] = size;
                sel["Length"] = m.Groups[2].Value;
                return sel;
            }
            return null;
        }

        /// <summary>
        /// A complete selection from only some picks (by option key or label), the way the part page fills in the rest:
        /// numbers are tidied ("19*2" in a mm box is 38 mm), and for vendor parts the first option that has every pick.
        /// Throws FormatException, saying what can be chosen, when a pick makes no sense.
        /// </summary>
        public static Dictionary<string, string> Complete(CatalogPart part, IDictionary<string, string> picks, string partNo = null)
        {
            var sel = VariantResolver.DefaultSelection(part);
            if (!string.IsNullOrEmpty(partNo))
            {
                var v = part.Variants.FirstOrDefault(x => VariantResolver.Same(x.PartNo, partNo))
                        ?? throw new FormatException($"{part.Name} has no part number {partNo}.");
                foreach (var kv in v.Values) sel[kv.Key] = kv.Value;
            }
            var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pick in picks)
            {
                var prm = part.Parameters.FirstOrDefault(p => VariantResolver.Same(p.Key, pick.Key))
                          ?? part.Parameters.FirstOrDefault(p => VariantResolver.Same(p.Label, pick.Key))
                          ?? part.Parameters.FirstOrDefault(p => p.LabelFor != null && VariantResolver.Same(p.LabelFor(sel), pick.Key));
                var keys = part.Parameters.Select(p => p.Key)
                    .Concat(part.Variants.SelectMany(v => v.Values.Keys)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var key = prm?.Key ?? keys.FirstOrDefault(k => VariantResolver.Same(k, pick.Key))
                          ?? throw new FormatException(keys.Count == 0 ? $"{part.Name} has no options."
                              : $"{part.Name} has no option \"{pick.Key}\". It has: {string.Join(", ", keys)}.");
                var value = (pick.Value ?? "").Trim();
                if (prm?.IsNumeric == true) value = Units.Normalise(value, prm.Unit) ?? Units.NormaliseNumber(value, prm.Unit) ?? value;
                else
                {
                    var all = prm?.Options.Count > 0 ? prm.Options
                        : part.Variants.Select(v => v.Values.TryGetValue(key, out var x) ? x : null).Where(x => x != null).Distinct().ToList();
                    if (all.Count > 0)
                        value = all.FirstOrDefault(o => VariantResolver.OptionMatches(o, value))
                                ?? throw new FormatException($"{key}: \"{value}\" isn't one of {string.Join(", ", all.Take(40))}{(all.Count > 40 ? ", ..." : "")}.");
                }
                chosen[key] = sel[key] = value;
            }
            // the other options follow the picks, like changing one drop-down on the part page
            if (part.Mode == PartMode.Variants && part.Cut == null && chosen.Count > 0 && VariantResolver.FindVariant(part, sel) == null)
            {
                var fits = part.Variants
                    .Where(v => chosen.All(c => !v.Values.TryGetValue(c.Key, out var x) || VariantResolver.Same(x, c.Value)))
                    .OrderByDescending(v => v.Values.Count(kv => sel.TryGetValue(kv.Key, out var x) && VariantResolver.Same(x, kv.Value)))
                    .FirstOrDefault() ?? throw new FormatException($"{part.Name} isn't made with {VariantResolver.Summary(chosen)}.");
                foreach (var kv in fits.Values) sel[kv.Key] = kv.Value;
            }
            if (part.Builtin == "bearing") sel = Bearing(chosen, sel);
            var problem = VariantResolver.Validate(part, sel);
            if (problem != null) throw new FormatException(problem);
            return sel;
        }

        /// <summary>
        /// The bearing builder keeps plain millimetres and a code that matches its sizes: a code alone fills in the
        /// sizes, sizes alone make a custom bearing.
        /// </summary>
        static Dictionary<string, string> Bearing(Dictionary<string, string> chosen, Dictionary<string, string> sel)
        {
            if (chosen.TryGetValue("Code", out var code) && code != "")
            {
                var m = Bearings.Parse(code) ?? throw new FormatException($"\"{code}\" isn't a bearing code the builder knows. Give ID, OD and Width instead.");
                sel = Bearings.ToSelection(m.Spec, m.Code);
                foreach (var kv in chosen) if (kv.Key != "Code") sel[kv.Key] = kv.Value;
            }
            foreach (var key in new[] { "ID", "OD", "Width", "FlangeOD", "FlangeWidth" })
            {
                if (!Units.TryParse(sel[key], "mm", out var v, out var u)) throw new FormatException($"{key}: enter a number (e.g. 8 mm).");
                sel[key] = VariantResolver.FormatNumber(Units.Convert(v, u, "mm"));
            }
            // the default flange is for a 608; a bigger bearing without one given gets a lip that fits
            var spec = Bearings.FromSelection(sel);
            if (!chosen.ContainsKey("FlangeOD") && spec.FlangeOD <= spec.OD + 0.2) spec.FlangeOD = spec.OD + 3;
            if (!chosen.ContainsKey("FlangeWidth") && spec.FlangeWidth >= spec.Width) spec.FlangeWidth = spec.Width * 0.25;
            return Bearings.ToSelection(spec, Bearings.CodeFor(sel["Code"], spec));
        }
    }
}
