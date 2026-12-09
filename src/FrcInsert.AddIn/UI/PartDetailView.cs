using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FrcInsert.Core;

namespace FrcInsert.UI
{
    /// <summary>
    /// Part page: title + ✕, large preview, one row per option, footer with ♥ ↺ ⋯ and an orange [+ Insert].
    /// Owns the user's current selection for the part; raises events for the task pane to act on.
    /// </summary>
    public sealed class PartDetailView : UserControl
    {
        readonly Label _title = new Label { UseMnemonic = false, AutoEllipsis = true, Font = Theme.UiTitle, TextAlign = ContentAlignment.MiddleLeft };
        readonly GlyphButton _close = new GlyphButton(Glyphs.Close);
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
        bool _updating;
        OptionPicker _matePicker;
        const string NoMate = "Don't mate";

        /// <summary>Connector to snap onto the assembly's selected coordinate system, or null.</summary>
        public string MateBy => _matePicker?.SelectedItem is string s && s != NoMate ? s : null;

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
            _tips.SetToolTip(_close, "Back to the list");
            _tips.SetToolTip(_reset, "Reset options to defaults");
            _tips.SetToolTip(_more, "More actions");
            _tips.SetToolTip(_insert, "Insert into the active part or assembly");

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
            _close.Bounds = new Rectangle(_header.Width - 40, 8, 30, 30);
            _title.Bounds = new Rectangle(10, 0, Math.Max(20, _header.Width - 56), _header.Height);
        }

        void LayoutFooter()
        {
            _fav.Location = new Point(8, 14);
            _reset.Location = new Point(42, 14);
            _more.Location = new Point(76, 14);
            _insert.Location = new Point(_footer.Width - _insert.Width - 10, 12);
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
            _tips.SetToolTip(_fav, fav ? "Remove from favourites" : "Add to favourites");
        }

        /// <summary>Shows a part; <paramref name="values"/> pre-fills options (e.g. from a selected component).</summary>
        public void Show(CatalogPart part, IDictionary<string, string> values)
        {
            Part = part;
            Selection = VariantResolver.DefaultSelection(part);
            if (values != null) foreach (var kv in values) Selection[kv.Key] = kv.Value;
            if (part.Mode == PartMode.Variants && VariantResolver.FindVariant(part, Selection) == null)
                VariantResolver.Reconcile(part, Selection, Selection.Keys.FirstOrDefault() ?? "");

            _title.Text = part.Name;
            var meta = new List<string>();
            if (!string.IsNullOrEmpty(part.Vendor)) meta.Add(part.Vendor);
            if (part.Properties.TryGetValue("PartNo", out var pn)) meta.Add(pn);
            meta.Add(part.Category);
            _meta.Text = string.Join("  ·  ", meta);
            UpdateFav();
            BuildParams();
            _body.AutoScrollPosition = Point.Empty;
            LayoutBody();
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
                    Text = prm?.Label ?? key, UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left,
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
                    if (VariantResolver.TryParamNumber(prm, current, out var native, out var shownV, out var shownU) && Units.IsLength(prm.Unit))
                    {
                        var inUnit = Units.Convert(shownV, shownU, unit);
                        current = Units.Format(inUnit, unit);
                        Selection[key] = current;
                    }
                    else if (current.Length > 0 && !string.IsNullOrEmpty(unit)) current += " " + unit;
                    box.Box.Text = current;
                    box.Box.TextChanged += (s, e) =>
                    {
                        var raw = box.Box.Text.Trim();
                        // a bare number is in the unit the box shows
                        if (raw.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(raw, "[A-Za-z\"'′″°]") && !string.IsNullOrEmpty(unit))
                            raw += " " + unit;
                        Selection[key] = raw;
                        if (!_updating) SelectionChanged?.Invoke();   // the preview follows as you type
                    };
                    box.Box.Leave += (s, e) =>
                    {
                        // tidy what was typed into the box's unit: "1in" in a mm box becomes "25.4 mm"
                        if (Units.IsLength(unit) && Units.TryParse(Selection.TryGetValue(key, out var typed) ? typed : "", unit, out var tv, out var tu))
                        {
                            var tidy = Units.Format(Units.Convert(tv, tu, unit), unit);
                            if (tidy != box.Box.Text.Trim()) { box.Box.Text = tidy; Selection[key] = tidy; }
                        }
                        SelectionChanged?.Invoke();
                    };
                    string R(double x) => Units.IsLength(prm.Unit) ? Units.Format(Units.Convert(x, prm.Unit, unit), unit) : $"{VariantResolver.FormatNumber(x)} {unit}";
                    _tips.SetToolTip(box.Box, (prm.Min.HasValue || prm.Max.HasValue
                        ? $"{R(prm.Min ?? 0)} to {(prm.Max.HasValue ? R(prm.Max.Value) : "∞")}" : unit) +
                        (Units.IsLength(unit) ? "\nType any unit: 25 mm, 1 in, 1/2\", 2.5 cm" : ""));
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
                _tips.SetToolTip(_matePicker, "Select a coordinate system in the assembly, then Insert: this connector snaps onto it");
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
