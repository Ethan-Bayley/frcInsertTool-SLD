using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PartLighten.Geometry;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

namespace PartLighten.SolidWorks
{
    /// <summary>
    /// The Part Lighten PropertyManager page: pick faces (or whole parts), optionally a rib sketch and regions to keep
    /// solid, set the numbers, see the pockets in red and the weight saved, then OK.
    /// </summary>
    [ComVisible(true)]
    public sealed class LightenPage : IPropertyManagerPage2Handler9
    {
        enum Id
        {
            GFaces = 1, Faces, FacesTip,
            GPreset = 10, Preset,
            GWalls = 20, Wall, Boss, BossMax, Rib, RibSketch, RibTip,
            GPattern = 30, Pattern, PatternSize, PatternAngle,
            GKeep = 40, Keep, KeepMargin,
            GCut = 50, Depth, PocketDepth, Floor, Corner, FloorFillet, MinPocket,
            GResult = 60, Result, PreviewCheck,
        }

        static readonly string[] PatternNames = { "None (only the rib sketch)", "Triangles", "Squares", "Diamonds", "Hexagons (honeycomb)" };
        static readonly string[] DepthNames = { "Through (this wall)", "Through all (both sides of a tube)", "Pocket: set depth", "Pocket: leave a floor" };

        readonly ISldWorks _sw;
        readonly ModelDoc2 _doc;
        readonly LightenBuilder _builder;
        readonly Action<string> _status;
        PropertyManagerPage2 _page;
        LightenOptions _o;
        bool _updating;
        int _closeReason = -1;

        PropertyManagerPageSelectionbox _faces, _ribs, _keep;
        PropertyManagerPageNumberbox _wall, _boss, _bossMax, _rib, _patSize, _patAngle, _margin, _depthVal, _floor, _corner, _floorFillet, _minPocket;
        PropertyManagerPageCombobox _preset, _pattern, _depth;
        PropertyManagerPageLabel _result;
        PropertyManagerPageCheckbox _previewCheck;

        // captured when OK is pressed (the selections are gone once the page closes)
        List<PickedTarget> _targets;
        LightenInputs _inputs;
        readonly List<string> _problems = new List<string>();
        readonly Preview _preview;
        System.Windows.Forms.Timer _timer;

        public LightenPage(ISldWorks sw, ModelDoc2 doc, Action<string> status)
        {
            _sw = sw; _doc = doc; _status = status;
            _builder = new LightenBuilder(sw);
            _preview = new Preview(sw);
            _o = Store.LoadLast();
        }

