using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace FrcInsert.UI
{
    public enum ButtonKind { Ghost, Outline, Primary }

    /// <summary>Flat icon(+text) button drawn with the theme: ghost, outlined accent, or filled accent.</summary>
    public class GlyphButton : Control
    {
        bool _hover, _down, _keyboardFocus;
        string _glyph = "", _label = "";
        public ButtonKind Kind { get; set; } = ButtonKind.Ghost;
        public Func<Color> GlyphColor { get; set; }
        public Font GlyphFontOverride { get; set; }

        public string Glyph { get => _glyph; set { _glyph = value ?? ""; Invalidate(); } }
        public string Label { get => _label; set { _label = value ?? ""; Invalidate(); } }

        public GlyphButton(string glyph, string label = "", ButtonKind kind = ButtonKind.Ghost)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            // reachable with Tab, Enter/Space click it; the focus ring shows only when focus came from the keyboard
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            _glyph = glyph; _label = label; Kind = kind;
            Cursor = Cursors.Hand;
            Size = string.IsNullOrEmpty(label) ? new Size(30, 30) : new Size(TextRenderer.MeasureText(label, Theme.UiBold).Width + 46, 32);
            Margin = new Padding(2);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnEnter(EventArgs e) { _keyboardFocus = MouseButtons == MouseButtons.None; Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { _keyboardFocus = false; Invalidate(); base.OnLeave(e); }
        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || keyData == Keys.Space || base.IsInputKey(keyData);

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new ControlAccessible(this, AccessibleRole.PushButton, "Press", () => OnClick(EventArgs.Empty));

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && e.Modifiers == Keys.None && Enabled)
            {
                e.Handled = e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? t.Bg);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fg;
            using (var path = Theme.Rounded(r, 5))
            {
                switch (Kind)
                {
                    case ButtonKind.Primary:
                        using (var b = new SolidBrush(!Enabled ? t.Border : _hover ? t.AccentHover : t.Accent)) g.FillPath(b, path);
                        fg = Enabled ? t.AccentText : t.Muted;   // white on the light theme's pale grey was unreadable
                        break;
                    case ButtonKind.Outline:
                        if (_hover) using (var b = new SolidBrush(Color.FromArgb(40, t.Accent))) g.FillPath(b, path);
                        using (var p = new Pen(Enabled ? t.Accent : t.Border, 1.2f)) g.DrawPath(p, path);
                        fg = Enabled ? t.Accent : t.Muted;
                        break;
                    default:
                        if (_hover || _down) using (var b = new SolidBrush(t.Hover)) g.FillPath(b, path);
                        fg = Enabled ? t.Text : t.Muted;
                        break;
                }
            }
            if (Focused && _keyboardFocus)
                using (var path = Theme.Rounded(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), 4))
                using (var p = new Pen(Kind == ButtonKind.Primary ? t.AccentText : t.Accent, 1.5f) { DashStyle = DashStyle.Dot })
                    g.DrawPath(p, path);
            var glyphColor = Enabled ? GlyphColor?.Invoke() ?? fg : fg;
            var gf = GlyphFontOverride ?? Theme.Glyph;
            if (string.IsNullOrEmpty(_label))
            {
                Theme.DrawGlyph(g, _glyph, gf, glyphColor, ClientRectangle);
                return;
            }
            var textSize = TextRenderer.MeasureText(_label, Theme.UiBold);
            var total = (string.IsNullOrEmpty(_glyph) ? 0 : 22) + textSize.Width;
            var x = (Width - total) / 2;
            if (!string.IsNullOrEmpty(_glyph))
            {
                Theme.DrawGlyph(g, _glyph, gf, glyphColor, new Rectangle(x, 0, 18, Height));
                x += 22;
            }
            TextRenderer.DrawText(g, _label, Theme.UiBold, new Rectangle(x, 0, textSize.Width + 2, Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// Editing keys a plain WinForms TextBox lacks: Ctrl+Backspace / Ctrl+Delete delete a word (instead of typing a
    /// box character), Ctrl+A selects everything.
    /// </summary>
    public static class TextKeys
    {
        public static void Attach(TextBox box)
        {
            box.KeyDown += (s, e) =>
            {
                if (!e.Control || e.Alt) return;
                if (e.KeyCode == Keys.A) { box.SelectAll(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Back) { DeleteWord(box, back: true); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Delete) { DeleteWord(box, back: false); e.SuppressKeyPress = true; }
            };
            box.KeyPress += (s, e) => { if (e.KeyChar == '\x7f') e.Handled = true; };   // the character Ctrl+Backspace types
        }

        static void DeleteWord(TextBox box, bool back)
        {
            if (box.ReadOnly) return;
            if (box.SelectionLength > 0) { box.SelectedText = ""; return; }
            var t = box.Text;
            var at = box.SelectionStart;
            int from = at, to = at;
            if (back)
            {
                while (from > 0 && char.IsWhiteSpace(t[from - 1])) from--;
                var word = from > 0 && char.IsLetterOrDigit(t[from - 1]);
                while (from > 0 && !char.IsWhiteSpace(t[from - 1]) && char.IsLetterOrDigit(t[from - 1]) == word) from--;
            }
            else
            {
                while (to < t.Length && char.IsWhiteSpace(t[to])) to++;
                var word = to < t.Length && char.IsLetterOrDigit(t[to]);
                while (to < t.Length && !char.IsWhiteSpace(t[to]) && char.IsLetterOrDigit(t[to]) == word) to++;
            }
            if (from == to) return;
            box.Text = t.Remove(from, to - from);
            box.SelectionStart = from;
        }
    }

    /// <summary>A borderless TextBox inside a rounded, themed frame, with an optional leading glyph.</summary>
    public sealed class InputBox : Control
    {
        public readonly TextBox Box = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Ui };
        readonly string _glyph;
        string _cue;

        public InputBox(string glyph = null, string cue = null)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _glyph = glyph;
            Height = 32;
            Controls.Add(Box);
            TextKeys.Attach(Box);
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Box.HandleCreated += (s, e) => ApplyCue();
            Box.KeyDown += (s, e) =>
            {
                if (_suggest == null || e.KeyCode != Keys.Down) return;     // ↓ opens the list, like a Windows combo box
                e.Handled = e.SuppressKeyPress = true;
                OpenList();
            };
            Cue = cue;
            Theme.Changed += ApplyTheme;
            ApplyTheme();
        }

        Func<System.Collections.Generic.List<string>> _suggest;
        /// <summary>Common values offered in a list from an arrow at the right; anything else can still be typed.</summary>
        public Func<System.Collections.Generic.List<string>> Suggest { get => _suggest; set { _suggest = value; Cursor = value != null ? Cursors.Hand : Cursors.Default; PerformLayout(); Invalidate(); } }
        /// <summary>A value was picked from the <see cref="Suggest"/> list (the box already holds it).</summary>
        public event Action Picked;
        int ListWidth => _suggest != null ? 28 : 0;

        void OpenList()
        {
            var items = _suggest?.Invoke();
            if (items == null || items.Count == 0) return;
            void Pick(int i) { Box.Text = items[i]; Picked?.Invoke(); }
            if (items.Count > 15) { FilterPopup.Show(this, items.ToArray(), -1, Pick); return; }
            var menu = MenuRenderer.NewMenu();
            for (var i = 0; i < items.Count; i++)
            {
                var idx = i;
                var item = new ToolStripMenuItem(items[i].Replace("&", "&&"));
                item.Click += (s, a) => Pick(idx);
                menu.Items.Add(item);
            }
            menu.MinimumSize = new Size(Width, 0);
            menu.Show(this, new Point(0, Height));
        }

        public string Cue { get => _cue; set { _cue = value; ApplyCue(); } }
        public override string Text { get => Box.Text; set => Box.Text = value; }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        void ApplyCue()
        {
            if (Box.IsHandleCreated && _cue != null) SendMessage(Box.Handle, 0x1501, (IntPtr)1, _cue);
        }

        void ApplyTheme()
        {
            Box.BackColor = Theme.Current.InputBg;
            Box.ForeColor = Theme.Current.Text;
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            var left = _glyph != null ? 34 : 10;
            Box.SetBounds(left, (Height - Box.PreferredHeight) / 2 + 1, Math.Max(10, Width - left - 10 - ListWidth), Box.PreferredHeight);
            base.OnLayout(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_suggest != null && e.X >= Width - ListWidth - 4) OpenList();
            else Box.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            Theme.Prepare(e.Graphics);
            e.Graphics.Clear(Parent?.BackColor ?? t.Bg);
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5))
            using (var fill = new SolidBrush(t.InputBg))
            using (var pen = new Pen(Box.Focused ? t.Accent : t.InputBorder))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
            if (_glyph != null) Theme.DrawGlyph(e.Graphics, _glyph, Theme.Glyph, t.Muted, new Rectangle(8, 0, 22, Height));
            if (_suggest == null) return;
            Theme.DrawGlyph(e.Graphics, Glyphs.ChevronUp, Theme.GlyphFont(6.5f), t.Muted, new Rectangle(Width - 28, -5, 20, Height));
            Theme.DrawGlyph(e.Graphics, Glyphs.ChevronDown, Theme.GlyphFont(6.5f), t.Muted, new Rectangle(Width - 28, 5, 20, Height));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Theme.Changed -= ApplyTheme;
            base.Dispose(disposing);
        }
    }

    /// <summary>Owner-drawn drop-down list that follows the theme (closed box and list).</summary>
    public sealed class ThemedCombo : ComboBox
    {
        public ThemedCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            Font = Theme.Ui;
            ItemHeight = 22;
            Theme.Changed += ApplyTheme;
            ApplyTheme();
        }

        void ApplyTheme()
        {
            BackColor = Theme.Current.InputBg;
            ForeColor = Theme.Current.Text;
            Invalidate();
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            var t = Theme.Current;
            var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var b = new SolidBrush(selected ? t.Hover : t.InputBg)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
                    new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), t.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Theme.Changed -= ApplyTheme;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Themed drop-down: a rounded box showing the current value with a ⌃⌄ glyph; clicking opens a
    /// themed menu of the options. (WinForms' ComboBox can't be fully dark-styled.)
    /// </summary>
    public sealed class OptionPicker : Control
    {
        object[] _items = new object[0];
        int _index = -1;
        bool _hover;
        public event EventHandler SelectedIndexChanged;

        public OptionPicker()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = 32;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public void SetItems(System.Collections.Generic.IEnumerable<string> items)
        {
            _items = items.Cast<object>().ToArray();
            if (_index >= _items.Length) _index = -1;
            Invalidate();
        }

        public int SelectedIndex
        {
            get => _index;
            set
            {
                var v = value < -1 || value >= _items.Length ? -1 : value;
                if (v == _index) return;
                _index = v;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public string SelectedItem => _index >= 0 ? _items[_index] as string : null;
        public int Count => _items.Length;

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        /// <summary>Above this many options the drop-down gets a filter box (type to find), not a long menu.</summary>
        const int FilterAbove = 15;

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            OpenList();
        }

        void OpenList()
        {
            if (_items.Length == 0 || !Enabled) return;
            if (_items.Length > FilterAbove)
            {
                FilterPopup.Show(this, _items.Select(i => i.ToString()).ToArray(), _index, i => SelectedIndex = i);
                return;
            }
            var menu = MenuRenderer.NewMenu();
            for (var i = 0; i < _items.Length; i++)
            {
                var idx = i;
                var item = new ToolStripMenuItem(_items[i].ToString().Replace("&", "&&")) { Checked = i == _index };
                item.Click += (s, a) => SelectedIndex = idx;
                menu.Items.Add(item);
            }
            menu.MinimumSize = new Size(Width, 0);
            menu.Show(this, new Point(0, Height));
        }

        // automation can also write the value: the option with that text is picked
        protected override AccessibleObject CreateAccessibilityInstance() =>
            new ControlAccessible(this, AccessibleRole.ComboBox, "Open", OpenList)
            {
                ReadValue = () => SelectedItem ?? "",
                WriteValue = v =>
                {
                    var i = Array.FindIndex(_items, x => FrcInsert.Core.VariantResolver.OptionMatches(x.ToString(), v));
                    if (i >= 0) SelectedIndex = i;
                },
            };

        // arrows step through the options; Enter, Space or Alt+Down open the list (like a Windows combo box)
        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Enter: case Keys.Space: return true;
                default: return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || (e.KeyCode == Keys.Down && e.Alt))
            {
                e.Handled = e.SuppressKeyPress = true;
                OpenList();
                return;
            }
            if (e.KeyCode == Keys.Down && _index < _items.Length - 1) { SelectedIndex = _index + 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Up && _index > 0) { SelectedIndex = _index - 1; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? t.Bg);
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5))
            using (var fill = new SolidBrush(_hover ? t.Hover : t.InputBg))
            using (var pen = new Pen(Focused ? t.Accent : t.InputBorder))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, SelectedItem ?? "", Theme.Ui, new Rectangle(10, 0, Width - 40, Height), Enabled ? t.Text : t.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            var chev = new Rectangle(Width - 28, 0, 20, Height);
            Theme.DrawGlyph(g, Glyphs.ChevronUp, Theme.GlyphFont(6.5f), t.Muted, new Rectangle(chev.X, -5, chev.Width, Height));
            Theme.DrawGlyph(g, Glyphs.ChevronDown, Theme.GlyphFont(6.5f), t.Muted, new Rectangle(chev.X, 5, chev.Width, Height));
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }

    /// <summary>
    /// Drop-down for long option lists (a pulley table, a vendor's 40 sizes): a filter box over the list. Type to narrow
    /// it, arrows move, Enter or a click picks, Esc closes.
    /// </summary>
    static class FilterPopup
    {
        public static void Show(Control owner, string[] items, int selected, Action<int> picked)
        {
            var t = Theme.Current;
            var width = Math.Max(owner.Width, 220);
            var height = Math.Min(320, 6 + 32 + 6 + items.Length * 24 + 6);
            var panel = new Panel { BackColor = t.Header, Padding = new Padding(6), Size = new Size(width, height) };
            var filter = new InputBox(Glyphs.Search, "Type to filter…") { Dock = DockStyle.Top };
            var gap = new Panel { Dock = DockStyle.Top, Height = 6, BackColor = t.Header };
            var list = new ListBox
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24,
                IntegralHeight = false, BackColor = t.Header, ForeColor = t.Text, Font = Theme.Ui,
            };
            panel.Controls.Add(list);
            panel.Controls.Add(gap);
            panel.Controls.Add(filter);
            var host = new ToolStripControlHost(panel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = panel.Size };
            var drop = new ToolStripDropDown { Padding = Padding.Empty, Renderer = new MenuRenderer() };
            drop.Items.Add(host);
            drop.Closed += (s, e) => { if (drop.IsHandleCreated && !drop.IsDisposed) drop.BeginInvoke((Action)drop.Dispose); };

            var shown = new System.Collections.Generic.List<int>();   // list row -> index into items
            void Fill()
            {
                var words = filter.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                list.BeginUpdate();
                list.Items.Clear();
                shown.Clear();
                for (var i = 0; i < items.Length; i++)
                    if (words.All(w => items[i].ToLowerInvariant().Contains(w))) { shown.Add(i); list.Items.Add(items[i]); }
                var at = shown.IndexOf(selected);
                list.SelectedIndex = at >= 0 ? at : (shown.Count > 0 ? 0 : -1);
                list.EndUpdate();
            }
            void Pick()
            {
                if (list.SelectedIndex < 0) return;
                var i = shown[list.SelectedIndex];
                drop.Close();
                picked(i);
            }
            filter.Box.TextChanged += (s, e) => Fill();
            filter.Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Down) { if (list.SelectedIndex < list.Items.Count - 1) list.SelectedIndex++; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Up) { if (list.SelectedIndex > 0) list.SelectedIndex--; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { Pick(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { drop.Close(); e.SuppressKeyPress = true; }
            };
            list.MouseClick += (s, e) => { if (list.IndexFromPoint(e.Location) >= 0) Pick(); };
            list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                var th = Theme.Current;
                var sel = (e.State & DrawItemState.Selected) != 0;
                using (var b = new SolidBrush(sel ? th.Hover : th.Header)) e.Graphics.FillRectangle(b, e.Bounds);
                if (shown[e.Index] == selected)
                    using (var b = new SolidBrush(th.Accent)) e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Y + 5, 3, e.Bounds.Height - 10);
                TextRenderer.DrawText(e.Graphics, list.Items[e.Index].ToString(), Theme.Ui,
                    new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height), th.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            Fill();
            drop.Show(owner, new Point(0, owner.Height));
            filter.Box.Focus();
        }
    }

    /// <summary>
    /// Part-page footer: small buttons on the left, the main action on the right. In a narrow task pane the main
    /// button drops its text (its tooltip still says what it does) instead of sliding over the small ones.
    /// </summary>
    public static class FooterLayout
    {
        public static void Arrange(Control footer, GlyphButton[] left, GlyphButton main, string label)
        {
            var x = 8;
            foreach (var b in left) { b.Location = new Point(x, 14); x += 34; }
            var room = footer.Width - 10 - (x + 4);
            var full = TextRenderer.MeasureText(label, Theme.UiBold).Width + 46;
            if (room >= full) { main.Label = label; main.Width = Math.Min(Math.Max(full, 118), room); }
            else { main.Label = ""; main.Width = 40; }
            main.Location = new Point(footer.Width - main.Width - 10, 12);
        }
    }

    /// <summary>Segmented tabs (e.g. FRC | FTC): equal-width segments, the active one underlined in the accent colour.</summary>
    public sealed class SegmentTabs : Control
    {
        readonly string[] _items;
        int _index, _hover = -1;
        public event EventHandler SelectedChanged;

        public SegmentTabs(params string[] items)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _items = items;
            Height = 36;
            Cursor = Cursors.Hand;
            Theme.Changed += Invalidate;
        }

        public string Selected
        {
            get => _items[_index];
            set
            {
                var i = Array.FindIndex(_items, x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
                if (i < 0 || i == _index) return;
                _index = i;
                Invalidate();
                SelectedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        int IndexAt(int x) => Math.Max(0, Math.Min(_items.Length - 1, x * _items.Length / Math.Max(1, Width)));

        protected override AccessibleObject CreateAccessibilityInstance() => new ListAccessible(this, AccessibleRole.PageTabList, () => _items.Length,
            (parent, i) => new ItemAccessible(this, parent, i, _items[i])
            {
                ItemRole = AccessibleRole.PageTab, Verb = "Switch", Press = () => Selected = _items[i],
                Area = () => new Rectangle(i * Width / _items.Length, 0, Width / _items.Length, Height),
                MoreState = () => AccessibleStates.Selectable | (i == _index ? AccessibleStates.Selected : AccessibleStates.None),
            }, p => IndexAt(p.X));

        protected override void OnMouseMove(MouseEventArgs e) { var i = IndexAt(e.X); if (i != _hover) { _hover = i; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { Selected = _items[IndexAt(e.X)]; base.OnMouseClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(t.Header);
            var w = (float)Width / _items.Length;
            for (var i = 0; i < _items.Length; i++)
            {
                var r = new Rectangle((int)(i * w), 0, (int)w, Height);
                if (i == _hover && i != _index) using (var b = new SolidBrush(t.Hover)) g.FillRectangle(b, r);
                var active = i == _index;
                TextRenderer.DrawText(g, _items[i], Theme.UiBold, r, active ? t.Text : t.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (active) using (var b = new SolidBrush(t.Accent)) g.FillRectangle(b, r.X + 12, Height - 3, r.Width - 24, 3);
            }
            using (var p = new Pen(t.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Theme.Changed -= Invalidate;
            base.Dispose(disposing);
        }
    }

    /// <summary>Square themed checkbox (accent fill + tick when checked).</summary>
    public sealed class ThemedCheck : Control
    {
        bool _checked;
        public event EventHandler CheckedChanged;
        public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }

        public ThemedCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(22, 22);
            Cursor = Cursors.Hand;
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new ControlAccessible(this, AccessibleRole.CheckButton, "Toggle", () => OnClick(EventArgs.Empty))
                { MoreState = () => _checked ? AccessibleStates.Checked : AccessibleStates.None };
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? t.Bg);
            var r = new RectangleF(1.5f, 1.5f, 18, 18);
            // locked (only one value exists for the other picks): faded, so it doesn't look clickable
            var a = Enabled ? 255 : 90;
            using (var path = Theme.Rounded(r, 3))
            {
                using (var b = new SolidBrush(Color.FromArgb(a, _checked ? t.Accent : t.InputBg))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(a, _checked ? t.Accent : t.InputBorder))) g.DrawPath(p, path);
            }
            if (_checked)
                using (var p = new Pen(Color.FromArgb(a, t.AccentText), 2f))
                    g.DrawLines(p, new[] { new PointF(5.5f, 10.5f), new PointF(9f, 14f), new PointF(15.5f, 7f) });
        }
    }

    /// <summary>Large rounded preview of the selected variant.</summary>
    public sealed class PreviewBox : Control
    {
        Image _image;
        public Image Image { get => _image; set { _image = value; Invalidate(); } }

        public PreviewBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? t.Bg);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Rounded(r, 6))
            {
                using (var b = new SolidBrush(t.Header)) g.FillPath(b, path);
                g.SetClip(path);
                if (_image != null) Theme.DrawFit(g, _image, Rectangle.Inflate(ClientRectangle, -12, -12));
                else Theme.DrawGlyph(g, Glyphs.Box, Theme.GlyphLarge, t.Muted, ClientRectangle);
                g.ResetClip();
                using (var p = new Pen(t.Border)) g.DrawPath(p, path);
            }
        }
    }

    /// <summary>Redbacks Design Lib logo: black tile with the redback spider's red hourglass.</summary>
    public sealed class Logo : Control
    {
        public Logo()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(28, 28);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent?.BackColor ?? Theme.Current.Header);
            Draw(g, new RectangleF(0, 0, Width - 1, Height - 1));
        }

        // the team's 4613 icon, shipped next to the add-in (Resources\team-4613.png); null if missing
        static Image _team;
        static bool _teamTried;

        static Image Team
        {
            get
            {
                if (_teamTried) return _team;
                _teamTried = true;
                try
                {
                    var dll = typeof(Logo).Assembly.Location;
                    var png = string.IsNullOrEmpty(dll) ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dll), "Resources", "team-4613.png");
                    if (png != null && System.IO.File.Exists(png))
                        using (var src = Image.FromFile(png)) _team = new Bitmap(src);   // copy, so the file isn't kept locked
                }
                catch (Exception e) { FrcInsert.Core.AppPaths.WriteLog("team icon: " + e.Message); }
                return _team;
            }
        }

        /// <summary>Draws the logo into any rectangle (also used for the task pane tab icons).</summary>
        public static void Draw(Graphics g, RectangleF r)
        {
            if (Team != null)
            {
                using (var path = Theme.Rounded(r, r.Width * 0.18f))
                {
                    var clip = g.Clip;
                    g.SetClip(path);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(Team, r);
                    g.Clip = clip;
                }
                return;
            }
            using (var path = Theme.Rounded(r, r.Width * 0.2f))
            {
                using (var b = new SolidBrush(Theme.RedbackBlack)) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(70, Theme.RedbackRed), Math.Max(1f, r.Width / 28f))) g.DrawPath(p, path);
            }
            // hourglass: two triangles meeting in the middle, slightly pinched like the redback's marking
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            float hw = r.Width * 0.24f, hh = r.Height * 0.32f, waist = r.Width * 0.035f;
            using (var red = new SolidBrush(Theme.RedbackRed))
            {
                g.FillPolygon(red, new[] { new PointF(cx - hw, cy - hh), new PointF(cx + hw, cy - hh), new PointF(cx + waist, cy), new PointF(cx - waist, cy) });
                g.FillPolygon(red, new[] { new PointF(cx - waist, cy), new PointF(cx + waist, cy), new PointF(cx + hw, cy + hh), new PointF(cx - hw, cy + hh) });
            }
        }
    }

    /// <summary>Themed context menus.</summary>
    public sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new Colors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Current.Text : Theme.Current.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            Theme.DrawGlyph(e.Graphics, "", Theme.Glyph, Theme.Current.Accent, r);
        }

        sealed class Colors : ProfessionalColorTable
        {
            static Theme T => Theme.Current;
            public override Color ToolStripDropDownBackground => T.Header;
            public override Color MenuBorder => T.Border;
            public override Color MenuItemBorder => T.Hover;
            public override Color MenuItemSelected => T.Hover;
            public override Color ImageMarginGradientBegin => T.Header;
            public override Color ImageMarginGradientMiddle => T.Header;
            public override Color ImageMarginGradientEnd => T.Header;
            public override Color SeparatorDark => T.Border;
            public override Color SeparatorLight => T.Border;
            public override Color CheckBackground => T.Header;
            public override Color CheckSelectedBackground => T.Hover;
            public override Color CheckPressedBackground => T.Hover;
        }

        /// <summary>A themed menu that disposes itself once closed (after its item's Click has run).</summary>
        public static ContextMenuStrip NewMenu()
        {
            var m = new ContextMenuStrip { Renderer = new MenuRenderer(), Font = Theme.Ui, ShowImageMargin = true };
            m.Closed += (s, e) => { if (m.IsHandleCreated && !m.IsDisposed) m.BeginInvoke((Action)m.Dispose); };
            return m;
        }
    }
}
