using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FrcInsert.Core;

namespace FrcInsert.UI
{
    /// <summary>
    /// Part page: ← + title, large preview, one row per option, footer with ♥ ↺ ⋯ and a red [+ Insert]
    /// ([⟳ Replace] in edit mode, after ✎ loaded a selected component). Esc goes back; Enter in a number box inserts.
    /// Owns the user's current selection for the part; raises events for the task pane to act on.
    /// </summary>
    public sealed class PartDetailView : UserControl
    {
        readonly Label _title = new Label { UseMnemonic = false, AutoEllipsis = true, Font = Theme.UiTitle, TextAlign = ContentAlignment.MiddleLeft };
        readonly GlyphButton _close = new GlyphButton(Glyphs.Back);
        readonly Panel _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly PreviewBox _preview = new PreviewBox();
        readonly TableLayoutPanel _params = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        readonly Label _meta = new Label { UseMnemonic = false, AutoSize = false, Font = Theme.UiSmall };
        readonly Panel _header = new Panel { Dock = DockStyle.Top, Height = 46 };
        readonly Panel _footer = new Panel { Dock = DockStyle.Bottom, Height = 58 };
        readonly GlyphButton _fav = new GlyphButton(Glyphs.Heart);
        readonly GlyphButton _reset = new GlyphButton(Glyphs.Reset);
        readonly GlyphButton _more = new GlyphButton(Glyphs.More);
        readonly GlyphButton _insert = new GlyphButton(Glyphs.Add, "Insert", ButtonKind.Primary);
        readonly ToolTip _tips = new ToolTip();
        bool _updating, _editMode, _mateChosen;
        OptionPicker _matePicker;
        const string NoMate = "Don't mate";

        /// <summary>Connector to snap onto the assembly's selected coordinate system, or null.</summary>
        public string MateBy => _matePicker?.SelectedItem is string s && s != NoMate ? s : null;

        /// <summary>The student picked a connector in Mate by themselves (so a "select a coordinate system" tip is useful).</summary>
        public bool MateChosen => _mateChosen && MateBy != null;

        /// <summary>
        /// Editing a component loaded from the assembly (✎): the main button replaces it instead of adding a copy;
        /// Insert moves into ⋯.
        /// </summary>
        public bool EditMode
        {
            get => _editMode;
            set
            {
                _editMode = value;
                _insert.Glyph = value ? Glyphs.Refresh : Glyphs.Add;
                _tips.Name(_insert, value ? "Replace the selected component with these options" : "Insert into the active part or assembly");
                LayoutFooter();
            }
        }

        string MainLabel => _editMode ? "Replace" : "Insert";

        public CatalogPart Part { get; private set; }
        public Dictionary<string, string> Selection { get; private set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Func<CatalogPart, bool> IsFavorite;

        public event Action Closed, InsertClicked, FavoriteClicked, SelectionChanged;
        public event Action<Point> MoreClicked;

        public PartDetailView()
        {
            DoubleBuffered = true;
            Font = Theme.Ui;

            _header.Controls.Add(_title);
            _header.Controls.Add(_close);
            _header.Resize += (s, e) => LayoutHeader();
            _header.Paint += (s, e) => { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1); };

            _params.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _params.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            // scroll up and down only: the rows always fit the width, but the vertical bar appearing used to bring a sideways one
            _body.AutoScroll = false;
            _body.HorizontalScroll.Maximum = 0;
            _body.HorizontalScroll.Enabled = _body.HorizontalScroll.Visible = false;
            _body.AutoScroll = true;
            _body.Controls.Add(_preview);
            _body.Controls.Add(_params);
            _body.Controls.Add(_meta);
            _body.Resize += (s, e) => LayoutBody();
            _params.SizeChanged += (s, e) => LayoutBody();

            _footer.Controls.AddRange(new Control[] { _fav, _reset, _more, _insert });
            _footer.Resize += (s, e) => LayoutFooter();
            _footer.Paint += (s, e) => { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, 0, _footer.Width, 0); };
            _insert.Size = new Size(118, 34);
            _fav.GlyphColor = () => Part != null && IsFavorite?.Invoke(Part) == true ? Theme.Current.Heart : Theme.Current.Text;

            Controls.Add(_body);
            Controls.Add(_footer);
            Controls.Add(_header);