        public void Show()
        {
            var errors = 0;
            var options = (int)(swPropertyManagerPageOptions_e.swPropertyManagerOptions_OkayButton |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_CancelButton |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_PushpinButton |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_HandleKeystrokes |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_CanEscapeCancel);
            _page = (PropertyManagerPage2)_sw.CreatePropertyManagerPage("Part Lighten", options, this, ref errors);
            if (_page == null) throw new LightenException($"SOLIDWORKS couldn't open the Part Lighten panel (error {errors}).");
            _page.SetMessage3("Pick the flat faces to lighten (or whole parts in an assembly). Optional: a sketch whose lines become ribs, and regions to keep solid. Red shows what will be cut.",
                (int)swPropertyManagerPageMessageVisibility.swImportantMessageBox, (int)swPropertyManagerPageMessageExpanded.swMessageBoxExpand, "Part Lighten");

            var g = Group(Id.GFaces, "Faces to lighten");
            _faces = Selection(g, Id.Faces, "Faces, bodies or parts to lighten. In an assembly, pick several parts: each gets pockets that fit its own holes.",
                Selections.FaceMark, 4, swSelectType_e.swSelFACES, swSelectType_e.swSelSOLIDBODIES, swSelectType_e.swSelCOMPONENTS);

            g = Group(Id.GPreset, "Start from");
            _preset = Combo(g, Id.Preset, "Preset settings for common jobs (then change anything below)", Presets.Names.Concat(new[] { "Last used" }).ToArray());
            _preset.CurrentSelection = (short)Presets.Names.Length;

            g = Group(Id.GWalls, "Walls and ribs");
            _wall = Length(g, Id.Wall, "Outer wall: solid band kept around the outside of the face", 0, 0.1);
            _boss = Length(g, Id.Boss, "Boss: solid ring kept around each hole", 0, 0.05);
            _bossMax = Length(g, Id.BossMax, "Holes bigger than this are treated as cut-outs and get the outer wall instead of a boss", 0, 1);
            _rib = Length(g, Id.Rib, "Rib thickness (sketch ribs and pattern ribs)", 0, 0.05);
            _ribs = Selection(g, Id.RibSketch, "Rib sketch: every line, arc or spline in it becomes a rib (it can be drawn anywhere: it's projected onto each face)",
                Selections.RibMark, 3, swSelectType_e.swSelSKETCHES, swSelectType_e.swSelSKETCHSEGS, swSelectType_e.swSelEXTSKETCHSEGS);

            g = Group(Id.GPattern, "Rib pattern");
            _pattern = Combo(g, Id.Pattern, "Fill the face with a pattern of ribs (added to any sketch ribs)", PatternNames);
            _patSize = Length(g, Id.PatternSize, "Pattern cell size (triangle side, square side, hexagon across flats)", 0.001, 1);
            _patAngle = Number(g, Id.PatternAngle, "Pattern angle", swNumberboxUnitType_e.swNumberBox_Angle, -Math.PI, Math.PI, Math.PI / 36);

            g = Group(Id.GKeep, "Keep solid");
            _keep = Selection(g, Id.Keep, "Regions to keep solid: closed shapes in a sketch (no pocket, no wall needed around them)",
                Selections.KeepMark, 2, swSelectType_e.swSelSKETCHES, swSelectType_e.swSelSKETCHSEGS, swSelectType_e.swSelEXTSKETCHSEGS);
            _margin = Length(g, Id.KeepMargin, "Extra solid margin around those regions (0 = exactly as drawn)", 0, 0.05);

            g = Group(Id.GCut, "Cut");
            _depth = Combo(g, Id.Depth, "How deep the pockets go", DepthNames);
            _depthVal = Length(g, Id.PocketDepth, "Pocket depth", 0.0001, 0.5);
            _floor = Length(g, Id.Floor, "Floor left at the bottom of each pocket", 0.0001, 0.5);
            _corner = Length(g, Id.Corner, "Inside corner radius = radius of the end mill (pockets too narrow for it are left solid)", 0, 0.05);
            _floorFillet = Length(g, Id.FloorFillet, "Fillet where pocket walls meet the floor (pockets only; 0 = none)", 0, 0.02);
            _minPocket = Length(g, Id.MinPocket, "Skip pockets smaller than a square this size", 0, 0.2);

            g = Group(Id.GResult, "Result");
            _result = (PropertyManagerPageLabel)g.AddControl2((int)Id.Result, (short)swPropertyManagerPageControlType_e.swControlType_Label, "Pick a face to see the pockets.",
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, (int)(swAddControlOptions_e.swControlOptions_Visible | swAddControlOptions_e.swControlOptions_Enabled), "");
            _result.Height = 60;
            _previewCheck = (PropertyManagerPageCheckbox)g.AddControl2((int)Id.PreviewCheck, (short)swPropertyManagerPageControlType_e.swControlType_Checkbox, "Show pockets in red",
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, (int)(swAddControlOptions_e.swControlOptions_Visible | swAddControlOptions_e.swControlOptions_Enabled), "Preview the pockets on the model");
            _previewCheck.Checked = true;

            Fill(_o);
            _timer = new System.Windows.Forms.Timer { Interval = 350 };
            _timer.Tick += (s, e) => { _timer.Stop(); UpdatePreview(); };
            _page.Show2(0);
            _open = true;
            // anything already selected becomes the faces to lighten
            PreselectFaces();
            _faces.SetSelectionFocus();
            Schedule();
        }

        /// <summary>The result box's text, while the panel is open.</summary>
        public string ResultText => _open ? _result?.Caption ?? "" : "";

        public void Close(bool ok) { if (_open) _page.Close(ok); }

        bool _open;

