using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.DevTools
{
    static partial class Program
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        /// <summary>
        /// cli-test &lt;outDir&gt; --own-instance: runs RedbacksParts.exe against a separate SOLIDWORKS with the INSTALLED add-in
        /// in it (so also: does the tool work with the version people have), then the new add-in's own call from this process.
        /// </summary>
        static int CliTest(string outDir)
        {
            var fails = 0;
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what); if (!ok) fails++; }
            if (_ownProcess == null) throw new Exception("cli-test needs --own-instance");
            if (OwnAddin() == null) return 1;
            var release = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Release"));

            Dictionary<string, object> Cli(params string[] args)
            {
                var all = args.Concat(new[] { "--pid", _ownProcess.Id.ToString() }).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a);
                var clock = Stopwatch.StartNew();
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(release, "RedbacksParts.exe"), string.Join(" ", all))
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 }))
                {
                    var text = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    Console.WriteLine($"  > {string.Join(" ", args).Replace(outDir + "\\", "")}\n        {text.Trim().Replace(outDir.Replace("\\", "\\\\") + "\\\\", "")}  ({clock.Elapsed.TotalSeconds:0.0} s)");
                    return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                }
            }
            string S(Dictionary<string, object> r, string key) => r.TryGetValue(key, out var v) ? v?.ToString() : null;
            bool Ok(Dictionary<string, object> r) => (bool)r["ok"];

            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(Path.Combine(outDir, "robot", ".git"));
            int e = 0, w = 0;
            ModelDoc2 New(string folder)
            {
                var file = Path.Combine(outDir, "robot", folder, folder + ".SLDASM");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var d = (ModelDoc2)_sw.NewDocument(_sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly), 0, 0, 0);
                d.Extension.SaveAs3(file, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref e, ref w);
                return d;
            }
            string At(params string[] p) => Path.Combine(new[] { outDir, "robot" }.Concat(p).ToArray());
            var turret = New("Turret");
            var arm = New("Arm");                     // the one the user is looking at
            var front = GetForegroundWindow();
            const string mount = "gb-1204-series-gusseted-angle-mount", mountFile = mount + "__1-1.SLDPRT";

            var r = Cli("insert", mount, "--into", At("Turret", "Turret.SLDASM"), "--set", "Option=1-1");
            Check(Ok(r) && S(r, "file") == At("Turret", "COTS", mountFile) && File.Exists(S(r, "file")), "vendor part goes into the assembly's COTS folder");
            Check(Components((AssemblyDoc)turret).Any(c => c.Name2 == S(r, "component")), "the component name is the assembly's");
            Check(((ModelDoc2)_sw.ActiveDoc)?.GetPathName() == arm.GetPathName(), "the document that was in front is in front again");
            r = Cli("insert", mount, "--into", At("Turret", "Turret.SLDASM"), "--set", "Option=1-1");
            Check(Ok(r) && Components((AssemblyDoc)turret).Count == 2 && S(r, "component").EndsWith("-2"), "a second one gets its own component name");
            r = Cli("insert", "frc-shaft", "--into", At("Turret", "Turret.SLDASM"), "--set", "Across flats=7 mm", "--set", "Length=300 mm + 19 mm");
            Check(Ok(r) && S(r, "file") == At("Turret", "COTS", "frc-shaft.SLDPRT") && S(r, "configuration") == "7mm hex x 319 mm", "builder shaft, with a sum: " + (S(r, "configuration") ?? S(r, "error")));
            var shaft = Components((AssemblyDoc)turret).FirstOrDefault(c => c.Name2 == S(r, "component"));
            Check(shaft != null && Math.Abs(Extent(shaft).Max() * 25.4 - 319) < 0.1, "the shaft is 319 mm long");
            r = Cli("insert", "frc-bearing", "--into", At("Turret", "Turret.SLDASM"), "--set", "Code=6205ZZ");
            Check(Ok(r) && (S(r, "configuration") ?? "").StartsWith("6205ZZ 25x52x15"), "bearing from its code alone: " + (S(r, "configuration") ?? S(r, "error")));
            r = Cli("insert", "gb-12mm-rex-shaft", "--into", At("Arm", "Arm.SLDASM"), "--set", "Length=88.8");
            Check(Ok(r) && S(r, "file").StartsWith(At("Arm", "COTS")) && Math.Abs(Extent(Components((AssemblyDoc)arm)[0]).Max() * 25.4 - 88.8) < 0.1, "vendor shaft cut to a length that isn't sold");
            r = Cli("insert", mount, "--into", At("Arm", "Arm.SLDASM"));
            Check(Ok(r) && S(r, "file") == At("Turret", "COTS", mountFile), "another subsystem shares the project's copy, like the panel");

            r = Cli("get", mount, "--folder", At("Arm", "COTS"));
            Check(Ok(r) && S(r, "file") == At("Turret", "COTS", mountFile) && !File.Exists(At("Arm", "COTS", mountFile)), "get: finds the project's copy");
            r = Cli("get", mount, "--folder", At("Arm", "COTS"), "--set", "Option=1-2");
            Check(Ok(r) && S(r, "file") == At("Arm", "COTS", mount + "__1-2.SLDPRT") && File.Exists(S(r, "file")), "get: saves a new one in the folder");
            Check(Components((AssemblyDoc)arm).Count == 2 && Components((AssemblyDoc)turret).Count == 4, "get: no assembly was touched");
            r = Cli("insert", mount, "--into", At("Nope", "Nope.SLDASM"));
            Check(!Ok(r) && S(r, "error").Contains("isn't open"), "an assembly that isn't open is refused");
            Check(front == GetForegroundWindow(), "the window in front never changed");

            // the call that isn't in the installed add-in yet: the new one, hosted by this process
            var flag = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert", "no-addin-" + Process.GetCurrentProcess().Id);
            File.WriteAllText(flag, "headless cli-test");
            try
            {
                var addinType = Assembly.LoadFrom(Path.Combine(release, "FrcInsert.dll")).GetType("FrcInsert.SolidWorks.SwAddin", true);
                var addin = Activator.CreateInstance(addinType);
                addinType.GetMethod("ConnectToSW").Invoke(addin, new object[] { _sw, -1 });
                var has = Assembly.LoadFrom(Path.Combine(release, "RedbacksParts.exe")).GetType("FrcInsert.Cli.Program", true).GetMethod("HasMember", BindingFlags.NonPublic | BindingFlags.Static);
                bool Has(object o, string name) => (bool)has.Invoke(null, new object[] { Marshal.GetIDispatchForObject(o), name });
                object installed = _sw.GetAddInObject("{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}");
                Check(Has(installed, "InsertDeferred") && !Has(installed, "Nonsense"), "can tell which calls the running add-in has");
                Check(Has(addin, "PrepareIntoDeferred"), "the new add-in has PrepareIntoDeferred");
                string Into(string id, string json, string folder)
                {
                    addinType.GetMethod("PrepareIntoDeferred").Invoke(addin, new object[] { id, json, folder });
                    string last;
                    while ((last = (string)addinType.GetProperty("LastResult").GetValue(addin)) == "pending") { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(50); }
                    return last;
                }
                var lone = Path.Combine(outDir, "elsewhere", "COTS");
                var one = Into("frc-nut-metric", "{}", lone);
                Check(one == Path.Combine(lone, "frc-nut-metric.SLDPRT") && File.Exists(one), "builder part into a folder of its own: " + one);
                var size = Path.Combine(outDir, "robot", "Arm", "COTS");
                var two = Into("frc-shaft", "{\"Size\":\"9 mm\",\"Length\":\"50 mm\"}", size);
                object names = ((ModelDoc2)_sw.GetOpenDocumentByName(two))?.GetConfigurationNames();
                Check(two == At("Turret", "COTS", "frc-shaft.SLDPRT") && ((object[])names ?? new object[0]).Contains("9mm hex x 50 mm") && ((object[])names).Contains("7mm hex x 319 mm"),
                    "builder part a project already has: a new size in the project's file, the old one kept");
            }
            finally { File.Delete(flag); }
            Console.WriteLine(fails == 0 ? "\nCommand-line test passed." : $"\n{fails} check(s) FAILED.");
            return fails == 0 ? 0 : 1;
        }
    }
}
