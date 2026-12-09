using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace PartLighten.Smoke
{
    /// <summary>
    /// End-to-end check in a real SOLIDWORKS (its own background process, never the user's):
    ///   PartLighten.Smoke.exe &lt;PartLighten.dll&gt; &lt;output folder&gt; [show]
    /// Models test plates, lightens them through the add-in's scripting API and checks the results.
    /// </summary>
    static class Program
    {
        static ISldWorks _sw;
        static System.Diagnostics.Process _proc;
        static string _out;
        static int _failed;
        const double Mm = 0.001;

        static int Main(string[] args)
        {
            if (args.Length < 2) { Console.WriteLine("usage: PartLighten.Smoke <PartLighten.dll> <output folder> [show]"); return 2; }
            _out = Directory.CreateDirectory(args[1]).FullName;
            var show = args.Length > 2 && args[2] == "show";
            try
            {
                _sw = Start(show);
                var load = _sw.LoadAddIn(Path.GetFullPath(args[0]));
                dynamic api = _sw.GetAddInObject("{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}");
                Console.WriteLine($"LoadAddIn={load}, api={(api == null ? "MISSING" : "v" + api.Version)}");
                if (api == null) return 3;
                Scenario("A plate: rib sketch + keep region + corner holes", () => PlateWithRibs(api));
                Scenario("B plate: hexagon pattern, leave a floor, floor fillet", () => PatternPocket(api));
                Scenario("C assembly: two plates with different holes, one rib sketch", () => TwoPlates(api));
                Scenario("D panel: preview, result text, OK", () => Panel(api));
            }
            catch (Exception e) { Console.WriteLine("SMOKE ERROR: " + e); _failed++; }
            finally { Stop(); }
            Console.WriteLine(_failed == 0 ? "SMOKE PASSED" : $"SMOKE FAILED ({_failed})");
            return _failed == 0 ? 0 : 1;
        }

        static void Scenario(string name, Action run)
        {
            Console.WriteLine($"--- {name}");
            try { run(); }
            catch (Exception e) { Console.WriteLine("  FAIL " + e.Message); Console.WriteLine(e.StackTrace); _failed++; }
        }

        static void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) _failed++; }

        // ------------------------------------------------------------------ scenarios

        static void PlateWithRibs(dynamic api)
        {
            var doc = Plate(200, 100, 6, new[] { (10.0, 10.0, 5.0), (190.0, 10.0, 5.0), (190.0, 90.0, 5.0), (10.0, 90.0, 5.0), (100.0, 50.0, 8.0) });
            Sketch(doc, "Ribs", sm => { sm.CreateLine(0, 0, 0, 0.2, 0.1, 0); sm.CreateLine(0, 0.1, 0, 0.2, 0, 0); });
            Sketch(doc, "Keep", sm => sm.CreateCornerRectangle(0.14, 0.03, 0, 0.17, 0.07, 0));
            var before = Mass(doc);
            SelectFace(doc, new[] { 0.0, 0, 1 });
            var plan = (string)api.Plan("{}", "Ribs", "Keep");
            Console.WriteLine("  plan: " + plan);
            SelectFace(doc, new[] { 0.0, 0, 1 });
            var msg = (string)api.Lighten("{\"Wall\":0.005,\"Boss\":0.003,\"Rib\":0.004,\"CornerRadius\":0.003175}", "Ribs", "Keep");
            Console.WriteLine("  result: " + msg.Replace("\n", " | "));
            var after = Mass(doc);
            Check(((PartDoc)doc).FeatureByName("Lighten 1") != null, "feature 'Lighten 1' exists");
            Check(((PartDoc)doc).FeatureByName("Lighten 1 sketch") != null, "sketch 'Lighten 1 sketch' exists");
            Check(after < before * 0.75 && after > before * 0.2, $"mass {before * 1000:0} g -> {after * 1000:0} g");
            Check(Faces(doc) > 20, $"{Faces(doc)} faces after the cut");
            Save(doc, "A-plate-ribs");
        }

        static void PatternPocket(dynamic api)
        {
            var doc = Plate(150, 120, 5, new[] { (8.0, 8.0, 4.0), (142.0, 8.0, 4.0), (142.0, 112.0, 4.0), (8.0, 112.0, 4.0) });
            var before = Mass(doc);
            SelectFace(doc, new[] { 0.0, 0, 1 });
            var msg = (string)api.Lighten("{\"Wall\":0.004,\"Rib\":0.002,\"Pattern\":4,\"PatternSize\":0.02,\"Depth\":3,\"Floor\":0.001,\"FloorFillet\":0.0005,\"CornerRadius\":0.0015,\"MinPocket\":0.004}", "", "");
            Console.WriteLine("  result: " + msg.Replace("\n", " | "));
            var after = Mass(doc);
            Check(after < before * 0.8 && after > before * 0.2, $"mass {before * 1000:0} g -> {after * 1000:0} g (floor left)");
            Check(((PartDoc)doc).FeatureByName("Lighten 1 fillet") != null, "floor fillet made");
            // a floor is left: the back face is still one whole face of the original size
            var back = ((object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true)).Cast<Body2>().First()
                .GetFaces() is object[] fs ? fs.Cast<Face2>().FirstOrDefault(f => Normal(f)?[2] < -0.999) : null;
            Check(back != null && Math.Abs(back.GetArea() - (0.15 * 0.12 - 4 * Math.PI * 0.002 * 0.002)) < 1e-6, "back face untouched (floor left)");
            Save(doc, "B-plate-hex-floor");
        }

        static void TwoPlates(dynamic api)
        {
            var a = Plate(200, 100, 6, new[] { (10.0, 10.0, 5.0), (190.0, 10.0, 5.0), (190.0, 90.0, 5.0), (10.0, 90.0, 5.0) });
            var pathA = Save(a, "C-plate-small-holes");
            var b = Plate(200, 100, 6, new[] { (10.0, 10.0, 5.0), (190.0, 10.0, 5.0), (190.0, 90.0, 5.0), (10.0, 90.0, 5.0), (60.0, 50.0, 22.0) });
            var pathB = Save(b, "C-plate-bearing-hole");
            var errors = 0; var warnings = 0;
            var tmpl = _sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
            var asm = (ModelDoc2)_sw.NewDocument(tmpl, 0, 0, 0);
            var ad = (AssemblyDoc)asm;
            var ca = ad.AddComponent5(pathA, 0, "", false, "", 0, 0, 0);
            var cb = ad.AddComponent5(pathB, 0, "", false, "", 0, 0, 0.05);
            Check(ca != null && cb != null, "two plates in an assembly");
            // rib sketch in the assembly, on its front plane: projected onto both plates
            asm.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
            asm.SketchManager.InsertSketch(true);
            // AddComponent centres each part on the point given: draw the X across where the plates really are
            var t = (double[])((MathTransform)ca.Transform2).ArrayData;
            double x0 = t[9], y0 = t[10];
            asm.SketchManager.AddToDB = true;
            asm.SketchManager.CreateLine(x0, y0, 0, x0 + 0.2, y0 + 0.1, 0);
            asm.SketchManager.CreateLine(x0, y0 + 0.1, 0, x0 + 0.2, y0, 0);
            asm.SketchManager.AddToDB = false;
            asm.SketchManager.InsertSketch(true);
            ((Feature)asm.FeatureByPositionReverse(0)).Name = "Ribs";
            asm.ClearSelection2(true);
            var massA = Mass(a); var massB = Mass(b);
            foreach (var c in new[] { ca, cb })
            {
                var part = (ModelDoc2)c.GetModelDoc2();
                var face = TopFace(part);
                var proxy = (Entity)c.GetCorrespondingEntity(face);
                proxy.Select4(true, null);
            }
            var msg = (string)api.Lighten("{}", "Ribs", "");
            Console.WriteLine("  result: " + msg.Replace("\n", " | "));
            Check(((PartDoc)a).FeatureByName("Lighten 1") != null && ((PartDoc)b).FeatureByName("Lighten 1") != null, "both parts have 'Lighten 1'");
            var m = System.Text.RegularExpressions.Regex.Match(msg, @"Cut (\d+) pockets");
            Check(m.Success && int.Parse(m.Groups[1].Value) >= 8, "rib sketch splits each plate into at least 4 pockets");
            var savedA = massA - Mass(a); var savedB = massB - Mass(b);
            Check(savedA > 0 && savedB > 0 && Math.Abs(savedA - savedB) > 0.001, $"each part cut to fit its own holes: saved {savedA * 1000:0} g and {savedB * 1000:0} g");
            asm.Extension.SaveAs3(Path.Combine(_out, "C-two-plates.SLDASM"), 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref errors, ref warnings);
            Snap(asm, "C-two-plates");
            a.Save3(1, ref errors, ref warnings); b.Save3(1, ref errors, ref warnings);
        }

        static void Panel(dynamic api)
        {
            var doc = Plate(180, 90, 4, new[] { (8.0, 8.0, 4.0), (172.0, 8.0, 4.0), (172.0, 82.0, 4.0), (8.0, 82.0, 4.0) });
            var before = Mass(doc);
            SelectFace(doc, new[] { 0.0, 0, 1 });
            api.ShowPanel();
            string text = "";
            for (var i = 0; i < 40 && !text.Contains("pocket"); i++) { Thread.Sleep(500); text = (string)api.PanelResult; }
            Console.WriteLine("  panel says: " + text.Replace("\n", " | "));
            Check(text.Contains("pocket") && text.Contains("Saves about"), "panel shows pockets and the weight saved");
            Snap(doc, "D-panel-preview");
            api.ClosePanel(true);
            Thread.Sleep(3000);
            var after = Mass(doc);
            Check(((PartDoc)doc).FeatureByName("Lighten 1") != null && after < before * 0.9, $"OK cut the pockets: {before * 1000:0} g -> {after * 1000:0} g");
            Check((string)api.PanelResult == "", "panel closed");
            Save(doc, "D-panel-after");
        }

        // ------------------------------------------------------------------ modelling helpers

        /// <summary>A plate on the front plane, extruded towards +Z, with round holes (x, y, diameter in mm), 6061.</summary>
        static ModelDoc2 Plate(double w, double h, double t, (double x, double y, double d)[] holes)
        {
            var tmpl = _sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            var doc = (ModelDoc2)_sw.NewDocument(tmpl, 0, 0, 0) ?? throw new Exception("couldn't make a new part (template " + tmpl + ")");
            doc.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
            var sm = doc.SketchManager;
            sm.InsertSketch(true);
            sm.AddToDB = true;
            sm.CreateCornerRectangle(0, 0, 0, w * Mm, h * Mm, 0);
            foreach (var (x, y, d) in holes) sm.CreateCircleByRadius(x * Mm, y * Mm, 0, d / 2 * Mm);
            sm.AddToDB = false;
            sm.InsertSketch(true);
            doc.ClearSelection2(true);
            doc.Extension.SelectByID2("Sketch1", "SKETCH", 0, 0, 0, false, 0, null, 0);
            var feat = doc.FeatureManager.FeatureExtrusion3(true, false, false, 0, 0, t * Mm, 0, false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
            if (feat == null) throw new Exception("couldn't extrude the plate");
            ((PartDoc)doc).SetMaterialPropertyName2("", "solidworks materials.sldmat", "6061 Alloy");
            doc.ClearSelection2(true);
            return doc;
        }

        static void Sketch(ModelDoc2 doc, string name, Action<SketchManager> draw)
        {
            doc.ClearSelection2(true);
            doc.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
            doc.SketchManager.InsertSketch(true);
            doc.SketchManager.AddToDB = true;
            draw(doc.SketchManager);
            doc.SketchManager.AddToDB = false;
            doc.SketchManager.InsertSketch(true);
            ((Feature)doc.FeatureByPositionReverse(0)).Name = name;
            doc.ClearSelection2(true);
        }

        static Face2 TopFace(ModelDoc2 doc) =>
            ((object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true)).Cast<Body2>().SelectMany(b => ((object[])b.GetFaces()).Cast<Face2>())
                .Where(f => Normal(f)?[2] > 0.999).OrderByDescending(f => f.GetArea()).First();

        static void SelectFace(ModelDoc2 doc, double[] normal)
        {
            doc.ClearSelection2(true);
            ((Entity)TopFace(doc)).Select4(false, null);
        }

        static double[] Normal(Face2 f)
        {
            var s = (Surface)f.GetSurface();
            return s != null && s.IsPlane() ? (double[])f.Normal : null;
        }

        static double Mass(ModelDoc2 doc) { doc.EditRebuild3(); return doc.Extension.CreateMassProperty().Mass; }

        static int Faces(ModelDoc2 doc) => ((object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true)).Cast<Body2>().Sum(b => b.GetFaceCount());

        static string Save(ModelDoc2 doc, string name)
        {
            var path = Path.Combine(_out, name + ".SLDPRT");
            int e = 0, w = 0;
            doc.Extension.SaveAs3(path, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);
            Snap(doc, name);
            return path;
        }

        static void Snap(ModelDoc2 doc, string name)
        {
            doc.ShowNamedView2("*Front", (int)swStandardViews_e.swFrontView);
            doc.ViewZoomtofit2();
            doc.GraphicsRedraw2();
            doc.SaveBMP(Path.Combine(_out, name + ".bmp"), 900, 600);
        }

        // ------------------------------------------------------------------ own SOLIDWORKS

        [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out System.Runtime.InteropServices.ComTypes.IRunningObjectTable rot);
        [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out System.Runtime.InteropServices.ComTypes.IBindCtx ctx);
        static readonly Mutex SwLock = new Mutex(false, @"Local\RedbacksThumbnailSolidWorks");

        static ISldWorks Start(bool show)
        {
            var exe = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\SOLIDWORKS 2025\Setup", "SolidWorks Folder", null) as string;
            exe = exe != null ? Path.Combine(exe, "SLDWORKS.exe") : @"C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe";
            // start-ups take turns with the thumbnail workers' imports (another SOLIDWORKS starting can hang them)
            try { SwLock.WaitOne(TimeSpan.FromMinutes(10)); } catch (AbandonedMutexException) { }
            try
            {
                _proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                { WindowStyle = show ? System.Diagnostics.ProcessWindowStyle.Normal : System.Diagnostics.ProcessWindowStyle.Minimized, UseShellExecute = true });
                var flag = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert", "no-addin-" + _proc.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(flag));
                File.WriteAllText(flag, "part lighten smoke test");   // Design Lib and its launcher stay out
                var name = "SolidWorks_PID_" + _proc.Id;
                var deadline = DateTime.Now.AddMinutes(4);
                while (DateTime.Now < deadline)
                {
                    Thread.Sleep(2000);
                    GetRunningObjectTable(0, out var rot);
                    CreateBindCtx(0, out var ctx);
                    rot.EnumRunning(out var monikers);
                    var one = new System.Runtime.InteropServices.ComTypes.IMoniker[1];
                    while (monikers.Next(1, one, IntPtr.Zero) == 0)
                    {
                        one[0].GetDisplayName(ctx, null, out var display);
                        if (display == null || !display.Contains(name)) continue;
                        rot.GetObject(one[0], out var obj);
                        if (obj is ISldWorks sw)
                        {
                            Thread.Sleep(10000);
                            sw.Visible = true;
                            if (!show) sw.FrameState = (int)swWindowState_e.swWindowMinimized;
                            Console.WriteLine($"SOLIDWORKS {sw.RevisionNumber()} (process {_proc.Id})");
                            return sw;
                        }
                    }
                }
                throw new Exception("SOLIDWORKS didn't start within 4 minutes");
            }
            finally { SwLock.ReleaseMutex(); }
        }

        static void Stop()
        {
            try { _sw?.CloseAllDocuments(true); _sw?.ExitApp(); } catch (Exception) { }
            Thread.Sleep(3000);
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch (Exception) { }
            try { File.Delete(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert", "no-addin-" + _proc?.Id)); } catch (Exception) { }
        }
    }
}