        void PreselectFaces()
        {
            var sel = (SelectionMgr)_doc.SelectionManager;
            var picks = new List<(object obj, swSelectType_e type)>();
            for (var i = 1; i <= sel.GetSelectedObjectCount2(-1); i++)
            {
                var t = (swSelectType_e)sel.GetSelectedObjectType3(i, -1);
                if (t == swSelectType_e.swSelFACES || t == swSelectType_e.swSelSOLIDBODIES || t == swSelectType_e.swSelCOMPONENTS)
                    picks.Add((sel.GetSelectedObject6(i, -1), t));
            }
            if (picks.Count == 0) return;
            _doc.ClearSelection2(true);
            var data = sel.CreateSelectData(); data.Mark = Selections.FaceMark;
            foreach (var (obj, type) in picks)
            {
                if (obj is Entity e) e.Select4(true, data);
                else if (obj is Body2 b) b.Select2(true, data);
                else if (obj is Component2 c) c.Select4(true, data, false);
            }
        }

        // ------------------------------------------------------------------ controls

        PropertyManagerPageGroup Group(Id id, string caption) =>
            (PropertyManagerPageGroup)_page.AddGroupBox((int)id, caption, (int)(swAddGroupBoxOptions_e.swGroupBoxOptions_Visible | swAddGroupBoxOptions_e.swGroupBoxOptions_Expanded));

        static int Opts => (int)(swAddControlOptions_e.swControlOptions_Visible | swAddControlOptions_e.swControlOptions_Enabled);

