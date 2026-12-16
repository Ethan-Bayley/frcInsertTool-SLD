using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.DevTools
{
    /// <summary>
    /// Developer utilities that drive a running SOLIDWORKS from outside:
    ///   make-samples &lt;outDir&gt;               build the demo library: equation-driven master parts
    ///   smoke-test &lt;workDir&gt; [libraryDir]    insert parts through the add-in's automation API and check them
    /// Start SOLIDWORKS with the "SOLIDWORKS + Redbacks Design Lib" shortcut first.
    /// </summary>
    static partial class Program
    {
        const double IN = 0.0254;
        const string AddinProgId = "FrcInsert.SwAddin";
        static ISldWorks _sw;

        [STAThread]
        static int Main(string[] args)
        {
            // --own-instance: start a separate, minimised SOLIDWORKS for this run and close it at the end, so the
            // user's own SOLIDWORKS session is never touched
            _ownInstance = args.Contains("--own-instance");
            args = args.Where(a => a != "--own-instance").ToArray();
            // --shard k/n: this run does every n-th thumbnail starting at k, writing results to its own file (see
            // thumbnails-merge), so several background SOLIDWORKS can work on one library at once
            var shardAt = Array.IndexOf(args, "--shard");
            if (shardAt >= 0 && shardAt + 1 < args.Length)
            {
                var kn = args[shardAt + 1].Split('/');
                _shard = int.Parse(kn[0]); _shards = int.Parse(kn[1]);
                args = args.Where((a, i) => i != shardAt && i != shardAt + 1).ToArray();
            }
            if (args.Length < 2) { Console.WriteLine("usage: FrcInsert.DevTools make-samples|smoke-test <dir> [libraryDir]"); return 2; }
            try
            {
                if (args[0] != "thumbnails-merge") _sw = _ownInstance ? StartOwnInstance() : Connect();   // merging needs no SOLIDWORKS
                switch (args[0])
                {
                    case "make-samples": MakeSamples(Path.GetFullPath(args[1])); return 0;
                    case "thumbnails": return Thumbnails(Path.GetFullPath(args[1]), args.Length > 2 ? int.Parse(args[2]) : int.MaxValue);
                    case "thumbnails-merge": return args.Length > 2 && args[2] == "--live"
                            ? ThumbnailsMerge(Path.GetFullPath(args[1]), null, live: true)
                            : ThumbnailsMerge(Path.GetFullPath(args[1]), args.Length > 2 ? args[2] : null);
                    case "thumbnails-untint": return ThumbnailsUntint(Path.GetFullPath(args[1]), args.Contains("--dry"));
                    case "smoke-test": return SmokeTest(Path.GetFullPath(args[1]), args.Length > 2 ? Path.GetFullPath(args[2]) : null);
                    case "inspect": return Inspect(Path.GetFullPath(args[1]));
                    case "packandgo-test": return PackAndGoTest(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
                    case "shaft-test": return ShaftTest(Path.GetFullPath(args[1]));
                    case "shared-cots-test": return SharedCotsTest(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
                    case "cli-test": return CliTest(Path.GetFullPath(args[1]));
                    case "cut-insert-test": return CutInsertTest(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
                    case "cut-test": return CutTest(Path.GetFullPath(args[1]), args.Skip(2).ToArray());
                    case "loadaddin-test":
                    {
                        // can SOLIDWORKS load the add-in itself (no VBA macro) for a per-user install?
                        var dll = Path.GetFullPath(args[1]);
                        foreach (var what in new[] { dll, "{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}", "FrcInsert.SwAddin" })
                        {
                            var r = _sw.LoadAddIn(what);
                            Console.WriteLine($"  LoadAddIn({what}) = {r}");
                            Thread.Sleep(4000);
                            object running = null;
                            try { running = Marshal.GetActiveObject(AddinProgId); } catch (Exception) { }
                            Console.WriteLine($"  add-in running: {running != null}");
                            if (r == 0) break;
                        }
                        return 0;
                    }
                    case "try-insert": return TryInsert(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args.Skip(3).ToArray());
                    default: Console.WriteLine("unknown command " + args[0]); return 2;
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("ERROR: " + e);
                return 1;
            }
            finally
            {
                if (_ownProcess != null) StopOwnInstance();
            }
        }

        static bool _ownInstance;
        static int _shard, _shards;     // _shards > 0: this run is one of several working on the same library
        static System.Diagnostics.Process _ownProcess;
        static string _noAddinFlag;

        [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out System.Runtime.InteropServices.ComTypes.IRunningObjectTable rot);
        [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out System.Runtime.InteropServices.ComTypes.IBindCtx ctx);

        /// <summary>
        /// Starts a new SOLIDWORKS process (minimised) and finds it in the Running Object Table by the
        /// "SolidWorks_PID_&lt;pid&gt;" entry each SOLIDWORKS registers, rather than attaching to the user's session.
        /// </summary>
        static ISldWorks StartOwnInstance()
        {
            var exe = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\SOLIDWORKS 2025\Setup", "SolidWorks Folder", null) as string;
            exe = exe != null ? Path.Combine(exe, "SLDWORKS.exe") : @"C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe";
            Console.WriteLine("Starting a separate SOLIDWORKS for this run...");
            // another SOLIDWORKS starting up makes an import running in a worker hang: start-ups and imports take turns
            TakeSwLock();
            try { return LaunchOwnInstance(exe); }
            finally { SwLock.ReleaseMutex(); }
        }

        static readonly Mutex SwLock = new Mutex(false, @"Local\RedbacksThumbnailSolidWorks");

        static void TakeSwLock()
        {
            try { SwLock.WaitOne(TimeSpan.FromMinutes(10)); }
            catch (AbandonedMutexException) { /* a worker was killed while holding it: it's ours now */ }
        }

        static ISldWorks LaunchOwnInstance(string exe)
        {
            _ownProcess = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                WindowStyle = System.Environment.GetEnvironmentVariable("FRC_THUMB_SHOW") == "1" ? System.Diagnostics.ProcessWindowStyle.Normal : System.Diagnostics.ProcessWindowStyle.Minimized, UseShellExecute = true,
            });
            // tell the add-in launcher (and the add-in) to leave this SOLIDWORKS alone: the task pane loading a whole
            // library inside a thumbnail worker stalls it
            _noAddinFlag = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert", "no-addin-" + _ownProcess.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(_noAddinFlag));
            File.WriteAllText(_noAddinFlag, "headless thumbnail worker");
            var name = "SolidWorks_PID_" + _ownProcess.Id;
            var deadline = DateTime.Now.AddMinutes(4);
            while (DateTime.Now < deadline)
            {
                Thread.Sleep(2000);
                if (_ownProcess.HasExited) throw new Exception("the separate SOLIDWORKS closed while starting");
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
                        Thread.Sleep(10000);                        // let it finish starting up before others import
                        sw.Visible = true;                          // views must render for SaveBMP
                        if (System.Environment.GetEnvironmentVariable("FRC_THUMB_SHOW") != "1")
                            sw.FrameState = (int)swWindowState_e.swWindowMinimized;
                        Console.WriteLine($"  SOLIDWORKS {sw.RevisionNumber()} (process {_ownProcess.Id})");
                        return sw;
                    }
                }
            }
            StopOwnInstance();
            throw new Exception("the separate SOLIDWORKS didn't start within 4 minutes");
        }

        static void StopOwnInstance()
        {
            try { _sw?.CloseAllDocuments(true); _sw?.ExitApp(); } catch (Exception) { }
            try { if (!_ownProcess.WaitForExit(20000)) _ownProcess.Kill(); } catch (Exception) { }
            try { if (_noAddinFlag != null) File.Delete(_noAddinFlag); } catch (Exception) { }
            _ownProcess = null;
        }

        static ISldWorks Connect()
        {
            Console.WriteLine("Connecting to SOLIDWORKS (starting it if needed)...");
            var sw = (ISldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application"));
            sw.Visible = true; // views must render for thumbnails, and equations can't be edited on hidden docs
            Console.WriteLine("  SOLIDWORKS " + sw.RevisionNumber());
            return sw;
        }

        // ============================================================ shaft builder
        /// <summary>
        /// shaft-test &lt;outDir&gt; [--own-instance]: builds the shaft master with the add-in's own code (loaded from
        /// build\Release), makes configurations with the add-in's PartPreparer (no task pane needed) and checks each
        /// one's length, volume and which end features are on.
        /// </summary>
        static int ShaftTest(string outDir)
        {
            int fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            var dll = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Release", "FrcInsert.dll"));
            var asm = System.Reflection.Assembly.LoadFrom(dll);
            Type T(string n) => asm.GetType(n, true);
            var master = (string)T("FrcInsert.SolidWorks.ShaftMaster").GetMethod("Ensure").Invoke(null, new object[] { _sw });
            Console.WriteLine("  master: " + master);
            var part = T("FrcInsert.Core.Builtins").GetMethod("Shaft").Invoke(null, null);
            var libType = T("FrcInsert.Core.Library");
            var noLib = System.Linq.Expressions.Expression.Lambda(typeof(Func<>).MakeGenericType(libType),
                System.Linq.Expressions.Expression.Constant(null, libType)).Compile();
            var preparer = Activator.CreateInstance(T("FrcInsert.SolidWorks.PartPreparer"), _sw, noLib);
            var prepare = preparer.GetType().GetMethod("Prepare");
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(outDir);

            var make = T("FrcInsert.Core.Shafts").GetMethod("Make");
            var values = T("FrcInsert.Core.Shafts").GetMethod("EndSizes");
            Dictionary<string, double> SizesIn(string shape, double mm)
            {
                var d = (Dictionary<string, string>)values.Invoke(null, new[] { make.Invoke(null, new object[] { shape == "Hex", mm }) });
                d["S"] = mm.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm";
                return d.ToDictionary(kv => kv.Key, kv =>
                {
                    var m = Regex.Match(kv.Value, "^([0-9.]+)\\s*(mm|in)$");
                    var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return m.Groups[2].Value == "mm" ? v / 25.4 : v;   // everything in inches
                });
            }
            var cases = new[]
            {
                ("Hex", 12.7, "6", "Tapped hole", "Bolt + washer"),
                ("Hex", 12.7, "6", "Plain", "Plain"),
                ("Hex", 9.525, "100 mm", "Bolt + washer", "Bolt + washer"),
                ("Round", 8.0, "100 mm", "Bolt + washer", "Plain"),
                ("Hex", 9.525, "4", "Tapped hole", "Tapped hole"),
                // sizes typed in: odd ones, and the ends of the range
                ("Round", 7.35, "123.4 mm", "Plain", "Tapped hole"),
                ("Hex", 17.3, "33.33 mm", "Plain", "Plain"),
                ("Round", 1.0, "20 mm", "Plain", "Plain"),
                ("Round", 150.0, "10 mm", "Plain", "Plain"),
                ("Round", 31.75, "1500 mm", "Bolt + washer", "Plain"),
            };
            string file = null;
            var made = new List<(string cfg, string prof, double mm, double len, int e1, int e2)>();
            foreach (var (prof, mm, len, e1, e2) in cases)
            {
                var sel = new Dictionary<string, string> { ["Shape"] = prof, ["Size"] = mm.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm", ["Length"] = len, ["End1"] = e1, ["End2"] = e2 };
                var prepared = prepare.Invoke(preparer, new object[] { part, sel, null, outDir });
                file = (string)prepared.GetType().GetField("Path").GetValue(prepared);
                var cfg = (string)prepared.GetType().GetField("Configuration").GetValue(prepared);
                var lenIn = len.EndsWith("mm") ? double.Parse(len.Replace("mm", "").Trim(), System.Globalization.CultureInfo.InvariantCulture) / 25.4 : double.Parse(len, System.Globalization.CultureInfo.InvariantCulture);
                int Idx(string e) => e == "Plain" ? 0 : e == "Tapped hole" ? 1 : 2;
                made.Add((cfg, prof, mm, lenIn, Idx(e1), Idx(e2)));
                Console.WriteLine($"  made [{cfg}]");
            }
            int err = 0, warn = 0;
            var doc = _sw.OpenDoc6(file, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref err, ref warn);
            foreach (var (cfg, prof, mm, lenIn, e1, e2) in made)
            {
                doc.ShowConfiguration2(cfg);
                doc.ForceRebuild3(false);
                var s = SizesIn(prof, mm);
                var hex = prof == "Hex";
                var area = hex ? Math.Sqrt(3) / 2 * s["S"] * s["S"] : Math.PI * s["S"] * s["S"] / 4;
                double Hole() => Math.PI * s["TapD"] * s["TapD"] / 4 * s["TapDepth"];
                double Bolt() => Math.PI * (s["WasherOD"] * s["WasherOD"] - s["TapD"] * s["TapD"]) / 4 * s["WasherT"] + Math.PI * s["HeadD"] * s["HeadD"] / 4 * s["HeadH"];
                var want = area * lenIn - (e1 > 0 ? Hole() : 0) - (e2 > 0 ? Hole() : 0) + (e1 == 2 ? Bolt() : 0) + (e2 == 2 ? Bolt() : 0);
                var wantLen = lenIn + (e1 == 2 ? s["WasherT"] + s["HeadH"] : 0) + (e2 == 2 ? s["WasherT"] + s["HeadH"] : 0);
                var mp = doc.Extension.CreateMassProperty();
                var vol = mp.Volume / (IN * IN * IN);
                object boxObj = ((PartDoc)doc).GetPartBox(true);
                var b = (double[])boxObj;
                var zLen = Math.Abs(b[5] - b[2]) / IN;
                double cx = (b[0] + b[3]) / 2 / IN, cy = (b[1] + b[4]) / 2 / IN;
                Check(Math.Abs(vol - want) < 1e-4 * Math.Max(1, want) && Math.Abs(zLen - wantLen) < 1e-4 && Math.Abs(cx) < 1e-5 && Math.Abs(cy) < 1e-5,
                    $"[{cfg}] volume {vol:0.#####} in³ (want {want:0.#####}), length {zLen:0.####} in (want {wantLen:0.####}), centred ({cx:0.#####}, {cy:0.#####})");
            }
            _sw.CloseDoc(doc.GetTitle());
            Console.WriteLine(fails == 0 ? "\nShaft test passed." : $"\n{fails} shaft check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }

        // ============================================================ cut to length
        /// <summary>
        /// cut-test &lt;libraryDir&gt; [partId...] [--own-instance]: cuts the library's shafts, tubes and rails to odd lengths with
        /// the add-in's own code and checks each file: exact length, same width, a clip still on, volume in proportion.
        /// </summary>
        static int CutTest(string libraryDir, string[] only)
        {
            int fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            var dll = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Release", "FrcInsert.dll"));
            var asm = System.Reflection.Assembly.LoadFrom(dll);
            Type T(string n) => asm.GetType(n, true);
            dynamic Get(object o, string name) => o.GetType().GetField(name) is System.Reflection.FieldInfo f ? f.GetValue(o) : o.GetType().GetProperty(name).GetValue(o);
            var libType = T("FrcInsert.Core.Library");
            var lib = Activator.CreateInstance(libType, libraryDir, null);
            libType.GetMethod("Load").Invoke(lib, null);
            var getLib = System.Linq.Expressions.Expression.Lambda(typeof(Func<>).MakeGenericType(libType),
                System.Linq.Expressions.Expression.Constant(lib, libType)).Compile();
            var preparer = Activator.CreateInstance(T("FrcInsert.SolidWorks.PartPreparer"), _sw, getLib);
            var prepare = preparer.GetType().GetMethod("Prepare");
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            double[] Measure(string path, out int bodies)
            {
                int e = 0, w = 0;
                var doc = _sw.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
                object list = ((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, false);
                var all = ((object[])list).Cast<Body2>().ToList();
                bodies = all.Count;
                var main = all.OrderByDescending(b => ((double[])b.GetMassProperties(1))[3]).First();
                double Span(int a)
                {
                    main.GetExtremePoint(a == 0 ? 1 : 0, a == 1 ? 1 : 0, a == 2 ? 1 : 0, out var x, out var y, out var z);
                    main.GetExtremePoint(a == 0 ? -1 : 0, a == 1 ? -1 : 0, a == 2 ? -1 : 0, out var x2, out var y2, out var z2);
                    return ((a == 0 ? x : a == 1 ? y : z) - (a == 0 ? x2 : a == 1 ? y2 : z2)) * 1000;
                }
                var r = new[] { Span(0), Span(1), Span(2) }.OrderByDescending(v => v).Concat(new[] { ((double[])main.GetMassProperties(1))[3] * 1e9 }).ToArray();
                _sw.CloseDoc(doc.GetTitle());
                return r;
            }

            foreach (var part in (System.Collections.IEnumerable)Get(Get(lib, "Catalog"), "Parts"))
            {
                object cut = Get(part, "Cut");
                string id = Get(part, "Id");
                if (cut == null || (only.Length > 0 && !only.Contains(id))) continue;
                string unit = Get(cut, "Unit");
                foreach (var type in (List<string>)Get(cut, "Types"))
                {
                    var lengths = ((System.Collections.IEnumerable)Get(cut, "Pieces")).Cast<object>()
                        .Where(p => (string)Get(p, "Type") == type).Select(p => (double)Get(p, "Length")).OrderBy(v => v).ToList();
                    var sold = lengths[lengths.Count / 2];
                    var want = Math.Round(sold * 0.8731, 2);
                    if (lengths.Any(l => l >= want && l < sold)) want = Math.Round(sold - (unit == "in" ? 0.13 : 1.37), 2);
                    try
                    {
                        string Make(double len)
                        {
                            var sel = new Dictionary<string, string> { ["Type"] = type, ["Length"] = len.ToString(inv) + " " + unit };
                            var t0 = DateTime.Now;
                            var prepared = prepare.Invoke(preparer, new object[] { part, sel, null, null });
                            Console.WriteLine($"        {len} {unit}: {(DateTime.Now - t0).TotalSeconds:0.0} s");
                            return (string)Get(prepared, "Path");
                        }
                        var whole = Measure(Make(sold), out var wholeBodies);
                        var path = Make(want);
                        var got = Measure(path, out var bodies);
                        var mm = want * (unit == "in" ? 25.4 : 1);
                        var all = new[] { got[0], got[1], got[2] };
                        Check(all.Any(v => Math.Abs(v - mm) < 0.001) && bodies == wholeBodies && got[3] < whole[3] && Math.Abs(got[3] / whole[3] - want / sold) < 0.06,
                            $"{id} [{type}] {sold} -> {want} {unit}: measures {string.Join(" x ", all.Select(v => v.ToString("0.###", inv)))} mm, {bodies}/{wholeBodies} bodies, volume {got[3] / whole[3]:0.000} of it (length {want / sold:0.000})  {Path.GetFileName(path)}");
                    }
                    catch (Exception e) { Check(false, $"{id} [{type}]: {e.InnerException ?? e}"); }
                }
            }
            Console.WriteLine(fails == 0 ? "\nCut test passed." : $"\n{fails} cut check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }

        /// <summary>
        /// shared-cots-test &lt;libraryDir&gt; &lt;outDir&gt; [--own-instance]: two subsystems of one Git project, each with
        /// its own assembly, plus another project, all inserting the same parts while the others are open. $env:RDL_DLL tests
        /// another build of the add-in.
        /// </summary>
        static int SharedCotsTest(string libraryDir, string outDir)
        {
            int fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            var dll = System.Environment.GetEnvironmentVariable("RDL_DLL");
            var asm = System.Reflection.Assembly.LoadFrom(!string.IsNullOrEmpty(dll) ? dll
                : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Release", "FrcInsert.dll")));
            Console.WriteLine("  add-in: " + asm.Location);
            Type T(string n) => asm.GetType(n, true);
            object Func(Type t, object value) => System.Linq.Expressions.Expression.Lambda(typeof(Func<>).MakeGenericType(t),
                System.Linq.Expressions.Expression.Constant(value, t)).Compile();
            var libType = T("FrcInsert.Core.Library");
            var lib = Activator.CreateInstance(libType, libraryDir, null);
            var catalog = libType.GetMethod("Load").Invoke(lib, null);
            var preparer = Activator.CreateInstance(T("FrcInsert.SolidWorks.PartPreparer"), _sw, Func(libType, lib));
            var settingsType = T("FrcInsert.Core.Settings");
            var inserter = Activator.CreateInstance(T("FrcInsert.SolidWorks.InsertService"), _sw, preparer, Func(settingsType, Activator.CreateInstance(settingsType)));
            object Vendor(string id) => catalog.GetType().GetMethod("Find").Invoke(catalog, new object[] { id });
            var mount = Vendor("gb-1204-series-gusseted-angle-mount");
            var rex = Vendor("gb-12mm-rex-shaft");
            var shaft = T("FrcInsert.Core.Builtins").GetMethod("Shaft").Invoke(null, null);
            Dictionary<string, string> D(params string[] kv) => Enumerable.Range(0, kv.Length / 2).ToDictionary(i => kv[i * 2], i => kv[i * 2 + 1]);
            var resolver = T("FrcInsert.Core.VariantResolver");
            Dictionary<string, string> Default(object part) => new Dictionary<string, string>(
                (IDictionary<string, string>)resolver.GetMethod("DefaultSelection").Invoke(null, new[] { part }));

            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(Path.Combine(outDir, "robot", ".git"));
            Directory.CreateDirectory(Path.Combine(outDir, "other", ".git"));
            int e = 0, w = 0;
            ModelDoc2 New(params string[] path)
            {
                var file = Path.Combine(new[] { outDir }.Concat(path).ToArray());
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var d = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly), 0, 0, 0);
                d.Extension.SaveAs3(file, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);
                return d;
            }
            void Insert(string step, ModelDoc2 into, object part, Dictionary<string, string> sel, string want)
            {
                _sw.ActivateDoc3(into.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e);
                var count = Components((AssemblyDoc)into).Count;
                try
                {
                    var got = (string)inserter.GetType().GetMethod("Insert").Invoke(inserter, new object[] { part, sel, null, null });
                    var comps = Components((AssemblyDoc)into);
                    got = got.Substring(outDir.Length + 1);
                    Check(got.Equals(want, StringComparison.OrdinalIgnoreCase) && comps.Count == count + 1 &&
                          comps.Any(c => c.GetPathName().EndsWith(want, StringComparison.OrdinalIgnoreCase)),
                        $"{step}: {got}" + (got == want ? "" : $" (want {want})") + "  " + inserter.GetType().GetProperty("LastNote").GetValue(inserter));
                }
                catch (System.Reflection.TargetInvocationException x) { Check(false, $"{step}: {x.InnerException.Message}"); }
            }
            void Save(ModelDoc2 d) => d.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);
            const string mountFile = "gb-1204-series-gusseted-angle-mount__1-1.SLDPRT", rexFile = "gb-12mm-rex-shaft__Stainless-Steel-cut-77.7mm.SLDPRT";
            var rexSel = D("Type", "Stainless Steel", "Length", "77.7 mm");
            Dictionary<string, string> Shaft(string l) => D("Shape", "Round", "Size", "10 mm", "Length", l, "End1", "Plain", "End2", "Plain");
            var mountSel = Default(mount);

            var intake = New("robot", "Intake", "Intake.SLDASM");
            Insert("intake, mount", intake, mount, mountSel, "robot\\Intake\\COTS\\" + mountFile);
            Insert("intake, cut shaft", intake, rex, rexSel, "robot\\Intake\\COTS\\" + rexFile);
            Insert("intake, built shaft", intake, shaft, Shaft("50 mm"), "robot\\Intake\\COTS\\frc-shaft.SLDPRT");
            Save(intake);
            var transition = New("robot", "Transition", "Transition.SLDASM");
            // what an earlier failed insert left behind
            Directory.CreateDirectory(Path.Combine(outDir, "robot", "Transition", "COTS"));
            File.Copy(Path.Combine(outDir, "robot", "Intake", "COTS", mountFile), Path.Combine(outDir, "robot", "Transition", "COTS", mountFile));
            Insert("transition, same mount", transition, mount, mountSel, "robot\\Intake\\COTS\\" + mountFile);
            Insert("transition, same cut shaft", transition, rex, rexSel, "robot\\Intake\\COTS\\" + rexFile);
            Insert("transition, another built shaft", transition, shaft, Shaft("60 mm"), "robot\\Intake\\COTS\\frc-shaft.SLDPRT");
            Save(transition);
            var other = New("other", "Other.SLDASM");
            Insert("another project, same mount", other, mount, mountSel, "other\\COTS\\" + mountFile.Replace(".SLDPRT", " (2).SLDPRT"));
            Insert("another project, mount again", other, mount, mountSel, "other\\COTS\\" + mountFile.Replace(".SLDPRT", " (2).SLDPRT"));
            Insert("another project, built shaft", other, shaft, Shaft("70 mm"), "other\\COTS\\frc-shaft (2).SLDPRT");
            Save(other);
            _sw.CloseAllDocuments(true);

            // the other subsystem closed: still one copy
            var climber = New("robot", "Climber", "Climber.SLDASM");
            Insert("intake closed, cut shaft", climber, rex, rexSel, "robot\\Intake\\COTS\\" + rexFile);
            Insert("intake closed, built shaft", climber, shaft, Shaft("80 mm"), "robot\\Intake\\COTS\\frc-shaft.SLDPRT");
            Save(climber);
            _sw.CloseAllDocuments(true);

            // Intake open with its parts lightweight
            var light = (ModelDoc2)_sw.OpenDoc6(Path.Combine(outDir, "robot", "Intake", "Intake.SLDASM"), (int)swDocumentTypes_e.swDocASSEMBLY,
                (int)(swOpenDocOptions_e.swOpenDocOptions_Silent | swOpenDocOptions_e.swOpenDocOptions_OverrideDefaultLoadLightweight | swOpenDocOptions_e.swOpenDocOptions_LoadLightweight), "", ref e, ref w);
            Console.WriteLine("        intake reopened, component states: " + string.Join(",", Components((AssemblyDoc)light).Select(c => c.GetSuppression2())));
            var shooter = New("robot", "Shooter", "Shooter.SLDASM");
            Insert("intake lightweight, mount", shooter, mount, mountSel, "robot\\Intake\\COTS\\" + mountFile);
            Insert("intake lightweight, built shaft", shooter, shaft, Shaft("90 mm"), "robot\\Intake\\COTS\\frc-shaft.SLDPRT");
            Insert("shooter, its own new length", shooter, rex, D("Type", "Stainless Steel", "Length", "91.3 mm"), "robot\\Shooter\\COTS\\" + rexFile.Replace("77.7", "91.3"));
            Save(shooter);

            foreach (var f in Directory.GetFiles(outDir, "*.SLDPRT", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("~")))
                Console.WriteLine("        " + f.Substring(outDir.Length + 1));
            Console.WriteLine(fails == 0 ? "\nShared COTS test passed." : $"\n{fails} check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }

        /// <summary>
        /// cut-insert-test &lt;libraryDir&gt; &lt;outDir&gt; [--own-instance]: inserts a cut shaft and a built one into a saved assembly
        /// with the add-in's own InsertService, then changes both with Replace, and checks what the assembly ends up with.
        /// </summary>
        static int CutInsertTest(string libraryDir, string outDir)
        {
            int fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            var asm = System.Reflection.Assembly.LoadFrom(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Release", "FrcInsert.dll")));
            Type T(string n) => asm.GetType(n, true);
            object Func(Type t, object value) => System.Linq.Expressions.Expression.Lambda(typeof(Func<>).MakeGenericType(t),
                System.Linq.Expressions.Expression.Constant(value, t)).Compile();
            var libType = T("FrcInsert.Core.Library");
            var lib = Activator.CreateInstance(libType, libraryDir, null);
            var catalog = libType.GetMethod("Load").Invoke(lib, null);
            var preparer = Activator.CreateInstance(T("FrcInsert.SolidWorks.PartPreparer"), _sw, Func(libType, lib));
            var settingsType = T("FrcInsert.Core.Settings");
            var inserter = Activator.CreateInstance(T("FrcInsert.SolidWorks.InsertService"), _sw, preparer, Func(settingsType, Activator.CreateInstance(settingsType)));
            var gb = catalog.GetType().GetMethod("Find").Invoke(catalog, new object[] { "gb-12mm-rex-shaft" });
            var built = T("FrcInsert.Core.Builtins").GetMethod("Shaft").Invoke(null, null);
            Dictionary<string, string> D(params string[] kv) => Enumerable.Range(0, kv.Length / 2).ToDictionary(i => kv[i * 2], i => kv[i * 2 + 1]);

            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(outDir);
            int e = 0, w = 0;
            var doc = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly), 0, 0, 0);
            var asmPath = Path.Combine(outDir, "CutInsert.SLDASM");
            doc.Extension.SaveAs3(asmPath, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);

            void Expect(string step, params double[] lengths)
            {
                var active = ((ModelDoc2)_sw.ActiveDoc)?.GetPathName();
                var got = Components((AssemblyDoc)doc).Select(c => Extent(c).Max() * 25.4).OrderBy(v => v).ToList();
                Check(string.Equals(active, asmPath, StringComparison.OrdinalIgnoreCase), step + ": the assembly is still the open document");
                Check(got.Count == lengths.Length && got.Zip(lengths.OrderBy(v => v), (a, b) => Math.Abs(a - b) < 0.06).All(x => x),
                    $"{step}: {string.Join(", ", got.Select(v => v.ToString("0.##")))} mm (want {string.Join(", ", lengths)})");
            }
            void Run(string method, object part, Dictionary<string, string> sel)
            {
                var m = inserter.GetType().GetMethod(method);
                m.Invoke(inserter, m.GetParameters().Length == 4 ? new object[] { part, sel, null, null } : new object[] { part, sel, null });
            }
            Run("Insert", gb, D("Type", "Stainless Steel", "Length", "77.7 mm")); Expect("insert a cut REX shaft", 77.7);
            Run("ReplaceSelected", gb, D("Type", "Stainless Steel", "Length", "91.3 mm")); Expect("change its length", 91.3);
            Run("Insert", built, D("Shape", "Round", "Size", "10 mm", "Length", "123.4 mm", "End1", "Plain", "End2", "Plain")); Expect("insert a 10 mm round shaft", 91.3, 123.4);
            Run("ReplaceSelected", built, D("Shape", "Hex", "Size", "11 mm", "Length", "55.5 mm", "End1", "Plain", "End2", "Plain")); Expect("change it to an 11 mm hex", 55.5, 91.3);
            foreach (var f in Directory.GetFiles(Path.Combine(outDir, "COTS"))) Console.WriteLine("        " + Path.GetFileName(f));
            Console.WriteLine(fails == 0 ? "\nCut insert test passed." : $"\n{fails} check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }

        // ============================================================ pack and go
        /// <summary>
        /// packandgo-test &lt;assembly&gt; &lt;outDir&gt;: Pack and Go (flattened) the assembly, reopen the copy and check every
        /// component still points at a file in the copy, uses the same configuration and has the same size; then rebuild
        /// every configuration of every multi-configuration part in the copy and compare its size with the original.
        /// </summary>
        static int PackAndGoTest(string asmPath, string outDir)
        {
            int e = 0, w = 0, fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            double[] Box(Component2 c) { object b = c.GetBox(false, false); var a = (double[])b; return new[] { a[3] - a[0], a[4] - a[1], a[5] - a[2] }; }
            bool Same(double[] a, double[] b) => a.Zip(b, (x, y) => Math.Abs(x - y) < 1e-6).All(t => t);

            _sw.CloseAllDocuments(true);
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(outDir);
            var doc = _sw.OpenDoc6(asmPath, (int)swDocumentTypes_e.swDocASSEMBLY, 0, "", ref e, ref w)
                      ?? throw new Exception($"can't open {asmPath} (error {e})");
            var before = Components((AssemblyDoc)doc).Select(c => new
            {
                Name = c.Name2, File = Path.GetFileName(c.GetPathName()), Config = c.ReferencedConfiguration, Size = Box(c),
            }).ToList();
            _sw.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e);
            ((AssemblyDoc)doc).ResolveAllLightWeightComponents(false);
            doc.ForceRebuild3(false);
            var pg = (PackAndGo)doc.Extension.GetPackAndGo();
            pg.GetDocumentNames(out object pgNames);           // has to be read before SavePackAndGo does anything
            Console.WriteLine($"  Pack and Go lists {((object[])pgNames)?.Length ?? 0} files (count {pg.GetDocumentNamesCount()}, doc type {doc.GetType()}, path {doc.GetPathName()}, active {(_sw.ActiveDoc as ModelDoc2)?.GetTitle()})");
            pg.IncludeDrawings = false;
            pg.IncludeSimulationResults = false;
            pg.IncludeToolboxComponents = true;
            pg.FlattenToSingleFolder = true;
            pg.SetSaveToName(true, outDir);
            object statusObj = doc.Extension.SavePackAndGo(pg);
            var statuses = statusObj as int[] ?? new int[0];
            string hidden = null;
            var srcDir = Path.GetDirectoryName(asmPath);
            if (statuses.Length == 0)
            {
                // SOLIDWORKS' Pack and Go API won't run from outside here: do what a flattened Pack and Go does - every
                // referenced file into one folder, same names - and hide the originals so the copy can't find them
                Console.WriteLine("  (Pack and Go API unavailable from outside; copying the files the way a flattened Pack and Go does)");
                var files = new[] { asmPath }.Concat(Components((AssemblyDoc)doc).Select(c => c.GetPathName())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _sw.CloseAllDocuments(true);
                foreach (var f in files) File.Copy(f, Path.Combine(outDir, Path.GetFileName(f)), true);
                Check(true, $"copied {files.Count} files into {outDir}");
                if (srcDir.IndexOf("packandgo-src", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hidden = srcDir + "-hidden";
                    if (Directory.Exists(hidden)) Directory.Delete(hidden, true);
                    Directory.Move(srcDir, hidden);
                }
                else Console.WriteLine("  (originals left in place: pass a copy in a folder named packandgo-src to hide them)");
            }
            else
                Check(statuses.All(s => s == (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_Succeed), $"Pack and Go saved {statuses.Length} files to {outDir}");
            _sw.CloseAllDocuments(true);
            // every configuration of every multi-configuration part, measured in the original
            var partSizes = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in before.Select(b => b.File).Distinct())
            {
                var origDir = hidden ?? srcDir;                    // the originals, wherever they are now
                var sizes = ConfigSizes(Path.Combine(origDir, "COTS", file)) ?? ConfigSizes(FindFile(Path.Combine(origDir, Path.GetFileName(asmPath)), file));
                if (sizes != null && sizes.Count > 1) partSizes[file] = sizes;
            }
            Console.WriteLine($"  {before.Count} components, {partSizes.Count} multi-configuration parts ({partSizes.Sum(p => p.Value.Count)} configurations)");


            var packed = Path.Combine(outDir, Path.GetFileName(asmPath));
            doc = _sw.OpenDoc6(packed, (int)swDocumentTypes_e.swDocASSEMBLY, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
            Check(doc != null, $"packed assembly opens (error {e}, warnings {w})");
            if (doc == null) return 1;
            doc.ForceRebuild3(false);
            var after = Components((AssemblyDoc)doc).ToDictionary(c => c.Name2, c => c);
            Check(after.Count == before.Count, $"same number of components ({after.Count} / {before.Count})");
            foreach (var b in before)
            {
                if (!after.TryGetValue(b.Name, out var c)) { Check(false, $"{b.Name} missing"); continue; }
                var inCopy = c.GetPathName().StartsWith(outDir, StringComparison.OrdinalIgnoreCase);
                Check(inCopy && c.ReferencedConfiguration == b.Config && Same(Box(c), b.Size),
                    $"{b.Name}: {Path.GetFileName(c.GetPathName())} [{c.ReferencedConfiguration}]" +
                    (inCopy ? "" : " NOT IN THE COPY: " + c.GetPathName()) + (c.ReferencedConfiguration == b.Config ? "" : $" (was [{b.Config}])") +
                    (Same(Box(c), b.Size) ? "" : " SIZE CHANGED"));
            }
            _sw.CloseAllDocuments(true);
            foreach (var kv in partSizes)
            {
                var sizes = ConfigSizes(Path.Combine(outDir, kv.Key));
                var bad = kv.Value.Where(c => sizes == null || !sizes.TryGetValue(c.Key, out var s) || !Same(s, c.Value)).Select(c => c.Key).ToList();
                Check(bad.Count == 0, $"{kv.Key}: all {kv.Value.Count} configurations rebuild to the same size" + (bad.Count > 0 ? ": " + string.Join(", ", bad) : ""));
            }
            if (hidden != null) { _sw.CloseAllDocuments(true); Directory.Move(hidden, srcDir); }   // put the originals back
            Console.WriteLine(fails == 0 ? "\nPack and Go test passed." : $"\n{fails} Pack and Go check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }

        static string FindFile(string asmPath, string file) =>
            Directory.EnumerateFiles(Path.GetDirectoryName(asmPath), file, SearchOption.AllDirectories).FirstOrDefault();

        /// <summary>Bounding-box size of a part in each of its configurations (null if it can't be opened).</summary>
        static Dictionary<string, double[]> ConfigSizes(string path)
        {
            if (path == null || !File.Exists(path) || !path.EndsWith(".SLDPRT", StringComparison.OrdinalIgnoreCase)) return null;
            int e = 0, w = 0;
            var doc = _sw.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
            if (doc == null) return null;
            try
            {
                var result = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                object names = doc.GetConfigurationNames();
                foreach (var cfg in (string[])names)
                {
                    doc.ShowConfiguration2(cfg);
                    doc.ForceRebuild3(false);
                    object b = ((PartDoc)doc).GetPartBox(true);
                    var a = b as double[] ?? new double[6];
                    result[cfg] = new[] { a[3] - a[0], a[4] - a[1], a[5] - a[2] };
                }
                return result;
            }
            finally { _sw.CloseDoc(doc.GetTitle()); }
        }

        // ============================================================ try-insert
        /// <summary>
        /// try-insert &lt;workDir&gt; &lt;libraryDir&gt; id[=json] ...: inserts library parts into a new assembly
        /// through the running add-in (like clicking Insert) and prints time, size and part number for each.
        /// </summary>
        static int TryInsert(string workDir, string libraryDir, string[] items)
        {
            _sw.CloseAllDocuments(true);
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);
            var settingsPath = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "FrcInsert", "settings.json");
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var settings = File.Exists(settingsPath) ? (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(settingsPath)) : new Dictionary<string, object>();
            settings["CatalogSource"] = libraryDir;
            File.WriteAllText(settingsPath, ser.Serialize(settings));

            dynamic api = RunningAddin();
            if (api == null) { Console.WriteLine("add-in isn't running"); return 1; }
            int count = api.ReloadCatalog();
            Console.WriteLine($"  catalog: {count} parts");
            var asmDoc = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly), 0, 0, 0);
            int e = 0, w = 0;
            asmDoc.Extension.SaveAs3(Path.Combine(workDir, "TryInsert.SLDASM"), 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);
            var asm = (AssemblyDoc)asmDoc;
            var fails = 0;
            foreach (var item in items)
            {
                // "id", "id={json}" or "id|Key=Value|Key=Value" (no quotes to survive PowerShell 5.1 argument passing)
                string id, json;
                if (item.Contains("|"))
                {
                    var bits = item.Split('|');
                    id = bits[0];
                    json = ser.Serialize(bits.Skip(1).Select(b => b.Split(new[] { '=' }, 2))
                        .ToDictionary(kv => kv[0], kv => kv.Length > 1 ? kv[1] : ""));
                }
                else
                {
                    var eqAt = item.IndexOf('=');
                    id = eqAt < 0 ? item : item.Substring(0, eqAt);
                    json = eqAt < 0 ? "{}" : item.Substring(eqAt + 1);
                }
                var beforeNames = new HashSet<string>(Components(asm).Select(x => x.Name2));
                var before = beforeNames.Count;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                api.InsertDeferred(id, json);
                string r = "pending";
                for (var t = 0; t < 1200 && r == "pending"; t++) { Thread.Sleep(250); r = api.LastResult; }
                var after = Components(asm);
                if (r.StartsWith("ERROR") || r == "pending" || after.Count <= before)
                {
                    fails++;
                    Console.WriteLine($"  FAIL {id} {json}: {r} ({sw.Elapsed.TotalSeconds:0.0}s)");
                    continue;
                }
                var c = after.FirstOrDefault(x => !beforeNames.Contains(x.Name2)) ?? after.Last();
                var ext = Extent(c);
                var model = (ModelDoc2)c.GetModelDoc2();
                var pn = model == null ? "" : Prop(model, "", "PartNo");
                Console.WriteLine($"  ok   {id} -> {Path.GetFileName(r)} in {sw.Elapsed.TotalSeconds:0.0}s, {ext[0]:0.###} x {ext[1]:0.###} x {ext[2]:0.###} in, PartNo '{pn}'");
            }
            asmDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);
            Console.WriteLine(fails == 0 ? "all inserted" : $"{fails} failed");
            return fails == 0 ? 0 : 1;
        }

        // ---- per-file watchdog for background workers: a file that hangs SOLIDWORKS is marked and its SOLIDWORKS closed,
        // so the runner starts a fresh one after at most 90 s (6 min for big files) instead of waiting forever
        static volatile string _watchFile, _watchResults;
        static DateTime _watchDeadline = DateTime.MaxValue;
        static volatile bool _warmingUp;
        const double MemoryLimitGb = 6;

        /// <summary>
        /// Imports one small part known to be good before any real part, so a fresh SOLIDWORKS that hangs on its first
        /// import is restarted (by the runner) without blaming a real part. Returns false if this SOLIDWORKS hung.
        /// </summary>
        static bool WarmUp(string libraryDir)
        {
            var known = new[] { "parts/gb-1522-0010-0090/gb-1522-0010-0090.step" }
                .Select(r => Path.Combine(libraryDir, r.Replace('/', Path.DirectorySeparatorChar))).FirstOrDefault(File.Exists);
            if (known == null) return true;
            Console.WriteLine("  ...  warm-up import (" + Path.GetFileName(known) + ")");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _warmingUp = true;
            _watchDeadline = DateTime.Now.AddSeconds(120);
            try
            {
                int err = 0;
                object importData = _sw.GetImportFileData(known);
                var doc = (ModelDoc2)_sw.LoadFile4(known, "r", importData, ref err);
                _watchDeadline = DateTime.MaxValue;
                if (doc != null) _sw.CloseDoc(doc.GetTitle());
                Console.WriteLine($"  warm-up ok ({sw.Elapsed.TotalSeconds:0.0}s): SOLIDWORKS is ready");
                return true;
            }
            catch (Exception e)
            {
                Console.WriteLine("  warm-up failed: " + e.Message);
                StopOwnInstance();
                return false;
            }
            finally { _warmingUp = false; _watchDeadline = DateTime.MaxValue; }
        }

        static void StartWatchdog()
        {
            new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(2000);
                    if (DateTime.Now < _watchDeadline || _ownProcess == null) continue;
                    if (_warmingUp)
                    {
                        // a fresh SOLIDWORKS sometimes never finishes its very first import: no part is to blame
                        Console.WriteLine("  WARM-UP HUNG: closing this SOLIDWORKS; a fresh one will try again");
                        try { _ownProcess.Kill(); } catch (Exception) { }
                        _watchDeadline = DateTime.MaxValue;
                        continue;
                    }
                    if (_watchFile == null) continue;
                    var ser = new JavaScriptSerializer();
                    try
                    {
                        File.AppendAllText(_watchResults, ser.Serialize(new Dictionary<string, object>
                            { ["file"] = _watchFile, ["importError"] = "SOLIDWORKS hung making its thumbnail" }) + System.Environment.NewLine);
                    }
                    catch (Exception) { }
                    Console.WriteLine($"  HUNG on {_watchFile}: closing this SOLIDWORKS (the file will be skipped)");
                    try { _ownProcess.Kill(); } catch (Exception) { }
                    _watchDeadline = DateTime.MaxValue;
                }
            }) { IsBackground = true }.Start();
        }

        // ============================================================ inspect
        /// <summary>Prints a part's equations and, per configuration, suppressed features, volume and bounding box.</summary>
        static int Inspect(string file)
        {
            int e = 0, w = 0;
            var doc = _sw.OpenDoc6(file, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w)
                      ?? throw new Exception($"can't open {file} (error {e})");
            var eq = doc.GetEquationMgr();
            for (var i = 0; i < eq.GetCount(); i++) Console.WriteLine($"  eq  {eq.Equation[i]}");
            object namesObj = doc.GetConfigurationNames();
            foreach (var cfg in (string[])namesObj)
            {
                doc.ShowConfiguration2(cfg);
                doc.ForceRebuild3(false);
                var suppressed = Features(doc).Where(f => f.IsSuppressed()).Select(f => f.Name);
                var mp = doc.Extension.CreateMassProperty();
                object boxObj = ((PartDoc)doc).GetPartBox(true);
                var box = boxObj as double[] ?? new double[6];
                Console.WriteLine($"  cfg '{cfg}': volume {mp.Volume / (IN * IN * IN):0.####} in³, box {(box[3] - box[0]) / IN:0.####} x {(box[4] - box[1]) / IN:0.####} x {(box[5] - box[2]) / IN:0.####} in, suppressed: {string.Join(", ", suppressed)}");
                object bodiesObj = ((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true);
                Console.WriteLine($"        bodies: {((object[])bodiesObj)?.Length ?? 0}");
                for (var i = 0; i < eq.GetCount(); i++)
                {
                    var m = Regex.Match(eq.Equation[i] ?? "", "^\\s*\"([^\"]+@[^\"]+)\"");
                    if (!m.Success) continue;
                    object found = doc.Parameter(m.Groups[1].Value);
                    if (!(found is Dimension d)) continue;
                    object vals = d.GetSystemValue3((int)swInConfigurationOpts_e.swThisConfiguration, null);
                    var val = vals is double[] v && v.Length > 0 ? v[0] / IN : double.NaN;
                    Console.WriteLine($"        {m.Groups[1].Value} = {val:0.#####} in");
                }
            }
            return 0;
        }

        // ============================================================ sample library
        static void MakeSamples(string outDir)
        {
            // Snapping would merge sketch points, and the "modify dimension" box would block; turn both off.
            var toggles = new[]
            {
                swUserPreferenceToggle_e.swSketchInference, swUserPreferenceToggle_e.swSnapToPoints,
                swUserPreferenceToggle_e.swInputDimValOnCreate,
            };
            var previous = toggles.Select(t => _sw.GetUserPreferenceToggle((int)t)).ToArray();
            foreach (var t in toggles) _sw.SetUserPreferenceToggle((int)t, false);
            try
            {
                Directory.CreateDirectory(outDir);
                var parts = new List<object> { MakeTube(outDir), MakeSpacer(outDir), MakeBearing(outDir) };
                var json = new JavaScriptSerializer().Serialize(new Dictionary<string, object>
                {
                    ["schemaVersion"] = 1, ["name"] = "Sample Library", ["parts"] = parts,
                });
                File.WriteAllText(Path.Combine(outDir, "catalog.json"), PrettyJson(json));
                Console.WriteLine($"Wrote {Path.Combine(outDir, "catalog.json")} ({parts.Count} parts)");
            }
            finally
            {
                for (var i = 0; i < toggles.Length; i++) _sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }

        /// <summary>Box tube: outer rectangle (Width x Height) extruded Length, shelled to Wall with open ends.</summary>
        static object MakeTube(string outDir)
        {
            var doc = NewPart();
            var sketch = StartSketch(doc);
            var lines = ((object[])doc.SketchManager.CreateCenterRectangle(0, 0, 0, 1 * IN, 0.5 * IN, 0))
                .Cast<SketchSegment>().Where(s => !s.ConstructionGeometry).ToList();
            string widthDim = null, heightDim = null;
            foreach (var line in lines.Take(2))
            {
                var (name, horizontal) = DimensionLine(doc, (SketchLine)line);
                if (horizontal) widthDim = name; else heightDim = name;
            }
            var sketchName = EndSketch(doc, sketch);
            var extrude = Extrude(doc, sketchName, 12 * IN);

            // shell inward, removing both end faces
            var body = (Body2)((object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true))[0];
            doc.ClearSelection2(true);
            foreach (Face2 face in (object[])body.GetFaces())
                if (face.Normal is double[] n && Math.Abs(n[2]) > 0.99) ((Entity)face).Select4(true, null);
            doc.InsertFeatureShell(0.0625 * IN, false);
            var shell = Features(doc).Last(f => f.GetTypeName2() == "Shell").Name;

            AddEquations(doc,
                "\"Width\" = 2in", "\"Height\" = 1in", "\"Wall\" = 0.0625in", "\"Length\" = 12in",
                $"\"{widthDim}@{sketchName}\" = \"Width\"", $"\"{heightDim}@{sketchName}\" = \"Height\"",
                $"\"D1@{extrude}\" = \"Length\"", $"\"D1@{shell}\" = \"Wall\"");
            AddOriginCoordinateSystem(doc, "Start");

            var file = SaveMaster(doc, outDir, "sample-tube");
            return new Dictionary<string, object>
            {
                ["id"] = "sample-tube", ["name"] = "Box tube (any length)", ["vendor"] = "Redbacks",
                ["category"] = "Extrusions & Shafts/Tube", ["tags"] = new[] { "tube", "box tube", "2x1", "1x1", "2x2", "1.5x1.5", "aluminum", "aluminium", "rectangular" },
                ["mode"] = "parametric", ["file"] = file, ["sha256"] = Sha(Path.Combine(outDir, file)),
                ["thumbnail"] = "thumbs/sample-tube.png",
                ["connectors"] = new[] { "Start" },
                ["properties"] = new Dictionary<string, object> { ["PartNo"] = "SAMPLE-TUBE", ["Material"] = "6061-T6" },
                ["parameters"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["key"] = "Size", ["type"] = "enum", ["options"] = new[] { "2x1", "1x1", "2x2", "1.5x1.5" }, ["default"] = "2x1",
                        ["values"] = new Dictionary<string, object>
                        {
                            ["2x1"] = new Dictionary<string, object> { ["Width"] = "2 in", ["Height"] = "1 in" },
                            ["1x1"] = new Dictionary<string, object> { ["Width"] = "1 in", ["Height"] = "1 in" },
                            ["2x2"] = new Dictionary<string, object> { ["Width"] = "2 in", ["Height"] = "2 in" },
                            ["1.5x1.5"] = new Dictionary<string, object> { ["Width"] = "1.5 in", ["Height"] = "1.5 in" },
                        },
                    },
                    new Dictionary<string, object>
                    {
                        ["key"] = "Wall", ["type"] = "quantity", ["options"] = new[] { "0.0625 in", "0.09 in", "0.125 in" },
                        ["default"] = "0.0625 in", ["drives"] = "Wall@GlobalVariables",
                    },
                    new Dictionary<string, object>
                    {
                        ["key"] = "Length", ["type"] = "number", ["unit"] = "in", ["default"] = 12, ["min"] = 0.5, ["max"] = 72,
                        ["step"] = 0.25, ["drives"] = "Length@GlobalVariables",
                    },
                },
            };
        }

        /// <summary>Round spacer: concentric circles (0.75 in OD, ID) extruded Length.</summary>
        static object MakeSpacer(string outDir)
        {
            var doc = NewPart();
            var sketch = StartSketch(doc);
            var sm = doc.SketchManager;
            var outer = sm.CreateCircleByRadius(0, 0, 0, 0.375 * IN);
            var inner = sm.CreateCircleByRadius(0, 0, 0, 0.25 * IN);
            doc.ClearSelection2(true);
            outer.Select4(false, null);
            inner.Select4(true, null);
            doc.SketchAddConstraints("sgCONCENTRIC");
            DimensionCircle(doc, outer, 0.375 * IN);
            var idDim = DimensionCircle(doc, inner, 0.25 * IN);
            var sketchName = EndSketch(doc, sketch);
            var extrude = Extrude(doc, sketchName, 0.5 * IN);

            AddEquations(doc, "\"ID\" = 0.5in", "\"Length\" = 0.5in",
                $"\"{idDim}@{sketchName}\" = \"ID\"", $"\"D1@{extrude}\" = \"Length\"");
            AddOriginCoordinateSystem(doc, "Face");

            var file = SaveMaster(doc, outDir, "sample-spacer");
            return new Dictionary<string, object>
            {
                ["id"] = "sample-spacer", ["name"] = "Round spacer (any length)", ["vendor"] = "Redbacks",
                ["category"] = "Spacers & Standoffs", ["tags"] = new[] { "spacer", "standoff", "round spacer", "aluminum" },
                ["mode"] = "parametric", ["file"] = file, ["sha256"] = Sha(Path.Combine(outDir, file)),
                ["thumbnail"] = "thumbs/sample-spacer.png",
                ["connectors"] = new[] { "Face" },
                ["properties"] = new Dictionary<string, object> { ["PartNo"] = "SAMPLE-SPACER" },
                ["parameters"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["key"] = "ID", ["label"] = "Inner diameter", ["type"] = "quantity",
                        ["options"] = new[] { "0.5 in", "0.375 in", "0.257 in", "0.196 in" }, ["default"] = "0.5 in", ["drives"] = "ID@GlobalVariables",
                    },
                    new Dictionary<string, object>
                    {
                        ["key"] = "Length", ["type"] = "number", ["unit"] = "in", ["default"] = 0.5, ["min"] = 0.125, ["max"] = 3,
                        ["step"] = 0.125, ["drives"] = "Length@GlobalVariables",
                    },
                },
            };
        }

        /// <summary>
        /// Bearing exported like an Onshape part: one Parasolid file per bore, with mate connectors stored in the
        /// catalog (the add-in turns them into coordinate systems). "Top" moves with the thickness; "Side" is rotated.
        /// </summary>
        static object MakeBearing(string outDir)
        {
            var variants = new List<object>();
            foreach (var (bore, boreIn, t) in new[] { ("1/2 in", 0.5, 0.3125), ("3/8 in", 0.375, 0.25) })
            {
                var doc = NewPart();
                var sketch = StartSketch(doc);
                var outer = doc.SketchManager.CreateCircleByRadius(0, 0, 0, 0.5625 * IN);
                var inner = doc.SketchManager.CreateCircleByRadius(0, 0, 0, boreIn / 2 * IN);
                doc.ClearSelection2(true);
                outer.Select4(false, null);
                inner.Select4(true, null);
                doc.SketchAddConstraints("sgCONCENTRIC");
                Extrude(doc, EndSketch(doc, sketch), t * IN);

                var slug = "Bore-" + bore.Replace("/", "-").Replace(" ", "-");
                var partDir = Directory.CreateDirectory(Path.Combine(outDir, "parts", "sample-bearing")).FullName;
                var thumbDir = Directory.CreateDirectory(Path.Combine(outDir, "thumbs", "sample-bearing")).FullName;
                var x_t = Path.Combine(partDir, slug + ".x_t");
                int e = 0, w = 0;
                if (!doc.Extension.SaveAs3(x_t, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy, null, null, ref e, ref w))
                    throw new Exception("couldn't export " + x_t);
                Thumb(doc, Path.Combine(thumbDir, slug + ".png"));
                _sw.CloseDoc(doc.GetTitle());
                Console.WriteLine($"  sample-bearing: {slug}.x_t");

                object Conn(string name, double[] o, double[] x, double[] z) =>
                    new Dictionary<string, object> { ["name"] = name, ["origin"] = o.Select(v => v * IN).ToArray(), ["x"] = x, ["z"] = z };
                variants.Add(new Dictionary<string, object>
                {
                    ["values"] = new Dictionary<string, object> { ["Bore"] = bore },
                    ["file"] = $"parts/sample-bearing/{slug}.x_t",
                    ["thumbnail"] = $"thumbs/sample-bearing/{slug}.png",
                    ["sha256"] = Sha(x_t),
                    ["connectors"] = new[]
                    {
                        Conn("Center", new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 }),
                        Conn("Top", new[] { 0.0, 0, t }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 }),
                        Conn("Side", new[] { 0.5625, 0, t / 2 }, new[] { 0.0, 0, 1 }, new[] { 1.0, 0, 0 }),
                    },
                });
            }
            return new Dictionary<string, object>
            {
                ["id"] = "sample-bearing", ["name"] = "Flanged bearing (exported example)", ["vendor"] = "Redbacks",
                ["category"] = "Bearings & Bushings/Flanged Bearings", ["tags"] = new[] { "bearing", "sample", "exported" },
                ["format"] = "PARASOLID", ["mode"] = "variants",
                ["parameters"] = new object[]
                {
                    new Dictionary<string, object> { ["key"] = "Bore", ["type"] = "enum", ["options"] = new[] { "1/2 in", "3/8 in" } },
                },
                ["variants"] = variants,
            };
        }

        /// <summary>Coordinate system at the part origin, aligned with the part axes.</summary>
        static void AddOriginCoordinateSystem(ModelDoc2 doc, string name)
        {
            doc.ClearSelection2(true);
            doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
            var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
            if (cs == null) throw new Exception("couldn't add coordinate system " + name);
            cs.Name = name;
            doc.ClearSelection2(true);
        }

        /// <summary>Applies sharded runs' result files (thumbs-results-*.jsonl) to the catalog's variants; optionally deletes them.</summary>
        static int ApplyResults(List<Dictionary<string, object>> parts, string libraryDir, bool delete, string onlyShard = null)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var byFile = parts.SelectMany(p => (object[])(p.TryGetValue("variants", out var vs) ? vs : new object[0]))
                .Cast<Dictionary<string, object>>().Where(v => v.ContainsKey("file"))
                .GroupBy(v => (string)v["file"]).ToDictionary(g => g.Key, g => g.ToList());
            var n = 0;
            foreach (var f in Directory.GetFiles(libraryDir, onlyShard == null ? "thumbs-results-*.jsonl" : $"thumbs-results-{onlyShard}.jsonl"))
            {
                string[] lines;
                try { lines = File.ReadAllLines(f); } catch (IOException) { continue; }   // being merged by the runner right now
                foreach (var line in lines.Where(l => l.Trim().Length > 0))
                {
                    if (!(ser.DeserializeObject(line) is Dictionary<string, object> r) || !r.TryGetValue("file", out var file)) continue;
                    if (!byFile.TryGetValue((string)file, out var variants)) continue;
                    foreach (var v in variants)
                        foreach (var kv in r.Where(kv => kv.Key != "file")) v[kv.Key] = kv.Value;
                    n++;
                }
                if (delete) { try { File.Delete(f); } catch (IOException) { } }
            }
            return n;
        }

        /// <summary>
        /// thumbnails-merge &lt;library&gt;: folds the sharded runs' results into catalog.json (one writer), marks files a dead
        /// worker was stuck on, and prints how many thumbnails are left.
        /// </summary>
        /// <param name="live">while workers are still running: apply what they've made so far (results are kept, applying
        /// them again later is harmless) and leave their in-progress markers alone</param>
        static int ThumbnailsMerge(string libraryDir, string onlyShard = null, bool live = false)
        {
            var catalogPath = Path.Combine(libraryDir, "catalog.json");
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var catalog = (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(catalogPath));
            var parts = ((object[])catalog["parts"]).Cast<Dictionary<string, object>>().ToList();
            foreach (var stuckFile in live ? new string[0] : Directory.GetFiles(libraryDir, onlyShard == null ? "thumbs-inprogress-*.txt" : $"thumbs-inprogress-{onlyShard}.txt"))
            {
                var shard = Regex.Match(Path.GetFileName(stuckFile), "inprogress-(\\d+)").Groups[1].Value;
                File.AppendAllText(Path.Combine(libraryDir, $"thumbs-results-{shard}.jsonl"), ser.Serialize(new Dictionary<string, object>
                    { ["file"] = File.ReadAllText(stuckFile).Trim(), ["importError"] = "SOLIDWORKS hung or crashed making its thumbnail" }) + "\n");
                File.Delete(stuckFile);
            }
            var merged = ApplyResults(parts, libraryDir, delete: !live, onlyShard: onlyShard);
            File.WriteAllText(catalogPath, PrettyJson(ser.Serialize(catalog)));
            var vs = parts.SelectMany(p => (object[])(p.TryGetValue("variants", out var x) ? x : new object[0])).Cast<Dictionary<string, object>>().ToList();
            var left = vs.Count(v => (!v.ContainsKey("thumbnail") || !v.ContainsKey("thumbStyle")) && !v.ContainsKey("importError") && v.ContainsKey("file") &&
                                     Regex.IsMatch((string)v["file"], "\\.(step|stp|x_t|x_b|igs|iges|sldprt|sldasm)$", RegexOptions.IgnoreCase));
            var firstLeft = parts.Count(p => p.TryGetValue("variants", out var x) && ((object[])x).Length > 0 &&
                                     ((object[])x)[0] is Dictionary<string, object> v0 && !v0.ContainsKey("thumbStyle") && !v0.ContainsKey("importError"));
            Console.WriteLine($"merged {merged} results; {left} thumbnails left ({firstLeft} parts still without their main picture)");
            return 0;
        }

        // ================================================================ thumbnails
        /// <summary>
        /// For every variant in &lt;library&gt;/catalog.json without a thumbnail: import its CAD file the way the
        /// add-in does (STEP assemblies as one multibody part), save an isometric PNG, and record import failures
        /// ("importError") so broken downloads are easy to find. Saves progress as it goes; re-run to resume.
        /// </summary>
        static int Thumbnails(string libraryDir, int max)
        {
            var catalogPath = Path.Combine(libraryDir, "catalog.json");
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var catalog = (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(catalogPath));
            var parts = ((object[])catalog["parts"]).Cast<Dictionary<string, object>>().ToList();
            // a file the last run was still working on when it died (SOLIDWORKS hung or crashed on it): skip it from now on
            var inProgress = Path.Combine(libraryDir, _shards > 0 ? $"thumbs-inprogress-{_shard}.txt" : "thumbs-inprogress.txt");
            var results = _shards > 0 ? Path.Combine(libraryDir, $"thumbs-results-{_shard}.jsonl") : null;
            ApplyResults(parts, libraryDir, delete: false);   // other workers' results not merged yet count as done
            if (File.Exists(inProgress) && results != null)
            {
                File.AppendAllText(results, ser.Serialize(new Dictionary<string, object>
                    { ["file"] = File.ReadAllText(inProgress).Trim(), ["importError"] = "SOLIDWORKS hung or crashed making its thumbnail" }) + "\n");
                Console.WriteLine($"  skipping {File.ReadAllText(inProgress).Trim()} from now on: the last run stopped on it");
                File.Delete(inProgress);
                ApplyResults(parts, libraryDir, delete: false);
            }
            else if (File.Exists(inProgress))
            {
                var stuck = File.ReadAllText(inProgress).Trim();
                foreach (var v in parts.SelectMany(p => (object[])(p.TryGetValue("variants", out var vs0) ? vs0 : new object[0])).Cast<Dictionary<string, object>>())
                    if (v.TryGetValue("file", out var vf) && (string)vf == stuck && !v.ContainsKey("thumbnail"))
                    {
                        v["importError"] = "SOLIDWORKS hung or crashed making its thumbnail";
                        Console.WriteLine($"  skipping {stuck} from now on: the last run stopped on it");
                    }
                File.Delete(inProgress);
                File.WriteAllText(catalogPath, PrettyJson(ser.Serialize(catalog)));
            }
            // every part's first variant first (that's the picture in the parts grid), then the other options
            var todo = new List<(Dictionary<string, object> part, Dictionary<string, object> variant, int index)>();
            foreach (var p in parts)
            {
                int i = 0;
                foreach (Dictionary<string, object> v in (object[])(p.TryGetValue("variants", out var vs) ? vs : new object[0]))
                {
                    // redo pictures from before colour thumbnails ("thumbStyle" missing) as well as missing ones
                    if ((!v.ContainsKey("thumbnail") || !v.ContainsKey("thumbStyle")) && !v.ContainsKey("importError") && v.TryGetValue("file", out var f) &&
                        Regex.IsMatch((string)f, "\\.(step|stp|x_t|x_b|igs|iges|sldprt|sldasm)$", RegexOptions.IgnoreCase))
                        todo.Add((p, v, i));
                    i++;
                }
            }
            // first options first; within each pass, small files first (seconds each) before big assemblies (minutes)
            long Size(Dictionary<string, object> v)
            {
                try { return new FileInfo(Path.Combine(libraryDir, ((string)v["file"]).Replace('/', Path.DirectorySeparatorChar))).Length; }
                catch (Exception) { return long.MaxValue; }
            }
            todo = todo.OrderBy(t => t.index == 0 ? 0 : 1).ThenBy(t => Size(t.variant)).ToList();
            Console.WriteLine($"{todo.Count} thumbnails to make");
            if (_shards > 0) todo = todo.Where((t, i) => i % _shards == _shard).ToList();
            if (_ownInstance && System.Environment.GetEnvironmentVariable("FRC_NO_CIP") != "1") _sw.CommandInProgress = true;   // faster, and no UI prompts, in our own SOLIDWORKS only
            if (_ownInstance && results != null) StartWatchdog();
            // With the add-in running, each file is converted by the add-in itself, on SOLIDWORKS' own message loop
            // (so later inserts are instant, and a fresh SOLIDWORKS doesn't hang importing from outside);
            // without it, files are imported directly just for the picture.
            // (a worker asks its own SOLIDWORKS for its headless add-in, never the ROT, which is the user's)
            dynamic api = _ownInstance ? OwnAddin() : RunningAddin();
            if (_ownInstance && api == null && results != null && !WarmUp(libraryDir)) return 3;   // the runner restarts SOLIDWORKS
            if (api != null)
            {
                var settingsPath = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "FrcInsert", "settings.json");
                var settings = File.Exists(settingsPath) ? (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(settingsPath)) : new Dictionary<string, object>();
                settings["CatalogSource"] = libraryDir;
                File.WriteAllText(settingsPath, ser.Serialize(settings));
                int n = api.ReloadCatalog();
                Console.WriteLine($"converting through the add-in ({n} parts in its catalog)");
            }
            else Console.WriteLine("add-in not running: importing directly (inserts will convert on first use)");

            var mapping = (int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping;
            var prevMapping = _sw.GetUserPreferenceIntegerValue(mapping);
            var diag = (int)swUserPreferenceToggle_e.swImportAutoRunImportDiagnostics;
            var prevDiag = _sw.GetUserPreferenceToggle(diag);
            _sw.SetUserPreferenceIntegerValue(mapping, (int)swImportNeutralAssemblyStructureMapping_e.swImportNeutralAssemblyStructureMapping_MultibodyPart);
            _sw.SetUserPreferenceToggle(diag, false);
            int done = 0, failed = 0;
            var lost = false;
            try
            {
                foreach (var (part, variant, _) in todo.Take(max))
                {
                    var rel = (string)variant["file"];
                    var file = Path.Combine(libraryDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    var thumbRel = "thumbs/" + Path.ChangeExtension(rel.Substring(rel.IndexOf('/') + 1), ".png");
                    var thumb = Path.Combine(libraryDir, thumbRel.Replace('/', Path.DirectorySeparatorChar));
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    ModelDoc2 doc = null;
                    File.WriteAllText(inProgress, rel);          // cleared below; left behind if SOLIDWORKS hangs or dies here
                    long bytes = 0; try { bytes = new FileInfo(file).Length; } catch (Exception) { }
                    _watchFile = rel; _watchResults = results;
                    _watchDeadline = DateTime.Now.AddSeconds(bytes < 5_000_000 ? 90 : 360);   // small parts take seconds
                    Console.WriteLine($"  ...  {part["id"]} {rel}");
                    try
                    {
                        if (!File.Exists(file)) throw new Exception("file missing");
                        int err = 0, warn = 0;
                        if (api != null)
                        {
                            // convert through the add-in, exactly as Insert would; the .sldprt stays in its cache
                            api.PrepareDeferred((string)part["id"], ser.Serialize(variant.TryGetValue("values", out var vals) ? vals : new Dictionary<string, object>()));
                            string r = "pending";
                            for (var t = 0; t < 2400 && r == "pending"; t++) { Thread.Sleep(250); r = api.LastResult; }
                            if (r == "pending" || r.StartsWith("ERROR")) throw new Exception(r == "pending" ? "conversion timed out" : r.Substring(7));
                            var type = r.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase) ? swDocumentTypes_e.swDocASSEMBLY : swDocumentTypes_e.swDocPART;
                            doc = _sw.OpenDoc6(r, (int)type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref err, ref warn);
                            if (doc == null) throw new Exception($"couldn't open converted {r} (error {err})");
                        }
                        else
                        {
                            TakeSwLock();
                            try
                            {
                                // waiting for the lock doesn't count; the first import in a fresh SOLIDWORKS loads its STEP
                                // importer and can take a minute and a half on its own
                                _watchDeadline = DateTime.Now.AddSeconds(bytes < 5_000_000 ? 90 : 360);
                                object importData = _sw.GetImportFileData(file);
                                doc = _sw.LoadFile4(file, "r", importData, ref err);
                            }
                            finally { SwLock.ReleaseMutex(); }
                            if (doc == null) throw new Exception($"import failed (error {err})");
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(thumb));
                        Console.WriteLine("       imported, taking the picture");
                        Thumb(doc, thumb);
                        if (!File.Exists(thumb)) throw new Exception("thumbnail not saved");
                        variant["thumbnail"] = thumbRel;
                        variant["thumbStyle"] = "color";
                        if (results != null) File.AppendAllText(results, ser.Serialize(new Dictionary<string, object>
                            { ["file"] = rel, ["thumbnail"] = thumbRel, ["thumbStyle"] = "color" }) + "\n");
                        done++;
                        Console.WriteLine($"  ok   {part["id"]} {rel} ({sw.Elapsed.TotalSeconds:0.0}s)");
                    }
                    catch (Exception e) when (Disconnected(e))
                    {
                        // SOLIDWORKS crashed or ran out of memory: not this part's fault, so don't mark it
                        Console.WriteLine($"  LOST SOLIDWORKS at {part["id"]} {rel}: {e.Message}");
                        lost = true;
                        doc = null;
                        break;
                    }
                    catch (Exception e)
                    {
                        variant["importError"] = e.Message;
                        if (results != null) File.AppendAllText(results, ser.Serialize(new Dictionary<string, object>
                            { ["file"] = rel, ["importError"] = e.Message }) + "\n");
                        failed++;
                        Console.WriteLine($"  FAIL {part["id"]} {rel}: {e.Message}");
                    }
                    finally
                    {
                        try { if (doc != null) _sw.CloseDoc(doc.GetTitle()); } catch (Exception) { }
                        if (!lost) File.Delete(inProgress);
                    }
                    if ((done + failed) % 10 == 0 && results == null) File.WriteAllText(catalogPath, PrettyJson(ser.Serialize(catalog)));
                    // SOLIDWORKS doesn't give back all the memory of closed documents: past a few GB, end this batch so
                    // the runner starts a fresh one (through the add-in that costs half a minute, and it never hangs)
                    if (_ownProcess != null)
                    {
                        _ownProcess.Refresh();
                        var gb = _ownProcess.PrivateMemorySize64 / 1073741824.0;
                        if (gb > MemoryLimitGb)
                        {
                            Console.WriteLine($"  SOLIDWORKS is using {gb:0.0} GB: closing it to free memory (a fresh one carries on)");
                            break;
                        }
                    }
                }
            }
            finally
            {
                if (results == null) File.WriteAllText(catalogPath, PrettyJson(ser.Serialize(catalog)));   // first, so progress survives a dead SOLIDWORKS
                try
                {
                    _sw.SetUserPreferenceIntegerValue(mapping, prevMapping);
                    _sw.SetUserPreferenceToggle(diag, prevDiag);
                    if (api != null) api.ReloadCatalog();   // the task pane picks up the new pictures
                }
                catch (Exception e) when (Disconnected(e)) { lost = true; }
            }
            Console.WriteLine($"\n{done} thumbnails, {failed} failed imports" + (lost ? " (SOLIDWORKS stopped)" : ""));
            return lost ? 3 : 0;
        }

        /// <summary>SOLIDWORKS has gone away (crash, out of memory, closed): RPC errors rather than a problem with a file.</summary>
        static bool Disconnected(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
            {
                var hr = (uint)x.HResult;
                if (hr == 0x800706BE || hr == 0x800706BA || hr == 0x80010108 || hr == 0x800706BF ||
                    x.Message.IndexOf("remote procedure call", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        // ------------------------------------------------------------- modelling helpers
        static ModelDoc2 NewPart()
        {
            var template = _sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            return (ModelDoc2)_sw.NewDocument(template, 0, 0, 0)
                   ?? throw new Exception("Couldn't create a part. Set a default part template in SOLIDWORKS options.");
        }

        static IEnumerable<Feature> Features(ModelDoc2 doc)
        {
            for (var f = (Feature)doc.FirstFeature(); f != null; f = (Feature)f.GetNextFeature()) yield return f;
        }

        static Feature StartSketch(ModelDoc2 doc)
        {
            Features(doc).First(f => f.GetTypeName2() == "RefPlane").Select2(false, 0); // front plane (any language)
            doc.SketchManager.InsertSketch(true);
            return (Feature)doc.SketchManager.ActiveSketch;
        }

        static string EndSketch(ModelDoc2 doc, Feature sketch)
        {
            var name = sketch.Name;
            doc.SketchManager.InsertSketch(true);
            return name;
        }

        /// <summary>Adds a length dimension to a line; returns its name (e.g. "D1") and whether the line is horizontal.</summary>
        static (string name, bool horizontal) DimensionLine(ModelDoc2 doc, SketchLine line)
        {
            var a = (SketchPoint)line.GetStartPoint2();
            var b = (SketchPoint)line.GetEndPoint2();
            var horizontal = Math.Abs(a.Y - b.Y) < Math.Abs(a.X - b.X);
            double mx = (a.X + b.X) / 2, my = (a.Y + b.Y) / 2;
            doc.ClearSelection2(true);
            ((SketchSegment)line).Select4(false, null);
            var dd = (DisplayDimension)doc.AddDimension2(horizontal ? mx : mx + Math.Sign(mx) * 0.3 * IN,
                                                        horizontal ? my + Math.Sign(my) * 0.3 * IN : my, 0);
            if (dd == null) throw new Exception("couldn't dimension sketch line");
            return (dd.GetDimension2(0).Name, horizontal);
        }

        static string DimensionCircle(ModelDoc2 doc, SketchSegment circle, double radius)
        {
            doc.ClearSelection2(true);
            circle.Select4(false, null);
            var dd = (DisplayDimension)doc.AddDimension2(radius + 0.3 * IN, radius + 0.3 * IN, 0);
            if (dd == null) throw new Exception("couldn't dimension circle");
            return dd.GetDimension2(0).Name;
        }

        static string Extrude(ModelDoc2 doc, string sketchName, double depth)
        {
            doc.ClearSelection2(true);
            Features(doc).Last(f => f.Name == sketchName).Select2(false, 0);
            var feat = doc.FeatureManager.FeatureExtrusion2(true, false, false, 0, 0, depth, 0, false, false, false, false,
                0, 0, false, false, false, false, true, true, true, 0, 0, false);
            if (feat == null) throw new Exception("extrusion failed");
            doc.ClearSelection2(true);
            return feat.Name;
        }

        static void AddEquations(ModelDoc2 doc, params string[] equations)
        {
            var eq = doc.GetEquationMgr();
            foreach (var e in equations)
                if (eq.Add2(-1, e, true) < 0) throw new Exception("couldn't add equation " + e);
            doc.ForceRebuild3(false);
        }

        static string SaveMaster(ModelDoc2 doc, string outDir, string id)
        {
            var rel = $"parts/{id}/{id}-master.SLDPRT";
            var path = Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            int e = 0, w = 0;
            if (!doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy, null, null, ref e, ref w)
                || !File.Exists(path))
                throw new Exception($"SaveAs {path} failed ({e})");
            Thumb(doc, Path.Combine(Directory.CreateDirectory(Path.Combine(outDir, "thumbs")).FullName, id + ".png"));
            _sw.CloseDoc(doc.GetTitle());
            Console.WriteLine($"  {id}: {rel}");
            return rel;
        }

        // the colours old pictures were tinted with (grey parts got one of these); only used to take the tint back out
        static readonly double[][] Palette =
        {
            new[] { 0.86, 0.15, 0.15 }, new[] { 0.23, 0.51, 0.96 }, new[] { 0.96, 0.62, 0.04 }, new[] { 0.13, 0.70, 0.37 },
            new[] { 0.55, 0.36, 0.96 }, new[] { 0.08, 0.66, 0.62 }, new[] { 0.98, 0.45, 0.09 }, new[] { 0.93, 0.29, 0.60 },
        };

        static int Clamp(double v) => (int)Math.Max(0, Math.Min(255, v));

        /// <summary>
        /// Takes the palette tint (see the old Tint) back out of existing pictures, so parts show their real grey.
        /// The tint was out = 0.7 c 255 k + 0.3 p with k = 0.35 + 0.95 luminance(p), which can be solved for p exactly.
        /// Each picture's colour is found by trying every palette colour and keeping the one that explains the most pixels;
        /// a pixel is only changed when tinting the restored grey gives back the pixel we see, so real vendor colours
        /// (the blue Kraken logo, goBILDA yellow) stay. The old pictures are kept in thumbs.tinted-backup.
        /// </summary>
        static int ThumbnailsUntint(string libraryDir, bool dry)
        {
            var thumbs = Path.Combine(libraryDir, "thumbs");
            var backup = Path.Combine(libraryDir, "thumbs.tinted-backup");
            var files = Directory.GetFiles(thumbs, "*.png", SearchOption.AllDirectories);
            int changed = 0, skipped = 0;
            foreach (var file in files)
            {
                // already done: a second pass would take real colours that resemble a tint (yellow XT30 connectors) for one
                if (File.Exists(Path.Combine(backup, file.Substring(thumbs.Length + 1)))) { skipped++; continue; }
                Bitmap img;
                using (var ms = new MemoryStream(File.ReadAllBytes(file))) using (var b = new Bitmap(ms)) img = new Bitmap(b);
                using (img)
                {
                    var px = ReadPixels(img);
                    var bg = px[1 * img.Width + 1];
                    int model = px.Count(p => Far(p, bg, 24));
                    int best = -1, bestCount = 0;
                    for (var i = 0; i < Palette.Length; i++)
                    {
                        var n = px.Count(p => Far(p, bg, 24) && Untint(p, Palette[i]) != null);
                        if (n > bestCount) { bestCount = n; best = i; }
                    }
                    // not tinted (an older picture): leave it. A part with a real colour may only have its dark edges tinted, so a
                    // fixed pixel count, not a share of the picture: tinting the restored grey must match every pixel anyway
                    if (best < 0 || bestCount < 100) { skipped++; continue; }
                    for (var j = 0; j < px.Length; j++)
                        if (Far(px[j], bg, 24) && Untint(px[j], Palette[best]) is Color g) px[j] = g;
                    changed++;
                    if (dry) { Console.WriteLine($"  {file.Substring(thumbs.Length + 1)}: palette {best}, {bestCount}/{model} pixels"); continue; }
                    var keep = Path.Combine(backup, file.Substring(thumbs.Length + 1));
                    Directory.CreateDirectory(Path.GetDirectoryName(keep));
                    File.Copy(file, keep);
                    WritePixels(img, px);
                    img.Save(file, ImageFormat.Png);
                }
            }
            Console.WriteLine($"{(dry ? "would restore" : "restored")} {changed} picture(s), left {skipped} as they were" + (dry ? "" : $"; originals in {backup}"));
            return 0;
        }

        static bool Far(Color p, Color bg, int d) => Math.Abs(p.R - bg.R) + Math.Abs(p.G - bg.G) + Math.Abs(p.B - bg.B) >= d;

        /// <summary>The grey this pixel was before Tint with colour c, or null when Tint can't have made it.</summary>
        static Color? Untint(Color o, double[] c)
        {
            double[] outc = { o.R, o.G, o.B }, w = { 0.3, 0.59, 0.11 }, p = new double[3];
            var free = Enumerable.Range(0, 3).Where(i => outc[i] > 0 && outc[i] < 255).ToList();
            if (free.Count == 3)
            {
                // out = 62.475 c + 0.665 c L + 0.3 p per channel, with L = sum w p
                double O = 0, C = 0;
                for (var i = 0; i < 3; i++) { O += w[i] * outc[i]; C += w[i] * c[i]; }
                var L = (O - 62.475 * C) / (0.3 + 0.665 * C);
                for (var i = 0; i < 3; i++) p[i] = (outc[i] - 62.475 * c[i] - 0.665 * c[i] * L) / 0.3;
            }
            else
            {
                // a channel hit 0 or 255: assume it was a plain grey and use the channels that didn't
                var g = free.Count == 0 ? (outc[0] >= 255 ? 255 : 0) : free.Average(i => (outc[i] - 62.475 * c[i]) / (0.665 * c[i] + 0.3));
                p[0] = p[1] = p[2] = g;
            }
            if (p.Any(v => v < -4 || v > 259) || p.Max() - p.Min() > 44) return null;
            var r = Color.FromArgb(o.A, Clamp(Math.Round(p[0])), Clamp(Math.Round(p[1])), Clamp(Math.Round(p[2])));
            // tinting the restored grey must give back what we see
            var k = 0.35 + 0.95 * (r.R * 0.3 + r.G * 0.59 + r.B * 0.11) / 255.0;
            var back = new[] { r.R, r.G, r.B }.Select((v, i) => Clamp(0.7 * c[i] * 255 * k + 0.3 * v)).ToArray();
            return Math.Abs(back[0] - o.R) + Math.Abs(back[1] - o.G) + Math.Abs(back[2] - o.B) <= 6 ? r : (Color?)null;
        }

        static Color[] ReadPixels(Bitmap img)
        {
            var d = img.LockBits(new Rectangle(0, 0, img.Width, img.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var raw = new int[img.Width * img.Height];
            for (var y = 0; y < img.Height; y++) Marshal.Copy(d.Scan0 + y * d.Stride, raw, y * img.Width, img.Width);
            img.UnlockBits(d);
            return raw.Select(Color.FromArgb).ToArray();
        }

        static void WritePixels(Bitmap img, Color[] px)
        {
            var d = img.LockBits(new Rectangle(0, 0, img.Width, img.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var raw = px.Select(c => c.ToArgb()).ToArray();
            for (var y = 0; y < img.Height; y++) Marshal.Copy(raw, y * img.Width, d.Scan0 + y * d.Stride, img.Width);
            img.UnlockBits(d);
        }

        static void Thumb(ModelDoc2 doc, string png)
        {
            if (doc.ActiveView is ModelView mv) mv.EnableGraphicsUpdate = true;   // could be left off by an interrupted run
            // parts keep the colours their vendor gave them (grey parts used to be tinted a palette colour; see ThumbnailsUntint)
            doc.Extension.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swViewDisplayHideAllTypes, 0, true);
            // imported STEP files often carry a 3D sketch; keep sketches, axes, planes, origins and coordinate systems out of the picture
            foreach (var t in new[] { swUserPreferenceToggle_e.swDisplaySketches, swUserPreferenceToggle_e.swDisplayAxes,
                                      swUserPreferenceToggle_e.swDisplayPlanes, swUserPreferenceToggle_e.swDisplayOrigins,
                                      swUserPreferenceToggle_e.swDisplayCoordSystems,
                                      swUserPreferenceToggle_e.swDisplayCurves })
                doc.Extension.SetUserPreferenceToggle((int)t, 0, false);
            doc.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
            doc.ViewZoomtofit2();
            var bmp = Path.ChangeExtension(png, ".bmp");
            if (!doc.SaveBMP(bmp, 768, 768) || !File.Exists(bmp)) { Console.WriteLine("  (thumbnail failed)"); return; }
            using (var img = new Bitmap(bmp))
            using (var square = CropToContent(img, 256))
            {
                square.Save(png, ImageFormat.Png);
            }
            File.Delete(bmp);
        }

        /// <summary>
        /// SOLIDWORKS' zoom-to-fit doesn't match the bitmap size, so parts come out small and off-centre:
        /// trim to the pixels that differ from the background, add a margin, centre in a square, scale.
        /// </summary>
        static Bitmap CropToContent(Bitmap src, int size)
        {
            var bg = src.GetPixel(2, 2);
            bool Differs(Color c) => Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) > 40;
            // SOLIDWORKS draws a thin vertical line beside the model in some renders: erase narrow runs (up to 8 px) of
            // tall columns with background on both sides, so it neither shows nor throws off the crop
            var frac = new double[src.Width];
            for (var x = 0; x < src.Width; x++)
            {
                var hits = 0;
                for (var y = 0; y < src.Height; y += 2) if (Differs(src.GetPixel(x, y))) hits++;
                frac[x] = hits / (src.Height / 2.0);
            }
            for (var x = 0; x < src.Width; x++)
            {
                if (frac[x] < 0.25) continue;
                var end = x;
                while (end + 1 < src.Width && frac[end + 1] >= 0.25) end++;
                bool Empty(int sx) => sx < 0 || sx >= src.Width || frac[sx] < 0.15;
                if (end - x < 8 && Empty(x - 3) && Empty(end + 3))
                    for (var ex = x; ex <= end; ex++)
                        for (var y = 0; y < src.Height; y++) src.SetPixel(ex, y, bg);
                x = end;
            }
            int minX = src.Width, minY = src.Height, maxX = -1, maxY = -1;
            for (var y = 0; y < src.Height; y += 2)
                for (var x = 0; x < src.Width; x += 2)
                    if (Differs(src.GetPixel(x, y)))
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
            var outBmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(outBmp))
            {
                g.Clear(bg);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                if (maxX < 0) { g.DrawImage(src, 0, 0, size, size); return outBmp; }
                var w = maxX - minX + 1; var h = maxY - minY + 1;
                var side = Math.Max(w, h) * 1.12f;                       // 6% margin each side
                var scale = size / side;
                var dw = w * scale; var dh = h * scale;
                // TileFlipXY: without it GDI+ smears a line along the edge of the drawn region when it resamples
                using (var wrap = new ImageAttributes())
                {
                    wrap.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    g.DrawImage(src, new Rectangle((int)((size - dw) / 2), (int)((size - dh) / 2), (int)dw, (int)dh),
                        minX, minY, w, h, GraphicsUnit.Pixel, wrap);
                }
            }
            return outBmp;
        }

        static string Sha(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        static string PrettyJson(string json)
        {
            var sb = new System.Text.StringBuilder();
            int indent = 0; bool inStr = false;
            for (var i = 0; i < json.Length; i++)
            {
                var c = json[i];
                if (c == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (inStr) { sb.Append(c); continue; }
                switch (c)
                {
                    case '{': case '[': sb.Append(c).AppendLine().Append(' ', (++indent) * 2); break;
                    case '}': case ']': sb.AppendLine().Append(' ', (--indent) * 2).Append(c); break;
                    case ',': sb.Append(c).AppendLine().Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.AppendLine().ToString();
        }

        // ================================================================ smoke test
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine($"  {(ok ? "ok  " : "FAIL")}  {what}");
            if (!ok) _fails++;
        }

        static object OwnAddin()
        {
            // the per-user add-in doesn't load at start-up by itself (the launcher normally does this)
            var dll = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Programs", "FrcInsert", "FrcInsert.dll");
            if (File.Exists(dll))
            {
                try { Console.WriteLine($"  loading the add-in (headless): LoadAddIn={_sw.LoadAddIn(dll)}"); }
                catch (Exception e) { Console.WriteLine("  LoadAddIn failed: " + e.Message); }
            }
            for (var i = 0; i < 15; i++)
            {
                try { object o = _sw.GetAddInObject("{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}"); if (o != null) return o; }
                catch (Exception) { }
                Thread.Sleep(2000);
            }
            Console.WriteLine("  (the add-in didn't load in this SOLIDWORKS)");
            return null;
        }

        static object RunningAddin()
        {
            try { return Marshal.GetActiveObject(AddinProgId); }
            catch (COMException) { return _sw.GetAddInObject(AddinProgId); }
        }

        /// <summary>Inserts on SOLIDWORKS' own message loop (equations can't be edited inside a cross-process call).</summary>
        static string Insert(dynamic api, string id, string json)
        {
            api.InsertDeferred(id, json);
            string r = "pending";
            for (var t = 0; t < 240 && r == "pending"; t++) { Thread.Sleep(250); r = api.LastResult; }
            return r;
        }

        static double[] Extent(Component2 c)
        {
            var b = (double[])c.GetBox(false, false);
            return new[] { Math.Abs(b[3] - b[0]) / IN, Math.Abs(b[4] - b[1]) / IN, Math.Abs(b[5] - b[2]) / IN };
        }

        static List<Component2> Components(AssemblyDoc asm) =>
            ((object[])asm.GetComponents(true) ?? new object[0]).Cast<Component2>().ToList();

        static string Prop(ModelDoc2 doc, string config, string name)
        {
            doc.Extension.CustomPropertyManager[config].Get6(name, false, out var val, out var resolved, out _, out _);
            return string.IsNullOrEmpty(resolved) ? val : resolved;
        }

        // component transform (row-vector convention: rows 0-2 = rotated axes, 9-11 = translation, metres)
        static double[] World(double[] t, double[] p, bool isPoint) => new[]
        {
            p[0] * t[0] + p[1] * t[3] + p[2] * t[6] + (isPoint ? t[9] : 0),
            p[0] * t[1] + p[1] * t[4] + p[2] * t[7] + (isPoint ? t[10] : 0),
            p[0] * t[2] + p[1] * t[5] + p[2] * t[8] + (isPoint ? t[11] : 0),
        };

        /// <summary>The component's connector frame must coincide with the tube's origin frame.</summary>
        static void CheckSnapped(Component2 comp, double[] tubeT, double[] origin, double[] x, double[] z, string what)
        {
            if (comp == null) { Check(false, what + " (component missing)"); return; }
            var t = (double[])comp.Transform2.ArrayData;
            var o = World(t, origin, true);
            var want = World(tubeT, new double[] { 0, 0, 0 }, true);
            var miss = Math.Sqrt(Enumerable.Range(0, 3).Sum(i => (o[i] - want[i]) * (o[i] - want[i]))) / IN;
            var wx = World(t, x, false); var tx = World(tubeT, new double[] { 1, 0, 0 }, false);
            var wz = World(t, z, false); var tz = World(tubeT, new double[] { 0, 0, 1 }, false);
            var ax = wx[0] * tx[0] + wx[1] * tx[1] + wx[2] * tx[2];
            var az = wz[0] * tz[0] + wz[1] * tz[1] + wz[2] * tz[2];
            Check(miss < 0.001 && ax > 0.999 && az > 0.999, $"{what} (off by {miss:0.####} in, X·X={ax:0.###}, Z·Z={az:0.###})");
        }

        static int SmokeTest(string workDir, string libraryDir)
        {
            _sw.CloseAllDocuments(true); // release files from a previous run before deleting them
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);

            if (libraryDir != null)
            {
                var settingsPath = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "FrcInsert", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                var ser = new JavaScriptSerializer();
                var settings = File.Exists(settingsPath)
                    ? (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(settingsPath))
                    : new Dictionary<string, object>();
                settings["CatalogSource"] = libraryDir;
                File.WriteAllText(settingsPath, ser.Serialize(settings));
                Console.WriteLine("  library set to " + libraryDir);
            }

            dynamic api = RunningAddin();
            Check(api != null, "add-in running in SOLIDWORKS");
            if (api == null) return 1;
            int count = api.ReloadCatalog();
            Check(count >= 2, $"catalog loaded ({count} parts)");

            var asmDoc = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly), 0, 0, 0);
            var asmPath = Path.Combine(workDir, "SmokeTest.SLDASM");
            int e = 0, w = 0;
            asmDoc.Extension.SaveAs3(asmPath, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);
            var asm = (AssemblyDoc)asmDoc;
            var cots = Path.Combine(workDir, "COTS");

            string p1 = Insert(api, "sample-tube", "{\"Size\":\"2x1\",\"Wall\":\"0.125 in\",\"Length\":\"12\"}");
            Check(p1 == Path.Combine(cots, "sample-tube.SLDPRT"), $"tube goes into one project file: {p1}");
            string p2 = Insert(api, "sample-tube", "{\"Size\":\"2x1\",\"Wall\":\"0.125 in\",\"Length\":\"20\"}");
            string p3 = Insert(api, "sample-tube", "{\"Size\":\"1x1\",\"Wall\":\"0.0625 in\",\"Length\":\"6\"}");
            Check(p2 == p1 && p3 == p1, $"other sizes reuse the same file ({p2} / {p3})");
            Check(Directory.Exists(cots) && Directory.GetFiles(cots, "sample-tube*").Length == 1, "only one tube file in COTS");

            var tubeDoc = (ModelDoc2)_sw.GetOpenDocumentByName(p1);
            var configs = tubeDoc == null ? new List<string>() : ((object[])tubeDoc.GetConfigurationNames()).Cast<string>().ToList();
            Check(configs.Contains("Size=2x1 Wall=0.125in Length=12in") && configs.Contains("Size=2x1 Wall=0.125in Length=20in")
                  && configs.Contains("Size=1x1 Wall=0.0625in Length=6in"), $"one configuration per size ({configs.Count}: {string.Join(" | ", configs)})");

            var comps = Components(asm);
            Check(comps.Count == 3, $"3 components ({comps.Count})");
            foreach (var (cfg, len, width) in new[] { ("Length=12in", 12.0, 2.0), ("Length=20in", 20.0, 2.0), ("Length=6in", 6.0, 1.0) })
            {
                var c = comps.FirstOrDefault(x => x.ReferencedConfiguration.EndsWith(cfg));
                var ext = c != null ? Extent(c) : new double[3];
                Check(c != null && Math.Abs(ext[2] - len) < 0.01 && Math.Abs(ext[0] - width) < 0.01,
                    $"'{c?.ReferencedConfiguration}' measures {ext[0]:0.###} x {ext[1]:0.###} x {ext[2]:0.###} in (want {width} wide, {len} long)");
            }

            if (tubeDoc != null)
            {
                var before = configs.Count;
                Insert(api, "sample-tube", "{\"Size\":\"2x1\",\"Wall\":\"0.125in\",\"Length\":\"20.0\"}");
                var after = ((object[])tubeDoc.GetConfigurationNames()).Length;
                Check(after == before && Components(asm).Count == 4, "re-inserting a size reuses its configuration");
                var desc = Prop(tubeDoc, "Size=2x1 Wall=0.125in Length=20in", "Description") ?? "";
                Check(desc.Contains("Length=20"), $"per-configuration BOM description: '{desc}'");
                Check(Prop(tubeDoc, "", "PartNo") == "SAMPLE-TUBE", "file-level catalog properties (PartNo)");
            }

            string s1 = Insert(api, "sample-spacer", "{\"ID\":\"0.375 in\",\"Length\":\"1\"}");
            Check(s1 == Path.Combine(cots, "sample-spacer.SLDPRT"), $"spacer goes into its own single file ({s1})");
            var spacer = Components(asm).FirstOrDefault(c => c.GetPathName().EndsWith("sample-spacer.SLDPRT", StringComparison.OrdinalIgnoreCase));
            Check(spacer != null && Math.Abs(Extent(spacer)[2] - 1) < 0.01, "spacer length 1 in");

            // ---- mate connectors: snap exported bearings onto the tube's "Start" coordinate system
            var tube12 = Components(asm).FirstOrDefault(c => c.ReferencedConfiguration == "Size=2x1 Wall=0.125in Length=12in");
            var start = tube12?.FeatureByName("Start");
            Check(start != null, "tube master carries its 'Start' coordinate system");
            if (start != null)
            {
                asmDoc.ClearSelection2(true);
                start.Select2(false, 0);
                string b1 = Insert(api, "sample-bearing", "{\"Bore\":\"1/2 in\",\"_mate\":\"Top\"}");
                Check(!b1.StartsWith("ERROR"), $"bearing inserted ({b1})");
                var bearingDoc = b1.StartsWith("ERROR") ? null : (ModelDoc2)_sw.GetOpenDocumentByName(b1);
                foreach (var n in new[] { "Center", "Top", "Side" })
                    Check(bearingDoc != null && ((PartDoc)bearingDoc).FeatureByName(n) != null, $"imported bearing has coordinate system '{n}' (from catalog connectors)");
                var tubeT = (double[])tube12.Transform2.ArrayData;
                var bearing1 = Components(asm).LastOrDefault(c => string.Equals(c.GetPathName(), b1, StringComparison.OrdinalIgnoreCase));
                CheckSnapped(bearing1, tubeT, new[] { 0, 0, 0.3125 * IN }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 }, "bearing 'Top' snapped onto tube 'Start'");

                asmDoc.ClearSelection2(true);
                start.Select2(false, 0);
                string b2 = Insert(api, "sample-bearing", "{\"Bore\":\"3/8 in\",\"_mate\":\"Side\"}");
                var bearing2 = Components(asm).LastOrDefault(c => string.Equals(c.GetPathName(), b2, StringComparison.OrdinalIgnoreCase));
                CheckSnapped(bearing2, tubeT, new[] { 0.5625 * IN, 0, 0.125 * IN }, new[] { 0.0, 0, 1 }, new[] { 1.0, 0, 0 },
                    "rotated 'Side' connector snapped onto tube 'Start' (position and axes)");
            }

            // ---- bearing builder (built-in, equation-driven master built by the add-in)
            const string common = "\"Bore\":\"Round\",\"Seal\":\"ZZ\"";
            string br1 = Insert(api, "frc-bearing", "{\"Code\":\"6205ZZ\"," + common + ",\"ID\":\"25\",\"OD\":\"52\",\"Width\":\"15\",\"Flanged\":\"false\",\"FlangeOD\":\"57\",\"FlangeWidth\":\"2\"}");
            string br2 = Insert(api, "frc-bearing", "{\"Code\":\"F608ZZ\"," + common + ",\"ID\":\"8\",\"OD\":\"22\",\"Width\":\"7\",\"Flanged\":\"true\",\"FlangeOD\":\"25\",\"FlangeWidth\":\"1.5\"}");
            if (start != null) { asmDoc.ClearSelection2(true); start.Select2(false, 0); }
            string br3 = Insert(api, "frc-bearing", "{\"Code\":\"FR8ZZ-HEX\",\"Bore\":\"Hex\",\"Seal\":\"ZZ\",\"ID\":\"12.7\",\"OD\":\"28.575\",\"Width\":\"7.9375\",\"Flanged\":\"true\",\"FlangeOD\":\"31.75\",\"FlangeWidth\":\"1.5875\",\"_mate\":\"Face\"}");
            var bearingFile = Path.Combine(cots, "frc-bearing.SLDPRT");
            Check(br1 == bearingFile && br2 == bearingFile && br3 == bearingFile, $"bearing builder: all sizes in one file ({br1} | {br2} | {br3})");
            var bDoc = (ModelDoc2)_sw.GetOpenDocumentByName(bearingFile);
            if (bDoc != null)
            {
                var bCfgs = ((object[])bDoc.GetConfigurationNames()).Cast<string>().ToList();
                Console.WriteLine("        bearing configurations: " + string.Join(" | ", bCfgs));
                var cfg1 = "6205ZZ 25x52x15"; var cfg2 = "F608ZZ 8x22x7 F25x1.5"; var cfg3 = "FR8ZZ-HEX 12.7x28.575x7.938 F31.75x1.588 hex";
                Check(bCfgs.Contains(cfg1) && bCfgs.Contains(cfg2) && bCfgs.Contains(cfg3), "bearing configurations named by code and size");
                foreach (var (cfg, dia, width) in new[] { (cfg1, 52.0, 15.0), (cfg2, 25.0, 7.0), (cfg3, 31.75, 7.9375) })
                {
                    var c = Components(asm).FirstOrDefault(x => x.ReferencedConfiguration == cfg);
                    var ext = c != null ? Extent(c).Select(v => v * 25.4).ToArray() : new double[3];
                    Check(c != null && Math.Abs(ext[0] - dia) < 0.05 && Math.Abs(ext[2] - width) < 0.05,
                        $"'{cfg}' measures {ext[0]:0.###} x {ext[1]:0.###} x {ext[2]:0.###} mm (want {dia} dia, {width} wide)");
                }
                bool Suppressed(string feature, string cfg)
                {
                    var f = ((PartDoc)bDoc).FeatureByName(feature);
                    object r = f?.IsSuppressed2((int)swInConfigurationOpts_e.swSpecifyConfiguration, new[] { cfg });
                    return r is bool[] b && b.Length > 0 && b[0];
                }
                Check(Suppressed("Flange", cfg1) && !Suppressed("Flange", cfg2), "equations switch the flange per configuration");
                Check(Suppressed("HexBore", cfg2) && !Suppressed("HexBore", cfg3) && Suppressed("RoundBore", cfg3), "equations switch round/hex bore per configuration");
                Check(Prop(bDoc, cfg2, "PartNo") == "F608ZZ", "bearing code stored as the configuration's part number");
                var hexComp = Components(asm).FirstOrDefault(x => x.ReferencedConfiguration == cfg3);
                if (tube12 != null && hexComp != null)
                    CheckSnapped(hexComp, (double[])tube12.Transform2.ArrayData, new double[] { 0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 },
                        "hex bearing 'Face' snapped onto tube 'Start'");
            }
            else Check(false, "bearing file open");

            // ---- screw builders (metric + inch)
            string sc1 = Insert(api, "frc-screw-metric", "{\"Type\":\"Socket head (SHCS)\",\"Size\":\"M3\",\"Length\":\"10\"}");
            string sc2 = Insert(api, "frc-screw-metric", "{\"Type\":\"Countersunk (FHCS)\",\"Size\":\"M5\",\"Length\":\"16\"}");
            string sc3 = Insert(api, "frc-screw-inch", "{\"Type\":\"Button head (BHCS)\",\"Size\":\"#10-32\",\"Length\":\"0.5\"}");
            Check(sc1 == Path.Combine(cots, "frc-screw-metric.SLDPRT") && sc2 == sc1 && sc3 == Path.Combine(cots, "frc-screw-inch.SLDPRT"),
                $"screws: one file per unit system ({sc1} | {sc2} | {sc3})");
            foreach (var (cfg, dia, tall) in new[] { ("M3x10 SHCS", 5.5, 13.0), ("M5x16 FHCS", 11.2, 16.0), ("#10-32 x 0.5 BHCS", 0.348 * 25.4, 0.596 * 25.4) })
            {
                var c = Components(asm).FirstOrDefault(x => x.ReferencedConfiguration == cfg);
                var ext = c != null ? Extent(c).Select(v => v * 25.4).ToArray() : new double[3];
                Check(c != null && Math.Abs(ext[0] - dia) < 0.05 && Math.Abs(ext[2] - tall) < 0.05,
                    $"screw '{cfg}' measures {ext[0]:0.###} x {ext[1]:0.###} x {ext[2]:0.###} mm (want {dia:0.###} across, {tall:0.###} long)");
            }
            var screwDoc = (ModelDoc2)_sw.GetOpenDocumentByName(Path.Combine(cots, "frc-screw-metric.SLDPRT"));
            if (screwDoc != null)
            {
                bool Sup(string feature, string cfg)
                {
                    object r = ((PartDoc)screwDoc).FeatureByName(feature)?.IsSuppressed2((int)swInConfigurationOpts_e.swSpecifyConfiguration, new[] { cfg });
                    return r is bool[] b && b.Length > 0 && b[0];
                }
                Check(!Sup("CapHead", "M3x10 SHCS") && Sup("FlatHead", "M3x10 SHCS") && Sup("CapHead", "M5x16 FHCS") && !Sup("FlatHead", "M5x16 FHCS"),
                    "equations switch the head type per configuration");
                Check(Prop(screwDoc, "M3x10 SHCS", "PartNo") == "M3x10 SHCS", "screw designation stored as part number");
            }
            else Check(false, "screw file open");

            // ---- shaft builder
            string sh1 = Insert(api, "frc-shaft", "{\"Shape\":\"Hex\",\"Size\":\"1/2 in\",\"Length\":\"6\"}");
            string sh2 = Insert(api, "frc-shaft", "{\"Shape\":\"Round\",\"Size\":\"8 mm\",\"Length\":\"4.25\"}");
            Check(sh1 == Path.Combine(cots, "frc-shaft.SLDPRT") && sh2 == sh1, $"shafts: one file ({sh1} | {sh2})");
            foreach (var (cfg, across, len) in new[] { ("1⁄2 hex x 6 in", 0.5, 6.0), ("8mm round x 107.95 mm", 8 / 25.4, 4.25) })
            {
                var c = Components(asm).FirstOrDefault(x => x.ReferencedConfiguration == cfg);
                var ext = c != null ? Extent(c).OrderBy(v => v).ToArray() : new double[3];
                Check(c != null && Math.Abs(ext[0] - across) < 0.002 && Math.Abs(ext[2] - len) < 0.002,
                    $"shaft '{cfg}' measures {ext[0]:0.####} x {ext[1]:0.####} x {ext[2]:0.####} in (want {across:0.####} across, {len} long)");
            }
            var shaftDoc = (ModelDoc2)_sw.GetOpenDocumentByName(Path.Combine(cots, "frc-shaft.SLDPRT"));
            Check(shaftDoc != null && Prop(shaftDoc, "1⁄2 hex x 6 in", "PartNo") == "1/2 hex x 6 in", "shaft size stored as part number");

            // ---- nut & washer builders
            foreach (var (id, json, cfg, small, mid, big) in new[]
            {
                ("frc-nut-metric", "{\"Type\":\"Hex nut\",\"Size\":\"M3\"}", "M3 hex nut", 2.4 / 25.4, 5.5 / 25.4, 5.5 / 25.4 / Math.Cos(Math.PI / 6)),
                ("frc-nut-metric", "{\"Type\":\"Flat washer\",\"Size\":\"M3\"}", "M3 flat washer", 0.5 / 25.4, 7 / 25.4, 7 / 25.4),
                ("frc-nut-inch", "{\"Type\":\"Hex nut\",\"Size\":\"#10-32\"}", "#10-32 hex nut", 0.125, 0.375, 0.375 / Math.Cos(Math.PI / 6)),
                ("frc-nut-inch", "{\"Type\":\"Flat washer\",\"Size\":\"1/4-20\"}", "1⁄4 flat washer", 0.065, 0.625, 0.625),
            })
            {
                var nr = Insert(api, id, json);
                var c = Components(asm).FirstOrDefault(x => x.ReferencedConfiguration == cfg);
                var ext = c != null ? Extent(c).OrderBy(v => v).ToArray() : new double[3];
                Check(!nr.StartsWith("ERROR") && c != null && Math.Abs(ext[0] - small) < 0.002 && Math.Abs(ext[1] - mid) < 0.002 && Math.Abs(ext[2] - big) < 0.002,
                    $"'{cfg}' measures {ext[0]:0.###} x {ext[1]:0.###} x {ext[2]:0.###} in (want {small:0.###} x {mid:0.###} x {big:0.###}) {(nr.StartsWith("ERROR") ? nr : "")}");
            }

            string bad = Insert(api, "sample-tube", "{\"Length\":\"500\"}");
            Check(bad.StartsWith("ERROR") && bad.Contains("72"), "out-of-range length rejected");
            asmDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);

            var partDoc = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart), 0, 0, 0);
            string r = Insert(api, "sample-spacer", "{\"ID\":\"0.5 in\",\"Length\":\"0.25\"}");
            var bodies = (object[])((PartDoc)partDoc).GetBodies2((int)swBodyType_e.swSolidBody, true);
            Check(!r.StartsWith("ERROR") && bodies != null && bodies.Length == 1, $"inserted into a part document as a body ({r})");

            _sw.CloseAllDocuments(true);
            Console.WriteLine(_fails == 0 ? "\nSmoke test passed." : $"\n{_fails} smoke check(s) FAILED.");
            return _fails == 0 ? 0 : 1;
        }
    }
}
