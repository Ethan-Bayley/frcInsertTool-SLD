using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FrcInsert.Core;

namespace FrcInsert.UI
{
    /// <summary>
    /// Owner-drawn, scrollable list of sections, categories and parts:
    ///   ♥ Favourites ˄ / part rows      ▤ Library ˄ / category rows →
    /// Part rows show [+ Insert] ♥ ⋯ on hover (and a tooltip; right-click = ⋯); dragging a part row starts a drag into
    /// SOLIDWORKS. Hint rows (and empty rows with a Click) are links: "4 matches in FTC – click to switch".
    /// </summary>
    public sealed class BrowserList : Control
    {
        public enum Kind { Section, Part, Category, Empty, Back, Hint }

        public sealed class Row
        {
            public Kind Kind;
            public string Title;
            public string Glyph;
            public Func<Color> GlyphColor;
            public CatalogPart Part;
            public string Category;   // full category path for Category/Back rows
            public string Key;        // section key
            public bool Collapsed;
            public bool Collapsible = true;   // sections: false = no chevron (e.g. search results)
            public string Subtitle;   // empty rows: a second, link-coloured line
            public Action Click;      // hint rows, and empty rows that lead somewhere
        }

        enum Zone { None, Row, Insert, Heart, More, Chevron }

        List<Row> _rows = new List<Row>();
        int _scroll, _hover = -1;
        Zone _hoverZone;
        Point _downAt;
        int _downIndex = -1;
        bool _dragStarted, _thumbDrag;
        int _thumbDragOffset;
        readonly ToolTip _tip = new ToolTip();

        public Func<CatalogPart, Image> ThumbFor;
        public Func<string, Image> CategoryThumb;
        public Func<CatalogPart, bool> IsFavorite;

        public event Action<CatalogPart> OpenPart, InsertPart, ToggleFavorite, DragPart;
        public event Action<CatalogPart, Point> PartMenu;
        public event Action<string> OpenCategory;
        public event Action<Row> ToggleSection;
        public event Action Back;

        public BrowserList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Theme.Changed += Invalidate;
        }

        public void SetRows(List<Row> rows, bool keepScroll = false)
        {
            _rows = rows;
            if (!keepScroll) _scroll = 0;
            _hover = -1;
            ClampScroll();
            Invalidate();
        }

        static int HeightOf(Row r)
        {
            switch (r.Kind)
            {
                case Kind.Section: return 46;
                case Kind.Empty: return 116;
                case Kind.Back: return 44;
                case Kind.Hint: return 40;
                default: return 52;
            }
        }

        int ContentHeight { get { var h = 0; foreach (var r in _rows) h += HeightOf(r); return h; } }

        void ClampScroll() => _scroll = Math.Max(0, Math.Min(_scroll, Math.Max(0, ContentHeight - Height)));

        Rectangle RowRect(int index)
        {
            var y = -_scroll;
            for (var i = 0; i < index; i++) y += HeightOf(_rows[i]);
            return new Rectangle(0, y, Width - ScrollbarWidth, HeightOf(_rows[index]));
        }

        int ScrollbarWidth => ContentHeight > Height ? 8 : 0;

        (int index, Rectangle rect) RowAt(Point p)
        {
            var y = -_scroll;
            for (var i = 0; i < _rows.Count; i++)
            {
                var h = HeightOf(_rows[i]);
                if (p.Y >= y && p.Y < y + h && p.X < Width - ScrollbarWidth) return (i, new Rectangle(0, y, Width - ScrollbarWidth, h));
                y += h;
            }
            return (-1, Rectangle.Empty);
        }

        // part-row button rectangles (right aligned): [+ Insert] [♥] [⋯]
        static Rectangle MoreRect(Rectangle row) => new Rectangle(row.Right - 34, row.Y + (row.Height - 28) / 2, 28, 28);
        static Rectangle HeartRect(Rectangle row) => new Rectangle(row.Right - 64, row.Y + (row.Height - 28) / 2, 28, 28);
        static Rectangle InsertRect(Rectangle row) => new Rectangle(row.Right - 152, row.Y + (row.Height - 28) / 2, 84, 28);

        Zone ZoneAt(Row row, Rectangle rect, Point p)
        {
            if (row.Kind == Kind.Part)
            {
                if (MoreRect(rect).Contains(p)) return Zone.More;
                if (HeartRect(rect).Contains(p)) return Zone.Heart;
                if (InsertRect(rect).Contains(p) && rect.Width > 230) return Zone.Insert;
            }
            if (row.Kind == Kind.Section && row.Collapsible) return Zone.Chevron;
            return Zone.Row;
        }

