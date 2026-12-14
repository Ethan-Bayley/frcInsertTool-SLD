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
            GFaces = 1, Faces, FacesLabel,
            GPreset = 10, Preset,
            GWalls = 20, Wall, Boss, BossMax, Rib, RibSketch, RibLabel, BossRatio,
            GPattern = 30, Pattern, PatternSize, PatternAngle, PatternRib, OffsetX, OffsetY,
            GKeep = 40, Keep, KeepMargin, KeepLabel,
            GCut = 50, Depth, PocketDepth, Floor, EndMill, FloorFillet, MinPocket, TieIslands, ReuseCurves,
            GResult = 60, PreviewCheck,
        }

        static readonly string[] PatternNames = { "None (only the rib sketch)", "Triangles", "Squares", "Diamonds", "Hexagons (honeycomb)", "Truss (join the holes)" };
        static readonly string[] DepthNames = { "Through the plate (stops at the next face)", "Through everything", "Pocket: set depth", "Pocket: leave a floor", "Both walls of a tube" };
        const string Intro = "Pick the flat faces to lighten (or whole parts in an assembly). With nothing picked in a part, its biggest flat face is used. Optional: a sketch whose lines become ribs, and closed areas to keep solid. Red shows what will be cut. To change an earlier Lighten, pick the same face again.";

        readonly ISldWorks _sw;
        readonly ModelDoc2 _doc;
        readonly LightenBuilder _builder;
        readonly Action<string> _status;
        readonly Units _units;
        PropertyManagerPage2 _page;
        LightenOptions _o;
        bool _updating, _open, _previewing, _touched;
        int _closeReason = -1;
        string _resultText = "", _loadedFrom;

        PropertyManagerPageSelectionbox _faces, _ribs, _keep;
        PropertyManagerPageNumberbox _wall, _boss, _bossRatio, _bossMax, _rib, _patSize, _patAngle, _patRib, _offX, _offY, _margin, _depthVal, _floor, _endMill, _floorFillet, _minPocket;
        PropertyManagerPageCombobox _preset, _pattern, _depth;
        PropertyManagerPageCheckbox _previewCheck, _tie, _reuse;

        // captured when OK is pressed (the selections are gone once the page closes)
        List<PickedTarget> _targets;
        LightenInputs _inputs;
        readonly List<string> _problems = new List<string>();
        readonly Preview _preview;
        List<PickedTarget> _lastTargets;
        LightenInputs _lastInputs;
        List<string> _lastProblems = new List<string>();

        public LightenPage(ISldWorks sw, ModelDoc2 doc, Action<string> status)
        {
            _sw = sw; _doc = doc; _status = status;
            _builder = new LightenBuilder(sw);
            _preview = new Preview(sw);
            _units = Units.Of(doc);
            _o = Store.LoadLast();
        }

        /// <summary>The result text (pockets, weight saved, notes) while the panel is open, else "".</summary>
        public string ResultText => _open ? _resultText : "";

        public void Close(bool ok) { if (_open) _page.Close(ok); }

        /// <summary>A preview is being worked out (scripted OK must wait).</summary>
        public bool Busy => _previewing || _dirty;

        public void Show()
        {
            var errors = 0;
            var options = (int)(swPropertyManagerPageOptions_e.swPropertyManagerOptions_OkayButton |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_CancelButton |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_HandleKeystrokes |
                                swPropertyManagerPageOptions_e.swPropertyManagerOptions_CanEscapeCancel);
            _page = (PropertyManagerPage2)_sw.CreatePropertyManagerPage("Part Lighten", options, this, ref errors);
            if (_page == null) throw new LightenException($"SOLIDWORKS couldn't open the Part Lighten panel (error {errors}).");
            SetResult(Intro);

            var g = Group(Id.GFaces, "Faces to lighten");
            // Components only in an assembly: in a part, accepting them makes a click on a face select the whole part
            // ("Part1"), and then SOLIDWORKS won't also select a sketch inside it for the ribs (or the other way round).
            var faceFilters = _doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                ? new[] { swSelectType_e.swSelFACES, swSelectType_e.swSelSOLIDBODIES, swSelectType_e.swSelCOMPONENTS }
                : new[] { swSelectType_e.swSelFACES, swSelectType_e.swSelSOLIDBODIES };
            _faces = Selection(g, Id.Faces, Id.FacesLabel, "Faces, bodies or parts", "Faces, bodies or parts to lighten. In an assembly, pick several parts: each gets pockets that fit its own holes.",
                Selections.FaceMark, 4, -1, faceFilters);

            g = Group(Id.GPreset, "Start from a preset");
            _preset = Combo(g, Id.Preset, "Preset (then change anything below)", "Settings for common jobs (then change anything below)", Presets.Names.Concat(new[] { "Last used" }).ToArray());
            _preset.CurrentSelection = (short)Presets.Names.Length;

            g = Group(Id.GWalls, "Walls and ribs");
            _wall = Length(g, Id.Wall, "Outer wall: solid band kept around the outside of the face", 0, 0.1);
            _boss = Length(g, Id.Boss, "Boss: solid ring kept around each hole", 0, 0.05);
            _bossRatio = Number(g, Id.BossRatio, "Bigger holes get bigger bosses: the boss is at least this fraction of the hole's diameter (0 = off, 0.25 is typical)", swNumberboxUnitType_e.swNumberBox_UnitlessDouble, 0, 2, 0.05);
            _bossMax = Length(g, Id.BossMax, "Holes bigger than this are treated as cut-outs and get the outer wall instead of a boss", 0, 1);
            _rib = Length(g, Id.Rib, "Thickness of the ribs from the rib sketch", 0, 0.05);
            _ribs = Selection(g, Id.RibSketch, Id.RibLabel, "Rib sketch (optional)", "Every line, arc or spline in this sketch becomes a rib. Draw it parallel to the face: it's projected onto each face.",
                Selections.RibMark, 3, 0xD07020, swSelectType_e.swSelSKETCHES, swSelectType_e.swSelSKETCHSEGS, swSelectType_e.swSelEXTSKETCHSEGS);

            g = Group(Id.GPattern, "Rib pattern");
            _pattern = Combo(g, Id.Pattern, "Pattern", "Fill the face with a pattern of ribs (as well as any sketch ribs). Truss joins the holes to each other and to the corners.", PatternNames);
            _patSize = Length(g, Id.PatternSize, "Pattern cell size (triangle side, square side, hexagon across flats)", 0.001, 1);
            _patRib = Length(g, Id.PatternRib, "Thickness of the pattern's ribs (0 = same as the rib sketch's)", 0, 0.05);
            _patAngle = Number(g, Id.PatternAngle, "Pattern angle, measured from the face's longest straight edge", swNumberboxUnitType_e.swNumberBox_Angle, -Math.PI, Math.PI, Math.PI / 36);
            _offX = Length(g, Id.OffsetX, "Slide the pattern along the longest edge", -1, 1);
            _offY = Length(g, Id.OffsetY, "Slide the pattern across the longest edge", -1, 1);

            g = Group(Id.GKeep, "Keep solid");
            _keep = Selection(g, Id.Keep, Id.KeepLabel, "Areas to keep solid (optional)", "Closed shapes in a sketch, or click inside a sketch region: no pocket there, and no wall needed around them (motor mounts, bearing seats, sensor pads)",
                Selections.KeepMark, 2, 0x30A030, swSelectType_e.swSelSKETCHREGION, swSelectType_e.swSelSKETCHCONTOUR, swSelectType_e.swSelSKETCHES, swSelectType_e.swSelSKETCHSEGS, swSelectType_e.swSelEXTSKETCHSEGS);
            _margin = Length(g, Id.KeepMargin, "Extra solid margin around those areas (0 = exactly as drawn)", 0, 0.05);

            g = Group(Id.GCut, "Cut depth and end mill");
            _depth = Combo(g, Id.Depth, "Cut depth", "How deep the pockets go. 'Both walls of a tube' plans each wall from its own holes.", DepthNames);
            _depthVal = Length(g, Id.PocketDepth, "Pocket depth", 0.0001, 0.5);
            _floor = Length(g, Id.Floor, "Floor left at the bottom of each pocket", 0.0001, 0.5);
            _endMill = Length(g, Id.EndMill, "Diameter of the end mill that will cut the pockets: inside corners get its radius, and pockets too narrow for it stay solid", 0, 0.1);
            _floorFillet = Length(g, Id.FloorFillet, "Fillet where pocket walls meet the floor (pockets only; 0 = none)", 0, 0.02);
            _minPocket = Length(g, Id.MinPocket, "Skip pockets smaller than a square this size", 0, 0.2);
            _tie = Check(g, Id.TieIslands, "Tie loose bosses to the frame", "Through cuts: a hole no rib reaches gets a short rib to the frame, so its boss isn't left as a loose ring");
            _reuse = Check(g, Id.ReuseCurves, "Reuse an earlier Lighten's ribs and keep areas", "Only matters when a face already has a Lighten: use its rib sketch and keep-solid areas again unless you pick new ones");

            g = Group(Id.GResult, "Preview");
            _previewCheck = Check(g, Id.PreviewCheck, "Show pockets in red", "Preview the pockets on the model");

            Fill(_o);
            _previewCheck.Checked = true; _reuse.Checked = true;
            _page.Show2(0);
            _open = true;
        }

        bool _activated, _dirty, _showPreview = true, _tieOn = true, _reuseOn = true;
        System.Windows.Forms.Timer _timer;

        /// <summary>The page is on screen: sort out what was already selected, then preview.</summary>
        public void AfterActivation()
        {
            if (_activated) return;
            _activated = true;
            // the preview runs from a timer on this (SOLIDWORKS' main) thread, never inside the page's own callbacks
            _timer = new System.Windows.Forms.Timer { Interval = 300 };
            _timer.Tick += (sender, e) => Tick();
            _timer.Start();
            try { Preselect(); _faces.SetSelectionFocus(); }
            catch (COMException e) { Log.Write("preselect: " + e.Message); }
            Schedule();
        }

        void Tick()
        {
            if (!_open || !_dirty || _previewing) return;
            _dirty = false;
            _previewing = true;
            try { UpdatePreview(); }
            finally { _previewing = false; }
        }

        void Preselect()
        {
            var sel = (SelectionMgr)_doc.SelectionManager;
            var picks = new List<(object obj, swSelectType_e type, Component2 comp)>();
            for (var i = 1; i <= sel.GetSelectedObjectCount2(-1); i++)
                picks.Add((sel.GetSelectedObject6(i, -1), (swSelectType_e)sel.GetSelectedObjectType3(i, -1), null));
            if (picks.Count == 0) return;
            _doc.ClearSelection2(true);
            foreach (var (obj, type, _) in picks)
            {
                var data = sel.CreateSelectData();
                switch (type)
                {
                    case swSelectType_e.swSelFACES: case swSelectType_e.swSelSOLIDBODIES: case swSelectType_e.swSelCOMPONENTS: data.Mark = Selections.FaceMark; break;
                    case swSelectType_e.swSelSKETCHES: case swSelectType_e.swSelSKETCHSEGS: case swSelectType_e.swSelEXTSKETCHSEGS: data.Mark = Selections.RibMark; break;
                    case swSelectType_e.swSelSKETCHREGION: case swSelectType_e.swSelSKETCHCONTOUR: data.Mark = Selections.KeepMark; break;
                    default: continue;
                }
                if (obj is Entity e) e.Select4(true, data);
                else if (obj is Body2 b) b.Select2(true, data);
                else if (obj is Component2 c) c.Select4(true, data, false);
                else if (obj is Feature f) f.Select2(true, data.Mark);
                else if (obj is SketchSegment sg) sg.Select4(true, data);
                else if (obj is SketchRegion r) r.Select2(true, data);
                else if (obj is SketchContour sc) sc.Select2(true, data);
            }
        }

        // ------------------------------------------------------------------ controls

        PropertyManagerPageGroup Group(Id id, string caption) =>
            (PropertyManagerPageGroup)_page.AddGroupBox((int)id, caption, (int)(swAddGroupBoxOptions_e.swGroupBoxOptions_Visible | swAddGroupBoxOptions_e.swGroupBoxOptions_Expanded));

        static int Opts => (int)(swAddControlOptions_e.swControlOptions_Visible | swAddControlOptions_e.swControlOptions_Enabled);

        PropertyManagerPageSelectionbox Selection(PropertyManagerPageGroup g, Id id, Id labelId, string caption, string tip, int mark, short height, int color, params swSelectType_e[] filters)
        {
            g.AddControl2((int)labelId, (short)swPropertyManagerPageControlType_e.swControlType_Label, caption,
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            var box = (PropertyManagerPageSelectionbox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Selectionbox, caption,
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            box.SingleEntityOnly = false;
            box.AllowMultipleSelectOfSameEntity = false;
            box.Height = (short)(height * 15);
            box.Mark = mark;
            box.SetSelectionFilters(filters.Select(f => (int)f).ToArray());
            if (color >= 0) box.SetSelectionColor(true, color);
            return box;
        }

        PropertyManagerPageCombobox Combo(PropertyManagerPageGroup g, Id id, string caption, string tip, string[] items)
        {
            var c = (PropertyManagerPageCombobox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Combobox, "",
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);
            c.AddItems(items);
            c.Height = 160;
            return c;
        }

        PropertyManagerPageCheckbox Check(PropertyManagerPageGroup g, Id id, string caption, string tip) =>
            (PropertyManagerPageCheckbox)g.AddControl2((int)id, (short)swPropertyManagerPageControlType_e.swControlType_Checkbox, caption,
                (short)swPropertyManagerPageControlLeftAlign_e.swControlAlign_LeftEdge, Opts, tip);

        /// <summary>A length box stepping in the document's units (1/32" or 0.5 mm).</summary>
        PropertyManagerPageNumberbox Length(PropertyManagerPageGroup g, Id id, string tip, double min, double max) =>
            Number(g, id, tip, swNumberboxUnitType_e.swNumberBox_Length, min, max, _units.Inches ? 0.0254 / 32 : 0.0005);

        readonly Dictionary<Id, PropertyManagerPageLabel> _labels = new Dictionary<Id, PropertyManagerPageLabel>();

        PropertyManagerPageNumberbox Number(PropertyManagerPageGroup g, Id id, string tip, swNumberboxUnitType_e units, double min, double max, double step)
        {
            // a caption label above each box: the tip says what it does in full
            _labels[id] = (PropertyManagerPageLabel)g.AddControl2((int)id + 1000, (short)swPropertyManagerPageControlType_e.swControlType_Label, Caption(id),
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
                case Id.BossRatio: return "Boss grows with hole size (0 = off)";
                case Id.BossMax: return "Largest hole that gets a boss";
                case Id.Rib: return "Rib thickness (sketch ribs)";
                case Id.PatternSize: return "Cell size";
                case Id.PatternRib: return "Pattern rib thickness (0 = same as sketch ribs)";
                case Id.PatternAngle: return "Angle (from the longest edge)";
                case Id.OffsetX: return "Slide along";
                case Id.OffsetY: return "Slide across";
                case Id.KeepMargin: return "Extra margin around kept areas";
                case Id.PocketDepth: return "Pocket depth";
                case Id.Floor: return "Floor thickness";
                case Id.EndMill: return "End mill diameter";
                case Id.FloorFillet: return "Floor fillet";
                case Id.MinPocket: return "Smallest pocket (square side)";
                default: return "";
            }
        }

        void Fill(LightenOptions o)
        {
            _updating = true;
            try
            {
                _wall.Value = o.Wall; _boss.Value = o.Boss; _bossRatio.Value = o.BossRatio; _bossMax.Value = o.BossMaxHole; _rib.Value = o.Rib;
                _pattern.CurrentSelection = (short)o.Pattern; _patSize.Value = o.PatternSize; _patRib.Value = o.PatternRib; _patAngle.Value = o.PatternAngle * Math.PI / 180;
                _offX.Value = o.PatternOffsetX; _offY.Value = o.PatternOffsetY;
                _margin.Value = o.KeepMargin;
                _depth.CurrentSelection = (short)o.Depth; _depthVal.Value = o.PocketDepth; _floor.Value = o.Floor;
                _endMill.Value = o.CornerRadius * 2; _floorFillet.Value = o.FloorFillet; _minPocket.Value = o.MinPocket;
                _tie.Checked = o.TieIslands; _tieOn = o.TieIslands;
                ShowRelevant();
            }
            finally { _updating = false; }
        }

        LightenOptions Read() => new LightenOptions
        {
            Wall = _wall.Value, Boss = _boss.Value, BossRatio = _bossRatio.Value, BossMaxHole = _bossMax.Value, Rib = _rib.Value,
            Pattern = (RibPattern)Math.Max((short)0, _pattern.CurrentSelection), PatternSize = _patSize.Value, PatternRib = _patRib.Value,
            PatternAngle = _patAngle.Value * 180 / Math.PI, PatternOffsetX = _offX.Value, PatternOffsetY = _offY.Value,
            KeepMargin = _margin.Value,
            Depth = (DepthMode)Math.Max((short)0, _depth.CurrentSelection), PocketDepth = _depthVal.Value, Floor = _floor.Value,
            CornerRadius = _endMill.Value / 2, FloorFillet = _floorFillet.Value, MinPocket = _minPocket.Value,
            TieIslands = _tieOn,
        };

        /// <summary>Only the boxes that matter for the chosen pattern and depth are enabled (their labels too).</summary>
        void ShowRelevant()
        {
            var pattern = (RibPattern)Math.Max((short)0, _pattern.CurrentSelection);
            var lattice = pattern != RibPattern.None && pattern != RibPattern.Truss;
            Enable(Id.PatternSize, _patSize, lattice);
            Enable(Id.PatternAngle, _patAngle, lattice);
            Enable(Id.OffsetX, _offX, lattice);
            Enable(Id.OffsetY, _offY, lattice);
            Enable(Id.PatternRib, _patRib, pattern != RibPattern.None);
            var d = (DepthMode)Math.Max((short)0, _depth.CurrentSelection);
            Enable(Id.PocketDepth, _depthVal, d == DepthMode.Blind);
            Enable(Id.Floor, _floor, d == DepthMode.LeaveFloor);
            Enable(Id.FloorFillet, _floorFillet, d == DepthMode.Blind || d == DepthMode.LeaveFloor);
            ((PropertyManagerPageControl)_tie).Enabled = d.IsThrough();
        }

        void Enable(Id id, PropertyManagerPageNumberbox box, bool on)
        {
            ((PropertyManagerPageControl)box).Enabled = on;
            if (_labels.TryGetValue(id, out var l)) ((PropertyManagerPageControl)l).Enabled = on;
        }

        void Changed()
        {
            if (_updating) return;
            _touched = true;
            _o = Read();
            ShowRelevant();
            Schedule();
        }

        /// <summary>Asks for a new preview, made the next time SOLIDWORKS is idle.</summary>
        void Schedule() { _dirty = true; }

        void SetResult(string text)
        {
            _resultText = text;
            try { _page?.SetMessage3(text, (int)swPropertyManagerPageMessageVisibility.swImportantMessageBox, (int)swPropertyManagerPageMessageExpanded.swMessageBoxExpand, "Part Lighten"); }
            catch (COMException e) { Log.Write("message: " + e.Message); }
        }

        void AllowOk(bool ok)
        {
            try { _page?.EnableButton((int)swPropertyManagerPageButtons_e.swPropertyManagerPageButton_Ok, ok); }
            catch (COMException) { }
        }

        // ------------------------------------------------------------------ preview

        /// <summary>The picked faces (plus the far walls for "both walls"), with any earlier Lighten of each face.</summary>
        List<PickedTarget> Targets(List<string> problems) => Selections.Expand(Selections.Targets(_doc, problems), _o, problems);

        void UpdatePreview()
        {
            try
            {
                Log.Write("preview: start"); _preview.Clear();
                var problem = _o.Validate();
                if (problem != null) { SetResult(problem); AllowOk(false); _doc.GraphicsRedraw2(); return; }
                var problems = new List<string>();
                var targets = Targets(problems); Log.Write($"preview: {targets.Count} target(s)");
                if (targets.Count == 0) { _lastTargets = targets; _lastInputs = Inputs(); _lastProblems = problems.ToList(); SetResult(problems.FirstOrDefault() ?? Intro); AllowOk(false); _doc.GraphicsRedraw2(); return; }
                LoadEarlier(targets);
                Log.Write("preview: earlier loaded"); var inputs = Inputs(); Log.Write("preview: inputs read");
                _lastTargets = targets; _lastInputs = inputs; _lastProblems = problems.ToList();
                int pockets = 0; double kg = 0; var noMaterial = false; var unknownDepth = false;
                var notes = new List<string>(problems);
                foreach (var pt in targets)
                {
                    var plan = _builder.PlanFace(pt.Target, inputs); Log.Write("preview: planned");
                    if (plan.Problem != null) { notes.Add($"{pt.Target.Name}: {plan.Problem}"); continue; }
                    pockets += plan.Plan.Pockets.Count;
                    var density = LightenBuilder.Density(pt.Target.Part, out var mat);
                   
                    noMaterial |= !mat;
                    if (plan.Depth <= 0) unknownDepth = true;
                    kg += plan.Plan.RemovedArea * plan.Depth * density;
                    if (_showPreview) _preview.Show(pt, plan);
                    if (plan.Plan.Pockets.Count == 0) notes.Add($"{pt.Target.Name}: no pockets fit. Try a thinner wall, smaller bosses, a smaller end mill or a smaller 'Smallest pocket'.");
                    notes.AddRange(plan.Plan.Notes.Select(n => $"{pt.Target.Name}: {n}"));
                }
                // each part's weight once, however many of its faces are picked
                var before = targets.Select(t => t.Target.Part).Distinct().Sum(LightenBuilder.PartMass);
                var faces = targets.Count;
                var text = $"{pockets} pocket{(pockets == 1 ? "" : "s")} on {faces} face{(faces == 1 ? "" : "s")}";
                var editing = targets.Any(t => t.Target.Earlier.Count > 0);   // the part is already lightened: a percentage of it would mislead
                if (kg > 0 && editing) text += $"\nSaves about {_units.Mass(kg)} compared with the face uncut";
                else if (kg > 0) text += $"\nSaves about {_units.Mass(kg)}" + (before > 0 ? $": {kg / before:P0} of the {_units.Mass(before)} {(targets.Select(t => t.Target.Part).Distinct().Count() == 1 ? "part" : "parts")}" : "");
                if (_o.Depth == DepthMode.ThroughAll) text += " (through everything: approximate)";
                if (unknownDepth) text += "\n(can't tell the thickness behind some faces: their weight isn't counted)";
                if (noMaterial) text += "\nNo material set: weights assume 1000 kg/m³. Set one (e.g. 6061 Alloy) for real numbers.";
                if (_loadedFrom != null) text += $"\n{_loadedFrom}";
                if (notes.Count > 0) text += "\n" + string.Join("\n", notes.Distinct().Take(4)) + (notes.Count > 4 ? $"\n(and {notes.Count - 4} more)" : "");
                SetResult(text);
                var readOnly = targets.All(t => t.Target.Part.IsOpenedReadOnly());
                if (readOnly) SetResult(text + "\nThis part is read-only, so OK is off: reopen it with write access.");
                AllowOk(pockets > 0 && !readOnly);
                _doc.GraphicsRedraw2();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Write("preview: " + e);
                SetResult("Couldn't preview: " + e.Message);
            }
        }

        /// <summary>
        /// A face with an earlier Lighten: start from its settings (unless the student has already changed some), and
        /// say that OK replaces it.
        /// </summary>
        void LoadEarlier(List<PickedTarget> targets)
        {
            var with = targets.Where(t => t.Target.Earlier.Count > 0).ToList();
            if (with.Count == 0) { _loadedFrom = null; return; }
            var earlier = with[0].Target.Earlier.Last();
            var names = string.Join(", ", with.Select(t => $"{t.Target.Earlier.Last().Folder} on {t.Target.Name}").Distinct().Take(3));
            if (!_touched && _loadedFrom == null && earlier.Options != null)
            {
                _o = earlier.Options;
                Fill(_o);
                _loadedFrom = $"Editing {names}: started from its saved settings. OK replaces it.";
            }
            else if (_loadedFrom == null) _loadedFrom = $"OK replaces {names}.";
        }

        LightenInputs Inputs() => new LightenInputs
        {
            Options = _o,
            Ribs = Selections.Curves(_doc, Selections.RibMark),
            Keep = SwRead.ClosedLoops(Selections.Curves(_doc, Selections.KeepMark)),
            ReuseEarlierCurves = _reuseOn,
        };

        // ------------------------------------------------------------------ IPropertyManagerPage2Handler9

        public void OnClose(int reason)
        {
            _closeReason = reason;
            _open = false;
            _timer?.Stop();
            Log.Write($"page closing, reason {reason}");
            if (reason != (int)swPropertyManagerPageCloseReasons_e.swPropertyManagerPageClose_Okay) return;
            // SOLIDWORKS is half-way through closing the page: read nothing from it here (reading controls or the
            // selection at this point crashes SOLIDWORKS). The settings are kept up to date as they change and
            // what was picked comes from the last preview.
            _targets = _lastTargets;
            _inputs = _lastInputs;
            if (_inputs != null) _inputs.Options = _o;
            _problems.Clear();
            _problems.AddRange(_lastProblems);
        }

        public void AfterClose()
        {
            _timer?.Dispose(); _timer = null;
            try { _preview.Clear(); } catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("clear preview: " + e.Message); }
            if (_closeReason != (int)swPropertyManagerPageCloseReasons_e.swPropertyManagerPageClose_Okay) { _doc.GraphicsRedraw2(); return; }
            Log.Write($"OK: {_targets?.Count ?? 0} target(s)");
            // cut once SOLIDWORKS has finished closing the page: building features (and showing a message box)
            // from inside the page's own close callback can bring SOLIDWORKS down
            var later = new System.Windows.Forms.Timer { Interval = 50 };
            later.Tick += (sender, e) => { later.Stop(); later.Dispose(); Build(); };
            later.Start();
        }

        void Build()
        {
            try
            {
                var problem = _o.Validate();
                if (problem != null) { _status(problem); return; }
                if (_targets == null || _targets.Count == 0) { _status(_problems.FirstOrDefault() ?? "Nothing was lightened: pick a face first."); return; }
                Store.SaveLast(_o);
                var result = Runner.Run(_sw, _doc, _builder, _targets, _inputs);
                result.Messages.InsertRange(0, _problems.Where(p => !p.StartsWith("Nothing picked")));
                _status(Runner.Describe(result));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Write("build after OK: " + e);
                _status("Part Lighten hit a problem while cutting: " + e.Message);
            }
        }

        public bool OnHelp() { Help.Show(_sw); return true; }
        public bool OnPreviousPage() => false;
        public bool OnNextPage() => false;
        public bool OnPreview() { Schedule(); return true; }
        public void OnWhatsNew() { }
        public void OnUndo() { }
        public void OnRedo() { }
        public bool OnTabClicked(int id) => true;
        public void OnGroupExpand(int id, bool expanded) { }
        public void OnGroupCheck(int id, bool check) { }

        public void OnCheckboxCheck(int id, bool check)
        {
            if (id == (int)Id.PreviewCheck) { _showPreview = check; if (!check) { _preview.Clear(); _doc.GraphicsRedraw2(); } else Schedule(); return; }
            if (id == (int)Id.ReuseCurves) { _reuseOn = check; Schedule(); return; }
            if (id == (int)Id.TieIslands) _tieOn = check;
            Changed();
        }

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
                _touched = true;
                Fill(o);
                Schedule();
                return;
            }
            Changed();
        }

        public void OnListboxSelectionChanged(int id, int item) { }

        public void OnSelectionboxFocusChanged(int id) { }

        public void OnSelectionboxListChanged(int id, int count)
        {
            // a new face: forget which earlier Lighten we started from
            if (id == (int)Id.Faces) _loadedFrom = null;
            // Clicks in the model go to the ACTIVE selection box, through its filter, and Rib sketch only takes
            // sketches: after a sketch is picked, a click on a face was filtered out ("ignored"). With no face picked
            // yet, hand the focus back to Faces so the next click on a face lands there.
            if (id == (int)Id.RibSketch && count > 0 && _faces.ItemCount == 0) _faces.SetSelectionFocus();
            Schedule();
        }

        public void OnSelectionboxCalloutCreated(int id) { }
        public void OnSelectionboxCalloutDestroyed(int id) { }

        public bool OnSubmitSelection(int id, object selection, int selType, ref string itemText)
        {
            // only flat faces can be lightened: say so, rather than silently ignoring the click
            if (id == (int)Id.Faces && selType == (int)swSelectType_e.swSelFACES && selection is Face2 f && Frame.PlaneOf(f) == null)
            {
                SetResult("Only flat faces can be lightened: that face is curved. Pick a flat face (or the whole part).");
                return false;
            }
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
