using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace FrcInsert.Core
{
    public enum PartMode { Variants, Parametric }

    public enum ParamType { Enum, Boolean, Quantity, Number, String }

    public sealed class CatalogParameter
    {
        public string Key;
        public string Label;
        public ParamType Type;
        public List<string> Options = new List<string>();
        // parametric-only
        public string Unit;          // in, mm, deg ...
        public double? Default, Min, Max, Step;
        public string Drives;        // "config", "Name@GlobalVariables", "D1@Sketch1"
        public string DefaultOption;
        /// <summary>
        /// Parametric dropdowns: option -> equations to apply, e.g. "2x1" -> { Width: "2in", Height: "1in" }.
        /// Keys are global variable names (or "D1@Sketch1" dimensions); values are equation right-hand sides.
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> OptionValues =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Number boxes: common values to offer in a list beside the box (any other can still be typed).</summary>
        public Func<IDictionary<string, string>, List<string>> Suggest;
        /// <summary>A label that depends on the other options ("Across flats" of a hex, "Diameter" of a round). Null = <see cref="Label"/>.</summary>
        public Func<IDictionary<string, string>, string> LabelFor;

        public bool IsNumeric => Type == ParamType.Number || (Type == ParamType.Quantity && Options.Count == 0);
    }

    /// <summary>
    /// A mate connector (Onshape) / coordinate system (SOLIDWORKS). Exported parts carry the full frame in
    /// metres in part coordinates; equation-driven masters only list names of coordinate systems they contain.
    /// </summary>
    public sealed class CatalogConnector
    {
        public string Name;
        public double[] Origin, X, Z;
        public bool HasFrame => Origin != null && X != null && Z != null;
    }

    public sealed class CatalogVariant
    {
        public List<CatalogConnector> Connectors = new List<CatalogConnector>();
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string File;
        public string Thumbnail;
        public string Sha256;
        public string Configuration; // optional: SolidWorks configuration inside File
        public string PartNo;        // optional: vendor part number of this option (WCP-1444, am-4462 ...)
    }

    public sealed class CatalogPart
    {
        public string Id;
        public string Name;
        public string Vendor = "";
        public string Category = "Uncategorised";
        public List<string> Tags = new List<string>();
        public string Format;
        public PartMode Mode = PartMode.Variants;
        public string Builtin;       // set for parts the add-in provides itself (e.g. "bearing")
        /// <summary>"FRC", "FTC"; empty = both (bearings, screws, ...).</summary>
        public List<string> Programs = new List<string>();

        public bool IsFor(string program) =>
            string.IsNullOrEmpty(program) || Programs.Count == 0 ||
            Programs.Any(p => string.Equals(p, program, StringComparison.OrdinalIgnoreCase));
        public string File;          // parametric master
        public string Thumbnail;     // optional part-level thumbnail
        public string Sha256;
        public Dictionary<string, string> Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<CatalogParameter> Parameters = new List<CatalogParameter>();
        public List<CatalogVariant> Variants = new List<CatalogVariant>();
        public List<CatalogConnector> Connectors = new List<CatalogConnector>();

        /// <summary>Set for vendor stock that is cut to any length (shafts, tubes, rails).</summary>
        public CutStock Cut;

        /// <summary>Values saved in a component by an earlier version, changed in place to this version's options.</summary>
        public void Upgrade(IDictionary<string, string> values)
        {
            if (Builtin == "shaft") Shafts.Upgrade(values);
            Cut?.Upgrade(values);
        }

        /// <summary>Every connector name offered for mating (part-level plus any variant's).</summary>
        public List<string> ConnectorNames =>
            Connectors.Concat(Variants.SelectMany(v => v.Connectors)).Select(c => c.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public string DisplayThumbnail => Thumbnail ?? Variants.Select(v => v.Thumbnail).FirstOrDefault(t => !string.IsNullOrEmpty(t));

        public string ProductUrl
        {
            get
            {
                foreach (var k in new[] { "Url", "URL", "ProductUrl", "Link" })
                    if (Properties.TryGetValue(k, out var u) && !string.IsNullOrWhiteSpace(u)) return u;
                return null;
            }
        }

        string _searchText;
        /// <summary>Everything a search matches: names, tags, properties, option names and part numbers.</summary>
        public string SearchText => _searchText ?? (_searchText = string.Join(" ",
            new[] { Id, Name, Vendor, Category }.Concat(Tags).Concat(Properties.Values)
                .Concat(Parameters.SelectMany(p => p.Options))
                .Concat(Variants.Select(v => v.PartNo).Where(n => !string.IsNullOrEmpty(n)))).ToLowerInvariant());
    }

    public sealed class Catalog
    {
        public int SchemaVersion = 1;
        public string Name;
        public List<CatalogPart> Parts = new List<CatalogPart>();

        public CatalogPart Find(string id) =>
            Parts.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<string> Categories => Parts.Select(p => p.Category).Distinct().OrderBy(c => c);
        public IEnumerable<string> Vendors => Parts.Select(p => p.Vendor).Where(v => v != "").Distinct().OrderBy(v => v);

        // ------------------------------------------------------------------ parsing
        public static Catalog Parse(string json)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>
                       ?? throw new FormatException("catalog.json must be a JSON object.");
            var cat = new Catalog();
            if (root.TryGetValue("schemaVersion", out var sv)) cat.SchemaVersion = Convert.ToInt32(sv, CultureInfo.InvariantCulture);
            cat.Name = Str(root, "name");
            foreach (var p in AsList(Get(root, "parts")))
            {
                try { cat.Parts.Add(ParsePart((Dictionary<string, object>)p)); }
                catch (Exception e) { throw new FormatException($"Bad catalog entry {DescribeEntry(p)}: {e.Message}", e); }
            }
            return cat;
        }

        static string DescribeEntry(object p) =>
            p is Dictionary<string, object> d && d.TryGetValue("id", out var id) ? $"'{id}'" : "(no id)";

        static CatalogPart ParsePart(Dictionary<string, object> d)
        {
            var part = new CatalogPart
            {
                Id = Str(d, "id") ?? throw new FormatException("missing 'id'"),
                Format = Str(d, "format"),
                File = Str(d, "file"),
                Thumbnail = Str(d, "thumbnail"),
                Sha256 = Str(d, "sha256"),
            };
            part.Name = Str(d, "name") ?? part.Id;
            part.Vendor = Str(d, "vendor") ?? "";
            part.Category = Str(d, "category") ?? "Uncategorised";
            part.Mode = string.Equals(Str(d, "mode"), "parametric", StringComparison.OrdinalIgnoreCase)
                ? PartMode.Parametric : PartMode.Variants;
            part.Tags = AsList(Get(d, "tags")).Select(ValueToString).ToList();
            part.Programs = AsList(Get(d, "programs")).Select(ValueToString).Where(x => x.Length > 0).ToList();
            if (Get(d, "properties") is Dictionary<string, object> props)
                foreach (var kv in props) part.Properties[kv.Key] = ValueToString(kv.Value);

            foreach (Dictionary<string, object> pd in AsList(Get(d, "parameters")))
            {
                var prm = new CatalogParameter
                {
                    Key = Str(pd, "key") ?? throw new FormatException("parameter missing 'key'"),
                    Type = ParseType(Str(pd, "type")),
                    Unit = Str(pd, "unit"),
                    Drives = Str(pd, "drives"),
                    Default = Num(pd, "default"),
                    Min = Num(pd, "min"),
                    Max = Num(pd, "max"),
                    Step = Num(pd, "step"),
                };
                prm.Label = Str(pd, "label") ?? prm.Key;
                prm.Options = AsList(Get(pd, "options")).Select(ValueToString).ToList();
                if (Get(pd, "default") is object dv && !(dv is int || dv is decimal || dv is double || dv is long))
                    prm.DefaultOption = ValueToString(dv);
                if (prm.Type == ParamType.Boolean && prm.Options.Count == 0) prm.Options = new List<string> { "true", "false" };
                if (Get(pd, "values") is Dictionary<string, object> map)
                {
                    var driveVar = GlobalVariableName(prm.Drives) ?? prm.Drives ?? prm.Key;
                    foreach (var kv in map)
                    {
                        var assigns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (kv.Value is Dictionary<string, object> many)
                            foreach (var a in many) assigns[GlobalVariableName(a.Key) ?? a.Key] = ValueToString(a.Value);
                        else assigns[driveVar] = ValueToString(kv.Value);
                        prm.OptionValues[kv.Key] = assigns;
                    }
                    if (prm.Options.Count == 0) prm.Options = map.Keys.ToList();
                }
                part.Parameters.Add(prm);
            }

            foreach (Dictionary<string, object> vd in AsList(Get(d, "variants")))
            {
                var v = new CatalogVariant
                {
                    File = Str(vd, "file"),
                    Thumbnail = Str(vd, "thumbnail"),
                    Sha256 = Str(vd, "sha256"),
                    Configuration = Str(vd, "configuration"),
                    PartNo = Str(vd, "partNo"),
                };
                if (Get(vd, "values") is Dictionary<string, object> vals)
                    foreach (var kv in vals) v.Values[kv.Key] = ValueToString(kv.Value);
                v.Connectors = ParseConnectors(Get(vd, "connectors"));
                part.Variants.Add(v);
            }

            part.Connectors = ParseConnectors(Get(d, "connectors"));
            if (part.Mode == PartMode.Variants && part.Variants.Count == 0)
            {
                if (part.File == null) throw new FormatException("needs 'variants' or 'file'");
                part.Variants.Add(new CatalogVariant { File = part.File, Thumbnail = part.Thumbnail, Sha256 = part.Sha256 });
            }
            if (part.Mode == PartMode.Parametric && part.File == null)
                throw new FormatException("parametric part needs 'file' (the SolidWorks master)");
            CutStock.Apply(part);
            return part;
        }

        static ParamType ParseType(string t)
        {
            switch ((t ?? "enum").ToLowerInvariant())
            {
                case "boolean": case "bool": return ParamType.Boolean;
                case "quantity": return ParamType.Quantity;
                case "number": return ParamType.Number;
                case "string": return ParamType.String;
                default: return ParamType.Enum;
            }
        }

        static List<CatalogConnector> ParseConnectors(object raw)
        {
            var list = new List<CatalogConnector>();
            foreach (var item in AsList(raw))
            {
                if (item is string name) { list.Add(new CatalogConnector { Name = name }); continue; }
                if (!(item is Dictionary<string, object> d) || Str(d, "name") is null) continue;
                double[] Vec(string k)
                {
                    var v = AsList(Get(d, k)).Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray();
                    return v.Length == 3 ? v : null;
                }
                list.Add(new CatalogConnector { Name = Str(d, "name"), Origin = Vec("origin"), X = Vec("x"), Z = Vec("z") });
            }
            return list;
        }

        // ------------------------------------------------------------------ helpers
        /// <summary>"Length@GlobalVariables" -> "Length"; anything else -> null.</summary>
        public static string GlobalVariableName(string drives)
        {
            if (string.IsNullOrEmpty(drives)) return null;
            var at = drives.IndexOf('@');
            if (at < 0) return null;
            return drives.Substring(at + 1).Equals("GlobalVariables", StringComparison.OrdinalIgnoreCase) ? drives.Substring(0, at) : null;
        }

        static object Get(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v : null;
        static string Str(Dictionary<string, object> d, string k) => Get(d, k) is object v ? ValueToString(v) : null;

        static double? Num(Dictionary<string, object> d, string k)
        {
            var v = Get(d, k);
            if (v == null || v is string || v is bool) return null;
            return Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        static IEnumerable<object> AsList(object o) =>
            o is IEnumerable e && !(o is string) ? e.Cast<object>() : Enumerable.Empty<object>();

        /// <summary>Normalises JSON scalars so Python's True/1.0/"x" all compare consistently.</summary>
        public static string ValueToString(object v)
        {
            switch (v)
            {
                case null: return "";
                case bool b: return b ? "true" : "false";
                case string s: return s;
                case decimal m: return m.ToString(CultureInfo.InvariantCulture);
                case double dbl: return dbl.ToString("R", CultureInfo.InvariantCulture);
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return v.ToString();
            }
        }
    }
}