        // ================================================================= painting
        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(t.Bg);
            var y = -_scroll;
            for (var i = 0; i < _rows.Count; i++)
            {
                var h = HeightOf(_rows[i]);
                if (y + h > 0 && y < Height) DrawRow(g, _rows[i], new Rectangle(0, y, Width - ScrollbarWidth, h), i == _hover);
                y += h;
            }
            if (ScrollbarWidth > 0)
            {
                var thumb = ThumbRect();
                using (var path = Theme.Rounded(new RectangleF(thumb.X + 2, thumb.Y, 4, thumb.Height), 2))
                using (var b = new SolidBrush(Color.FromArgb(_thumbDrag ? 200 : 120, t.Muted))) g.FillPath(b, path);
            }
        }

        Rectangle ThumbRect()
        {
            var content = ContentHeight;
            var h = Math.Max(30, Height * Height / Math.Max(1, content));
            var y = (int)((long)(Height - h) * _scroll / Math.Max(1, content - Height));
            return new Rectangle(Width - 8, y, 8, h);
        }

        void DrawRow(Graphics g, Row row, Rectangle r, bool hover)
        {
            var t = Theme.Current;
            if (hover && row.Kind != Kind.Empty)
                using (var b = new SolidBrush(t.Hover)) g.FillRectangle(b, r);
            using (var pen = new Pen(t.Border)) g.DrawLine(pen, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            // NoPrefix: show "&" in names like "Nuts & Washers" instead of treating it as a keyboard mnemonic
            const TextFormatFlags left = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

            switch (row.Kind)
            {
                case Kind.Section:
                    Theme.DrawGlyph(g, row.Glyph, Theme.GlyphFont(11f), row.GlyphColor?.Invoke() ?? t.Accent, new Rectangle(r.X + 12, r.Y, 22, r.Height));
                    TextRenderer.DrawText(g, row.Title, Theme.UiTitle, new Rectangle(r.X + 42, r.Y, r.Width - 90, r.Height), t.Text, left);
                    if (row.Collapsible)
                        Theme.DrawGlyph(g, row.Collapsed ? Glyphs.ChevronDown : Glyphs.ChevronUp, Theme.GlyphFont(9f), t.Muted, new Rectangle(r.Right - 36, r.Y, 24, r.Height));
                    break;

                case Kind.Empty:
                    const TextFormatFlags centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                    Theme.DrawGlyph(g, row.Glyph, Theme.GlyphLarge, row.GlyphColor?.Invoke() ?? t.Accent, new Rectangle(r.X, r.Y + 14, r.Width, 40));
                    TextRenderer.DrawText(g, row.Title, Theme.UiBold, new Rectangle(r.X + 8, r.Y + 56, r.Width - 16, 26), t.Text, centred);
                    if (row.Subtitle != null)
                        TextRenderer.DrawText(g, row.Subtitle, hover && row.Click != null ? Theme.UiBold : Theme.Ui,
                            new Rectangle(r.X + 8, r.Y + 82, r.Width - 16, 24), row.Click != null ? t.Accent : t.Muted, centred);
                    break;

                case Kind.Hint:
                    Theme.DrawGlyph(g, row.Glyph ?? Glyphs.Filter, Theme.Glyph, t.Accent, new Rectangle(r.X + 12, r.Y, 22, r.Height));
                    TextRenderer.DrawText(g, row.Title, hover ? Theme.UiBold : Theme.Ui, new Rectangle(r.X + 42, r.Y, r.Width - 54, r.Height), t.Accent, left);
                    break;

                case Kind.Back:
                    Theme.DrawGlyph(g, Glyphs.Back, Theme.Glyph, t.Text, new Rectangle(r.X + 12, r.Y, 22, r.Height));
                    TextRenderer.DrawText(g, row.Title, Theme.UiTitle, new Rectangle(r.X + 42, r.Y, r.Width - 54, r.Height), t.Text, left);
                    break;

                case Kind.Category:
                    DrawThumb(g, CategoryThumb?.Invoke(row.Category), new Rectangle(r.X + 14, r.Y + 8, 36, 36), Glyphs.Folder);
                    TextRenderer.DrawText(g, row.Title, Theme.Ui, new Rectangle(r.X + 64, r.Y, r.Width - 104, r.Height), t.Text, left);
                    Theme.DrawGlyph(g, Glyphs.Forward, Theme.Glyph, t.Muted, new Rectangle(r.Right - 36, r.Y, 24, r.Height));
                    break;

                case Kind.Part:
                    var part = row.Part;
                    DrawThumb(g, ThumbFor?.Invoke(part), new Rectangle(r.X + 14, r.Y + 8, 36, 36), Glyphs.Box);
                    var fav = IsFavorite?.Invoke(part) == true;
                    var showButtons = hover;
                    var textRight = showButtons && r.Width > 230 ? InsertRect(r).Left - 8 : (fav || showButtons ? HeartRect(r).Left - 8 : r.Right - 12);
                    var nameRect = new Rectangle(r.X + 64, r.Y, Math.Max(20, textRight - r.X - 64), r.Height);
                    var nameW = Math.Min(TextRenderer.MeasureText(part.Name, Theme.Ui).Width, nameRect.Width - (part.Parameters.Count > 0 ? 22 : 0));
                    TextRenderer.DrawText(g, part.Name, Theme.Ui, new Rectangle(nameRect.X, r.Y, nameW, r.Height), t.Text, left);
                    if (part.Parameters.Count > 0 || part.Variants.Count > 1)
                        Theme.DrawGlyph(g, Glyphs.Sliders, Theme.GlyphFont(9f), t.Accent, new Rectangle(nameRect.X + nameW + 4, r.Y, 18, r.Height));

                    if (showButtons && r.Width > 230)
                    {
                        var ir = InsertRect(r);
                        var insertHot = _hoverZone == Zone.Insert;
                        using (var path = Theme.Rounded(new RectangleF(ir.X + 0.5f, ir.Y + 0.5f, ir.Width - 1, ir.Height - 1), 4))
                        {
                            if (insertHot) using (var b = new SolidBrush(Color.FromArgb(45, t.Accent))) g.FillPath(b, path);
                            using (var p = new Pen(t.Accent, 1.2f)) g.DrawPath(p, path);
                        }
                        Theme.DrawGlyph(g, Glyphs.Add, Theme.GlyphFont(9f), t.Accent, new Rectangle(ir.X + 8, ir.Y, 16, ir.Height));
                        TextRenderer.DrawText(g, "Insert", Theme.UiBold, new Rectangle(ir.X + 28, ir.Y, ir.Width - 30, ir.Height), t.Accent, left);
                    }
                    if (fav || showButtons)
                        Theme.DrawGlyph(g, fav ? Glyphs.HeartFill : Glyphs.Heart, Theme.Glyph, fav ? t.Heart : t.Muted, HeartRect(r));
                    if (showButtons)
                        Theme.DrawGlyph(g, Glyphs.More, Theme.Glyph, _hoverZone == Zone.More ? t.Text : t.Muted, MoreRect(r));
                    break;
            }
        }

        static void DrawThumb(Graphics g, Image img, Rectangle box, string fallbackGlyph)
        {
            if (img != null) Theme.DrawFit(g, img, box);
            else Theme.DrawGlyph(g, fallbackGlyph, Theme.GlyphFont(16f), Theme.Current.Muted, box);
        }

        // ================================================================== mouse
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_thumbDrag)
            {
                var content = ContentHeight;
                var thumb = ThumbRect();
                var track = Math.Max(1, Height - thumb.Height);
                _scroll = (int)((long)(e.Y - _thumbDragOffset) * (content - Height) / track);
                ClampScroll();
                Invalidate();
                return;
            }
            var (i, rect) = RowAt(e.Location);
            var zone = i >= 0 ? ZoneAt(_rows[i], rect, e.Location) : Zone.None;
            if (i != _hover)
            {
                // full name, vendor and part number: long names are cut off in a narrow pane
                _tip.Hide(this);
                _tip.SetToolTip(this, i >= 0 && _rows[i].Kind == Kind.Part ? Describe(_rows[i].Part) : null);
            }
            if (i != _hover || zone != _hoverZone) { _hover = i; _hoverZone = zone; Invalidate(); }
            Cursor = i >= 0 && (_rows[i].Kind != Kind.Empty || _rows[i].Click != null) ? Cursors.Hand : Cursors.Default;

            if (e.Button == MouseButtons.Left && !_dragStarted && _downIndex >= 0 && _rows[_downIndex].Kind == Kind.Part &&
                (Math.Abs(e.X - _downAt.X) > 6 || Math.Abs(e.Y - _downAt.Y) > 6))
            {
                _dragStarted = true;
                DragPart?.Invoke(_rows[_downIndex].Part);
            }
            base.OnMouseMove(e);
        }

        static string Describe(CatalogPart p)
        {
            var pn = p.Properties.TryGetValue("PartNo", out var n) ? n : p.Variants.Count == 1 ? p.Variants[0].PartNo : null;
            var line2 = string.Join("  ·  ", new[] { p.Vendor, pn, p.Cut != null ? "any length" : p.Variants.Count > 1 ? $"{p.Variants.Count} options" : null }
                .Where(x => !string.IsNullOrEmpty(x)));
            return line2.Length == 0 ? p.Name : p.Name + "\n" + line2;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1; _hoverZone = Zone.None; Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (ScrollbarWidth > 0 && e.X >= Width - 10)
            {
                var thumb = ThumbRect();
                if (thumb.Contains(e.X, e.Y)) { _thumbDrag = true; _thumbDragOffset = e.Y - thumb.Y; }
                else { _scroll += (e.Y < thumb.Y ? -1 : 1) * Height; ClampScroll(); Invalidate(); }
                return;
            }
            // a double-click's second press must not act again (insert twice, toggle the heart back)
            if (e.Clicks > 1) { _downIndex = -1; return; }
            _downAt = e.Location;
            _downIndex = RowAt(e.Location).index;
            _dragStarted = false;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_thumbDrag) { _thumbDrag = false; Invalidate(); return; }
            var (i, rect) = RowAt(e.Location);
            var wasDrag = _dragStarted;
            _dragStarted = false;
            if (!wasDrag && i >= 0 && i == _downIndex && e.Button == MouseButtons.Right && _rows[i].Kind == Kind.Part)
            {
                PartMenu?.Invoke(_rows[i].Part, PointToScreen(e.Location));
                base.OnMouseUp(e);
                return;
            }
            if (wasDrag || i < 0 || i != _downIndex || e.Button != MouseButtons.Left) { base.OnMouseUp(e); return; }
            Press(_rows[i], ZoneAt(_rows[i], rect, e.Location), rect);
            base.OnMouseUp(e);
        }

        void Press(Row row, Zone zone, Rectangle rect)
        {
            switch (row.Kind)
            {
                case Kind.Section: if (row.Collapsible) ToggleSection?.Invoke(row); break;
                case Kind.Hint: case Kind.Empty: row.Click?.Invoke(); break;
                case Kind.Back: Back?.Invoke(); break;
                case Kind.Category: OpenCategory?.Invoke(row.Category); break;
                case Kind.Part:
                    switch (zone)
                    {
                        case Zone.Insert: InsertPart?.Invoke(row.Part); break;
                        case Zone.Heart: ToggleFavorite?.Invoke(row.Part); Invalidate(); break;
                        case Zone.More: PartMenu?.Invoke(row.Part, PointToScreen(new Point(MoreRect(rect).Left, MoreRect(rect).Bottom))); break;
                        default: OpenPart?.Invoke(row.Part); break;
                    }
                    break;
            }
        }

        // ============================================================== accessibility
        protected override AccessibleObject CreateAccessibilityInstance() =>
            new ListAccessible(this, AccessibleRole.List, () => _rows.Count, AccessibleRow, p => RowAt(p).index);

        ItemAccessible AccessibleRow(AccessibleObject parent, int index)
        {
            var row = _rows[index];
            // the list may have changed since: a row that's gone has no place and does nothing
            Rectangle Where() { var i = _rows.IndexOf(row); return i < 0 ? Rectangle.Empty : RowRect(i); }
            void Act(Zone zone)
            {
                var i = _rows.IndexOf(row);
                if (i < 0) return;
                if (zone == Zone.More) { ScrollTo(i); Update(); }      // its menu opens beside the row
                Press(row, zone, RowRect(i));
            }
            var part = row.Kind == Kind.Part;
            var canPress = row.Kind == Kind.Section ? row.Collapsible : (row.Kind != Kind.Hint && row.Kind != Kind.Empty) || row.Click != null;
            var item = new ItemAccessible(this, parent, index, part ? row.Part.Name : row.Subtitle == null ? row.Title : row.Title + ". " + row.Subtitle)
            {
                ItemRole = canPress ? AccessibleRole.PushButton : AccessibleRole.StaticText, Verb = canPress ? "Open" : null, Area = Where,
                Press = canPress ? () => Act(Zone.Row) : (Action)null,
            };
            if (!part) return item;
            ItemAccessible Button(int n, string name, Zone zone, Func<Rectangle, Rectangle> area) => new ItemAccessible(this, item, n, name)
                { ItemRole = AccessibleRole.PushButton, Verb = "Press", Area = () => area(Where()), Press = () => Act(zone) };
            item.Items = new[]
            {
                Button(0, "Insert " + row.Part.Name, Zone.Insert, InsertRect),
                Button(1, (IsFavorite?.Invoke(row.Part) == true ? "Remove from favourites: " : "Add to favourites: ") + row.Part.Name, Zone.Heart, HeartRect),
                Button(2, "More actions: " + row.Part.Name, Zone.More, MoreRect),
            };
            return item;
        }

        void ScrollTo(int index)
        {
            var r = RowRect(index);
            if (r.Top < 0) _scroll += r.Top; else if (r.Bottom > Height) _scroll += r.Bottom - Height;
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll -= e.Delta * 78 / 120;   // 3 lines of 26 px per notch; touchpads send smaller deltas, which must count too
            ClampScroll();
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnResize(EventArgs e)
        {
            ClampScroll();
            base.OnResize(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Theme.Changed -= Invalidate; _tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
