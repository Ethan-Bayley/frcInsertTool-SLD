using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using FrcInsert.Core;

namespace FrcInsert.Tests
{
    /// <summary>Tiny dependency-free test runner for the SolidWorks-independent Core code.</summary>
    static class Program
    {
        static int _failed;

        static int Main()
        {
            var tests = typeof(Program).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .Where(m => m.Name.StartsWith("Test")).OrderBy(m => m.MetadataToken).ToList();
            foreach (var t in tests)
            {
                try { t.Invoke(null, null); Console.WriteLine($"  ok    {t.Name}"); }
                catch (TargetInvocationException e)
                {
                    _failed++;
                    Console.WriteLine($"  FAIL  {t.Name}: {e.InnerException?.Message}");
                }
            }
            Console.WriteLine(_failed == 0 ? $"\nAll {tests.Count} tests passed." : $"\n{_failed} of {tests.Count} tests FAILED.");
            return _failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ helpers
        static void Eq<T>(T expected, T actual, string what = "")
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{what} expected <{expected}> but got <{actual}>");
        }
        static void True(bool cond, string what) { if (!cond) throw new Exception(what); }
        static void Throws<TEx>(Action a, string contains = null) where TEx : Exception
        {
            try { a(); }
            catch (TEx e)
            {
                if (contains != null && !e.Message.Contains(contains)) throw new Exception($"message '{e.Message}' lacks '{contains}'");
                return;
            }
            throw new Exception($"expected {typeof(TEx).Name}");
        }
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", name));
        static Dictionary<string, string> Sel(params string[] kv)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
            return d;
        }
        static string TempDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "frcinsert-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        // ------------------------------------------------------------------- tests
        static void TestParsesPythonExporterOutput()
        {
            var cat = Catalog.Parse(Fixture("python_catalog.json"));
            Eq(1, cat.Parts.Count, "parts");
            var p = cat.Parts[0];
            Eq("test-bearing", p.Id);
            Eq(PartMode.Variants, p.Mode);
            Eq(4, p.Variants.Count, "variants");
            Eq("true", p.Variants[0].Values["Flanged"], "bool normalised");
            Eq("1/2 in Hex", p.Variants[0].Values["bore"], "case-insensitive keys");
            Eq(ParamType.Boolean, p.Parameters[1].Type);
            True(p.DisplayThumbnail.StartsWith("thumbs/test-bearing/"), "thumbnail from first variant");
            Eq(64, p.Variants[0].Sha256.Length, "sha");
        }

        static void TestPartSearchAndComplete()
        {
            var cat = Builtins.AddTo(Catalog.Parse(Fixture("python_catalog.json")));
            var shaft = cat.Find("frc-shaft");
            var sel = PartSearch.Complete(shaft, Sel("Across flats", "7 mm", "Length", "300 mm + 19 mm"));
            Eq("7mm hex x 319 mm", VariantResolver.ConfigurationName(shaft, sel), "shaft by label, with a sum");
            Throws<FormatException>(() => PartSearch.Complete(shaft, Sel("Colour", "red")), "It has: Shape, Size");
            Throws<FormatException>(() => PartSearch.Complete(shaft, Sel("Shape", "Square")), "Hex, Round");

            var bearing = cat.Find("frc-bearing");
            True(VariantResolver.ConfigurationName(bearing, PartSearch.Complete(bearing, Sel("Code", "6205ZZ"))).StartsWith("6205ZZ 25x52x15"), "bearing from its code");
            True(VariantResolver.ConfigurationName(bearing, PartSearch.Complete(bearing, Sel("ID", "1 in", "OD", "60", "Width", "12 mm"))).StartsWith("Custom 25.4x60x12"), "custom bearing, plain mm");
            Throws<FormatException>(() => PartSearch.Complete(bearing, Sel("Code", "banana")), "isn't a bearing code");

            // one pick on a vendor part: the rest follow it
            var p = cat.Find("test-bearing");
            foreach (var v in p.Variants)
                foreach (var kv in v.Values)
                    True(VariantResolver.FindVariant(p, PartSearch.Complete(p, Sel(kv.Key, kv.Value))).Values[kv.Key] == kv.Value, $"pick {kv.Key}={kv.Value}");

            Eq("frc-bearing", PartSearch.Find(cat.Parts, "608ZZ")[0].Id, "a code finds the builder first");
            Eq("M5", PartSearch.Selection(cat.Find("frc-screw-metric"), "M5x12")["Size"], "screw typed in search");
            Eq(0, PartSearch.Find(cat.Parts, "no such thing").Count);
        }

        static void TestDefaultSelectionAndFindVariant()
        {
            var p = Catalog.Parse(Fixture("python_catalog.json")).Parts[0];
            var sel = VariantResolver.DefaultSelection(p);
            Eq(p.Variants[0], VariantResolver.FindVariant(p, sel));
            var v = VariantResolver.FindVariant(p, Sel("Bore", "maxspline", "Flanged", "FALSE"));
            True(v != null && v.File.Contains("MAXSpline__Flanged-False"), "case-insensitive match");
            Eq(null, VariantResolver.Validate(p, sel));
        }

        static void TestCascadingOptionsOnlyOfferExistingCombos()
        {
            var p = Catalog.Parse(Fixture("parametric_catalog.json")).Find("sparse-bearing");
            var opts = VariantResolver.ValidOptions(p, "Flanged", Sel("Bore", "MAXSpline", "Flanged", "true"));
            Eq("false", string.Join(",", opts), "MAXSpline only comes unflanged");
            opts = VariantResolver.ValidOptions(p, "Bore", Sel("Bore", "1/2 in Hex", "Flanged", "true"));
            Eq("1/2 in Hex", string.Join(",", opts), "flanged only comes in hex");
        }

        static void TestReconcileSnapsToValidVariant()
        {
            var p = Catalog.Parse(Fixture("parametric_catalog.json")).Find("sparse-bearing");
            var sel = Sel("Bore", "MAXSpline", "Flanged", "true"); // doesn't exist
            VariantResolver.Reconcile(p, sel, "Bore");
            Eq("MAXSpline", sel["Bore"], "keeps the changed key");
            Eq("false", sel["Flanged"], "snaps the other");
            True(VariantResolver.FindVariant(p, sel) != null, "valid after reconcile");
        }

        static void TestSingleFilePartBecomesOneVariant()
        {
            var p = Catalog.Parse(Fixture("parametric_catalog.json")).Find("single-file");
            Eq(1, p.Variants.Count);
            Eq("parts/single.x_t", p.Variants[0].File);
            Eq(0, VariantResolver.DefaultSelection(p).Count);
            True(VariantResolver.FindVariant(p, Sel()) != null, "empty selection finds it");
            Eq("Uncategorised", Catalog.Parse("{\"parts\":[{\"id\":\"x\",\"file\":\"x.step\"}]}").Parts[0].Category);
        }

