using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using PartLighten.Geometry;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

namespace PartLighten.SolidWorks
{
    /// <summary>
    /// Redbacks Part Lighten: a SOLIDWORKS add-in that cuts lightening pockets (walls, bosses, ribs, patterns) into
    /// flat faces of parts, one part or many at once. Its own ribbon tab and a Tools › Part Lighten menu.
    /// </summary>
    /// <summary>Scripting: swApp.GetAddInObject("PartLighten.SwAddin") from VBA, PowerShell or Python.</summary>
    [ComVisible(true)]
    [Guid("5C0E7B12-8B7A-4F0E-9D41-2C6A0F3B9E77")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IPartLightenApi
    {
        string Version { get; }
        /// <summary>
        /// Lightens the faces, bodies or components selected in the active document, with options as JSON (see
        /// LightenOptions; missing fields keep their defaults) and optional sketch names for ribs and regions kept
        /// solid. Returns the result message.
        /// </summary>
        string Lighten(string optionsJson, string ribSketch, string keepSketch);
        /// <summary>Like Lighten but only plans: "pockets=N removedArea=m² faces=N" for the selection.</summary>
        string Plan(string optionsJson, string ribSketch, string keepSketch);
        /// <summary>Opens the Part Lighten panel, as the ribbon button does.</summary>
        void ShowPanel();
        /// <summary>The open panel's result text (pockets, weight saved, notes), or "" when it isn't open.</summary>
        string PanelResult { get; }
        /// <summary>Closes the open panel with OK (true: cuts the pockets) or Cancel.</summary>
        void ClosePanel(bool ok);

        // Ribbon / menu callbacks. SOLIDWORKS calls these by name through IDispatch, and with ClassInterfaceType.None
        // IDispatch only knows this interface: leave one out and its button silently does nothing.
        void OnLighten();
        int OnLightenEnable();
        void OnHelp();
    }

    [ComVisible(true)]
    [Guid(ClassGuid)]
    [ProgId("PartLighten.SwAddin")]
    [ClassInterface(ClassInterfaceType.None)]
    [ComDefaultInterface(typeof(IPartLightenApi))]
    public sealed class LightenAddin : ISwAddin, IPartLightenApi
    {
        public const string ClassGuid = "E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE";
        const string Title = "Redbacks Part Lighten";
        const string Description = "Cuts lightening pockets with walls, bosses and ribs into flat faces of one or many parts";
        const int GroupId = 4613;
        const int CmdLighten = 1, CmdHelp = 2;

        ISldWorks _sw;
        CommandManager _cmdMgr;
        int _cookie;
        LightenPage _page;

        public bool ConnectToSW(object thisSW, int cookie)
        {
            try
            {
                _sw = (ISldWorks)thisSW;
                _cookie = cookie;
                // a Redbacks thumbnail worker's background SOLIDWORKS: stay out of the way
                var flag = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "FrcInsert",
                    "no-addin-" + System.Diagnostics.Process.GetCurrentProcess().Id);
                if (File.Exists(flag) && File.ReadAllText(flag).Contains("thumbnail")) return true;
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("UNHANDLED: " + e.ExceptionObject);
                if (File.Exists(flag) && File.ReadAllText(flag).Contains("smoke"))
                {
                    // test runs only: every exception, caught or not, so a crash can be traced
                    var traced = 0;
                    AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
                    {
                        if (traced++ < 200) Log.Write($"first chance on thread {System.Threading.Thread.CurrentThread.ManagedThreadId}: {e.Exception.GetType().Name}: {e.Exception.Message}\n{System.Environment.StackTrace}");
                    };
                }
                _sw.SetAddinCallbackInfo2(0, this, cookie);
                _cmdMgr = _sw.GetCommandManager(cookie);
                AddCommands();
                // a window on SOLIDWORKS' main thread: scripting calls arrive on a COM worker thread and are run here
                _ui = new System.Windows.Forms.Control();
                _ui.CreateControl();
                var _ = _ui.Handle;
                Log.Write($"connected to SOLIDWORKS {_sw.RevisionNumber()} (pid {System.Diagnostics.Process.GetCurrentProcess().Id})");
                return true;
            }
            catch (Exception e)
            {
                Log.Write("connect failed: " + e);
                return false;
            }
        }

        public bool DisconnectFromSW()
        {
            try
            {
                if (_cmdMgr != null)
                {
                    foreach (var docType in DocTypes)
                    {
                        var tab = _cmdMgr.GetCommandTab(docType, "Part Lighten");
                        if (tab != null) _cmdMgr.RemoveCommandTab(tab);
                    }
                    _cmdMgr.RemoveCommandGroup2(GroupId, true);
                }
            }
            catch (COMException e) { Log.Write("disconnect: " + e.Message); }
            _ui?.Dispose(); _ui = null;
            _cmdMgr = null; _sw = null;
            GC.Collect(); GC.WaitForPendingFinalizers();
            return true;
        }

        static readonly int[] DocTypes = { (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY };

        void AddCommands()
        {
            var errors = 0;
            var group = _cmdMgr.CreateCommandGroup2(GroupId, "Part Lighten", "Cut lightening pockets", "Part Lighten", -1, true, ref errors);
            var icons = Icons.Write();
            group.IconList = icons.Strips;
            group.MainIconList = icons.Main;
            var both = (int)(swCommandItemType_e.swMenuItem | swCommandItemType_e.swToolbarItem);
            var lighten = group.AddCommandItem2("Lighten", -1, "Cut lightening pockets into flat faces (walls, bosses, ribs, patterns)", "Part Lighten", 0, Callback(nameof(OnLighten)), Callback(nameof(OnLightenEnable)), CmdLighten, both);
            var help = group.AddCommandItem2("Part Lighten help", -1, "How Part Lighten works", "Part Lighten help", 1, Callback(nameof(OnHelp)), "", CmdHelp, both);
            group.HasToolbar = true;
            group.HasMenu = true;
            group.Activate();

            foreach (var docType in DocTypes)
            {
                var tab = _cmdMgr.GetCommandTab(docType, "Part Lighten");
                if (tab != null) _cmdMgr.RemoveCommandTab(tab);   // stale from an earlier version
                tab = _cmdMgr.AddCommandTab(docType, "Part Lighten");
                var box = tab.AddCommandTabBox();
                box.AddCommands(new[] { group.CommandID[lighten], group.CommandID[help] },
                    new[] { (int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow, (int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow });
            }
        }

        /// <summary>A button's callback name; logs loudly if SOLIDWORKS won't be able to reach it through IDispatch.</summary>
        static string Callback(string name)
        {
            if (typeof(IPartLightenApi).GetMethod(name) == null)
                Log.Write($"BUG: {name} isn't in IPartLightenApi, so SOLIDWORKS can't call it and its button will do nothing");
            return name;
        }

        // ------------------------------------------------------------------ commands (called by SOLIDWORKS by name)

        public void OnLighten()
        {
            try
            {
                var doc = (ModelDoc2)_sw.ActiveDoc;
                if (doc == null) { Tell("Open a part or an assembly first."); return; }
                var type = doc.GetType();
                if (type != (int)swDocumentTypes_e.swDocPART && type != (int)swDocumentTypes_e.swDocASSEMBLY) { Tell("Part Lighten works in parts and assemblies."); return; }
                _quiet = false;
                _page = new LightenPage(_sw, doc, Tell);
                _page.Show();
                Log.Write("panel opened");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Write("lighten: " + e);
                Tell("Part Lighten hit a problem: " + e.Message);
            }
        }

        /// <summary>1 = enabled (a part or assembly is open), 0 = greyed out.</summary>
        public int OnLightenEnable()
        {
            var doc = (ModelDoc2)_sw?.ActiveDoc;
            if (doc == null) return 0;
            var t = doc.GetType();
            return t == (int)swDocumentTypes_e.swDocPART || t == (int)swDocumentTypes_e.swDocASSEMBLY ? 1 : 0;
        }

        public void OnHelp() => Help.Show(_sw);

        // ------------------------------------------------------------------ scripting API

        public string Version => typeof(LightenAddin).Assembly.GetName().Version.ToString();

        System.Windows.Forms.Control _ui;

        /// <summary>Runs on SOLIDWORKS' main thread (scripting calls come in on a COM worker thread).</summary>
        T OnMain<T>(Func<T> f) => _ui != null && _ui.InvokeRequired ? (T)_ui.Invoke(f) : f();

        public void ShowPanel() => OnMain(() => { OnLighten(); return 0; });

        public string PanelResult => OnMain(() => _page?.ResultText ?? "");

        public void ClosePanel(bool ok) => OnMain(() => { _quiet = true; _page?.Close(ok); return 0; });

        /// <summary>Scripted close: the result goes to the log instead of a message box nobody is there to click.</summary>
        bool _quiet;

        public string Lighten(string optionsJson, string ribSketch, string keepSketch) => OnMain(() => LightenNow(optionsJson, ribSketch, keepSketch));

        string LightenNow(string optionsJson, string ribSketch, string keepSketch)
        {
            try
            {
                var (doc, targets, inputs, problems) = Prepare(optionsJson, ribSketch, keepSketch);
                if (targets.Count == 0) return "Nothing to lighten: " + (problems.FirstOrDefault() ?? "select a face first.");
                var result = Runner.Run(_sw, doc, new LightenBuilder(_sw), targets, inputs);
                result.Messages.InsertRange(0, problems);
                return Runner.Describe(result);
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("api lighten: " + e); return "Error: " + e.Message; }
        }

        public string Plan(string optionsJson, string ribSketch, string keepSketch) => OnMain(() => PlanNow(optionsJson, ribSketch, keepSketch));

        string PlanNow(string optionsJson, string ribSketch, string keepSketch)
        {
            try
            {
                var (_, targets, inputs, problems) = Prepare(optionsJson, ribSketch, keepSketch);
                var builder = new LightenBuilder(_sw);
                var plans = targets.Select(t => builder.PlanFace(t.Target, inputs)).ToList();
                return $"faces={plans.Count} pockets={plans.Where(p => p.Plan != null).Sum(p => p.Plan.Pockets.Count)} " +
                       $"removedArea={plans.Where(p => p.Plan != null).Sum(p => p.Plan.RemovedArea):0.########} " +
                       $"problems={string.Join(" | ", problems.Concat(plans.Where(p => p.Problem != null).Select(p => p.Problem)))}";
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("api plan: " + e); return "Error: " + e.Message; }
        }

        /// <summary>Re-marks the current selection as faces to lighten and selects the named sketches as ribs / keep regions.</summary>
        (ModelDoc2, List<PickedTarget>, LightenInputs, List<string>) Prepare(string optionsJson, string ribSketch, string keepSketch)
        {
            var doc = (ModelDoc2)_sw.ActiveDoc ?? throw new LightenException("Open a part or assembly first.");
            var sel = (SelectionMgr)doc.SelectionManager;
            var picks = new List<object>();
            for (var i = 1; i <= sel.GetSelectedObjectCount2(-1); i++) picks.Add(sel.GetSelectedObject6(i, -1));
            doc.ClearSelection2(true);
            var data = sel.CreateSelectData();
            data.Mark = Selections.FaceMark;
            foreach (var obj in picks)
            {
                if (obj is Entity e) e.Select4(true, data);
                else if (obj is Body2 b) b.Select2(true, data);
                else if (obj is Component2 c) c.Select4(true, data, false);
            }
            if (!string.IsNullOrEmpty(ribSketch)) doc.Extension.SelectByID2(ribSketch, "SKETCH", 0, 0, 0, true, Selections.RibMark, null, 0);
            if (!string.IsNullOrEmpty(keepSketch)) doc.Extension.SelectByID2(keepSketch, "SKETCH", 0, 0, 0, true, Selections.KeepMark, null, 0);
            var problems = new List<string>();
            var options = LightenOptions.FromJson(optionsJson);
            var targets = Selections.Expand(Selections.Targets(doc, problems), options, problems);
            var inputs = new LightenInputs
            {
                Options = options,
                Ribs = Selections.Curves(doc, Selections.RibMark),
                Keep = SwRead.ClosedLoops(Selections.Curves(doc, Selections.KeepMark)),
            };
            return (doc, targets, inputs, problems);
        }

        void Tell(string msg)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            Log.Write(msg.Replace("\n", " | "));
            if (_quiet) { _quiet = false; return; }
            _sw.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbInformation, (int)swMessageBoxBtn_e.swMbOk);
        }

        // ------------------------------------------------------------------ registration (RegAsm, or scripts\install-lighten.ps1)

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
                }
                catch (UnauthorizedAccessException) { }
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

    /// <summary>Draws the ribbon icons (a plate with triangle pockets; a question mark) at every size SOLIDWORKS asks for.</summary>
    static class Icons
    {
        public sealed class Set { public string[] Strips, Main; }
        static readonly int[] Sizes = { 20, 32, 40, 64, 96, 128 };

        public static Set Write()
        {
            var dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "PartLighten", "icons-v1");
            Directory.CreateDirectory(dir);
            var set = new Set { Strips = new string[Sizes.Length], Main = new string[Sizes.Length] };
            for (var i = 0; i < Sizes.Length; i++)
            {
                var s = Sizes[i];
                set.Strips[i] = Path.Combine(dir, $"strip-{s}.png");
                set.Main[i] = Path.Combine(dir, $"main-{s}.png");
                if (!File.Exists(set.Strips[i]))
                    using (var bmp = new Bitmap(s * 2, s, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        DrawLighten(g, 0, s);
                        DrawHelp(g, s, s);
                        bmp.Save(set.Strips[i], ImageFormat.Png);
                    }
                if (!File.Exists(set.Main[i]))
                    using (var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        DrawLighten(g, 0, s);
                        bmp.Save(set.Main[i], ImageFormat.Png);
                    }
            }
            return set;
        }

        static void DrawLighten(Graphics g, int x0, int s)
        {
            var pad = s * 0.08f;
            var plate = new RectangleF(x0 + pad, pad + s * 0.12f, s - 2 * pad, s - 2 * pad - s * 0.24f);
            using (var path = Rounded(plate, s * 0.08f))
            using (var fill = new SolidBrush(Color.FromArgb(170, 178, 189)))
            using (var edge = new Pen(Color.FromArgb(80, 88, 99), Math.Max(1, s / 20f)))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
            }
            // three triangle pockets, alternating up and down, in the Redbacks red
            using (var red = new SolidBrush(Color.FromArgb(220, 38, 38)))
            {
                var w = plate.Width / 3.4f; var h = plate.Height * 0.62f;
                var cy = plate.Top + plate.Height / 2;
                for (var k = 0; k < 3; k++)
                {
                    var cx = plate.Left + plate.Width * (0.22f + 0.28f * k);
                    var up = k % 2 == 0;
                    var pts = up
                        ? new[] { new PointF(cx, cy - h / 2), new PointF(cx + w / 2, cy + h / 2), new PointF(cx - w / 2, cy + h / 2) }
                        : new[] { new PointF(cx - w / 2, cy - h / 2), new PointF(cx + w / 2, cy - h / 2), new PointF(cx, cy + h / 2) };
                    g.FillPolygon(red, pts);
                }
            }
        }

        static void DrawHelp(Graphics g, int x0, int s)
        {
            var r = new RectangleF(x0 + s * 0.12f, s * 0.12f, s * 0.76f, s * 0.76f);
            using (var fill = new SolidBrush(Color.FromArgb(37, 99, 235))) g.FillEllipse(fill, r);
            using (var font = new Font("Segoe UI", s * 0.45f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("?", font, Brushes.White, r, sf);
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            var d = rad * 2;
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
