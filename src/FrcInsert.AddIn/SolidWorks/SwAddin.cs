using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using FrcInsert.Core;
using FrcInsert.UI;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;

namespace FrcInsert.SolidWorks
{
    /// <summary>Shared state for the add-in, the task pane and the automation API.</summary>
    public sealed class AddinContext
    {
        public ISldWorks Sw { get; }
        public Settings Settings { get; private set; }
        public Library Library { get; private set; }
        public PartPreparer Preparer { get; }
        public InsertService Inserter { get; }

        public AddinContext(ISldWorks sw)
        {
            Sw = sw;
            Settings = Settings.Load();
            Units.Preferred = Settings.Units;
            Preparer = new PartPreparer(sw, () => Library);
            Inserter = new InsertService(sw, Preparer, () => Settings);
        }

        /// <summary>Downloads/reads the catalog. Safe off the SolidWorks thread.</summary>
        public Catalog LoadLibrary()
        {
            Settings = Settings.Load(); // pick up edits made outside SOLIDWORKS too
            Units.Preferred = Settings.Units;
            var lib = new Library(Settings.CatalogSource);
            lib.Load();
            Library = lib;
            LoadTeamBearings(lib);
            return Builtins.AddTo(lib.Catalog);
        }

        /// <summary>Extra bearings for the bearing builder: bearings.json next to catalog.json, and in %APPDATA%\FrcInsert.</summary>
        static void LoadTeamBearings(Library lib)
        {
            foreach (var path in new[] { lib.TryGetFile("bearings.json"), System.IO.Path.Combine(AppPaths.Roaming, "bearings.json") })
            {
                try
                {
                    if (path != null && System.IO.File.Exists(path))
                        AppPaths.WriteLog($"loaded {Bearings.AddFromJson(System.IO.File.ReadAllText(path))} bearings from {path}");
                }
                catch (Exception e) { AppPaths.WriteLog($"bearings.json ({path}): {e.Message}"); }
            }
        }

        public void SaveSettings()
        {
            try { Settings.Save(); }
            catch (Exception e) { AppPaths.WriteLog("settings save failed: " + e.Message); }
        }
    }