        static void TestParametricDefaultsValidationAndUnits()
        {
            var p = Catalog.Parse(Fixture("parametric_catalog.json")).Find("tube-2x1");
            Eq(PartMode.Parametric, p.Mode);
            var sel = VariantResolver.DefaultSelection(p);
            Eq("12", sel["Length"]);
            Eq("0.5in Grid", sel["Pattern"]);
            Eq(null, VariantResolver.Validate(p, sel));
            sel["Length"] = "80";
            True(VariantResolver.Validate(p, sel).Contains("at most 72"), "max");
            sel["Length"] = "abc";
            True(VariantResolver.Validate(p, sel).Contains("enter a number"), "nan");
            Eq(0.3048, Math.Round(VariantResolver.ToSystemUnits(12, "in"), 6), "in->m");
            Eq(0.15, VariantResolver.ToSystemUnits(150, "mm"), "mm->m");
            Eq(Math.Round(Math.PI / 2, 9), Math.Round(VariantResolver.ToSystemUnits(90, "deg"), 9), "deg->rad");
            Eq("EX-2X1", p.Properties["PartNo"]);
            Eq("https://example.com/tube", p.ProductUrl);
        }

        static void TestSlugIsDeterministicAndSafe()
        {
            Eq("Length-12.5__Pattern-0.5in-Grid", VariantResolver.Slug(Sel("Pattern", "0.5in Grid", "Length", "12.5")));
            Eq(VariantResolver.Slug(Sel("a", "1", "b", "2")), VariantResolver.Slug(Sel("b", "2", "a", "1")));
            Eq("default", VariantResolver.Slug(Sel()));
            var longSlug = VariantResolver.Slug(Sel("x", new string('y', 300)));
            True(longSlug.Length <= 90, "long slug truncated");
            True(longSlug.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "file-name safe");
        }

        static void TestBadCatalogGivesHelpfulError()
        {
            Throws<FormatException>(() => Catalog.Parse("{\"parts\":[{\"name\":\"no id\"}]}"), "missing 'id'");
            Throws<FormatException>(() => Catalog.Parse("{\"parts\":[{\"id\":\"p1\"}]}"), "'p1'");
            Throws<FormatException>(() => Catalog.Parse("{\"parts\":[{\"id\":\"p2\",\"mode\":\"parametric\"}]}"), "master");
        }

        static void TestLocalLibraryFolder()
        {
            var dir = TempDir();
            Directory.CreateDirectory(Path.Combine(dir, "parts"));
            File.WriteAllText(Path.Combine(dir, "catalog.json"), "{\"parts\":[{\"id\":\"p\",\"file\":\"parts/p.x_t\"}]}");
            File.WriteAllText(Path.Combine(dir, "parts", "p.x_t"), "geometry");
            var lib = new Library(dir, TempDir());
            True(!lib.IsRemote, "local");
            Eq(1, lib.Load().Parts.Count);
            Eq(Path.Combine(dir, "parts", "p.x_t"), lib.GetFile("parts/p.x_t"));
            Throws<LibraryException>(() => lib.GetFile("parts/missing.x_t"), "missing");
            Throws<LibraryException>(() => new Library(Path.Combine(dir, "nope")).Load(), "No catalog.json");
        }

        static void TestRemoteLibraryDownloadsVerifiesCachesAndWorksOffline()
        {
            var files = new Dictionary<string, byte[]>
            {
                ["/lib/catalog.json"] = Encoding.UTF8.GetBytes(
                    "{\"parts\":[{\"id\":\"p\",\"variants\":[{\"values\":{},\"file\":\"parts/p.x_t\"," +
                    "\"sha256\":\"" + Sha("geometry") + "\"}]}]}"),
                ["/lib/parts/p.x_t"] = Encoding.UTF8.GetBytes("geometry"),
                ["/lib/bad.x_t"] = Encoding.UTF8.GetBytes("tampered"),
            };
            using (var server = new MiniHttpServer(files))
            {
                var cache = TempDir();
                var lib = new Library($"http://127.0.0.1:{server.Port}/lib/", cache);
                True(lib.IsRemote, "remote");
                Eq(1, lib.Load().Parts.Count);
                True(!lib.LoadedFromCache, "fresh");
                var v = lib.Catalog.Parts[0].Variants[0];
                var path = lib.GetFile(v.File, v.Sha256);
                Eq("geometry", File.ReadAllText(path));
                True(path.StartsWith(cache), "cached under cache dir");
                var hits = server.Requests;
                lib.GetFile(v.File, v.Sha256);
                Eq(hits, server.Requests, "second GetFile served from cache");
                Throws<LibraryException>(() => lib.GetFile("bad.x_t", Sha("geometry")), "Checksum");
                Throws<LibraryException>(() => lib.GetFile("nothere.x_t"), "404");

                server.Dispose(); // go "offline"
                var offline = new Library($"http://127.0.0.1:{server.Port}/lib/", cache);
                Eq(1, offline.Load().Parts.Count);
                True(offline.LoadedFromCache, "falls back to cached catalog");
            }
        }

        static void TestSettingsRoundTripFavoritesRecent()
        {
            var file = Path.Combine(TempDir(), "settings.json");
            var s = new Settings { CatalogSource = @"D:\library", CopyIntoProject = false };
            s.ToggleFavorite("a");
            for (var i = 0; i < 20; i++) s.AddRecent("p" + i);
            s.AddRecent("p5");
            s.Save(file);
            var back = Settings.Load(file);
            Eq(@"D:\library", back.CatalogSource);
            Eq(false, back.CopyIntoProject);
            True(back.IsFavorite("A"), "favourite (case-insensitive)");
            Eq(15, back.Recent.Count, "recent capped");
            Eq("p5", back.Recent[0], "most recent first");
            back.ToggleFavorite("a");
            True(!back.IsFavorite("a"), "unfavourite");
            // no settings file: the default catalog, or the vendor library when one has been built on this computer
            var expected = Settings.InstalledVendorLibrary ?? Settings.DefaultCatalog;
            Eq(expected, Settings.Load(Path.Combine(TempDir(), "none.json")).CatalogSource, "defaults");
        }

