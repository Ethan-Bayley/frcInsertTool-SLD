using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FrcInsert.Core;

namespace FrcInsert.UI
{
    /// <summary>
    /// Bearing builder: type a code (6205ZZ, F608-2RS, FR8ZZ-HEX, 1611-0514-0008) or pick a standard bearing,
    /// or edit the dimensions. Code and dimensions stay in sync both ways.
    /// </summary>
    public sealed class BearingView : UserControl
    {
        readonly Panel _header = new Panel { Dock = DockStyle.Top, Height = 46 };
        readonly Label _title = new Label { UseMnemonic = false, Text = "Bearing builder", Font = Theme.UiTitle, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly GlyphButton _close = new GlyphButton(Glyphs.Back);
        readonly Panel _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly BearingPreview _preview = new BearingPreview();
        readonly TableLayoutPanel _grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        readonly Panel _footer = new Panel { Dock = DockStyle.Bottom, Height = 58 };
        readonly GlyphButton _fav = new GlyphButton(Glyphs.Heart);
        readonly GlyphButton _reset = new GlyphButton(Glyphs.Reset);
        readonly GlyphButton _more = new GlyphButton(Glyphs.More);
        readonly GlyphButton _insert = new GlyphButton(Glyphs.Add, "Insert", ButtonKind.Primary) { Size = new Size(118, 34) };
        readonly ToolTip _tips = new ToolTip();

        // inputs
        readonly InputBox _code = new InputBox(null, "e.g. 6205ZZ, F608-2RS, FR8ZZ-HEX");
        readonly GlyphButton _pick = new GlyphButton(Glyphs.Library);
        readonly Label _status = new Label { AutoSize = false, Height = 48, Font = Theme.UiSmall };
        readonly OptionPicker _units = new OptionPicker();
        readonly OptionPicker _bore = new OptionPicker();
        readonly InputBox _id = new InputBox(), _od = new InputBox(), _width = new InputBox(), _fod = new InputBox(), _fw = new InputBox();
        readonly ThemedCheck _flanged = new ThemedCheck();
        readonly OptionPicker _seal = new OptionPicker();
        readonly OptionPicker _mate = new OptionPicker();
        Label _idLabel;

        static readonly string[] SealLabels = { "Open", "Z (one shield)", "ZZ (two shields)", "RS (one seal)", "2RS (two seals)" };
        const string NoMate = "Don't mate";

        BearingSpec _spec = new BearingSpec();
        bool _updating, _statusError, _statusOk, _editMode, _mateChosen;
        readonly Timer _codeTimer = new Timer { Interval = 450 };

        public CatalogPart Part { get; private set; }
        public Func<CatalogPart, bool> IsFavorite;
        public event Action Closed, InsertClicked, FavoriteClicked;
        public event Action<Point> MoreClicked;

        bool Inch => _units.SelectedItem == "in";
        public string MateBy => _mate.SelectedItem is string s && s != NoMate ? s : null;

        /// <summary>The student picked a connector in Mate by themselves.</summary>
        public bool MateChosen => _mateChosen && MateBy != null;

        /// <summary>Editing a bearing loaded from the assembly (✎): the main button replaces it; Insert moves into ⋯.</summary>
        public bool EditMode
        {
            get => _editMode;
            set
            {
                _editMode = value;
                _insert.Glyph = value ? Glyphs.Refresh : Glyphs.Add;
                _tips.Name(_insert, value ? "Replace the selected component with this bearing" : "Insert into the active part or assembly");
                LayoutFooter();
            }
        }

        void LayoutFooter() => FooterLayout.Arrange(_footer, new[] { _fav, _reset, _more }, _insert, _editMode ? "Replace" : "Insert");

        public BearingView()
        {
            DoubleBuffered = true;
            Font = Theme.Ui;

            _header.Controls.Add(_title);
            _header.Controls.Add(_close);
            _header.Resize += (s, e) =>
            {
                _close.Bounds = new Rectangle(6, 8, 30, 30);
                _title.Bounds = new Rectangle(40, 0, Math.Max(20, _header.Width - 48), _header.Height);
            };
            _header.Paint += (s, e) => { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1); };

            _units.SetItems(new[] { "mm", "in" });
            _bore.SetItems(new[] { "Round", "Hex" });
            _seal.SetItems(SealLabels);
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var codeRow = new TableLayoutPanel { ColumnCount = 2, Height = 36, Margin = new Padding(0, 4, 4, 0), Dock = DockStyle.Fill };
            codeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            codeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            _code.Dock = DockStyle.Fill;
            codeRow.Controls.Add(_code, 0, 0);
            codeRow.Controls.Add(_pick, 1, 0);
            _code.Box.AccessibleName = "Bearing code";
            AddRow("Code", codeRow);
            AddRow("", _status);
            AddRow("Units", _units);
            AddRow("Bore", _bore);
            _idLabel = AddRow("Bore size", _id);
            AddRow("Outer diameter", _od);
            AddRow("Width", _width);
            AddRow("Flanged", _flanged);
            AddRow("Flange diameter", _fod);
            AddRow("Flange width", _fw);
            AddRow("Seal / shield", _seal);
            AddRow("Mate by", _mate);

            _body.Controls.Add(_preview);
            _body.Controls.Add(_grid);
            _body.Resize += (s, e) => LayoutBody();
            _grid.SizeChanged += (s, e) => LayoutBody();

            _footer.Controls.AddRange(new Control[] { _fav, _reset, _more, _insert });
            _footer.Resize += (s, e) => LayoutFooter();
            _footer.Paint += (s, e) => { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, 0, _footer.Width, 0); };
            _fav.GlyphColor = () => Part != null && IsFavorite?.Invoke(Part) == true ? Theme.Current.Heart : Theme.Current.Text;