            _close.Click += (s, e) => Closed?.Invoke();
            _insert.Click += (s, e) => InsertClicked?.Invoke();
            _fav.Click += (s, e) => { FavoriteClicked?.Invoke(); UpdateFav(); };
            _reset.Click += (s, e) => { if (Part != null) Show(Part, null); SelectionChanged?.Invoke(); };
            _more.Click += (s, e) => MoreClicked?.Invoke(_more.PointToScreen(new Point(0, _more.Height)));
            _tips.Name(_close, "Back to the list (Esc)");
            _tips.Name(_reset, "Reset options to defaults");
            _tips.Name(_more, "More actions");
            _tips.Name(_insert, "Insert into the active part or assembly");

            Theme.Changed += ApplyTheme;
            ApplyTheme();
        }

        public bool InsertEnabled { get => _insert.Enabled; set => _insert.Enabled = value; }
        public Image Preview { get => _preview.Image; set => _preview.Image = value; }

        void ApplyTheme()
        {
            var t = Theme.Current;
            BackColor = _body.BackColor = _params.BackColor = t.Bg;
            _header.BackColor = _footer.BackColor = t.Bg;
            _title.BackColor = t.Bg;
            _title.ForeColor = t.Text;
            _meta.ForeColor = t.Muted;
            _meta.BackColor = t.Bg;
            foreach (Control c in _params.Controls)
            {
                if (c is Label l) { l.ForeColor = t.Text; l.BackColor = t.Bg; }
            }
            Invalidate(true);
        }

        void LayoutHeader()
        {
            // ← on the left, like the folder rows' back row
            _close.Bounds = new Rectangle(6, 8, 30, 30);
            _title.Bounds = new Rectangle(40, 0, Math.Max(20, _header.Width - 48), _header.Height);
        }