        static void TestEquationPlanForConfigurations()
        {
            var p = Catalog.Parse(Fixture("parametric_catalog.json")).Find("eq-tube");
            var sel = VariantResolver.DefaultSelection(p);
            Eq("2x1", sel["Size"]);
            Eq("false", sel["Holes"], "boolean default");
            Eq("Plain", sel["Style"]);
            sel["Style"] = "Plain";
            // Style has no values map and isn't a quantity -> a readable validation error
            True(VariantResolver.Validate(p, sel).Contains("\"values\" map"), "unmapped option rejected");
            p.Parameters.RemoveAt(4); sel.Remove("Style");

            sel["Wall"] = "0.125 in"; sel["Holes"] = "true"; sel["Length"] = "20";
            Eq(null, VariantResolver.Validate(p, sel));
            var plan = VariantResolver.Plan(p, sel);
            Eq("Size=2x1 Wall=0.125in Holes=true Length=20in", plan.ConfigurationName);
            Eq("Width = 2in; Height = 1in; Wall = 0.125in; Holes = 1; Length = 20in", string.Join("; ", plan.Assignments));
            True(plan.Assignments.All(a => !a.IsDimension), "all global variables");

            // same values written differently -> same configuration (so re-insert reuses it)
            var again = new Dictionary<string, string>(sel, StringComparer.OrdinalIgnoreCase) { ["Length"] = "20.0", ["Wall"] = "0.125in" };
            Eq(plan.ConfigurationName, VariantResolver.ConfigurationName(p, again));
            sel["Size"] = "1x1";
            Eq("Width = 1in; Height = 1in", string.Join("; ", VariantResolver.Plan(p, sel).Assignments.Take(2)));
        }

        static void TestPlanDimensionsConfigsAndQuantities()
        {
            var tube = Catalog.Parse(Fixture("parametric_catalog.json")).Find("tube-2x1");
            var plan = VariantResolver.Plan(tube, VariantResolver.DefaultSelection(tube));
            Eq("0.5in Grid", plan.BaseConfiguration, "config-driven param picks the base configuration");
            Eq("Length = 12in", string.Join("; ", plan.Assignments));

            var dimPart = Catalog.Parse("{\"parts\":[{\"id\":\"d\",\"mode\":\"parametric\",\"file\":\"d.SLDPRT\",\"parameters\":[" +
                "{\"key\":\"Len\",\"type\":\"number\",\"unit\":\"mm\",\"default\":150,\"drives\":\"D1@Boss-Extrude1\"}]}]}").Parts[0];
            var a = VariantResolver.Plan(dimPart, VariantResolver.DefaultSelection(dimPart)).Assignments.Single();
            True(a.IsDimension, "D1@... is a dimension");
            Eq(0.15, Math.Round(a.SystemValue.Value, 9), "mm -> m");
            Eq("0.125in", VariantResolver.ParseQuantity(" 0.125 in ").Value.rhs);
            Eq("3", VariantResolver.ParseQuantity("3").Value.rhs);
            True(VariantResolver.ParseQuantity("1/2 in Hex") == null, "not a quantity");
            Eq("Bore=1-2 in Hex", VariantResolver.ConfigurationName(
                new CatalogPart { Id = "x", Parameters = new List<CatalogParameter> { new CatalogParameter { Key = "Bore", Options = { "1/2 in Hex" } } } },
                Sel("Bore", "1/2 in Hex")), "illegal characters replaced");
        }

        static void TestMateConnectorsFromExporter()
        {
            var p = Catalog.Parse(Fixture("python_catalog.json")).Parts[0];
            var flanged = p.Variants.First(v => v.Values["Flanged"] == "true");
            var plain = p.Variants.First(v => v.Values["Flanged"] == "false");
            Eq("Center,Top", string.Join(",", flanged.Connectors.Select(c => c.Name)));
            True(flanged.Connectors.All(c => c.HasFrame), "exported connectors carry a full frame");
            Eq(0.0079375, flanged.Connectors[1].Origin[2], "Top position for this configuration");
            Eq(0.00635, plain.Connectors[1].Origin[2], "Top moves with the configuration");
            Eq("Center,Top", string.Join(",", p.ConnectorNames), "names offered for mating");

            var names = Catalog.Parse("{\"parts\":[{\"id\":\"m\",\"mode\":\"parametric\",\"file\":\"m.SLDPRT\",\"connectors\":[\"Start\",\"End\"]}]}").Parts[0];
            Eq("Start,End", string.Join(",", names.ConnectorNames), "masters list coordinate system names only");
            True(names.Connectors.All(c => !c.HasFrame), "name-only connectors have no frame");
        }

        static void TestBearingCodesParse()
        {
            var m = Bearings.Parse("6205ZZ");
            Eq("6205ZZ", m.Code); Eq(25.0, m.Spec.Bore); Eq(52.0, m.Spec.OD); Eq(15.0, m.Spec.Width);
            Eq(Seal.ZZ, m.Spec.Seal); True(!m.Spec.Flanged, "not flanged");

            m = Bearings.Parse(" f608-2rs ");
            Eq("F608-2RS", m.Code); Eq(8.0, m.Spec.Bore); Eq(22.0, m.Spec.OD); Eq(7.0, m.Spec.Width);
            True(m.Spec.Flanged, "F = flanged"); Eq(25.0, m.Spec.FlangeOD); Eq(1.5, m.Spec.FlangeWidth); Eq(Seal.TwoRS, m.Spec.Seal);

            m = Bearings.Parse("F6205ZZ");
            True(m.Spec.Flanged && m.Estimated && m.Spec.FlangeOD > 52, "flanged 6205 gets an estimated flange");

            m = Bearings.Parse("FR8ZZ-HEX");
            Eq(BoreShape.Hex, m.Spec.Shape); Eq(12.7, Math.Round(m.Spec.Bore, 3)); Eq(28.575, Math.Round(m.Spec.OD, 3));
            Eq(31.75, Math.Round(m.Spec.FlangeOD, 3), "1.25 in flange"); Eq("FR8ZZ-HEX", m.Code);

            m = Bearings.Parse("MF105ZZ");
            Eq("MF105ZZ", m.Code); Eq(5.0, m.Spec.Bore); Eq(10.0, m.Spec.OD); True(m.Spec.Flanged, "MF = flanged MR");

            m = Bearings.Parse("GB-1611-0514-0008");
            Eq("1611-0514-0008", m.Code); Eq(8.0, m.Spec.Bore); Eq(14.0, m.Spec.OD); True(m.Spec.Flanged && m.Estimated, "goBILDA flanged, thickness estimated");

            True(Bearings.Parse("banana") == null, "unknown code");
            True(Bearings.Parse("6299") == null, "unknown size");
        }