            Controls.Add(_body);
            Controls.Add(_footer);
            Controls.Add(_header);

            _tips.Name(_close, "Back to the list (Esc)");
            _tips.Name(_pick, "Pick a standard bearing");
            _tips.Name(_reset, "Back to a 608ZZ");
            _tips.Name(_insert, "Insert into the active part or assembly");
            _tips.Name(_mate, "Select a coordinate system in the assembly first, then Insert: the bearing's face snaps onto it");

            // events
            _close.Click += (s, e) => Closed?.Invoke();
            _insert.Click += (s, e) => InsertClicked?.Invoke();
            _fav.Click += (s, e) => { FavoriteClicked?.Invoke(); UpdateFav(); };
            _more.Click += (s, e) => MoreClicked?.Invoke(_more.PointToScreen(new Point(0, _more.Height)));
            _reset.Click += (s, e) => ApplyCode("608ZZ");
            _pick.Click += (s, e) => ShowStandardMenu();
            _codeTimer.Tick += (s, e) => { _codeTimer.Stop(); ApplyCode(_code.Text, quiet: true); };
            _code.Box.TextChanged += (s, e) => { if (_updating) return; _codeTimer.Stop(); _codeTimer.Start(); };
            _code.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { _codeTimer.Stop(); ApplyCode(_code.Text); e.SuppressKeyPress = true; } };
            _code.Box.Leave += (s, e) =>
            {
                if (_codeTimer.Enabled) { _codeTimer.Stop(); ApplyCode(_code.Text); return; }
                // tidy what was typed ("608zz" -> "608ZZ") without touching sizes edited since
                var m = Bearings.Parse(_code.Text);
                if (m != null && m.Code != _code.Text.Trim()) { _updating = true; _code.Text = m.Code; _updating = false; }
            };
            _mate.SelectedIndexChanged += (s, e) => { if (!_updating) _mateChosen = true; };
            _units.SelectedIndexChanged += (s, e) => { if (!_updating) ShowSpec(); };
            _bore.SelectedIndexChanged += (s, e) => { if (_updating) return; _spec.Shape = _bore.SelectedItem == "Hex" ? BoreShape.Hex : BoreShape.Round; Rematch(); };
            _seal.SelectedIndexChanged += (s, e) => { if (_updating) return; _spec.Seal = (Seal)Math.Max(0, _seal.SelectedIndex); Rematch(); };
            _flanged.CheckedChanged += (s, e) => { if (!_updating) OnFlangedChanged(); };
            foreach (var box in new[] { _id, _od, _width, _fod, _fw })
            {
                box.Box.TextChanged += (s, e) => { if (!_updating) OnDimensionTyped(); };
                box.Box.KeyDown += (s, e) =>
                {
                    if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
                    e.Handled = e.SuppressKeyPress = true;
                    Tidy();
                    InsertClicked?.Invoke();
                };
                box.Box.Leave += (s, e) => Tidy();
                // "4*2" shows as 8, "1in" in a mm box as 25.4 (already read into the bearing as it was typed)
                void Tidy()
                {
                    var unit = Inch ? "in" : "mm";
                    if (!Units.TryParse(box.Text, unit, out var v, out var u)) return;
                    var tidy = Units.Convert(v, u, unit).ToString(Inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);
                    if (tidy == box.Text.Trim()) return;
                    var was = _updating;
                    _updating = true;
                    box.Text = tidy;
                    _updating = was;
                }
            }

