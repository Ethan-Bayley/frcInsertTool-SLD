using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FrcInsert.Core
{
    /// <summary>
    /// Vendor shafts, tubes and rails that are sold in a list of lengths but made to be cut. Their "8mm Diameter, 120mm
    /// Length" options become a type (when there is more than one) and a length box that takes any value up to the
    /// longest one sold: a length that is sold uses that part as it is, any other is the next longer one cut down.
    /// </summary>
    public sealed class CutStock
    {
        public sealed class Piece
        {
            public string Type = "";
            public double Length;            // in Unit
            public CatalogVariant Variant;
        }

        public const string TypeKey = "Type", LengthKey = "Length", OldKey = "Option";
        public string Unit;                  // "mm" or "in": the unit the vendor sells it in
        public readonly List<Piece> Pieces = new List<Piece>();
        readonly Dictionary<string, Piece> _byOption = new Dictionary<string, Piece>(StringComparer.OrdinalIgnoreCase);

        static readonly string[] Categories = { "Extrusions & Shafts/Shafts", "Extrusions & Shafts/Tube", "Extrusions & Shafts/Extrusion & Rail" };

        static readonly (Regex regex, string unit)[] Patterns =
        {
            // goBILDA: "96mm Length", "Stainless Steel, 96mm Length", "8mm ID x 10mm OD, 100mm Length"
            (new Regex("^(?:(?<type>.*?),?\\s+)?(?<n>\\d+(?:\\.\\d+)?)\\s*mm Length$", RegexOptions.IgnoreCase), "mm"),
            // AndyMark: "Robits 0.375 in. Hex Shaft 12 in. Long"
            (new Regex("^(?<type>.*?)\\s+(?<n>\\d+(?:\\.\\d+)?)\\s*in\\.? Long$", RegexOptions.IgnoreCase), "in"),
            // WCP: ".375\" OD Hex Stock (36\")", "1\" OD ... Tube Stock (47\" L, 45A)", "... ID (Carbon Fiber Tube, 36\")"
            (new Regex("^(?<type>.*) \\((?:[^()]*, )?(?<n>\\d+(?:\\.\\d+)?)\"(?: L(?:, \\w+)?)?\\)$", RegexOptions.IgnoreCase), "in"),
            (new Regex("^(?<n>\\d+(?:\\.\\d+)?)\" (?!x |OD )(?<type>.*Stock.*)$", RegexOptions.IgnoreCase), "in"),
        };

        /// <summary>Turns a part's list of lengths into a length box, if it is one that is cut to length. Otherwise leaves it alone.</summary>
        public static void Apply(CatalogPart part)
        {
            if (part.Mode != PartMode.Variants || part.Variants.Count < 2 || part.Parameters.Count != 1 || part.Parameters[0].Key != OldKey) return;
            if (!Categories.Any(c => VariantResolver.Same(c, part.Category))) return;

            var cut = new CutStock();
            var stock = false;
            foreach (var v in part.Variants)
            {
                if (v.Values.Count != 1 || !v.Values.TryGetValue(OldKey, out var option)) return;
                var hit = Patterns.Select(p => (m: p.regex.Match(option), p.unit)).FirstOrDefault(x => x.m.Success);
                if (hit.m == null || (cut.Unit != null && cut.Unit != hit.unit)) return;
                cut.Unit = hit.unit;
                var type = hit.m.Groups["type"].Value.Trim();
                // "Robits ..." and "RoBits ..." are the same thing
                type = cut.Pieces.Select(p => p.Type).FirstOrDefault(t => VariantResolver.Same(t, type)) ?? type;
                var piece = new Piece { Type = type, Length = double.Parse(hit.m.Groups["n"].Value, CultureInfo.InvariantCulture), Variant = v };
                cut.Pieces.Add(piece);
                cut._byOption[option] = piece;
                stock |= Regex.IsMatch(option, "Stock|Carbon Fiber Tube", RegexOptions.IgnoreCase);
            }
            // one length per type isn't stock: a splined servo shaft, a flanged tube
            if (!stock && cut.Pieces.GroupBy(p => p.Type, StringComparer.OrdinalIgnoreCase).All(g => g.Count() < 2)) return;

            var types = cut.Types;
            var first = cut.Pieces[0].Type;
            var around100 = Units.Convert(100, "mm", cut.Unit);
            part.Parameters.Clear();
            if (types.Count > 1)
                part.Parameters.Add(new CatalogParameter { Key = TypeKey, Label = "Type", Type = ParamType.Enum, Options = types, DefaultOption = first });
            part.Parameters.Add(new CatalogParameter
            {
                Key = LengthKey, Label = "Length", Type = ParamType.Number, Unit = cut.Unit,
                Default = cut.Pieces.Where(p => p.Type == first).OrderBy(p => Math.Abs(p.Length - around100)).First().Length,
                Min = cut.Unit == "in" ? 0.04 : 1, Max = cut.Pieces.Max(p => p.Length),
                Suggest = sel => cut.PiecesOf(sel).Select(p => p.Length).Distinct().OrderBy(x => x).Select(x => Units.Format(x, cut.Unit)).ToList(),
            });
            foreach (var p in cut.Pieces)
            {
                p.Variant.Values.Clear();
                if (types.Count > 1) p.Variant.Values[TypeKey] = p.Type;
                p.Variant.Values[LengthKey] = Units.Format(p.Length, cut.Unit);
            }
            part.Cut = cut;
        }

        public List<string> Types => Pieces.Select(p => p.Type).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        IEnumerable<Piece> PiecesOf(IDictionary<string, string> sel)
        {
            if (Types.Count < 2) return Pieces;
            return sel.TryGetValue(TypeKey, out var t) ? Pieces.Where(p => VariantResolver.Same(p.Type, t)) : Enumerable.Empty<Piece>();
        }

        /// <summary>The length asked for, in <see cref="Unit"/>.</summary>
        public bool TryLength(IDictionary<string, string> sel, out double length)
        {
            length = 0;
            if (!sel.TryGetValue(LengthKey, out var s) || !Units.TryParse(s, Unit, out var v, out var u)) return false;
            length = Units.Convert(v, u, Unit);
            return true;
        }

        double Tolerance => Units.Convert(0.005, "mm", Unit);

        /// <summary>The piece to buy: the shortest one sold that is at least as long as asked. Null if none is.</summary>
        public Piece Find(IDictionary<string, string> sel) =>
            TryLength(sel, out var l) ? PiecesOf(sel).Where(p => p.Length >= l - Tolerance).OrderBy(p => p.Length).FirstOrDefault() : null;

        /// <summary>The length has to be cut (it isn't one that is sold).</summary>
        public bool NeedsCut(IDictionary<string, string> sel) =>
            Find(sel) is Piece p && TryLength(sel, out var l) && p.Length - l > Tolerance;

        /// <summary>The selection for the uncut piece this one is cut from.</summary>
        public Dictionary<string, string> Uncut(IDictionary<string, string> sel) =>
            new Dictionary<string, string>(sel, StringComparer.OrdinalIgnoreCase) { [LengthKey] = Units.Format(Find(sel).Length, Unit) };

        /// <summary>Longer than anything sold: null, or what to tell the student.</summary>
        public string Validate(CatalogPart part, IDictionary<string, string> sel)
        {
            if (!TryLength(sel, out var l)) return "Length: enter a number (e.g. 25 mm or 1 in).";
            var min = part.Parameters.First(p => p.Key == LengthKey).Min ?? 0;
            if (l < min - 1e-9) return $"Length must be at least {Units.Format(min, Unit)}.";
            var pieces = PiecesOf(sel).ToList();
            if (pieces.Count == 0) return $"Type: choose one of {string.Join(", ", Types)}.";
            if (Find(sel) != null) return null;
            var own = Units.Format(pieces.Max(p => p.Length), Unit);
            return $"Length: the longest {part.Vendor} sells is {own}. For a longer plain shaft use the Shaft builder.";
        }

        /// <summary>"-Stainless-Steel-123.4mm": what a cut file is called after the part id.</summary>
        public string FileSuffix(IDictionary<string, string> sel)
        {
            TryLength(sel, out var l);
            var type = Types.Count > 1 ? Find(sel).Type + "-" : "";
            return Regex.Replace(type + "cut-" + l.ToString("0.####", CultureInfo.InvariantCulture) + Unit, "[^A-Za-z0-9.]+", "-").Trim('-');
        }

        /// <summary>"cut from 1603-0008-0300 (300 mm)", or the part number when the length is one that is sold.</summary>
        public string Describe(IDictionary<string, string> sel)
        {
            if (!(Find(sel) is Piece p)) return null;
            var pn = p.Variant.PartNo;
            if (!NeedsCut(sel)) return string.IsNullOrEmpty(pn) ? "sold in this length" : $"{pn}, sold in this length";
            return $"cut from {(string.IsNullOrEmpty(pn) ? "the " + Units.Format(p.Length, Unit) + " one" : $"{pn} ({Units.Format(p.Length, Unit)})")}";
        }

        /// <summary>Values saved in a component before lengths could be typed ("Option": "Stainless Steel, 96mm Length").</summary>
        public void Upgrade(IDictionary<string, string> values)
        {
            if (!values.TryGetValue(OldKey, out var old)) return;
            values.Remove(OldKey);
            if (!_byOption.TryGetValue(old, out var p)) return;
            if (Types.Count > 1) values[TypeKey] = p.Type;
            values[LengthKey] = Units.Format(p.Length, Unit);
        }
    }
}