        static void TestBearingDimensionsToCode()
        {
            var s = new BearingSpec { Bore = 25, OD = 52, Width = 15, Seal = Seal.ZZ };
            Eq("6205ZZ", Bearings.Match(s).Code);
            s.Seal = Seal.TwoRS; Eq("6205-2RS", Bearings.Match(s).Code);
            s.Seal = Seal.Open; s.Flanged = true; s.FlangeOD = 57; s.FlangeWidth = 2; Eq("F6205", Bearings.Match(s).Code);

            // inch numbers typed in mm (rounded) still match
            var r8 = new BearingSpec { Bore = 12.7, OD = 28.58, Width = 7.94, Seal = Seal.ZZ, Flanged = true, FlangeOD = 31.75, FlangeWidth = 1.5875 };
            Eq("FR8ZZ", Bearings.Match(r8).Code);
            r8.Shape = BoreShape.Hex; Eq("FR8ZZ-HEX", Bearings.Match(r8).Code);

            var gb = Bearings.Parse("1611-0514-0006").Spec;
            Eq("1611-0514-0006", Bearings.Match(gb).Code, "goBILDA round-trips");
            gb.Flanged = false;
            True(Bearings.Match(gb).Code == "", "unflanged goBILDA size isn't a standard bearing");

            var custom = Bearings.Match(new BearingSpec { Bore = 26, OD = 52, Width = 15 });
            Eq("", custom.Code);
            True(custom.Message.Contains("6205"), "suggests nearest: " + custom.Message);

            // round trip: code -> spec -> code for every database entry
            foreach (var e in Bearings.All)
            {
                var code = e.FixedCode ? e.Code : e.Code + (e.Shape == BoreShape.Hex ? "ZZ-HEX" : "ZZ");
                var parsed = Bearings.Parse(code);
                True(parsed != null, "parses " + code);
                Eq(parsed.Code, Bearings.Match(parsed.Spec).Code, "round trip " + code);
            }
        }

        static void TestBearingSelectionAndValidation()
        {
            var m = Bearings.Parse("F608ZZ");
            var sel = Bearings.ToSelection(m.Spec, m.Code);
            Eq("F608ZZ 8x22x7 F25x1.5", Bearings.ConfigurationName(sel));
            var back = Bearings.FromSelection(sel);
            Eq(m.Code, Bearings.Match(back).Code, "selection round trip");
            Eq(null, Bearings.Validate(back));
            back.FlangeOD = 21; True(Bearings.Validate(back).Contains("flange diameter"), "flange smaller than OD");
            back = Bearings.FromSelection(sel); back.Bore = 21; True(Bearings.Validate(back).Contains("bore"), "bore too big");
            Eq(2, Bearings.AddFromJson("[{\"code\":\"TEAM-1\",\"bore\":0.5,\"od\":1,\"width\":0.25,\"inch\":true,\"sku\":true}," +
                                      "{\"code\":\"X9\",\"bore\":10,\"od\":20,\"width\":5}]"), "team entries");
            Eq(12.7, Math.Round(Bearings.Parse("TEAM-1").Spec.Bore, 3));
        }