            Theme.Changed += ApplyTheme;
            ApplyTheme();
        }

        Label AddRow(string label, Control input)
        {
            var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 10, 10, 4) };
            if (!(input is ThemedCheck)) input.Margin = input.Margin == Padding.Empty || input is InputBox || input is OptionPicker ? new Padding(0, 4, 4, 4) : input.Margin;
            (input is InputBox b ? b.Box : input).AccessibleName = label;
            _grid.RowCount++;
            _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _grid.Controls.Add(l, 0, _grid.RowCount - 1);
            _grid.Controls.Add(input, 1, _grid.RowCount - 1);
            return l;
        }

        void LayoutBody()
        {
            var w = _body.ClientSize.Width - 20;
            if (w < 40) return;
            _preview.Bounds = new Rectangle(10, 10 - _body.VerticalScroll.Value, w, Math.Max(120, Math.Min(200, (int)(w * 0.48))));
            _grid.Location = new Point(6, _preview.Bottom + 8);
            _grid.Width = w + 4;
            var inputWidth = Math.Max(60, w - _grid.GetColumnWidths()[0] - 12);
            foreach (Control c in _grid.Controls)
                if (_grid.GetColumn(c) == 1 && !(c is ThemedCheck)) c.Width = inputWidth;
        }

        void ApplyTheme()
        {
            var t = Theme.Current;
            BackColor = _body.BackColor = _grid.BackColor = _header.BackColor = _footer.BackColor = t.Bg;
            _title.BackColor = t.Bg; _title.ForeColor = t.Text;
            foreach (Control c in _grid.Controls)
            {
                if (c is Label l && c != _status) { l.ForeColor = t.Text; l.BackColor = t.Bg; }
                if (c is TableLayoutPanel p) p.BackColor = t.Bg;
            }
            _status.BackColor = t.Bg;
            _status.ForeColor = _statusError ? t.Error : _statusOk ? t.Success : t.Muted;
            Invalidate(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && Visible) { Closed?.Invoke(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void UpdateFav()
        {
            var fav = Part != null && IsFavorite?.Invoke(Part) == true;
            _fav.Glyph = fav ? Glyphs.HeartFill : Glyphs.Heart;
        }

        // ================================================================== public
        /// <summary>Opens the builder. <paramref name="values"/> (a stored selection) pre-fills it.</summary>
        public void Show(CatalogPart part, IDictionary<string, string> values)
        {
            Part = part;
            _updating = true;
            _mate.SetItems(part.ConnectorNames.Concat(new[] { NoMate }));
            _mate.SelectedIndex = 0;
            _updating = false;
            _mateChosen = false;
            UpdateFav();
            if (values != null && values.Count > 0)
            {
                _spec = Bearings.FromSelection(values);
                var code = values.TryGetValue("Code", out var c) ? c : "";
                var parsed = Bearings.Parse(code);
                SetUnits(parsed?.Entry?.Inch == true);
                ShowSpec(code);
                Rematch();
            }
            else ApplyCode("608ZZ");
            _body.AutoScrollPosition = Point.Empty;
            LayoutBody();
        }

        public BearingSpec Spec => _spec.Clone();
        public string Code => _code.Text.Trim();

        /// <summary>Validates and returns the selection for inserting, or null (status shows why).</summary>
        public Dictionary<string, string> SelectionForInsert()
        {
            // a code typed less than a moment ago hasn't filled in the sizes yet (the box waits for a pause in typing)
            if (_codeTimer.Enabled) { _codeTimer.Stop(); ApplyCode(_code.Text, quiet: true); }
            ReadDimensions();
            var problem = Bearings.Validate(_spec);
            if (problem != null) { SetStatus(problem, true); return null; }
            // the code names the configuration and part number: only keep it if it really is these sizes
            return Bearings.ToSelection(_spec, Bearings.CodeFor(Code, _spec));
        }

        public bool InsertEnabled { get => _insert.Enabled; set => _insert.Enabled = value; }

        // ================================================================== sync
        /// <summary>Code typed or picked → fill in the dimensions.</summary>
        void ApplyCode(string code, bool quiet = false)
        {
            var m = Bearings.Parse(code);
            if (m == null)
            {
                if (!string.IsNullOrWhiteSpace(code) && !quiet) SetStatus($"'{code.Trim()}' isn't a bearing code I know. Enter the sizes instead.", true);
                else if (!string.IsNullOrWhiteSpace(code)) SetStatus("Unknown code; keep typing or enter the sizes.", true);
                return;
            }
            _spec = m.Spec;
            SetUnits(m.Entry?.Inch == true);
            // while typing, leave the code box alone (rewriting it moved the caret to the start); Enter, leaving the
            // box or picking a bearing tidies it
            ShowSpec(quiet ? null : m.Code);
            SetStatus("✓ " + m.Message, false);
        }

        /// <summary>A dimension was typed → find the matching standard code.</summary>
        void OnDimensionTyped()
        {
            ReadDimensions();
            _preview.Spec = _spec;
            Rematch();
        }

        void OnFlangedChanged()
        {
            ReadDimensions();
            _spec.Flanged = _flanged.Checked;
            if (_spec.Flanged)
            {
                // fill in the standard flange for this size when there is one
                var m = Bearings.Match(_spec);
                var std = m.Entry != null ? Bearings.Parse(m.Code) : null;
                if (std?.Spec.Flanged == true) { _spec.FlangeOD = std.Spec.FlangeOD; _spec.FlangeWidth = std.Spec.FlangeWidth; }
                else if (_spec.FlangeOD <= _spec.OD) { _spec.FlangeOD = Bearings.EstimateFlangeOD(_spec.OD); _spec.FlangeWidth = Bearings.EstimateFlangeWidth(_spec.Width); }
            }
            ShowSpec(_code.Text);
            Rematch();
        }

        void Rematch()
        {
            var m = Bearings.Match(_spec);
            _updating = true;
            _code.Text = m.Code;
            _updating = false;
            _preview.Spec = _spec;
            SetStatus(m.Entry != null ? "✓ " + m.Message : m.Message, false);
        }

        void ReadDimensions()
        {
            double Read(InputBox b, double fallback)
            {
                // any unit can be typed ("1in", "25.4 mm", "1/2\""); a bare number is in the builder's mm/in setting
                if (!Units.TryParse(b.Text, Inch ? "in" : "mm", out var v, out var u)) return fallback;
                return Units.Convert(v, u, "mm");
            }
            _spec.Bore = Read(_id, _spec.Bore);
            _spec.OD = Read(_od, _spec.OD);
            _spec.Width = Read(_width, _spec.Width);
            _spec.FlangeOD = Read(_fod, _spec.FlangeOD);
            _spec.FlangeWidth = Read(_fw, _spec.FlangeWidth);
            _spec.Flanged = _flanged.Checked;
            _spec.Shape = _bore.SelectedItem == "Hex" ? BoreShape.Hex : BoreShape.Round;
            _spec.Seal = (Seal)Math.Max(0, _seal.SelectedIndex);
        }

        void SetUnits(bool inch)
        {
            _updating = true;
            _units.SelectedIndex = inch ? 1 : 0;
            _updating = false;
        }

        void ShowSpec(string code = null)
        {
            _updating = true;
            string F(double mm) => Inch ? (mm / 25.4).ToString("0.####", CultureInfo.InvariantCulture)
                                        : mm.ToString("0.###", CultureInfo.InvariantCulture);
            if (code != null) _code.Text = code;
            _id.Text = F(_spec.Bore); _od.Text = F(_spec.OD); _width.Text = F(_spec.Width);
            _fod.Text = F(_spec.FlangeOD); _fw.Text = F(_spec.FlangeWidth);
            _flanged.Checked = _spec.Flanged;
            _fod.Enabled = _fw.Enabled = _spec.Flanged;
            _bore.SelectedIndex = _spec.Shape == BoreShape.Hex ? 1 : 0;
            _seal.SelectedIndex = (int)_spec.Seal;
            _idLabel.Text = _spec.Shape == BoreShape.Hex ? "Hex (across flats)" : "Bore size";
            var unit = Inch ? "in" : "mm";
            foreach (var b in new[] { _id, _od, _width, _fod, _fw }) b.Cue = unit;
            _preview.Spec = _spec;
            _preview.Inch = Inch;
            _updating = false;
        }

        void SetStatus(string text, bool error)
        {
            _statusError = error;
            _statusOk = !error && text.StartsWith("✓");
            _status.Text = text;
            _status.ForeColor = error ? Theme.Current.Error : _statusOk ? Theme.Current.Success : Theme.Current.Muted;
        }

        void ShowStandardMenu()
        {
            var menu = MenuRenderer.NewMenu();
            foreach (var family in Bearings.All.GroupBy(b => b.Family))
            {
                var sub = new ToolStripMenuItem(family.Key);
                foreach (var e in family)
                {
                    var flanged = e.AlwaysFlanged;
                    var code = e.FixedCode ? e.Code : e.Code + "ZZ" + (e.Shape == BoreShape.Hex ? "-HEX" : "");
                    var label = $"{(e.Name != null && e.Shape == BoreShape.Hex ? e.Name : code)}   {e.Describe(e.Inch)}{(flanged ? ", flanged" : "")}";
                    var item = new ToolStripMenuItem(label);
                    item.Click += (s, a) => ApplyCode(code);
                    sub.DropDownItems.Add(item);
                }
                menu.Items.Add(sub);
            }
            menu.Show(_pick, new Point(_pick.Width - menu.PreferredSize.Width, _pick.Height));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Theme.Changed -= ApplyTheme; _codeTimer.Dispose(); _tips.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>Live drawing of the bearing: front view and a half section, with key sizes.</summary>
    public sealed class BearingPreview : Control
    {
        BearingSpec _spec = new BearingSpec { Bore = 8, OD = 22, Width = 7, FlangeOD = 25, FlangeWidth = 1.5 };
        bool _inch;
        public BearingSpec Spec { get => _spec; set { _spec = value?.Clone() ?? _spec; Invalidate(); } }
        public bool Inch { get => _inch; set { _inch = value; Invalidate(); } }

        public BearingPreview()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? t.Bg);
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6))
            using (var b = new SolidBrush(t.Header)) g.FillPath(b, path);
            Draw(g, new Rectangle(0, 0, Width, Height), _spec, t, labels: true, inch: _inch);
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6))
            using (var p = new Pen(t.Border)) g.DrawPath(p, path);
        }

        /// <summary>Draws front view (left) + section (right). Also used for the list thumbnail.</summary>
        public static void Draw(Graphics g, Rectangle area, BearingSpec s, Theme t, bool labels, bool inch)
        {
            if (s.OD <= 0) return;
            var outer = s.Flanged ? Math.Max(s.FlangeOD, s.OD) : s.OD;
            var pad = labels ? 22 : 4;
            var frontBox = new RectangleF(area.X + pad, area.Y + pad, area.Width * 0.55f - pad * 1.5f, area.Height - pad * 2);
            var scale = Math.Min(frontBox.Width, frontBox.Height) / (float)outer;
            var c = new PointF(frontBox.X + frontBox.Width / 2, frontBox.Y + frontBox.Height / 2);

            var metal = Color.FromArgb(170, 176, 186);
            var dark = Color.FromArgb(120, 126, 136);
            using (var fill = new SolidBrush(metal))
            using (var edge = new Pen(dark, 1.2f))
            using (var hole = new SolidBrush(t.Header))
            using (var groove = new Pen(Color.FromArgb(90, 95, 105), Math.Max(1f, scale * 0.25f)))
            {
                void Circle(Brush b, Pen p, double dia)
                {
                    var r = (float)(dia / 2 * scale);
                    var rect = new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r);
                    if (b != null) g.FillEllipse(b, rect);
                    if (p != null) g.DrawEllipse(p, rect);
                }
                if (s.Flanged) Circle(fill, edge, s.FlangeOD);
                Circle(fill, edge, s.OD);
                Circle(null, groove, s.OD - (s.OD - s.Bore) * 0.22);
                Circle(null, groove, s.Bore + (s.OD - s.Bore) * 0.3);
                if (s.Shape == BoreShape.Hex)
                {
                    var r = (float)(s.Bore / 2 / Math.Cos(Math.PI / 6) * scale);
                    var pts = Enumerable.Range(0, 6).Select(i => new PointF(c.X + r * (float)Math.Cos(Math.PI / 3 * i), c.Y + r * (float)Math.Sin(Math.PI / 3 * i))).ToArray();
                    g.FillPolygon(hole, pts);
                    g.DrawPolygon(edge, pts);
                }
                else Circle(hole, edge, s.Bore);

                // half section on the right: width horizontal, diameter vertical
                if (labels && area.Width > 160)
                {
                    var secBox = new RectangleF(area.X + area.Width * 0.6f, frontBox.Y, area.Width * 0.4f - pad, frontBox.Height);
                    var sx = secBox.X + (secBox.Width - (float)(s.Width * scale)) / 2;
                    float Y(double r) => c.Y - (float)(r * scale);
                    var ringTop = Y(s.OD / 2); var boreTop = Y(s.Bore / 2);
                    var w = (float)(s.Width * scale);
                    g.FillRectangle(fill, sx, ringTop, w, boreTop - ringTop);
                    g.FillRectangle(fill, sx, c.Y + (c.Y - boreTop), w, boreTop - ringTop);
                    g.DrawRectangle(edge, sx, ringTop, w, boreTop - ringTop);
                    g.DrawRectangle(edge, sx, c.Y + (c.Y - boreTop), w, boreTop - ringTop);
                    if (s.Flanged)
                    {
                        var fTop = Y(s.FlangeOD / 2); var fw = (float)(s.FlangeWidth * scale);
                        g.FillRectangle(fill, sx, fTop, fw, ringTop - fTop);
                        g.FillRectangle(fill, sx, c.Y + (c.Y - ringTop), fw, ringTop - fTop);
                        g.DrawRectangle(edge, sx, fTop, fw, ringTop - fTop);
                        g.DrawRectangle(edge, sx, c.Y + (c.Y - ringTop), fw, ringTop - fTop);
                    }
                    using (var axis = new Pen(t.Muted) { DashStyle = DashStyle.Dash })
                        g.DrawLine(axis, sx - 8, c.Y, sx + w + 8, c.Y);
                    string F(double mm) => inch ? (mm / 25.4).ToString("0.###", CultureInfo.InvariantCulture) + "\""
                                                : mm.ToString("0.##", CultureInfo.InvariantCulture);
                    TextRenderer.DrawText(g, $"W {F(s.Width)}", Theme.UiSmall, new Rectangle((int)sx - 30, (int)(c.Y + (c.Y - ringTop)) + 2, (int)w + 60, 16), t.Muted, TextFormatFlags.HorizontalCenter);
                }
                if (labels)
                {
                    string F(double mm) => inch ? (mm / 25.4).ToString("0.###", CultureInfo.InvariantCulture) + "\""
                                                : mm.ToString("0.##", CultureInfo.InvariantCulture) + " mm";
                    var line = $"{(s.Shape == BoreShape.Hex ? "Hex" : "ID")} {F(s.Bore)}   OD {F(s.OD)}" + (s.Flanged ? $"   Flange {F(s.FlangeOD)}" : "");
                    TextRenderer.DrawText(g, line, Theme.UiSmall, new Rectangle(area.X + 8, area.Bottom - 20, area.Width - 16, 16), t.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                }
            }
        }

        /// <summary>Small transparent icon for the part list.</summary>
        public static Bitmap Icon(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                Theme.Prepare(g);
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy; // the bore "hole" paints transparent
                var spec = new BearingSpec { Bore = 8, OD = 22, Width = 7, Flanged = true, FlangeOD = 25, FlangeWidth = 1.5, Shape = BoreShape.Hex };
                var t = new Theme { Header = Color.Transparent, Muted = Color.Gray, Border = Color.Gray };
                Draw(g, new Rectangle(0, 0, (int)(size / 0.55), size), spec, t, labels: false, inch: false);
            }
            return bmp;
        }
    }

    /// <summary>List icon for the screw builders: a socket head cap screw seen from the side.</summary>
    /// <summary>List icon for the shaft builder: a hex bar seen at an angle.</summary>
    public static class ShaftIcon
    {
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                Theme.Prepare(g);
                g.Clear(Color.Transparent);
                var dark = Color.FromArgb(105, 111, 121);
                // a hex prism lying diagonally (bottom-left to top-right), seen slightly from its top-right end.
                // Cross-section vertex k = r (cos t * across + sin t * toward), where "toward" (out of the screen)
                // projects onto the axis, foreshortened, so the near end cap shows as a squashed hexagon.
                float s = size, r = s * 0.15f;
                var axis = new PointF(0.7071f, -0.7071f);          // screen direction of the shaft (up-right)
                var across = new PointF(0.7071f, 0.7071f);         // screen direction across the shaft
                const float fore = 0.55f;                           // how much "toward the viewer" shows along the axis
                var c0 = new PointF(s * 0.22f, s * 0.78f);          // far end
                var c1 = new PointF(s * 0.70f, s * 0.30f);          // near end (cap visible)
                PointF V(PointF c, double t) => new PointF(
                    c.X + r * ((float)Math.Cos(t) * across.X + (float)Math.Sin(t) * fore * axis.X),
                    c.Y + r * ((float)Math.Cos(t) * across.Y + (float)Math.Sin(t) * fore * axis.Y));
                using (var edge = new Pen(dark, Math.Max(1f, s / 56f)))
                {
                    for (var k = 0; k < 6; k++)
                    {
                        double t0 = Math.PI / 6 + k * Math.PI / 3, t1 = t0 + Math.PI / 3, mid = (t0 + t1) / 2;
                        if (Math.Sin(mid) > -0.01) continue;   // faces whose normal points away from the viewer are hidden
                        var shade = (int)(150 + 50 * Math.Cos(mid + 0.6));
                        var quad = new[] { V(c0, t0), V(c0, t1), V(c1, t1), V(c1, t0) };
                        using (var b = new SolidBrush(Color.FromArgb(shade, shade + 6, shade + 16))) g.FillPolygon(b, quad);
                        g.DrawPolygon(edge, quad);
                    }
                    var cap = Enumerable.Range(0, 6).Select(k => V(c1, Math.PI / 6 + k * Math.PI / 3)).ToArray();
                    using (var b = new SolidBrush(Color.FromArgb(205, 211, 221))) g.FillPolygon(b, cap);
                    g.DrawPolygon(edge, cap);
                }
            }
            return bmp;
        }
    }

    /// <summary>List icon for the nut & washer builders: a hex nut face-on with its hole.</summary>
    public static class NutIcon
    {
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                Theme.Prepare(g);
                g.Clear(Color.Transparent);
                float c = size / 2f, r = size * 0.40f, hole = size * 0.17f;
                var hex = Enumerable.Range(0, 6).Select(k => new PointF(c + r * (float)Math.Cos(Math.PI / 3 * k), c + r * (float)Math.Sin(Math.PI / 3 * k))).ToArray();
                using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    path.AddPolygon(hex);
                    path.AddEllipse(c - hole, c - hole, hole * 2, hole * 2);   // even-odd fill leaves the hole open
                    using (var b = new SolidBrush(Color.FromArgb(175, 181, 191))) g.FillPath(b, path);
                    using (var edge = new Pen(Color.FromArgb(105, 111, 121), Math.Max(1f, size / 48f))) g.DrawPath(edge, path);
                }
                using (var chamfer = new Pen(Color.FromArgb(140, 146, 156), Math.Max(1f, size / 64f)))
                    g.DrawEllipse(chamfer, c - r * 0.86f, c - r * 0.86f, r * 1.72f, r * 1.72f);
            }
            return bmp;
        }
    }

    public static class ScrewIcon
    {
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                Theme.Prepare(g);
                g.Clear(Color.Transparent);
                var metal = Color.FromArgb(170, 176, 186);
                var dark = Color.FromArgb(110, 116, 126);
                float cx = size / 2f, headW = size * 0.42f, headH = size * 0.24f, shankW = size * 0.24f, top = size * 0.08f;
                using (var fill = new SolidBrush(metal))
                using (var edge = new Pen(dark, Math.Max(1f, size / 40f)))
                {
                    var head = new RectangleF(cx - headW / 2, top, headW, headH);
                    var shank = new RectangleF(cx - shankW / 2, top + headH, shankW, size * 0.62f);
                    using (var path = Theme.Rounded(head, size * 0.04f)) { g.FillPath(fill, path); g.DrawPath(edge, path); }
                    g.FillRectangle(fill, shank);
                    g.DrawRectangle(edge, shank.X, shank.Y, shank.Width, shank.Height);
                    for (var y = shank.Y + size * 0.08f; y < shank.Bottom - 2; y += size * 0.07f)   // threads
                        g.DrawLine(edge, shank.X, y, shank.Right, y - size * 0.03f);
                }
            }
            return bmp;
        }
    }
}