    /// <summary>Scripting API: swApp.GetAddInObject("FrcInsert.SwAddin") from VBA/PowerShell/Python.</summary>
    [ComVisible(true)]
    [Guid("78A2B58F-1C6A-41A3-B8AD-C70F8890C544")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IFrcInsertApi
    {
        string Version { get; }
        /// <summary>
        /// Starts the add-in inside SOLIDWORKS without the Add-In Manager (no admin rights needed):
        /// a macro does CreateObject("FrcInsert.SwAddin").Attach(Application.SldWorks).
        /// </summary>
        string Attach(object swApp);
        /// <summary>Reloads the catalog; returns the number of parts.</summary>
        int ReloadCatalog();
        /// <summary>JSON array of {id, name, vendor, category, parameters}.</summary>
        string ListParts();
        /// <summary>Prepares the SolidWorks file for a part. valuesJson like {"Bore":"1/2 in Hex"}; "" = defaults.</summary>
        string Prepare(string partId, string valuesJson);
        /// <summary>Inserts into the active part/assembly; returns the inserted file path.</summary>
        string Insert(string partId, string valuesJson);
        /// <summary>
        /// Queues an insert to run on SOLIDWORKS' own message loop (like a button click) and returns at once.
        /// Some SOLIDWORKS operations (e.g. editing equations) refuse to run inside a cross-process call.
        /// Poll <see cref="LastResult"/>: "pending", the inserted path, or "ERROR: ...".
        /// </summary>
        string InsertDeferred(string partId, string valuesJson);
        string LastResult { get; }
        /// <summary>Like <see cref="Prepare"/> but queued like <see cref="InsertDeferred"/>; poll LastResult for the file path.
        /// Used to pre-convert a vendor library (STEP -> SLDPRT) so later inserts are instant.</summary>
        string PrepareDeferred(string partId, string valuesJson);
        /// <summary>Like <see cref="PrepareDeferred"/>, but a builder part (shaft, bearing, screw, nut) goes into
        /// <paramref name="folder"/>, as a new configuration of the file that is already there if there is one.</summary>
        string PrepareIntoDeferred(string partId, string valuesJson, string folder);
    }

    [ComVisible(true)]
    [Guid(ClassGuid)]
    [ProgId(ProgIdName)]
    [ClassInterface(ClassInterfaceType.None)]
    [ComDefaultInterface(typeof(IFrcInsertApi))]
    public sealed class SwAddin : IFrcInsertApi, ISwAddin
    {
        public const string ClassGuid = "DBE4B5D0-0B87-49F3-86DB-4A91786179F3";
        public const string ProgIdName = "FrcInsert.SwAddin";
        public const string Title = "Redbacks Design Lib";
        const string Description = "Barker Redbacks parts library: insert configurable FRC COTS parts";

        // The one running instance in this SOLIDWORKS process (Add-In Manager or macro-attached).
        static SwAddin _active;

        ISldWorks _sw;
        TaskpaneView _taskPane;
        TaskPaneControl _control;
        Control _invoker;                 // runs deferred work on SOLIDWORKS' UI thread (the task pane, or a hidden control)
        AddinContext _ctx;
        int _rotCookie;

        public string Version => typeof(SwAddin).Assembly.GetName().Version.ToString();

        // ------------------------------------------------------------ ISwAddin
        public bool ConnectToSW(object ThisSW, int Cookie) => Connect((ISldWorks)ThisSW, Cookie, "Add-In Manager");

        public string Attach(object swApp)
        {
            if (_active != null) return "Redbacks Design Lib is already running.";
            if (!Connect((ISldWorks)swApp, -1, "macro")) throw new InvalidOperationException($"Redbacks Design Lib failed to start; see {AppPaths.Log}");
            return "Redbacks Design Lib started.";
        }

        bool Connect(ISldWorks sw, int cookie, string how)
        {
            if (_active != null && _active != this)
            {
                AppPaths.WriteLog($"second start via {how} ignored: already running");
                return true;
            }
            // a background SOLIDWORKS used by the thumbnail tool asked not to have the task pane
            // (headless: no task pane, but imports still run here on SOLIDWORKS' own message loop, which is the only
            // place a fresh SOLIDWORKS reliably finishes its first STEP import)
            var flag = Path.Combine(AppPaths.Local, "no-addin-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            var headless = false;
            if (File.Exists(flag))
            {
                headless = File.ReadAllText(flag).StartsWith("headless");
                if (!headless) { AppPaths.WriteLog($"not starting in SOLIDWORKS {System.Diagnostics.Process.GetCurrentProcess().Id}: it's a thumbnail worker"); return true; }
            }
            try
            {
                _sw = sw;
                if (cookie >= 0) _sw.SetAddinCallbackInfo2(0, this, cookie);
                _ctx = new AddinContext(_sw);
                if (headless) { _invoker = new Control(); _invoker.CreateControl(); }
                else CreateTaskPane();
                _active = this;
                // an exception escaping a click handler would otherwise show .NET's crash dialog, whose Quit button
                // closes SOLIDWORKS with the student's unsaved work: log it and show it in the status line instead
                Application.ThreadException += OnThreadException;
                if (!headless) RegisterRunningObject();   // a worker must never answer for the user's SOLIDWORKS
                if (headless) how += ", headless for thumbnails";
                AppPaths.WriteLog($"connected to SolidWorks {_sw.RevisionNumber()} via {how} (add-in {Version})");
                return true;
            }
            catch (Exception e)
            {
                AppPaths.WriteLog($"connect via {how} failed: " + e);
                return false;
            }
        }

        // Lets scripts find the running add-in with GetObject(, "FrcInsert.SwAddin") / Marshal.GetActiveObject.
        [DllImport("oleaut32.dll")]
        static extern int RegisterActiveObject([MarshalAs(UnmanagedType.IUnknown)] object punk, ref Guid clsid, uint flags, out int cookie);
        [DllImport("oleaut32.dll")]
        static extern int RevokeActiveObject(int cookie, IntPtr reserved);

        void RegisterRunningObject()
        {
            var clsid = new Guid(ClassGuid);
            if (RegisterActiveObject(this, ref clsid, 0 /*ACTIVEOBJECT_STRONG*/, out _rotCookie) != 0) _rotCookie = 0;
        }

        void OnThreadException(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            try
            {
                AppPaths.WriteLog("unhandled UI error: " + e.Exception);
                _control?.ReportUnhandled(e.Exception);
            }
            catch { /* never let the safety net itself crash SOLIDWORKS */ }
        }

        public bool DisconnectFromSW()
        {
            Application.ThreadException -= OnThreadException;
            if (_rotCookie != 0) { RevokeActiveObject(_rotCookie, IntPtr.Zero); _rotCookie = 0; }
            if (_active == this) _active = null;
            try
            {
                _taskPane?.DeleteView();
                _control?.Dispose();
                if (_taskPane != null) Marshal.ReleaseComObject(_taskPane);
            }
            catch (Exception e) { AppPaths.WriteLog("DisconnectFromSW: " + e.Message); }
            _taskPane = null;
            _control = null;
            _sw = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return true;
        }

        void CreateTaskPane()
        {
            var icons = Icons.Ensure();
            _taskPane = _sw.CreateTaskpaneView3(icons, Title);
            // Hosting as an ActiveX control gives proper keyboard handling inside the task pane.
            _control = _taskPane.AddControl(TaskPaneControl.ProgIdName, "") as TaskPaneControl;
            if (_control == null)
            {
                AppPaths.WriteLog("AddControl failed (TaskPane COM class not registered?); hosting by window handle");
                _control = new TaskPaneControl();
                _control.CreateControl();
                _taskPane.DisplayWindowFromHandlex64(_control.Handle.ToInt64());
            }
            _control.Initialize(_ctx);
            _invoker = _control;
        }

        // --------------------------------------------------------- automation API
        public int ReloadCatalog()
        {
            var cat = _ctx.LoadLibrary();
            _control?.ShowCatalog(cat);
            return cat.Parts.Count;
        }

        public string ListParts()
        {
            var cat = _ctx.Library?.Catalog ?? _ctx.LoadLibrary();
            return new JavaScriptSerializer().Serialize(cat.Parts.Select(p => new
            {
                id = p.Id, name = p.Name, vendor = p.Vendor, category = p.Category,
                parameters = p.Parameters.Select(x => new { key = x.Key, options = x.Options }),
            }));
        }

        public string Prepare(string partId, string valuesJson)
        {
            var (part, sel) = Resolve(partId, valuesJson);
            return _ctx.Preparer.Prepare(part, sel).Path;
        }

        public string Insert(string partId, string valuesJson)
        {
            var (part, sel) = Resolve(partId, valuesJson);
            // optional "_mate": connector name to snap onto the coordinate system selected in the assembly
            sel.TryGetValue("_mate", out var mateBy);
            sel.Remove("_mate");
            var path = _ctx.Inserter.Insert(part, sel, null, mateBy);
            _ctx.Settings.AddRecent(part.Id);
            _ctx.SaveSettings();
            return path;
        }

        public string LastResult { get; private set; } = "";

        public string InsertDeferred(string partId, string valuesJson) => Deferred(() => Insert(partId, valuesJson));

        public string PrepareDeferred(string partId, string valuesJson) => Deferred(() => Prepare(partId, valuesJson));

        public string PrepareIntoDeferred(string partId, string valuesJson, string folder) => Deferred(() =>
        {
            var (part, sel) = Resolve(partId, valuesJson);
            return _ctx.Preparer.Prepare(part, sel, null, part.Mode == PartMode.Parametric ? folder : null).Path;
        });

        string Deferred(Func<string> work)
        {
            if (_invoker == null || !_invoker.IsHandleCreated) throw new InvalidOperationException("Task pane not ready.");
            LastResult = "pending";
            _invoker.BeginInvoke((Action)(() =>
            {
                try { LastResult = work(); }
                catch (Exception e) { LastResult = "ERROR: " + e.Message; }
            }));
            return LastResult;
        }

        (CatalogPart, Dictionary<string, string>) Resolve(string partId, string valuesJson)
        {
            var cat = _ctx.Library?.Catalog ?? _ctx.LoadLibrary();
            var part = cat.Find(partId) ?? throw new ArgumentException($"No part '{partId}' in the catalog.");
            var sel = VariantResolver.DefaultSelection(part);
            if (!string.IsNullOrWhiteSpace(valuesJson) &&
                new JavaScriptSerializer().DeserializeObject(valuesJson) is Dictionary<string, object> d)
                foreach (var kv in d) sel[kv.Key] = Catalog.ValueToString(kv.Value);
            return (part, sel);
        }

        // ------------------------------------------------------ COM registration
        // Runs under "RegAsm /codebase" (admin installs). The per-user install script
        // writes the same keys under HKCU without needing admin.
        [ComRegisterFunction]
        public static void Register(Type t)
        {
            var key = $@"SOFTWARE\SolidWorks\AddIns\{{{ClassGuid}}}";
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using (var k = hive.CreateSubKey(key))
                    {
                        k.SetValue(null, 1, RegistryValueKind.DWord);
                        k.SetValue("Title", Title);
                        k.SetValue("Description", Description);
                    }
                    break;
                }
                catch (UnauthorizedAccessException) { /* try next hive */ }
            }
            using (var k = Registry.CurrentUser.CreateSubKey($@"SOFTWARE\SolidWorks\AddInsStartup\{{{ClassGuid}}}"))
                k.SetValue(null, 1, RegistryValueKind.DWord);
        }

        [ComUnregisterFunction]
        public static void Unregister(Type t)
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try { hive.DeleteSubKeyTree($@"SOFTWARE\SolidWorks\AddIns\{{{ClassGuid}}}", false); }
                catch (UnauthorizedAccessException) { }
            }
            Registry.CurrentUser.DeleteSubKeyTree($@"SOFTWARE\SolidWorks\AddInsStartup\{{{ClassGuid}}}", false);
        }
    }

    /// <summary>Draws the task pane tab icons at runtime (no binary assets in the repo).</summary>
    static class Icons
    {
        static readonly int[] Sizes = { 20, 32, 40, 64, 96, 128 };

        public static string[] Ensure()
        {
            return Sizes.Select(size =>
            {
                var path = Path.Combine(AppPaths.Icons, $"team4613_{size}.png");   // new name, so old cached icons aren't reused
                if (!File.Exists(path)) Draw(size).Save(path, ImageFormat.Png);
                return path;
            }).ToArray();
        }

        static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var pad = Math.Max(1f, size * 0.04f);
                FrcInsert.UI.Logo.Draw(g, new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad));
            }
            return bmp;
        }
    }
}
