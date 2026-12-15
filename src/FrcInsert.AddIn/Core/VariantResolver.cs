using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FrcInsert.Core
{
    /// <summary>
    /// Works out which option values are valid given the user's current picks, and which
    /// variant (file) a full selection maps to. Pure logic: no SolidWorks, no UI.
    /// </summary>
    public static class VariantResolver
    {
        public static bool Same(string a, string b) =>
            string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>Like <see cref="Same"/>, but "0.125in" also matches the option "0.125 in".</summary>
        public static bool OptionMatches(string option, string value)
        {
            if (Same(option, value)) return true;
            var a = ParseQuantity(option);
            var b = ParseQuantity(value);
            return a != null && b != null && a.Value.rhs == b.Value.rhs;
        }

        /// <summary>Default selection: first variant's values, or each parameter's default.</summary>
        public static Dictionary<string, string> DefaultSelection(CatalogPart part)
        {
            var sel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (part.Mode == PartMode.Variants && part.Cut == null)
            {
                var first = part.Variants.FirstOrDefault();
                if (first != null) foreach (var kv in first.Values) sel[kv.Key] = kv.Value;
                return sel;
            }
            foreach (var p in part.Parameters)
            {
                if (p.IsNumeric) sel[p.Key] = FormatNumber(p.Default ?? p.Min ?? 1);
                else if (p.Type == ParamType.Boolean && p.DefaultOption == null) sel[p.Key] = "false";
                else sel[p.Key] = p.DefaultOption ?? p.Options.FirstOrDefault() ?? "";
            }
            return sel;
        }

        /// <summary>
        /// Options for <paramref name="key"/> that exist in some variant agreeing with every
        /// OTHER current pick. Falls back to all options if nothing agrees (keeps UI usable).
        /// </summary>
        public static List<string> ValidOptions(CatalogPart part, string key, IDictionary<string, string> selection)
        {
            var param = part.Parameters.FirstOrDefault(p => Same(p.Key, key));
            var all = param?.Options.Count > 0
                ? param.Options
                : part.Variants.Select(v => v.Values.TryGetValue(key, out var x) ? x : null).Where(x => x != null).Distinct().ToList();
            if (part.Mode == PartMode.Parametric || part.Cut != null) return all.ToList();

            var valid = part.Variants
                .Where(v => selection.Where(s => !Same(s.Key, key))
                                     .All(s => !v.Values.TryGetValue(s.Key, out var vv) || Same(vv, s.Value)))
                .Select(v => v.Values.TryGetValue(key, out var x) ? x : null)
                .Where(x => x != null)
                .ToList();
            var ordered = all.Where(o => valid.Any(v => Same(v, o))).ToList();
            return ordered.Count > 0 ? ordered : all.ToList();
        }

        /// <summary>After the user changes <paramref name="changedKey"/>, snap other picks to valid ones.</summary>
        public static void Reconcile(CatalogPart part, Dictionary<string, string> selection, string changedKey)
        {
            if (part.Mode != PartMode.Variants || part.Cut != null) return;
            if (FindVariant(part, selection) != null) return;
            // keep changed key, pick the first variant consistent with it and as many other picks as possible
            var best = part.Variants
                .Where(v => !selection.TryGetValue(changedKey, out var c) || !v.Values.TryGetValue(changedKey, out var vv) || Same(vv, c))
                .OrderByDescending(v => selection.Count(s => v.Values.TryGetValue(s.Key, out var vv) && Same(vv, s.Value)))
                .FirstOrDefault();
            if (best != null) foreach (var kv in best.Values) selection[kv.Key] = kv.Value;
        }

        public static CatalogVariant FindVariant(CatalogPart part, IDictionary<string, string> selection)
        {
            if (part.Mode != PartMode.Variants) return null;
            if (part.Cut != null) return part.Cut.Find(selection)?.Variant;     // the piece sold that it is, or is cut from
            return part.Variants.FirstOrDefault(v =>
                v.Values.All(kv => selection.TryGetValue(kv.Key, out var s) && Same(s, kv.Value)));
        }

        /// <summary>Validates numeric picks for parametric parts. Returns null if OK, else a message.</summary>
        public static string Validate(CatalogPart part, IDictionary<string, string> selection)
        {
            if (part.Cut != null) return part.Cut.Validate(part, selection);
            if (part.Mode == PartMode.Variants)
                return FindVariant(part, selection) == null ? "That combination isn't in the library." : null;
            foreach (var p in part.Parameters)
            {
                if (p.IsNumeric)
                {
                    if (!selection.TryGetValue(p.Key, out var s) || !TryParamNumber(p, s, out var v, out _, out _))
                        return $"{p.Label}: enter a number" + (Units.IsLength(p.Unit) ? " (e.g. 25 mm or 1 in)." : ".");
                    if (p.Min.HasValue && v < p.Min - 1e-9) return $"{p.Label} must be at least {RangeText(p, p.Min.Value)}";
                    if (p.Max.HasValue && v > p.Max + 1e-9) return $"{p.Label} must be at most {RangeText(p, p.Max.Value)}";
                }
                else if (p.Options.Count > 0 && (!selection.TryGetValue(p.Key, out var o) || !p.Options.Any(x => OptionMatches(x, o))))
                    return $"{p.Label}: choose one of {string.Join(", ", p.Options)}.";
            }
            try { Plan(part, selection); }
            catch (FormatException e) { return e.Message; }
            if (part.Builtin == "shaft") return Shafts.Validate(selection);
            if (part.Builtin == "bearing") return Bearings.Validate(Bearings.FromSelection(selection));
            return null;
        }

        /// <summary>File-name-safe, deterministic name for a selection (matches the Python exporter's style).</summary>
        public static string Slug(IDictionary<string, string> values)
        {
            if (values == null || values.Count == 0) return "default";
            var parts = values.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                              .Select(kv => Regex.Replace($"{kv.Key}-{kv.Value}", "[^A-Za-z0-9.]+", "-").Trim('-'));
            var slug = string.Join("__", parts);
            if (slug.Length > 90)
            {
                using (var sha = SHA1.Create())
                {
                    var h = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(slug))).Replace("-", "").ToLowerInvariant();
                    slug = slug.Substring(0, 70) + "-" + h.Substring(0, 10);
                }
            }
            return slug;
        }

        // ============================================================ parametric parts

        /// <summary>One equation (global variable) or dimension value to apply in a configuration.</summary>
        public sealed class Assignment
        {
            public string Target;      // global variable name, or "D1@Sketch1" for a dimension
            public string Rhs;         // equation right-hand side, e.g. "20in", "1", "2*\"Wall\""
            public bool IsDimension => Target.Contains("@");
            public double? SystemValue; // for dimensions: value in metres / radians
            public override string ToString() => $"{Target} = {Rhs}";
        }

        public sealed class ParametricPlan
        {
            public string BaseConfiguration;               // from a "drives": "config" parameter
            public string ConfigurationName;               // the configuration this selection becomes
            public List<Assignment> Assignments = new List<Assignment>();
        }

        /// <summary>
        /// Turns a selection on a parametric part into the configuration to create and the equations/dimensions
        /// to set in it. Throws FormatException with a readable message when an option can't be mapped.
        /// </summary>
        public static ParametricPlan Plan(CatalogPart part, IDictionary<string, string> selection)
        {
            var plan = new ParametricPlan { ConfigurationName = ConfigurationName(part, selection) };
            foreach (var p in part.Parameters)
            {
                if (!selection.TryGetValue(p.Key, out var value)) continue;
                var drives = p.Drives ?? "";
                if (drives.Equals("config", StringComparison.OrdinalIgnoreCase)) { plan.BaseConfiguration = value; continue; }
                var target = Catalog.GlobalVariableName(drives) ?? (drives.Length > 0 ? drives : null);

                if (p.IsNumeric)
                {
                    if (!TryParamNumber(p, value, out _, out var shown, out var unit)) throw new FormatException($"{p.Label}: '{value}' isn't a number.");
                    if (target == null) continue;
                    // the value in the unit it was typed in: SOLIDWORKS equations understand "25.4mm" and "1in" alike
                    plan.Assignments.Add(Make(target, FormatNumber(shown) + UnitSuffix(unit), ToSystemUnits(shown, unit)));
                    continue;
                }

                var option = p.Options.FirstOrDefault(o => OptionMatches(o, value)) ?? value;
                if (p.OptionValues.TryGetValue(option, out var mapped))
                {
                    foreach (var kv in mapped)
                    {
                        var q = ParseQuantity(kv.Value);
                        plan.Assignments.Add(Make(kv.Key, q?.rhs ?? kv.Value, q?.system));
                    }
                    continue;
                }
                if (target == null) continue;
                if (p.Type == ParamType.Boolean)
                {
                    plan.Assignments.Add(Make(target, Same(value, "true") ? "1" : "0", Same(value, "true") ? 1 : 0));
                    continue;
                }
                var quantity = ParseQuantity(option)
                    ?? throw new FormatException($"{p.Label}: option '{option}' needs a value in the catalog's \"values\" map.");
                plan.Assignments.Add(Make(target, quantity.rhs, quantity.system));
            }
            // the end tap, bolt and washer follow from the shaft's size
            if (part.Builtin == "shaft" && Shafts.From(selection) is Shafts.Profile shaft)
                foreach (var kv in Shafts.EndSizes(shaft))
                {
                    var q = ParseQuantity(kv.Value);
                    plan.Assignments.Add(Make(kv.Key, q?.rhs ?? kv.Value, q?.system));
                }
            return plan;
        }

        static Assignment Make(string target, string rhs, double? system) =>
            new Assignment { Target = target, Rhs = rhs, SystemValue = system };

        /// <summary>"0.125 in" -> ("0.125in", 0.003175). Plain numbers have no unit. Null if not a quantity.</summary>
        public static (string rhs, double system)? ParseQuantity(string text)
        {
            var m = Regex.Match(text ?? "", "^\\s*(-?\\d*\\.?\\d+)\\s*([A-Za-z\"°]*)\\s*$");
            if (!m.Success || !TryParseNumber(m.Groups[1].Value, out var v)) return null;
            var unit = m.Groups[2].Value;
            return (FormatNumber(v) + UnitSuffix(unit), ToSystemUnits(v, unit));
        }

        /// <summary>SOLIDWORKS equation unit suffix for a catalog unit.</summary>
        public static string UnitSuffix(string unit)
        {
            switch ((unit ?? "").Trim().ToLowerInvariant())
            {
                case "in": case "inch": case "\"": return "in";
                case "mm": case "millimeter": return "mm";
                case "cm": return "cm";
                case "m": return "m";
                case "ft": case "foot": return "ft";
                case "deg": case "degree": case "°": return "deg";
                default: return "";
            }
        }

        /// <summary>
        /// Readable, deterministic configuration name, e.g. "Size=2x1 Wall=0.0625in Length=20in".
        /// Numbers are normalised to the parameter's own unit (20 / 20.0 / "20 in" / "508 mm" give the same name), so
        /// re-inserting reuses the configuration whichever unit the boxes show.
        /// </summary>
        public static string ConfigurationName(CatalogPart part, IDictionary<string, string> selection)
        {
            if (part.Builtin == "bearing") return Bearings.ConfigurationName(selection);
            if (part.Builtin == "screw-metric" || part.Builtin == "screw-inch")
                // "/" isn't allowed in configuration names; the fraction slash keeps "1⁄4-20" readable
                return Screws.ConfigurationName(selection, part.Builtin == "screw-metric").Replace("/", "⁄");
            if (part.Builtin == "shaft") return Shafts.ConfigurationName(selection).Replace("/", "⁄");
            if (part.Builtin == "nut-metric" || part.Builtin == "nut-inch") return Nuts.ConfigurationName(selection).Replace("/", "⁄");
            var bits = new List<string>();
            var keys = part.Parameters.Count > 0 ? part.Parameters.Select(p => p.Key) : selection.Keys;
            foreach (var key in keys)
            {
                if (!selection.TryGetValue(key, out var value)) continue;
                var p = part.Parameters.FirstOrDefault(x => Same(x.Key, key));
                string shown;
                if (p != null && p.IsNumeric && TryParamNumber(p, value, out var native, out _, out _)) shown = FormatNumber(native) + UnitSuffix(p.Unit);
                else shown = ParseQuantity(value)?.rhs ?? value.Trim();
                bits.Add($"{key}={shown}");
            }
            var name = bits.Count == 0 ? "Default" : string.Join(" ", bits);
            return Regex.Replace(name, "[@/\\\\:*?\"<>|]", "-");
        }

        public static string Summary(IDictionary<string, string> values) =>
            values == null || values.Count == 0 ? "" : string.Join(", ", values.Select(kv => $"{kv.Key}={kv.Value}"));

        /// <summary>
        /// A number box's value, which may carry its own unit ("25mm" in an inch box): <paramref name="native"/> in the
        /// parameter's unit (for range checks), <paramref name="shown"/> in <paramref name="unit"/>, the unit it was typed in.
        /// </summary>
        public static bool TryParamNumber(CatalogParameter p, string value, out double native, out double shown, out string unit)
        {
            native = shown = 0;
            unit = p.Unit ?? "";
            if (!Units.TryParse(value, p.Unit, out shown, out var u)) return false;
            unit = u ?? "";
            if (Units.IsLength(unit) && !Units.IsLength(p.Unit) && !string.IsNullOrEmpty(p.Unit)) return false;   // "5mm" in a degrees box
            native = Units.IsLength(p.Unit) && Units.IsLength(unit) ? Units.Convert(shown, unit, p.Unit) : shown;
            return true;
        }

        /// <summary>"96 in (2438.4 mm)": a limit in the parameter's unit, plus the preferred unit when that differs.</summary>
        static string RangeText(CatalogParameter p, double v)
        {
            var own = FormatNumber(v) + (string.IsNullOrEmpty(p.Unit) ? "" : " " + p.Unit);
            var pref = Units.Preferred;
            if (!Units.IsLength(p.Unit) || Units.Length(p.Unit) == Units.Length(pref)) return own;
            return $"{own} ({Units.Format(Units.Convert(v, p.Unit, pref), pref)})";
        }

        public static bool TryParseNumber(string s, out double v) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        public static string FormatNumber(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

        /// <summary>Converts a value in <paramref name="unit"/> to SolidWorks system units (m / rad).</summary>
        public static double ToSystemUnits(double value, string unit)
        {
            switch ((unit ?? "").Trim().ToLowerInvariant())
            {
                case "in": case "inch": case "\"": return value * 0.0254;
                case "ft": case "foot": return value * 0.3048;
                case "mm": case "millimeter": return value * 0.001;
                case "cm": case "centimeter": return value * 0.01;
                case "deg": case "degree": case "°": return value * Math.PI / 180.0;
                default: return value; // m, rad, unitless (e.g. tooth count)
            }
        }
    }
}