        void LayoutFooter() => FooterLayout.Arrange(_footer, new[] { _fav, _reset, _more }, _insert, MainLabel);

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && Visible) { Closed?.Invoke(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void LayoutBody()
        {
            var w = _body.ClientSize.Width - 20;
            if (w < 40) return;
            var previewH = Math.Max(120, Math.Min(240, (int)(w * 0.55)));
            _preview.Bounds = new Rectangle(10, 10 - _body.VerticalScroll.Value, w, previewH);
            _params.Location = new Point(6, _preview.Bottom + 10);
            _params.Width = w + 4;
            foreach (Control c in _params.Controls)
                if (!(c is Label) && !(c is ThemedCheck)) c.Width = Math.Max(60, w - _params.GetColumnWidths()[0] - 12);
            _meta.Bounds = new Rectangle(10, _params.Bottom + 6, w, 36);
        }

        void UpdateFav()
        {
            var fav = Part != null && IsFavorite?.Invoke(Part) == true;
            _fav.Glyph = fav ? Glyphs.HeartFill : Glyphs.Heart;
            _tips.Name(_fav, fav ? "Remove from favourites" : "Add to favourites");
        }

        /// <summary>Shows a part; <paramref name="values"/> pre-fills options (e.g. from a selected component).</summary>
        public void Show(CatalogPart part, IDictionary<string, string> values)
        {
            Part = part;
            Selection = VariantResolver.DefaultSelection(part);
            if (values != null)
            {
                var v = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
                part.Upgrade(v);                                   // a component inserted by an earlier version
                foreach (var kv in v) Selection[kv.Key] = kv.Value;
            }
            if (part.Mode == PartMode.Variants && part.Cut == null && VariantResolver.FindVariant(part, Selection) == null)
                VariantResolver.Reconcile(part, Selection, Selection.Keys.FirstOrDefault() ?? "");

            _title.Text = part.Name;
            UpdateFav();
            BuildParams();
            UpdateMeta();
            _body.AutoScrollPosition = Point.Empty;
            LayoutBody();
        }

        /// <summary>The small line under the options; for stock that is cut to length, also which piece to buy.</summary>
        void UpdateMeta()
        {
            var meta = new List<string>();
            if (!string.IsNullOrEmpty(Part.Vendor)) meta.Add(Part.Vendor);
            if (Part.Properties.TryGetValue("PartNo", out var pn)) meta.Add(pn);
            var cut = Part.Cut?.Describe(Selection);
            meta.Add(cut ?? Part.Category);
            _meta.Text = string.Join("  ·  ", meta);
        }

        void BuildParams()
        {
            _params.SuspendLayout();
            foreach (Control c in _params.Controls.Cast<Control>().ToList()) c.Dispose();
            _params.Controls.Clear();
            _params.RowStyles.Clear();
            _params.RowCount = 0;

            var keys = Part.Parameters.Count > 0 ? Part.Parameters.Select(p => p.Key).ToList() : Selection.Keys.ToList();
            foreach (var key in keys)
            {
                var prm = Part.Parameters.FirstOrDefault(p => VariantResolver.Same(p.Key, key));
                var label = new Label
                {
                    Name = key, Text = prm?.LabelFor?.Invoke(Selection) ?? prm?.Label ?? key, UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left,
                    Margin = new Padding(4, 10, 10, 6), ForeColor = Theme.Current.Text, BackColor = Theme.Current.Bg,
                };
                Control input;
                var options = VariantResolver.ValidOptions(Part, key, Selection);
                if (prm != null && prm.IsNumeric)
                {
                    var box = new InputBox { Margin = new Padding(0, 4, 4, 4), Tag = key };
                    // lengths show in the preferred unit (Settings: metric by default), except screw lengths, which
                    // follow the screw (M3x10 in mm, #10-32 x 0.5 in inches); any unit can be typed: "1in", "25 mm", "1/2\""
                    var keepUnit = Part.Builtin != null && Part.Builtin.StartsWith("screw");
                    var unit = Units.IsLength(prm.Unit) && !keepUnit ? Units.Preferred : prm.Unit ?? "";
                    var current = Selection.TryGetValue(key, out var v) ? v : "";
                    // only the box shows the converted value: the selection keeps the value as it was, so the
                    // configuration (named in the parameter's unit) doesn't depend on Settings › Default units
                    if (VariantResolver.TryParamNumber(prm, current, out var native, out var shownV, out var shownU) && Units.IsLength(prm.Unit))
                        current = Units.Format(Units.Convert(shownV, shownU, unit), unit);
                    else if (current.Length > 0 && !string.IsNullOrEmpty(unit)) current += " " + unit;
                    box.Box.Text = current;
                    box.Box.TextChanged += (s, e) =>
                    {
                        var raw = box.Box.Text.Trim();
                        // one value in one unit ("1in + 5" in a mm box is 30.4 mm), the same reading the preview, the
                        // insert and the tidy on leaving the box use
                        var single = Units.Normalise(raw, unit) ?? Units.NormaliseNumber(raw, unit);
                        if (single != null) raw = single;
                        // a bare number is in the unit the box shows
                        else if (raw.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(raw, "[A-Za-z\"'′″°]") && !string.IsNullOrEmpty(unit))
                            raw += " " + unit;
                        Selection[key] = raw;
                        if (Part.Cut != null) UpdateMeta();
                        if (!_updating) SelectionChanged?.Invoke();   // the preview follows as you type
                    };
                    box.Box.KeyDown += (s, e) =>
                    {
                        if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
                        e.Handled = e.SuppressKeyPress = true;   // no beep
                        Tidy();                                  // "19*2" shows as 38 mm
                        InsertClicked?.Invoke();
                    };
                    void Tidy()
                    {
                        // tidy what was typed into the box's unit: "1in" in a mm box becomes "25.4 mm"
                        // (from the box, not the selection: an untouched box shows "152.4 mm" for a selection of "6" inches)
                        if (Units.IsLength(unit) && Units.TryParse(box.Box.Text, unit, out var tv, out var tu))
                        {
                            var tidy = Units.Format(Units.Convert(tv, tu, unit), unit);
                            if (tidy != box.Box.Text.Trim())
                            {
                                // the box rounds for showing (5/16 in is 7.938 mm); the part keeps exactly what was typed
                                var exact = Selection.TryGetValue(key, out var x) ? x : tidy;
                                box.Box.Text = tidy;
                                Selection[key] = exact;
                            }
                        }
                        else if (Units.NormaliseNumber(box.Box.Text, unit) is string number && number != box.Box.Text.Trim())
                            box.Box.Text = number;
                        SelectionChanged?.Invoke();
                    }
                    box.Box.Leave += (s, e) => Tidy();
                    if (prm.Suggest != null)
                    {
                        box.Suggest = () => prm.Suggest(Selection);
                        box.Picked += Tidy;
                    }
                    string R(double x) => Units.IsLength(prm.Unit) ? Units.Format(Units.Convert(x, prm.Unit, unit), unit) : $"{VariantResolver.FormatNumber(x)} {unit}";
                    _tips.Name(box.Box, (prm.Min.HasValue || prm.Max.HasValue
                        ? $"{R(prm.Min ?? 0)} to {(prm.Max.HasValue ? R(prm.Max.Value) : "∞")}" : unit) +
                        (Units.IsLength(unit) ? (prm.Suggest != null ? "\nType any value, or pick a common one from the list" : "") +
                        "\nType any unit: 25 mm, 1 in, 1/2\", 2.5 cm" : "") +
                        "\nSums work too: 19*2, (100 - 6)/2" + (Units.IsLength(unit) ? ", 1in + 5mm" : ""));
                    input = box;
                }
                else if (IsBoolean(prm, options))
                {
                    var check = new ThemedCheck { Margin = new Padding(0, 7, 4, 4), Tag = key, Anchor = AnchorStyles.Left };
                    check.Checked = Selection.TryGetValue(key, out var v) && v.Equals("true", StringComparison.OrdinalIgnoreCase);
                    check.CheckedChanged += (s, e) => OnOptionChanged(key, check.Checked ? "true" : "false");
                    input = check;
                }
                else
                {
                    var picker = new OptionPicker { Margin = new Padding(0, 4, 4, 4), Tag = key };
                    picker.SelectedIndexChanged += (s, e) => { if (!_updating) OnOptionChanged(key, picker.SelectedItem); };
                    input = picker;
                }
                (input is InputBox b ? b.Box : input).AccessibleName = label.Text;
                _params.RowCount++;
                _params.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _params.Controls.Add(label, 0, _params.RowCount - 1);
                _params.Controls.Add(input, 1, _params.RowCount - 1);
            }

            // mate connectors -> coordinate systems: pick which one snaps onto the assembly's selection
            _matePicker = null;
            var connectors = Part.ConnectorNames;
            if (connectors.Count > 0)
            {
                _matePicker = new OptionPicker { Margin = new Padding(0, 4, 4, 4) };
                _matePicker.SetItems(connectors.Concat(new[] { NoMate }));
                _matePicker.SelectedIndex = 0;
                _matePicker.AccessibleName = "Mate by";
                _mateChosen = false;
                _matePicker.SelectedIndexChanged += (s, e) => _mateChosen = true;
                _tips.Name(_matePicker, "Select a coordinate system in the assembly, then Insert: this connector snaps onto it");
                _params.RowCount++;
                _params.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _params.Controls.Add(new Label
                {
                    Text = "Mate by", AutoSize = true, Anchor = AnchorStyles.Left,
                    Margin = new Padding(4, 10, 10, 6), ForeColor = Theme.Current.Text, BackColor = Theme.Current.Bg,
                }, 0, _params.RowCount - 1);
                _params.Controls.Add(_matePicker, 1, _params.RowCount - 1);
            }
            _params.ResumeLayout(true);
            RefreshOptions();
        }

        static bool IsBoolean(CatalogParameter prm, List<string> options)
        {
            if (prm?.Type == ParamType.Boolean) return true;
            var all = prm?.Options.Count > 0 ? prm.Options : options;
            return all.Count > 0 && all.Count <= 2 && all.All(o => o.Equals("true", StringComparison.OrdinalIgnoreCase) || o.Equals("false", StringComparison.OrdinalIgnoreCase));
        }

        void OnOptionChanged(string key, string value)
        {
            if (_updating || Part == null || value == null) return;
            Selection[key] = value;
            VariantResolver.Reconcile(Part, Selection, key);
            RefreshOptions();
            SelectionChanged?.Invoke();
        }

        void RefreshOptions()
        {
            _updating = true;
            foreach (var l in _params.Controls.OfType<Label>())
                if (Part.Parameters.FirstOrDefault(p => p.Key == l.Name)?.LabelFor is Func<IDictionary<string, string>, string> labelFor)
                {
                    l.Text = labelFor(Selection);
                    if (_params.Controls.OfType<InputBox>().FirstOrDefault(i => (string)i.Tag == l.Name) is InputBox box) box.Box.AccessibleName = l.Text;
                }
            if (Part.Cut != null) UpdateMeta();
            foreach (Control c in _params.Controls)
            {
                var key = c.Tag as string;
                if (key == null) continue;
                var options = VariantResolver.ValidOptions(Part, key, Selection);
                if (c is OptionPicker picker)
                {
                    picker.SetItems(options);
                    var want = Selection.TryGetValue(key, out var v) ? v : null;
                    var idx = options.FindIndex(o => VariantResolver.Same(o, want));
                    picker.SelectedIndex = idx >= 0 ? idx : (options.Count > 0 ? 0 : -1);
                    if (picker.SelectedItem is string sel) Selection[key] = sel;
                    picker.Invalidate();
                }
                else if (c is ThemedCheck check)
                {
                    var on = Selection.TryGetValue(key, out var v) && v.Equals("true", StringComparison.OrdinalIgnoreCase);
                    check.Checked = on;
                    // only one boolean value exists for this combination: lock it
                    check.Enabled = options.Count > 1;
                    _tips.Name(check, check.Enabled ? null : "Only this value exists for the other options chosen");
                }
            }
            _updating = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Theme.Changed -= ApplyTheme; _tips.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
