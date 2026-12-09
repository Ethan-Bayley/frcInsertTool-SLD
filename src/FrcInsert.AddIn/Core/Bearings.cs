using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FrcInsert.Core
{
    public enum BoreShape { Round, Hex }
    public enum Seal { Open, Z, ZZ, RS, TwoRS }

    /// <summary>A bearing's geometry. All lengths are millimetres; Bore is the across-flats size for hex bores.</summary>
    public sealed class BearingSpec
    {
        public double Bore, OD, Width;
        public bool Flanged;
        public double FlangeOD, FlangeWidth;
        public BoreShape Shape = BoreShape.Round;
        public Seal Seal = Seal.ZZ;

        public BearingSpec Clone() => (BearingSpec)MemberwiseClone();
    }

    /// <summary>One standard bearing in the database (millimetres).</summary>
    public sealed class BearingEntry
    {
        public string Code;          // base code without flange prefix / seal suffix: "608", "6205", "R8", "1611-0514-0008"
        public string Family;        // picker group
        public string Name;          // optional friendly name ("goBILDA 1611 Series")
        public double Bore, OD, Width;
        public double? FlangeOD, FlangeWidth;
        public bool FlangeEstimated;
        public BoreShape Shape = BoreShape.Round;
        public bool Inch;            // natural units for display
        public bool AlwaysFlanged;   // e.g. goBILDA: the code already means "flanged"
        public bool FixedCode;       // code is a vendor SKU: no prefixes/suffixes

        public string FlangedCode()
        {
            if (FixedCode) return Code;
            if (Code.StartsWith("MR", StringComparison.OrdinalIgnoreCase)) return "MF" + Code.Substring(2);
            return "F" + Code;
        }

        public string Describe(bool inch) =>
            inch ? $"{In(Bore)} × {In(OD)} × {In(Width)} in" : $"{Mm(Bore)} × {Mm(OD)} × {Mm(Width)} mm";

        static string Mm(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static string In(double v) => (v / 25.4).ToString("0.####", CultureInfo.InvariantCulture);
    }

    /// <summary>Result of reading a code or matching dimensions.</summary>
    public sealed class BearingMatch
    {
        public BearingEntry Entry;
        public BearingSpec Spec;
        public string Code;          // full code incl. flange prefix, seal suffix, -HEX
        public string Message;       // human summary / warning
        public bool Estimated;       // flange dimensions were estimated
    }

    /// <summary>
    /// Bearing database + code parser (e.g. "F6205ZZ", "608-2RS", "FR8ZZ-HEX", "1611-0514-0008") and the
    /// reverse: given dimensions, which standard bearing is it. Values are nominal catalogue sizes; always
    /// check the supplier's drawing for critical fits.
    /// </summary>
    public static class Bearings
    {
        const double Tol = 0.03; // mm, to absorb inch rounding
        static readonly List<BearingEntry> Db = BuildDatabase();

        public static IReadOnlyList<BearingEntry> All => Db;

        // ================================================================ parsing
        static readonly Regex CodeRx = new Regex(
            "^(?<flange>F|MF)?(?<base>R\\d{1,2}|MR\\d{2,4}|\\d{3,4})(?:-?(?<seal>2RS|2RZ|2Z|ZZ|DDU|LLU|VV|RS|RZ|Z|OPEN))?(?:-?(?<hex>HEX))?$",
            RegexOptions.IgnoreCase);

        /// <summary>Reads a bearing code. Returns null if it isn't recognised.</summary>
        public static BearingMatch Parse(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            var c = Regex.Replace(code.Trim().ToUpperInvariant(), "\\s+", "");
            if (c.StartsWith("GB-")) c = c.Substring(3);

            // vendor SKUs (exact)
            var sku = Db.FirstOrDefault(e => e.FixedCode && string.Equals(e.Code, c, StringComparison.OrdinalIgnoreCase));
            if (sku != null) return FromEntry(sku, true, Seal.ZZ);

            var m = CodeRx.Match(c);
            if (!m.Success) return null;
            var flangeGroup = m.Groups["flange"].Value;
            var baseCode = m.Groups["base"].Value;
            if (flangeGroup == "MF") baseCode = "MR" + baseCode; // MF105 = flanged MR105
            var hex = m.Groups["hex"].Success;
            var entry = Db.FirstOrDefault(e => !e.FixedCode && string.Equals(e.Code, baseCode, StringComparison.OrdinalIgnoreCase)
                                               && e.Shape == (hex ? BoreShape.Hex : BoreShape.Round));
            if (entry == null) return null;
            return FromEntry(entry, flangeGroup.Length > 0, ParseSeal(m.Groups["seal"].Value));
        }

        static Seal ParseSeal(string s)
        {
            switch (s.ToUpperInvariant())
            {
                case "": return Seal.Open;
                case "Z": return Seal.Z;
                case "ZZ": case "2Z": return Seal.ZZ;
                case "RS": case "RZ": return Seal.RS;
                case "OPEN": return Seal.Open;
                default: return Seal.TwoRS; // 2RS, 2RZ, DDU, LLU, VV
            }
        }

        static BearingMatch FromEntry(BearingEntry e, bool flanged, Seal seal)
        {
            flanged |= e.AlwaysFlanged;
            var spec = new BearingSpec { Bore = e.Bore, OD = e.OD, Width = e.Width, Shape = e.Shape, Seal = seal, Flanged = flanged };
            var estimated = false;
            if (flanged)
            {
                if (e.FlangeOD.HasValue) { spec.FlangeOD = e.FlangeOD.Value; spec.FlangeWidth = e.FlangeWidth ?? EstimateFlangeWidth(e.Width); estimated = e.FlangeEstimated; }
                else { spec.FlangeOD = EstimateFlangeOD(e.OD); spec.FlangeWidth = EstimateFlangeWidth(e.Width); estimated = true; }
            }
            else
            {
                spec.FlangeOD = e.FlangeOD ?? EstimateFlangeOD(e.OD);
                spec.FlangeWidth = e.FlangeWidth ?? EstimateFlangeWidth(e.Width);
            }
            var code = BuildCode(e, flanged, seal);
            var msg = (e.Name != null ? e.Name + ": " : "") + e.Describe(e.Inch) + (flanged ? ", flanged" : "") +
                      (estimated ? " (flange size estimated, check the datasheet)" : "");
            return new BearingMatch { Entry = e, Spec = spec, Code = code, Message = msg, Estimated = estimated };
        }

        public static double EstimateFlangeOD(double od) => Math.Round((od + Math.Max(2, od * 0.12)) * 2, MidpointRounding.AwayFromZero) / 2;
        public static double EstimateFlangeWidth(double width) => Math.Round(Math.Max(0.6, width * 0.15) * 10) / 10;

        // ================================================================ code building
        public static string SealSuffix(Seal seal, bool inch)
        {
            switch (seal)
            {
                case Seal.Z: return "Z";
                case Seal.ZZ: return "ZZ";
                case Seal.RS: return "-RS";
                case Seal.TwoRS: return "-2RS";
                default: return "";
            }
        }

        static string BuildCode(BearingEntry e, bool flanged, Seal seal)
        {
            if (e.FixedCode) return e.Code;
            var code = (flanged ? e.FlangedCode() : e.Code) + SealSuffix(seal, e.Inch);
            return e.Shape == BoreShape.Hex ? code + "-HEX" : code;
        }

        /// <summary>
        /// Finds the standard bearing with these dimensions and returns its code. Null Entry when nothing matches
        /// (Message then suggests the nearest standard size).
        /// </summary>
        public static BearingMatch Match(BearingSpec s)
        {
            var candidates = Db.Where(e => e.Shape == s.Shape && Near(e.Bore, s.Bore) && Near(e.OD, s.OD) && Near(e.Width, s.Width)).ToList();
            // vendor SKUs only when their flange matches too; otherwise prefer the generic code
            var entry = candidates.FirstOrDefault(e => e.FixedCode && s.Flanged && e.FlangeOD.HasValue && Near(e.FlangeOD.Value, s.FlangeOD))
                        ?? candidates.FirstOrDefault(e => !e.FixedCode && !e.AlwaysFlanged)
                        ?? candidates.FirstOrDefault(e => !e.AlwaysFlanged || s.Flanged);
            if (entry == null)
            {
                var nearest = Nearest(s);
                return new BearingMatch
                {
                    Spec = s.Clone(),
                    Code = "",
                    Message = "Custom size" + (nearest != null ? $": nearest standard is {BuildCode(nearest, s.Flanged && !nearest.FixedCode, s.Seal)} ({nearest.Describe(nearest.Inch)})" : ""),
                };
            }
            var match = new BearingMatch { Entry = entry, Spec = s.Clone(), Code = BuildCode(entry, s.Flanged, s.Seal) };
            var msg = (entry.Name != null ? entry.Name + ": " : "") + entry.Describe(entry.Inch);
            if (s.Flanged && entry.FlangeOD.HasValue &&
                (!Near(entry.FlangeOD.Value, s.FlangeOD) || (entry.FlangeWidth.HasValue && !Near(entry.FlangeWidth.Value, s.FlangeWidth))))
                msg += $"; flange differs from the standard {Fmt(entry.FlangeOD.Value)} × {Fmt(entry.FlangeWidth ?? 0)} mm";
            match.Message = msg;
            return match;
        }

        static BearingEntry Nearest(BearingSpec s) =>
            Db.Where(e => e.Shape == s.Shape)
              .OrderBy(e => Math.Abs(e.Bore - s.Bore) * 3 + Math.Abs(e.OD - s.OD) + Math.Abs(e.Width - s.Width))
              .FirstOrDefault();

        static bool Near(double a, double b) => Math.Abs(a - b) <= Tol;
        static string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>Configuration name for a bearing selection, e.g. "F608ZZ 8x22x7" or "Custom 10x30x9 F33x1.5 hex".</summary>
        public static string ConfigurationName(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v : "";
            double N(string k) => VariantResolver.TryParseNumber(G(k), out var v) ? v : 0;
            var code = G("Code").Trim();
            var name = $"{(code.Length > 0 ? code : "Custom")} {Fmt(N("ID"))}x{Fmt(N("OD"))}x{Fmt(N("Width"))}";
            if (VariantResolver.Same(G("Flanged"), "true")) name += $" F{Fmt(N("FlangeOD"))}x{Fmt(N("FlangeWidth"))}";
            if (VariantResolver.Same(G("Bore"), "Hex")) name += " hex";
            if (code.Length == 0 && G("Seal").Length > 0) name += " " + G("Seal");
            return Regex.Replace(name, "[@/\\\\:*?\"<>|]", "-");
        }

        /// <summary>
        /// The code to record for these sizes: the typed code (tidied) when it describes them, else "" (a custom size).
        /// Guards against a code box that hasn't caught up with the sizes, or sizes edited after picking a code.
        /// </summary>
        public static string CodeFor(string code, BearingSpec s)
        {
            var m = Parse(code);
            if (m == null) return "";
            var p = m.Spec;
            var same = p.Shape == s.Shape && p.Flanged == s.Flanged && Near(p.Bore, s.Bore) && Near(p.OD, s.OD) && Near(p.Width, s.Width)
                       && (m.Entry?.FixedCode == true || p.Seal == s.Seal);   // a vendor SKU names one bearing whatever the seal
            return same ? m.Code : "";
        }

        // ============================================================== selection <-> spec
        public static Dictionary<string, string> ToSelection(BearingSpec s, string code)
        {
            string F(double v) => VariantResolver.FormatNumber(Math.Round(v, 4));
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Code"] = code ?? "",
                ["Bore"] = s.Shape == BoreShape.Hex ? "Hex" : "Round",
                ["ID"] = F(s.Bore),
                ["OD"] = F(s.OD),
                ["Width"] = F(s.Width),
                ["Flanged"] = s.Flanged ? "true" : "false",
                // keep flange geometry valid even when the flange is suppressed
                ["FlangeOD"] = F(s.Flanged ? s.FlangeOD : Math.Max(s.FlangeOD, s.OD + 1)),
                ["FlangeWidth"] = F(s.Flanged ? s.FlangeWidth : Math.Max(0.5, Math.Min(s.FlangeWidth, s.Width * 0.5))),
                ["Seal"] = SealName(s.Seal),
            };
        }

        public static BearingSpec FromSelection(IDictionary<string, string> sel)
        {
            string G(string k) => sel.TryGetValue(k, out var v) ? v : "";
            double N(string k) => VariantResolver.TryParseNumber(G(k), out var v) ? v : 0;
            return new BearingSpec
            {
                Bore = N("ID"), OD = N("OD"), Width = N("Width"),
                Flanged = VariantResolver.Same(G("Flanged"), "true"),
                FlangeOD = N("FlangeOD"), FlangeWidth = N("FlangeWidth"),
                Shape = VariantResolver.Same(G("Bore"), "Hex") ? BoreShape.Hex : BoreShape.Round,
                Seal = SealFromName(G("Seal")),
            };
        }

        public static readonly string[] SealNames = { "Open", "Z", "ZZ", "RS", "2RS" };
        public static string SealName(Seal s) => s == Seal.TwoRS ? "2RS" : s.ToString();
        public static Seal SealFromName(string n) => n == "2RS" ? Seal.TwoRS : Enum.TryParse<Seal>(n, true, out var s) ? s : Seal.ZZ;

        /// <summary>Checks a spec can be modelled. Null if fine, else a readable problem.</summary>
        public static string Validate(BearingSpec s)
        {
            if (s.Bore <= 0 || s.OD <= 0 || s.Width <= 0) return "Enter the bore, outer diameter and width.";
            var boreSpan = s.Shape == BoreShape.Hex ? s.Bore / Math.Cos(Math.PI / 6) : s.Bore; // hex corners
            if (boreSpan >= s.OD * 0.92) return "The bore is too big for that outer diameter.";
            if (s.Flanged && s.FlangeOD <= s.OD + 0.2) return "The flange diameter must be bigger than the outer diameter.";
            if (s.Flanged && (s.FlangeWidth <= 0 || s.FlangeWidth >= s.Width)) return "The flange width must be more than 0 and less than the bearing width.";
            return null;
        }

        // ============================================================== extra entries
        /// <summary>
        /// Adds team/vendor bearings from JSON: [{"code","name","family","bore","od","width","flangeOD","flangeWidth",
        /// "hex","inch","alwaysFlanged","sku"}] (mm, or inches when "inch": true). Returns how many were added.
        /// </summary>
        public static int AddFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            var added = 0;
            foreach (var o in new JavaScriptSerializer().DeserializeObject(json) as object[] ?? new object[0])
            {
                if (!(o is Dictionary<string, object> d) || !d.ContainsKey("code")) continue;
                var inch = d.TryGetValue("inch", out var i) && i is bool ib && ib;
                double? Num(string k) => d.TryGetValue(k, out var v) && v != null && !(v is string) && !(v is bool)
                    ? Convert.ToDouble(v, CultureInfo.InvariantCulture) * (inch ? 25.4 : 1) : (double?)null;
                bool Flag(string k) => d.TryGetValue(k, out var v) && v is bool b && b;
                var e = new BearingEntry
                {
                    Code = Convert.ToString(d["code"], CultureInfo.InvariantCulture).Trim().ToUpperInvariant(),
                    Name = d.TryGetValue("name", out var n) ? Convert.ToString(n, CultureInfo.InvariantCulture) : null,
                    Family = d.TryGetValue("family", out var f) ? Convert.ToString(f, CultureInfo.InvariantCulture) : "Team bearings",
                    Bore = Num("bore") ?? 0, OD = Num("od") ?? 0, Width = Num("width") ?? 0,
                    FlangeOD = Num("flangeOD"), FlangeWidth = Num("flangeWidth"),
                    Shape = Flag("hex") ? BoreShape.Hex : BoreShape.Round,
                    Inch = inch, AlwaysFlanged = Flag("alwaysFlanged"), FixedCode = Flag("sku"),
                };
                if (e.Bore <= 0 || e.OD <= 0 || e.Width <= 0) continue;
                Db.RemoveAll(x => x.Code == e.Code && x.Shape == e.Shape);
                Db.Add(e);
                added++;
            }
            return added;
        }

        // ============================================================== database
        static List<BearingEntry> BuildDatabase()
        {
            var db = new List<BearingEntry>();
            void M(string family, string code, double d, double D, double B, double? fd = null, double? fb = null) =>
                db.Add(new BearingEntry { Family = family, Code = code, Bore = d, OD = D, Width = B, FlangeOD = fd, FlangeWidth = fb });
            void I(string family, string code, double d, double D, double B, double? fd = null, double? fb = null, BoreShape shape = BoreShape.Round, string name = null) =>
                db.Add(new BearingEntry
                {
                    Family = family, Code = code, Name = name, Inch = true, Shape = shape,
                    Bore = d * 25.4, OD = D * 25.4, Width = B * 25.4,
                    FlangeOD = fd * 25.4, FlangeWidth = fb * 25.4,
                });

            // ---- FRC / inch (R-series, FR flanged); hex-bore versions are the common FRC shaft bearings
            const string frc = "FRC / inch";
            I(frc, "R8", 0.5, 1.125, 0.3125, 1.25, 0.0625, BoreShape.Hex, "1/2 in hex bore bearing");
            I(frc, "R6", 0.375, 0.875, 0.28125, 0.969, 0.0625, BoreShape.Hex, "3/8 in hex bore bearing");
            I(frc, "R2", 0.125, 0.375, 0.15625, 0.44, 0.03);
            I(frc, "R3", 0.1875, 0.5, 0.196, 0.565, 0.042);
            I(frc, "R4", 0.25, 0.625, 0.196, 0.69, 0.042);
            I(frc, "R6", 0.375, 0.875, 0.28125, 0.969, 0.0625);
            I(frc, "R8", 0.5, 1.125, 0.3125, 1.25, 0.0625);
            I(frc, "R10", 0.625, 1.375, 0.34375);
            I(frc, "R12", 0.75, 1.625, 0.4375);

            // ---- goBILDA (flanged; flange thickness not published, so estimated)
            db.Add(new BearingEntry { Family = "goBILDA", Code = "1611-0514-0006", Name = "goBILDA 1611 Series", Bore = 6, OD = 14, Width = 5, FlangeOD = 15, FlangeWidth = 1, FlangeEstimated = true, AlwaysFlanged = true, FixedCode = true });
            db.Add(new BearingEntry { Family = "goBILDA", Code = "1611-0514-0008", Name = "goBILDA 1611 Series", Bore = 8, OD = 14, Width = 5, FlangeOD = 15, FlangeWidth = 1, FlangeEstimated = true, AlwaysFlanged = true, FixedCode = true });

            // ---- miniature metric (F = flanged)
            const string mini = "Miniature (6xx / 68x / 69x / MR)";
            M(mini, "623", 3, 10, 4, 11.5, 1); M(mini, "624", 4, 13, 5, 15, 1); M(mini, "625", 5, 16, 5, 18, 1);
            M(mini, "626", 6, 19, 6, 22, 1.5); M(mini, "627", 7, 22, 7, 25, 1.5); M(mini, "608", 8, 22, 7, 25, 1.5);
            M(mini, "609", 9, 24, 7, 27, 1.5); M(mini, "629", 9, 26, 8);
            M(mini, "604", 4, 12, 4, 14, 1); M(mini, "605", 5, 14, 5, 16, 1); M(mini, "606", 6, 17, 6, 19, 1.2); M(mini, "607", 7, 19, 6, 22, 1.5);
            M(mini, "683", 3, 7, 3, 8.1, 0.8); M(mini, "684", 4, 9, 4, 10.3, 1); M(mini, "685", 5, 11, 5, 12.5, 1);
            M(mini, "686", 6, 13, 5, 15, 1.1); M(mini, "687", 7, 14, 5, 16, 1.1); M(mini, "688", 8, 16, 5, 18, 1.1);
            M(mini, "693", 3, 8, 4, 9.5, 0.7); M(mini, "694", 4, 11, 4, 12.5, 1); M(mini, "695", 5, 13, 4, 15, 1);
            M(mini, "696", 6, 15, 5, 17, 1.2); M(mini, "697", 7, 17, 5, 19, 1.2); M(mini, "698", 8, 19, 6, 22, 1.5); M(mini, "699", 9, 20, 6, 22, 1.5);
            M(mini, "MR63", 3, 6, 2.5, 7.2, 0.6); M(mini, "MR74", 4, 7, 2.5, 8.2, 0.6); M(mini, "MR85", 5, 8, 2.5, 9.2, 0.6);
            M(mini, "MR105", 5, 10, 4, 11.6, 0.8); M(mini, "MR115", 5, 11, 4, 12.5, 0.8); M(mini, "MR126", 6, 12, 4, 13.6, 0.8);
            M(mini, "MR128", 8, 12, 3.5, 13.6, 0.8); M(mini, "MR148", 8, 14, 4, 15.6, 0.8);

            // ---- deep groove ball bearings (flanged versions get an estimated flange)
            void Series(string family, string prefix, params (double d, double D, double B)[] rows)
            {
                for (var i = 0; i < rows.Length; i++)
                {
                    var bore = rows[i].d;
                    var code = prefix + (bore == 10 ? "00" : bore == 12 ? "01" : bore == 15 ? "02" : bore == 17 ? "03" : ((int)(bore / 5)).ToString("00"));
                    M(family, code, rows[i].d, rows[i].D, rows[i].B);
                }
            }
            Series("Deep groove 60xx", "60", (10, 26, 8), (12, 28, 8), (15, 32, 9), (17, 35, 10), (20, 42, 12), (25, 47, 12), (30, 55, 13), (35, 62, 14), (40, 68, 15), (45, 75, 16), (50, 80, 16));
            Series("Deep groove 62xx", "62", (10, 30, 9), (12, 32, 10), (15, 35, 11), (17, 40, 12), (20, 47, 14), (25, 52, 15), (30, 62, 16), (35, 72, 17), (40, 80, 18), (45, 85, 19), (50, 90, 20));
            Series("Deep groove 63xx", "63", (10, 35, 11), (12, 37, 12), (15, 42, 13), (17, 47, 14), (20, 52, 15), (25, 62, 17), (30, 72, 19), (35, 80, 21), (40, 90, 23));
            Series("Thin section 68xx", "68", (10, 19, 5), (12, 21, 5), (15, 24, 5), (17, 26, 5), (20, 32, 7), (25, 37, 7), (30, 42, 7), (35, 47, 7), (40, 52, 7));
            Series("Thin section 69xx", "69", (10, 22, 6), (12, 24, 6), (15, 28, 7), (17, 30, 7), (20, 37, 9), (25, 42, 9), (30, 47, 9), (35, 55, 10), (40, 62, 12));
            return db;
        }
    }
}
