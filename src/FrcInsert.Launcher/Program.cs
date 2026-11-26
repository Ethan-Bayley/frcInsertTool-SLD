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
    /// Redbacks Design Lib by running the add-in's start macro inside SOLIDWORKS. This is only needed for the
    /// per-user (no admin) install: SOLIDWORKS only auto-loads add-ins registered for the whole machine.
    /// </summary>
    static class Program
    {
        static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string Macro = Path.Combine(Dir, "FrcInsertStart.swb");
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

            if (AddinRunning()) return true;
            if (!File.Exists(Macro)) { Log("start macro missing: " + Macro); return true; }

            object app;
            try { app = Marshal.GetActiveObject("SldWorks.Application"); }
            catch (COMException) { return false; } // not registered yet; try again shortly

            attempts.TryGetValue(p.Id, out var n);
            attempts[p.Id] = ++n;
            try
            {
                var sw = (ISldWorks)app;
                var ok = sw.RunMacro2(Macro, "", "main", (int)swRunMacroOption_e.swRunMacroUnloadAfterRun, out var err);
                Thread.Sleep(1500);
                var running = AddinRunning();
                Log($"SOLIDWORKS {p.Id}: start macro ran={ok} (error {err}), add-in running={running}");
                if (running) return true;
            }
            catch (Exception e) { Log($"SOLIDWORKS {p.Id}: {e.Message}"); }
            finally { Marshal.ReleaseComObject(app); }

            if (n >= 3) { Log($"SOLIDWORKS {p.Id}: giving up after {n} tries"); return true; }
            return false;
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