        PropertyManagerPageSelectionbox Selection(PropertyManagerPageGroup g, Id id, string tip, int mark, short height, params swSelectType_e[] filters)
        {
            var box = (PropertyManagerPageSelectionbox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Selectionbox, "",
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            box.SingleEntityOnly = false;
            box.AllowMultipleSelectOfSameEntity = false;
            box.Height = (short)(height * 15);
            box.Mark = mark;
            box.SetSelectionFilters(filters.Select(f => (int)f).ToArray());
            return box;
        }

        PropertyManagerPageCombobox Combo(PropertyManagerPageGroup g, Id id, string tip, string[] items)
        {
            var c = (PropertyManagerPageCombobox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Combobox, "",
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            c.AddItems(items);
            c.Height = 160;
            return c;
        }

        PropertyManagerPageNumberbox Length(PropertyManagerPageGroup g, Id id, string tip, double min, double max) =>
            Number(g, id, tip, swNumberboxUnitType_e.swNumberBox_Length, min, max, 0.0005);

        PropertyManagerPageNumberbox Number(PropertyManagerPageGroup g, Id id, string tip, swNumberboxUnitType_e units, double min, double max, double step)
        {
            // a caption label above each box: the tip says what it does in full
            g.AddControl2((int)id + 1000, (short)swPropertyManagerPageControlType_e.swControlType_Label, Caption(id),
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            var n = (PropertyManagerPageNumberbox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Numberbox, Caption(id),
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_Indent, Opts, tip);
            n.SetRange2((int)units, min, max, true, step, step * 10, step / 10);
            return n;
        }

        static string Caption(Id id)
        {
            switch (id)
            {
                case Id.Wall: return "Outer wall";
                case Id.Boss: return "Boss around holes";
                case Id.BossMax: return "Holes up to this size get a boss";
                case Id.Rib: return "Rib thickness";
                case Id.PatternSize: return "Cell size";
                case Id.PatternAngle: return "Angle";
                case Id.KeepMargin: return "Margin";
                case Id.PocketDepth: return "Pocket depth";
                case Id.Floor: return "Floor thickness";
                case Id.Corner: return "Corner radius (end mill)";
                case Id.FloorFillet: return "Floor fillet";
                case Id.MinPocket: return "Smallest pocket";
                default: return "";
            }
        }

        void Fill(LightenOptions o)
        {
            _updating = true;
            try
            {
                _wall.Value = o.Wall; _boss.Value = o.Boss; _bossMax.Value = o.BossMaxHole; _rib.Value = o.Rib;
                _pattern.CurrentSelection = (short)o.Pattern; _patSize.Value = o.PatternSize; _patAngle.Value = o.PatternAngle * Math.PI / 180;
                _margin.Value = o.KeepMargin;
                _depth.CurrentSelection = (short)o.Depth; _depthVal.Value = o.PocketDepth; _floor.Value = o.Floor;
                _corner.Value = o.CornerRadius; _floorFillet.Value = o.FloorFillet; _minPocket.Value = o.MinPocket;
                ShowRelevant();
            }
            finally { _updating = false; }
        }

        LightenOptions Read() => new LightenOptions
        {
            Wall = _wall.Value, Boss = _boss.Value, BossMaxHole = _bossMax.Value, Rib = _rib.Value,
            Pattern = (RibPattern)Math.Max((short)0, _pattern.CurrentSelection), PatternSize = _patSize.Value, PatternAngle = _patAngle.Value * 180 / Math.PI,
            KeepMargin = _margin.Value,
            Depth = (DepthMode)Math.Max((short)0, _depth.CurrentSelection), PocketDepth = _depthVal.Value, Floor = _floor.Value,
            CornerRadius = _corner.Value, FloorFillet = _floorFillet.Value, MinPocket = _minPocket.Value,
        };

        /// <summary>Only the boxes that matter for the chosen pattern and depth are enabled.</summary>
        void ShowRelevant()
        {
            var pattern = _pattern.CurrentSelection > 0;
            ((PropertyManagerPageControl)_patSize).Enabled = pattern;
            ((PropertyManagerPageControl)_patAngle).Enabled = pattern;
            var d = (DepthMode)Math.Max((short)0, _depth.CurrentSelection);
            ((PropertyManagerPageControl)_depthVal).Enabled = d == DepthMode.Blind;
            ((PropertyManagerPageControl)_floor).Enabled = d == DepthMode.LeaveFloor;
            ((PropertyManagerPageControl)_floorFillet).Enabled = d == DepthMode.Blind || d == DepthMode.LeaveFloor;
        }

        void Changed()
        {
            if (_updating) return;
            _o = Read();
            ShowRelevant();
            Schedule();
        }

        void Schedule() { _timer?.Stop(); _timer?.Start(); }

        // ------------------------------------------------------------------ preview

        void UpdatePreview()
        {
            try
            {
                _preview.Clear();
                var problem = _o.Validate();
                if (problem != null) { _result.Caption = problem; return; }
                var problems = new List<string>();
                var targets = Selections.Targets(_doc, problems);
                if (targets.Count == 0) { _result.Caption = problems.FirstOrDefault() ?? "Pick a face to see the pockets."; return; }
                var inputs = Inputs();
                int pockets = 0; double grams = 0, before = 0; var noMaterial = false; var unknownDepth = false;
                var notes = new List<string>(problems);
                foreach (var pt in targets)
                {
                    var plan = _builder.PlanFace(pt.Target, inputs);
                    if (plan.Problem != null) { notes.Add($"{pt.Target.Name}: {plan.Problem}"); continue; }
                    pockets += plan.Plan.Pockets.Count;
                    var density = LightenBuilder.Density(pt.Target.Part, out var mat);
                    noMaterial |= !mat;
                    if (plan.Depth <= 0) unknownDepth = true;
                    grams += plan.Plan.RemovedArea * plan.Depth * density * 1000;
                    before += LightenBuilder.PartMass(pt.Target.Part) * 1000;
                    if (_previewCheck.Checked) _preview.Show(pt, plan);
                    if (plan.Plan.Pockets.Count == 0) notes.Add($"{pt.Target.Name}: no pockets fit");
                }
                var text = $"{pockets} pocket{(pockets == 1 ? "" : "s")} on {targets.Count} face{(targets.Count == 1 ? "" : "s")}";
                if (grams > 0) text += $"\nSaves about {Weight(grams)}" + (before > 0 ? $" ({grams / before:P0} of {Weight(before)})" : "");
                if (unknownDepth) text += "\n(depth unknown for some faces: weight not counted)";
                if (noMaterial) text += "\nNo material set: weights assume 1000 kg/m³. Set one (e.g. 6061 Alloy) for real numbers.";
                if (notes.Count > 0) text += "\n" + string.Join("\n", notes.Take(3));
                _result.Caption = text;
                _doc.GraphicsRedraw2();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Write("preview: " + e);
                _result.Caption = "Couldn't preview: " + e.Message;
            }
        }

        static string Weight(double grams) => grams >= 1000 ? $"{grams / 1000:0.00} kg ({grams / 453.592:0.00} lb)" : $"{grams:0} g ({grams / 453.592:0.000} lb)";

        LightenInputs Inputs() => new LightenInputs
        {
            Options = _o,
            Ribs = Selections.Curves(_doc, Selections.RibMark),
            Keep = SwRead.ClosedLoops(Selections.Curves(_doc, Selections.KeepMark)),
        };

        // ------------------------------------------------------------------ IPropertyManagerPage2Handler9

        public void AfterActivation() { }

        public void OnClose(int reason)
        {
            _closeReason = reason;
            _open = false;
            _timer?.Stop();
            _preview.Clear();
            if (reason != (int)swPropertyManagerPageCloseReasons_e.swPropertyManagerPageClose_Okay) return;
            // read everything now: the selections are cleared once the page has closed
            _problems.Clear();
            _o = Read();
            _targets = Selections.Targets(_doc, _problems);
            _inputs = Inputs();
        }

        public void AfterClose()
        {
            _timer?.Dispose();
            if (_closeReason != (int)swPropertyManagerPageCloseReasons_e.swPropertyManagerPageClose_Okay) return;
            var problem = _o.Validate();
            if (problem != null) { _status(problem); return; }
            if (_targets == null || _targets.Count == 0) { _status(_problems.FirstOrDefault() ?? "Nothing was lightened: pick a face first."); return; }
            Store.SaveLast(_o);
            var result = Runner.Run(_sw, _doc, _builder, _targets, _inputs);
            result.Messages.InsertRange(0, _problems);
            _status(Runner.Describe(result));
        }

        public bool OnHelp() { Help.Show(); return true; }
        public bool OnPreviousPage() => false;
        public bool OnNextPage() => false;
        public bool OnPreview() { UpdatePreview(); return true; }
        public void OnWhatsNew() { }
        public void OnUndo() { }
        public void OnRedo() { }
        public bool OnTabClicked(int id) => true;
        public void OnGroupExpand(int id, bool expanded) { }
        public void OnGroupCheck(int id, bool check) { }
        public void OnCheckboxCheck(int id, bool check) { if (id == (int)Id.PreviewCheck) { if (!check) { _preview.Clear(); _doc.GraphicsRedraw2(); } else Schedule(); } }
        public void OnOptionCheck(int id) { }
        public void OnButtonPress(int id) { }
        public void OnTextboxChanged(int id, string text) { }
        public void OnNumberboxChanged(int id, double value) => Changed();
        public void OnNumberBoxTrackingCompleted(int id, double value) => Changed();
        public void OnComboboxEditChanged(int id, string text) { }

        public void OnComboboxSelectionChanged(int id, int item)
        {
            if (_updating) return;
            if (id == (int)Id.Preset)
            {
                var o = item < Presets.Names.Length ? Presets.Get(item) : Store.LoadLast();
                _o = o;
                Fill(o);
                Schedule();
                return;
            }
            Changed();
        }

        public void OnListboxSelectionChanged(int id, int item) { }
        public void OnSelectionboxFocusChanged(int id) { }
        public void OnSelectionboxListChanged(int id, int count) => Schedule();
        public void OnSelectionboxCalloutCreated(int id) { }
        public void OnSelectionboxCalloutDestroyed(int id) { }

        public bool OnSubmitSelection(int id, object selection, int selType, ref string itemText)
        {
            // only flat faces can be lightened
            if (id == (int)Id.Faces && selType == (int)swSelectType_e.swSelFACES && selection is Face2 f && Frame.PlaneOf(f) == null) return false;
            return true;
        }

        public int OnActiveXControlCreated(int id, bool status) => 0;
        public void OnSliderPositionChanged(int id, double value) { }
        public void OnSliderTrackingCompleted(int id, double value) { }
        public bool OnKeystroke(int wparam, int message, int lparam, int id) => false;
        public void OnPopupMenuItem(int id) { }
        public void OnPopupMenuItemUpdate(int id, ref int retval) { }
        public void OnGainedFocus(int id) { }
        public void OnLostFocus(int id) { }
        public int OnWindowFromHandleControlCreated(int id, bool status) => 0;
        public void OnListboxRMBUp(int id, int posX, int posY) { }
    }

    /// <summary>Remembers the last settings used, per user.</summary>
    public static class Store
    {
        static string Dir => Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "PartLighten");
        static string LastPath => Path.Combine(Dir, "last-settings.json");

        public static LightenOptions LoadLast()
        {
            try { return File.Exists(LastPath) ? LightenOptions.FromJson(File.ReadAllText(LastPath)) : Presets.Get(0); }
            catch (IOException) { return Presets.Get(0); }
        }

        public static void SaveLast(LightenOptions o)
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllText(LastPath, o.ToJson()); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write("save settings: " + e.Message); }
        }
    }
}