        static void TestScrewBuilder()
        {
            var metric = Builtins.Screw(true);
            var sel = VariantResolver.DefaultSelection(metric);
            Eq("M3", sel["Size"]); Eq("10", sel["Length"]); Eq(Screws.Types[0], sel["Type"]);
            Eq("M3x10 SHCS", VariantResolver.ConfigurationName(metric, sel));
            Eq(null, VariantResolver.Validate(metric, sel));
            var plan = VariantResolver.Plan(metric, sel);
            var a = plan.Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("1", a["Type"]); Eq("3mm", a["D"]); Eq("5.5mm", a["CapD"]); Eq("10mm", a["L"]);
            Eq("1.86mm", a["FlatH"], "flat head height from 90° countersink");

            sel["Type"] = Screws.Types[2]; sel["Size"] = "M5"; sel["Length"] = "16";
            Eq("M5x16 FHCS", VariantResolver.ConfigurationName(metric, sel));
            sel["Length"] = "500";
            True(VariantResolver.Validate(metric, sel).Contains("at most 200"), "length range");

            var inch = Builtins.Screw(false);
            var isel = VariantResolver.DefaultSelection(inch);
            Eq("#10-32 x 0.5 SHCS", VariantResolver.ConfigurationName(inch, isel));
            isel["Size"] = "1/4-20"; isel["Type"] = Screws.Types[1]; isel["Length"] = "0.75";
            Eq("1⁄20 x 0.75 BHCS".Replace("1⁄20", "1⁄4-20"), VariantResolver.ConfigurationName(inch, isel), "no '/' in config names");
            var ia = VariantResolver.Plan(inch, isel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("0.25in", ia["D"]); Eq("0.75in", ia["L"]); Eq("2", ia["Type"]);
            True(Math.Abs(Screws.FlatHeadHeight(Screws.Inch.First(x => x.Name == "1/4-20"), false) - (0.507 - 0.25) / 2 / Math.Tan(41 * Math.PI / 180)) < 1e-12, "82° countersink");

            var cat = Builtins.AddTo(new Catalog());
            Eq(6, cat.Parts.Count, "bearing + 2 screw + shaft + 2 nut builders");
            True(cat.Parts.All(x => x.Programs.Count == 0 && x.IsFor("FRC") && x.IsFor("FTC")), "builders show on both tabs");
        }

        static void TestUnitsParsing()
        {
            void P(string text, string box, double want, string wantUnit)
            {
                True(Units.TryParse(text, box, out var v, out var u), $"parses '{text}'");
                True(Math.Abs(v - want) < 1e-9 && u == wantUnit, $"'{text}' in a {box} box -> {v} {u} (want {want} {wantUnit})");
            }
            P("25.4", "mm", 25.4, "mm");
            P("1in", "mm", 1, "in");
            P("1 in", "mm", 1, "in");
            P("1\"", "mm", 1, "in");
            P("1/2in", "mm", 0.5, "in");
            P("1 1/2\"", "mm", 1.5, "in");
            P("2.5cm", "in", 2.5, "cm");
            P("6", "in", 6, "in");
            P("1ft", "in", 1, "ft");
            P("1in + 5mm", "mm", 30.4, "mm");
            P("10 - 2mm", "mm", 8, "mm");
            // sums
            P("19*2", "mm", 38, "mm");
            P("19 x 2", "in", 38, "in");
            P("=19×2", "mm", 38, "mm");
            P("2+3*4", "mm", 14, "mm");
            P("(2+3)*4", "mm", 20, "mm");
            P("(100 - 2*3.5)/2", "mm", 46.5, "mm");
            P("100-10-5", "mm", 85, "mm");
            P("100/10/2", "mm", 5, "mm");
            P("-5 + 10", "mm", 5, "mm");
            P("10 - -5", "mm", 15, "mm");
            P("2*1in", "mm", 2, "in");
            P("2x1in", "mm", 2, "in");
            P("1inx2", "mm", 2, "in");
            P("3*1 1/2\"", "mm", 4.5, "in");
            P("3*1/2in", "mm", 1.5, "in");
            P("(19*2)in", "mm", 38, "in");
            P("1in + 2*5", "mm", 35.4, "mm");
            P("2*(1in + 5)", "mm", 60.8, "mm");
            P("1in/2 + 1in", "mm", 1.5, "in");
            P("10in/2in", "mm", 5, "mm");
            P("1ft - 1in", "in", 11, "in");
            P("5.", "mm", 5, "mm");
            P("19*2", "", 38, "");
            P("90/4 deg", "deg", 22.5, "deg");
            P("45 deg", "deg", 45, "deg");
            foreach (var bad in new[] { "19*", "*2", "(19*2", "19*2)", "19**2", "1/0", "1/(2-2)", "2in*3in", "5 5", "1..2", "()", "=", "19*2 bolts", "1inmm", "(1in)mm",
                                        new string('(', 5000) })
                True(!Units.TryParse(bad, "mm", out _, out _), $"rejects '{(bad.Length > 20 ? "((((…" : bad)}'");
            True(!Units.TryParse("5 + 1in", "deg", out _, out _), "a length plus a plain number in a box that isn't a length");
            Eq("38 mm", Units.Normalise("19*2", "mm"));
            Eq("38", Units.NormaliseNumber("19*2", ""));
            Eq("22.5 deg", Units.NormaliseNumber("90/4", "deg"));
            Eq(null, Units.NormaliseNumber("19*2", "mm"), "lengths go through Normalise");
            var sums = Builtins.Shaft();
            var typed = VariantResolver.DefaultSelection(sums); typed["Length"] = Units.Normalise("19*2", "mm");
            var plain = VariantResolver.DefaultSelection(sums); plain["Length"] = "38 mm";
            Eq(VariantResolver.ConfigurationName(sums, plain), VariantResolver.ConfigurationName(sums, typed), "19*2 is the 38 mm shaft");
            True(Math.Abs(Units.Convert(1, "in", "mm") - 25.4) < 1e-12, "1 in = 25.4 mm");
            True(!Units.TryParse("abc", "mm", out _, out _) && !Units.TryParse("", "mm", out _, out _), "rejects junk");

            // a number option can carry its own unit: range checks convert, equations keep what was typed
            var shaft = Builtins.Shaft();
            var sel = VariantResolver.DefaultSelection(shaft);
            sel["Length"] = "152.4 mm";
            Eq(null, VariantResolver.Validate(shaft, sel), "152.4 mm is in range for an inch parameter");
            var a = VariantResolver.Plan(shaft, sel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("152.4mm", a["L"], "the equation uses the unit typed");
            Eq("1⁄2 hex x 6 in", VariantResolver.ConfigurationName(shaft, sel), "named in the parameter's own unit, whatever was typed");
            sel["Length"] = "3 m";
            True(VariantResolver.Validate(shaft, sel)?.Contains("at most 96 in") == true, "range checked in the parameter's unit");
            var screw = Builtins.Screw(false);
            var ss = VariantResolver.DefaultSelection(screw);
            ss["Length"] = "12.7mm";
            Eq("#10-32 x 0.5 SHCS", VariantResolver.ConfigurationName(screw, ss), "screws are named in their own unit");
        }

        static void TestPlaceholderLibrarySources()
        {
            True(Settings.IsPlaceholderSource(null) && Settings.IsPlaceholderSource(Settings.DefaultCatalog), "default");
            True(Settings.IsPlaceholderSource(Settings.LegacyDefaultCatalog), "the old default (which never existed) too");
            True(Settings.DefaultCatalog.EndsWith("/samples/library/catalog.json"), "default is the repo's sample library");
            True(File.Exists(Path.Combine(RepoRoot(), "samples", "library", "catalog.json")), "the default library exists in the repo");
            True(Settings.IsPlaceholderSource(@"C:\Repo\frcInsertTool-SLD\samples\library\"), "repo sample library");
            True(!Settings.IsPlaceholderSource(@"\\server\team\library") && !Settings.IsPlaceholderSource("https://example.com/catalog.json"),
                "a library someone chose stays");
        }

        static void TestConvertedNameFitsWindowsPaths()
        {
            var dir = @"C:\Users\someone\RedbacksDesignLib\vendor-library\converted\sw33\am-8-in-hd-pneumatic-wheel-hub-assembly-1-125-in-bearing-bore";
            var id = "am-8-in-hd-pneumatic-wheel-hub-assembly-1-125-in-bearing-bore";
            var src = @"C:\lib\parts\x\am-8-in-hd-pneumatic-wheel-hub-assembly-1-125-in-bearing-bore.step";
            var name = Library.ConvertedName(dir, id, src);
            True(Path.Combine(dir, name + ".SLDPRT").Length <= 240, "long names are shortened to fit");
            Eq(name, Library.ConvertedName(dir, id, src), "stable, so the converted file is found again");
            True(name != Library.ConvertedName(dir, id, src.Replace("bore.step", "bore2.step")), "still unique");
            Eq("gb-1__plate", Library.ConvertedName(@"C:\lib\converted\sw33\gb-1", "gb-1", @"C:\p\plate.step"), "short names unchanged");
        }

        static void TestFindConvertedFromAnotherPc()
        {
            var id = "am-8-in-hd-pneumatic-wheel-hub-assembly-1-125-in-bearing-bore-with-a-much-longer-id-than-usual";
            var src = @"C:\lib\parts\x\am-8-in-hd-pneumatic-wheel-hub-assembly-1-125-in-bearing-bore-long-file-name.step";
            var root = Path.Combine(Path.GetTempPath(), "frc-find-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var here = Path.Combine(root, "converted", "sw33", id);
            Directory.CreateDirectory(here);
            try
            {
                Eq(null, Library.FindConverted(here, id, src), "nothing converted yet");
                // named on a PC whose library sat at a longer path: shortened differently, same hash at the end
                var elsewhere = Path.Combine(@"C:\Users\a-much-longer-user-name\RedbacksDesignLib\vendor-library\converted\sw33", id);
                var name = Library.ConvertedName(elsewhere, id, src);
                True(name != Library.ConvertedName(here, id, src), "the two PCs name it differently");
                File.WriteAllText(Path.Combine(here, name + ".SLDPRT"), "part");
                Eq(Path.Combine(here, name + ".SLDPRT"), Library.FindConverted(here, id, src), "found by its hash");
                Eq(null, Library.FindConverted(here, id, src.Replace("name.step", "other.step")), "not another file's");
                Eq(null, Library.FindConverted(Path.Combine(root, "nope"), id, src), "missing folder");
            }
            finally { Directory.Delete(root, true); }
        }

        static void TestNutBuilder()
        {
            var metric = Builtins.Nut(true);
            var sel = VariantResolver.DefaultSelection(metric);
            Eq("Hex nut", sel["Type"]); Eq("M3", sel["Size"]);
            Eq("M3 hex nut", VariantResolver.ConfigurationName(metric, sel));
            var a = VariantResolver.Plan(metric, sel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("1", a["Type"]); Eq("5.5mm", a["NutAF"]); Eq("2.4mm", a["NutH"]); Eq("7mm", a["WOD"]);
            sel["Type"] = "Flat washer";
            Eq("M3 flat washer", VariantResolver.ConfigurationName(metric, sel));

            var inch = Builtins.Nut(false);
            var isel = VariantResolver.DefaultSelection(inch);
            Eq("#10-32 hex nut", VariantResolver.ConfigurationName(inch, isel));
            isel["Type"] = "Flat washer";
            Eq("#10 flat washer", VariantResolver.ConfigurationName(inch, isel), "washers don't carry the thread");
            isel["Size"] = "1/4-20";
            Eq("1⁄4 flat washer", VariantResolver.ConfigurationName(inch, isel));
            True(Nuts.Inch.Select(s => s.Name).SequenceEqual(Screws.Inch.Select(s => s.Name)) &&
                 Nuts.Metric.Select(s => s.Name).SequenceEqual(Screws.Metric.Select(s => s.Name)), "same sizes as the screw builder");
            True(Nuts.Metric.Concat(Nuts.Inch).All(s => s.NutAF > s.D && s.WasherOD > s.WasherID && s.WasherID > s.D), "sane sizes");
        }

        static void TestShaftBuilder()
        {
            var shaft = Builtins.Shaft();
            var sel = VariantResolver.DefaultSelection(shaft);
            Eq("Hex", sel["Shape"]); Eq("12.7", sel["Size"]); Eq("6", sel["Length"]);
            Eq("1⁄2 hex x 6 in", VariantResolver.ConfigurationName(shaft, sel), "no '/' in config names");
            Eq(null, VariantResolver.Validate(shaft, sel));
            var a = VariantResolver.Plan(shaft, sel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("1", a["Type"]); Eq("12.7mm", a["S"]); Eq("6in", a["L"]);

            sel["Shape"] = "Round"; sel["Size"] = "8 mm"; sel["Length"] = "4.25";
            a = VariantResolver.Plan(shaft, sel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("2", a["Type"]); Eq("8mm", a["S"], "metric stock stays exact"); Eq("4.25in", a["L"]);
            Eq("8mm round x 107.95 mm", Shafts.ConfigurationName(sel), "a metric shaft reads in mm");
            sel["Length"] = "123.4 mm";
            Eq("8mm round x 123.4 mm", Shafts.ConfigurationName(sel));

            // any size can be typed, in any unit, and gets one name
            string Name(string shape, string size) { sel["Shape"] = shape; sel["Size"] = size; return VariantResolver.Validate(shaft, sel) ?? Shafts.From(sel).Short; }
            Eq("1/2 hex", Name("Hex", "1/2 in")); Eq("1/2 hex", Name("Hex", "12.7 mm")); Eq("1/2 hex", Name("Hex", "0.5in"));
            Eq("5/16 hex", Name("Hex", "5/16 in")); Eq("1in round", Name("Round", "1 in")); Eq("1-1/4in round", Name("Round", "1 1/4 in"));
            Eq("7.35mm round", Name("Round", "7.35")); Eq("12mm hex", Name("Hex", "1.2 cm"));
            a = VariantResolver.Plan(shaft, sel).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("1.2cm", a["S"]); Eq("5mm", a["TapD"], "the end tap follows the size");
            True(Name("Round", "0.5 mm").Contains("at least 1 mm"), "too thin"); True(Name("Round", "abc").Contains("enter a number"), "not a size");
            sel["Shape"] = "Round"; sel["Size"] = "2 mm"; sel["End1"] = "Tapped hole";
            True(VariantResolver.Validate(shaft, sel).Contains("too thin for a tapped end"), "2 mm can't be tapped");
            sel["End1"] = "Plain";
            Eq(null, VariantResolver.Validate(shaft, sel));
            sel["Size"] = "8 mm";

            // the labels and the lists beside the boxes follow the shape
            var size = shaft.Parameters.First(p => p.Key == "Size");
            Eq("Diameter", size.LabelFor(sel)); True(size.Suggest(sel).Contains("8 mm"), "common round sizes");
            foreach (var hex in new[] { true, false })
                foreach (var s in Shafts.CommonSizes(hex))
                {
                    sel["Shape"] = hex ? "Hex" : "Round"; sel["Size"] = s;
                    Eq(null, VariantResolver.Validate(shaft, sel), s);
                }

            // shafts inserted when shape and size were one list still load
            foreach (var (old, now) in new[] { ("1/2 in. hex", "1/2 hex"), ("3/8 in. round", "3/8 round"), ("8 mm round", "8mm round") })
            {
                var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Profile"] = old, ["Length"] = "6" };
                shaft.Upgrade(saved);
                True(!saved.ContainsKey("Profile"), "old key gone"); Eq(now, Shafts.From(saved).Short);
            }
            sel["Length"] = "200";
            True(VariantResolver.Validate(shaft, sel).Contains("at most 96"), "length range");

            // ends: plain / tapped hole / bolt + washer, with the profile's tap and retaining bolt
            var e = VariantResolver.DefaultSelection(shaft);
            Eq("Plain", e["End1"]); Eq("Plain", e["End2"]);
            e["End1"] = "Tapped hole"; e["End2"] = "Bolt + washer";
            Eq("1⁄2 hex x 6 in T-B", VariantResolver.ConfigurationName(shaft, e));
            var ea = VariantResolver.Plan(shaft, e).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("1", ea["End1"]); Eq("2", ea["End2"]); Eq("5mm", ea["TapD"], "M6 tap drill"); Eq("12mm", ea["WasherOD"], "M6 washer");
            e["Shape"] = "Round"; e["Size"] = "8 mm"; e["End2"] = "Plain";
            var em = VariantResolver.Plan(shaft, e).Assignments.ToDictionary(x => x.Target, x => x.Rhs);
            Eq("3.3mm", em["TapD"], "M4 tap drill"); Eq("7.6mm", em["HeadD"], "M4 button head");
            Eq("8mm round x 152.4 mm T-P", VariantResolver.ConfigurationName(shaft, e));
        }

        static void TestOneCopyPerProject()
        {
            var top = Path.Combine(Path.GetTempPath(), "rdl-projectfiles-" + Guid.NewGuid().ToString("N"));
            try
            {
                string Dir(params string[] p) => Directory.CreateDirectory(Path.Combine(new[] { top }.Concat(p).ToArray())).FullName;
                Dir("robot", ".git", "COTS");
                var intake = Dir("robot", "CAD", "Intake", "COTS");
                var transition = Dir("robot", "CAD", "Transition");
                var loose = Dir("loose");
                var robot = Path.Combine(top, "robot");
                File.WriteAllText(Path.Combine(intake, "a.SLDPRT"), "");
                File.WriteAllText(Path.Combine(robot, ".git", "COTS", "b.SLDPRT"), "");
                File.WriteAllText(Path.Combine(transition, "c.SLDPRT"), "");

                Eq(robot, ProjectFiles.Root(transition));
                Eq(loose, ProjectFiles.Root(loose));
                Eq(true, ProjectFiles.Contains(robot, Path.Combine(intake, "a.SLDPRT")));
                Eq(false, ProjectFiles.Contains(robot, robot + "2\\a.SLDPRT"));
                Eq(Path.Combine(intake, "a.SLDPRT"), ProjectFiles.FindInCots(robot, "COTS", "a.SLDPRT"));
                Eq(null, ProjectFiles.FindInCots(robot, "COTS", "b.SLDPRT")); // Git's own folder
                Eq(null, ProjectFiles.FindInCots(robot, "COTS", "c.SLDPRT")); // not a COTS folder
                Eq("CAD\\Intake\\COTS", ProjectFiles.Relative(robot, intake));
                Eq("C:\\x\\p (3).SLDPRT", ProjectFiles.OtherName("C:\\x\\p.SLDPRT", p => p.EndsWith(" (2).SLDPRT")));
            }
            finally { Directory.Delete(top, true); }
        }

        static void TestCutToLength()
        {
            string Part(string cat, params string[] options) => "{\"parts\":[{\"id\":\"s\",\"name\":\"S\",\"vendor\":\"goBILDA\",\"category\":\"" + cat + "\",\"parameters\":[{\"key\":\"Option\",\"type\":\"enum\",\"options\":[" +
                string.Join(",", options.Select(o => "\"" + o.Replace("\"", "\\\"") + "\"")) + "]}],\"variants\":[" +
                string.Join(",", options.Select((o, i) => "{\"values\":{\"Option\":\"" + o.Replace("\"", "\\\"") + "\"},\"file\":\"" + i + ".step\",\"partNo\":\"pn" + i + "\"}")) + "]}]}";
            const string shafts = "Extrusions & Shafts/Shafts";
            CatalogPart P(string cat, params string[] options) => Catalog.Parse(Part(cat, options)).Parts[0];

            // two materials: a Type list and a length box
            var rex = P(shafts, "Aluminum, 1200mm Length", "Aluminum, 96mm Length", "Aluminum, 43mm Length", "Stainless Steel, 100mm Length", "Stainless Steel, 300mm Length");
            Eq("Type,Length", string.Join(",", rex.Parameters.Select(p => p.Key)));
            var sel = VariantResolver.DefaultSelection(rex);
            Eq("Aluminum", sel["Type"]); Eq("96", sel["Length"]);
            Eq(null, VariantResolver.Validate(rex, sel));
            True(!rex.Cut.NeedsCut(sel), "96 is sold"); Eq("pn1", VariantResolver.FindVariant(rex, sel).PartNo);
            sel["Length"] = "123.45 mm";
            Eq(null, VariantResolver.Validate(rex, sel)); True(rex.Cut.NeedsCut(sel), "cut");
            Eq("pn0", VariantResolver.FindVariant(rex, sel).PartNo, "from the next longer one");
            Eq("Aluminum-cut-123.45mm", rex.Cut.FileSuffix(sel)); Eq("cut from pn0 (1200 mm)", rex.Cut.Describe(sel));
            var uncut = rex.Cut.Uncut(sel);
            True(!rex.Cut.NeedsCut(uncut) && VariantResolver.FindVariant(rex, uncut).PartNo == "pn0", "the uncut piece");
            sel["Length"] = "2 in"; Eq("pn1", VariantResolver.FindVariant(rex, sel).PartNo, "any unit can be typed");
            sel["Type"] = "Stainless Steel";
            Eq("100 mm,300 mm", string.Join(",", rex.Parameters.Last().Suggest(sel)));
            Eq("pn3", VariantResolver.FindVariant(rex, sel).PartNo);
            sel["Length"] = "301"; True(VariantResolver.Validate(rex, sel).Contains("longest goBILDA sells is 300 mm"), "too long");
            sel["Length"] = "0"; True(VariantResolver.Validate(rex, sel).Contains("at least 1 mm"), "too short");
            sel["Length"] = ""; True(VariantResolver.Validate(rex, sel).Contains("enter a number"), "empty");

            // a component inserted when the lengths were a list
            var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Option"] = "Stainless Steel, 300mm Length" };
            rex.Upgrade(saved);
            Eq("Stainless Steel", saved["Type"]); Eq("300 mm", saved["Length"]); True(!saved.ContainsKey("Option"), "old key gone");

            // one type: only the length box
            var rail = P("Extrusions & Shafts/Extrusion & Rail", "120mm Length", "1200mm Length");
            Eq("Length", string.Join(",", rail.Parameters.Select(p => p.Key)));
            sel = VariantResolver.DefaultSelection(rail); sel["Length"] = "500";
            Eq("pn1", VariantResolver.FindVariant(rail, sel).PartNo); Eq("cut-500mm", rail.Cut.FileSuffix(sel));

            // inch stock, sold in one length
            var wcp = P(shafts, ".375\" OD Hex Stock (36\")", ".500\" OD x .159\" ID Hex Stock (36\")", "3\" SplineXS Steel Stock (#10-32 Tapped)");
            Eq("in", wcp.Cut.Unit); Eq("36", VariantResolver.DefaultSelection(wcp)["Length"]); Eq(3, wcp.Cut.Types.Count);

            // not stock: splined servo shafts in one length, channel with holes, and lists that aren't lengths
            foreach (var p in new[]
            {
                P(shafts, "24 Tooth Spline, 36mm Length", "25 Tooth Spline, 36mm Length"),
                P("Extrusions & Shafts/Channel", "1 Hole, 48mm Length", "2 Hole, 72mm Length"),
                P(shafts, "96mm Length", "Collar"),
            })
            {
                True(p.Cut == null && p.Parameters[0].Key == "Option", "left alone");
                Eq(null, VariantResolver.Validate(p, VariantResolver.DefaultSelection(p)));
            }
        }

        static void TestProgramsTag()
        {
            var cat = Catalog.Parse("{\"parts\":[{\"id\":\"a\",\"file\":\"a.step\",\"programs\":[\"FTC\"]},{\"id\":\"b\",\"file\":\"b.step\"}]}");
            True(cat.Find("a").IsFor("FTC") && !cat.Find("a").IsFor("FRC"), "FTC only");
            True(cat.Find("b").IsFor("FRC") && cat.Find("b").IsFor("FTC"), "untagged = both");
        }

        static void TestConfigurationNamesIgnoreDisplayUnit()
        {
            // the part page may show lengths in mm or inches: the configuration must not depend on that
            var shaft = Builtins.Shaft();
            var a = VariantResolver.DefaultSelection(shaft);
            var b = VariantResolver.DefaultSelection(shaft);
            a["Length"] = "6"; b["Length"] = "152.4 mm";
            Eq(VariantResolver.ConfigurationName(shaft, a), VariantResolver.ConfigurationName(shaft, b), "shaft");
            Eq(Shafts.ConfigurationName(a), Shafts.ConfigurationName(b), "shaft part number");
            b["Length"] = "150 mm";
            Eq("1⁄2 hex x 5.9055 in", VariantResolver.ConfigurationName(shaft, b), "4 dp in inches");

            var screw = Builtins.Screw(true);
            var s1 = VariantResolver.DefaultSelection(screw); s1["Length"] = "12";
            var s2 = VariantResolver.DefaultSelection(screw); s2["Length"] = "1.2 cm";
            Eq("M3x12 SHCS", VariantResolver.ConfigurationName(screw, s2));
            Eq(VariantResolver.ConfigurationName(screw, s1), VariantResolver.ConfigurationName(screw, s2), "screw");

            var tube = Catalog.Parse(Fixture("parametric_catalog.json")).Find("tube-2x1");
            var t1 = VariantResolver.DefaultSelection(tube); t1["Length"] = "12";
            var t2 = VariantResolver.DefaultSelection(tube); t2["Length"] = "304.8 mm";
            Eq(VariantResolver.ConfigurationName(tube, t1), VariantResolver.ConfigurationName(tube, t2), "catalog part");
            True(VariantResolver.ConfigurationName(tube, t2).Contains("Length=12in"), "in the parameter's unit");
        }

        static void TestUnitSumsReadOneWay()
        {
            // "1in + 5" in a mm box: the 5 is mm everywhere (preview, insert and the tidy on leaving the box)
            Eq("30.4 mm", Units.Normalise("1in + 5", "mm"));
            Eq("1 in", Units.Normalise("1in", "mm"), "one unit typed: kept");
            Eq("25 mm", Units.Normalise("25", "mm"), "bare number: the box's unit");
            Eq("6 in", Units.Normalise("6", "in"));
            Eq(null, Units.Normalise("1/", "mm"), "still typing");
            Eq(null, Units.Normalise("20", ""), "not a length box");
            var shaft = Builtins.Shaft();
            var sel = VariantResolver.DefaultSelection(shaft);
            sel["Length"] = Units.Normalise("1in + 5", "mm");
            True(VariantResolver.TryParamNumber(shaft.Parameters.First(p => p.Key == "Length"), sel["Length"], out var native, out _, out _), "parses");
            True(Math.Abs(native - 30.4 / 25.4) < 1e-9, "insert sees 30.4 mm");
        }

        static void TestBearingBuilderDefaultsAndCodeCheck()
        {
            var bearing = Builtins.Bearing();
            var sel = VariantResolver.DefaultSelection(bearing);
            Eq("608ZZ", sel["Code"], "list insert gives a named bearing");
            Eq("608ZZ 8x22x7", VariantResolver.ConfigurationName(bearing, sel));
            Eq(null, VariantResolver.Validate(bearing, sel));

            var spec = Bearings.Parse("608ZZ").Spec;
            Eq("608ZZ", Bearings.CodeFor("608zz", spec), "matching code kept (tidied)");
            Eq("", Bearings.CodeFor("6205ZZ", spec), "stale code dropped");
            Eq("", Bearings.CodeFor("608-2RS", spec), "different seal");
            Eq("", Bearings.CodeFor("not a code", spec));
            var wider = spec.Clone(); wider.Width = 8;
            Eq("", Bearings.CodeFor("608ZZ", wider), "sizes edited after the code");
            var gb = Bearings.Parse("1611-0514-0008").Spec;
            gb.Seal = Seal.TwoRS;
            Eq("1611-0514-0008", Bearings.CodeFor("1611-0514-0008", gb), "vendor SKU whatever the seal");
        }

        static void TestMissingAndUnreachableLibraries()
        {
            using (var server = new MiniHttpServer(new Dictionary<string, byte[]>()))
            {
                var lib = new Library($"http://127.0.0.1:{server.Port}/nothing/catalog.json", TempDir());
                Throws<LibraryException>(() => lib.Load(), "No library at this address");
            }
        }

        static string RepoRoot()
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "samples"))) d = d.Parent;
            return d?.FullName ?? "";
        }

        static string Sha(string s)
        {
            var f = Path.GetTempFileName();
            File.WriteAllText(f, s);
            try { return Library.Sha256(f); } finally { File.Delete(f); }
        }
    }

    /// <summary>Minimal HTTP/1.1 file server on 127.0.0.1 (HttpListener needs admin URL ACLs).</summary>
    sealed class MiniHttpServer : IDisposable
    {
        readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        readonly Dictionary<string, byte[]> _files;
        readonly Thread _thread;
        volatile bool _stopped;
        int _requests;

        public int Port { get; }
        public int Requests => _requests;

        public MiniHttpServer(Dictionary<string, byte[]> files)
        {
            _files = files;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        void Loop()
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); } catch { return; }
                using (client)
                using (var stream = client.GetStream())
                {
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    var requestLine = reader.ReadLine() ?? "";
                    while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                    Interlocked.Increment(ref _requests);
                    var path = requestLine.Split(' ').Skip(1).FirstOrDefault() ?? "/";
                    var found = _files.TryGetValue(path, out var body);
                    body = body ?? Encoding.ASCII.GetBytes("not found");
                    var head = $"HTTP/1.1 {(found ? "200 OK" : "404 Not Found")}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                    var bytes = Encoding.ASCII.GetBytes(head);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Write(body, 0, body.Length);
                }
            }
        }

        public void Dispose()
        {
            if (_stopped) return;
            _stopped = true;
            _listener.Stop();
        }
    }
}
