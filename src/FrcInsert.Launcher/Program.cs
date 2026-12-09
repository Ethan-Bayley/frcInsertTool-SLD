using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.Launcher
{
    /// <summary>
    /// Runs quietly from login (no window). Whenever SOLIDWORKS starts, however it was opened, it switches on
    /// Redbacks Design Lib with SOLIDWORKS' own LoadAddIn, so the add-in connects exactly as if it were in the
    /// Add-In Manager. (It used to run a VBA start macro; SOLIDWORKS then unloaded VBA while the task pane created
    /// inside the macro still referred to it, and crashed later, mid-sketch.) Only needed for the per-user (no
    /// admin) install: SOLIDWORKS only auto-loads add-ins registered for the whole machine.
    /// </summary>
    static class Program
    {
        static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string AddinDll = Path.Combine(Dir, "FrcInsert.dll");
        const string AddinClsid = "{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}";
        static readonly string LogFile = Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert", "launcher.log");

        [STAThread]
        static void Main()
        {
            using (var mutex = new Mutex(true, @"Local\RedbacksDesignLibLauncher", out var first))
            {
                if (!first) return; // already watching
                Log("launcher started");
                var done = new HashSet<int>();
                var attempts = new Dictionary<int, int>();
                while (true)
                {
                    try
                    {
                        var running = Process.GetProcessesByName("SLDWORKS");
                        foreach (var p in running)
                        {
                            if (done.Contains(p.Id)) continue;
                            if (TryStart(p, attempts)) done.Add(p.Id);
                        }
                        done.RemoveWhere(id => running.All(p => p.Id != id));
                    }
                    catch (Exception e) { Log("error: " + e.Message); }
                    Thread.Sleep(3000);
                }
            }
        }

        /// <summary>True when this SOLIDWORKS no longer needs attention (add-in running, or we gave up).</summary>
        static bool TryStart(Process p, Dictionary<int, int> attempts)
        {
            // let SOLIDWORKS finish starting (main window up, a few seconds old)
            p.Refresh();
            if (p.MainWindowHandle == IntPtr.Zero || (DateTime.Now - p.StartTime).TotalSeconds < 6) return false;

            if (!File.Exists(AddinDll)) { Log("add-in missing: " + AddinDll); return true; }
            // a background SOLIDWORKS started by the thumbnail tool: leave it without the add-in
            if (File.Exists(Path.Combine(Path.GetDirectoryName(LogFile), "no-addin-" + p.Id))) return true;

            // this SOLIDWORKS process's own object (each registers "SolidWorks_PID_<pid>"), not just the first one
            var app = SolidWorksFor(p.Id);
            if (app == null) return false;   // not registered yet; try again shortly

            attempts.TryGetValue(p.Id, out var n);
            attempts[p.Id] = ++n;
            try
            {
                var sw = (ISldWorks)app;
                if (Loaded(sw)) return true;
                var result = sw.LoadAddIn(AddinDll);      // 0 = loaded, 2 = already loaded
                Thread.Sleep(1500);
                var running = Loaded(sw) || AddinRunning();
                Log($"SOLIDWORKS {p.Id}: LoadAddIn={result}, add-in running={running}");
                if (running) return true;
            }
            catch (Exception e) { Log($"SOLIDWORKS {p.Id}: {e.Message}"); }
            finally { Marshal.ReleaseComObject(app); }

            if (n >= 3) { Log($"SOLIDWORKS {p.Id}: giving up after {n} tries"); return true; }
            return false;
        }

        /// <summary>Is the add-in loaded in this SOLIDWORKS (through its add-in mechanism)?</summary>
        static bool Loaded(ISldWorks sw)
        {
            try { object o = sw.GetAddInObject(AddinClsid); return o != null; }
            catch (Exception) { return false; }
        }

        [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out System.Runtime.InteropServices.ComTypes.IRunningObjectTable rot);
        [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out System.Runtime.InteropServices.ComTypes.IBindCtx ctx);

        /// <summary>The SOLIDWORKS application object of one process, from the Running Object Table.</summary>
        static object SolidWorksFor(int pid)
        {
            try
            {
                GetRunningObjectTable(0, out var rot);
                CreateBindCtx(0, out var ctx);
                rot.EnumRunning(out var monikers);
                var one = new System.Runtime.InteropServices.ComTypes.IMoniker[1];
                while (monikers.Next(1, one, IntPtr.Zero) == 0)
                {
                    one[0].GetDisplayName(ctx, null, out var name);
                    if (name == null || !name.Contains("SolidWorks_PID_" + pid)) continue;
                    rot.GetObject(one[0], out var obj);
                    return obj;
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>The add-in registers itself in the Running Object Table when it starts.</summary>
        static bool AddinRunning()
        {
            try
            {
                var o = Marshal.GetActiveObject("FrcInsert.SwAddin");
                Marshal.ReleaseComObject(o);
                return true;
            }
            catch (COMException) { return false; }
        }

        static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{System.Environment.NewLine}");
            }
            catch { /* never crash the watcher over logging */ }
        }
    }
}
