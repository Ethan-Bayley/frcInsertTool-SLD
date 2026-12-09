using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FrcInsert.Core;
using FrcInsert.SolidWorks;

namespace FrcInsert.UI
{
    /// <summary>
    /// The Redbacks Design Lib task pane.
    ///   header:  [logo] Redbacks Design Lib | ▤ Library            ✎ ⟳ ☀ ⚙
    ///   search:  [🔍 Search Library…                    ] [filter]
    ///   body:    sectioned list (Favorites / Library categories) or the part page
    /// </summary>
    [ComVisible(true)]
    [Guid("CA63C73A-AB22-4D57-8431-596A945707C2")]
    [ProgId(ProgIdName)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class TaskPaneControl : UserControl
    {
        public const string ProgIdName = "FrcInsert.TaskPane";
        const string SecFavorites = "fav", SecLibrary = "lib";

        AddinContext _ctx;
        Catalog _catalog;
        string _category;                      // current drill-down path, null = home
        string _vendor;                        // vendor filter, null = all
        readonly HashSet<string> _collapsed = new HashSet<string>();
        readonly Dictionary<string, Image> _thumbs = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _thumbLoading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource _thumbCts;

        // header
        readonly Panel _header = new Panel { Dock = DockStyle.Top, Height = 48 };
        readonly Logo _logo = new Logo();
        readonly Label _appName = new Label { Text = "Redbacks Design Lib", AutoSize = true, Font = Theme.UiBold };
        readonly Label _libName = new Label { UseMnemonic = false, Text = "Library", AutoSize = false, AutoEllipsis = true, Font = Theme.UiSmall, TextAlign = ContentAlignment.MiddleLeft };
        readonly GlyphButton _home = new GlyphButton(Glyphs.Home);
        readonly GlyphButton _editSel = new GlyphButton(Glyphs.Edit);
        readonly GlyphButton _refresh = new GlyphButton(Glyphs.Refresh);
        readonly GlyphButton _themeBtn = new GlyphButton(Glyphs.Sun);
        readonly GlyphButton _settingsBtn = new GlyphButton(Glyphs.Settings);
        // search
        readonly Panel _searchRow = new Panel { Dock = DockStyle.Top, Height = 50 };
        readonly SegmentTabs _programTabs = new SegmentTabs("FRC", "FTC") { Dock = DockStyle.Top };
        readonly InputBox _search = new InputBox(Glyphs.Search, "Search parts…");
        readonly GlyphButton _filter = new GlyphButton(Glyphs.Filter);
        // body
        readonly Panel _content = new Panel { Dock = DockStyle.Fill };
        readonly BrowserList _list = new BrowserList { Dock = DockStyle.Fill };
        readonly PartDetailView _detail = new PartDetailView { Dock = DockStyle.Fill, Visible = false };
        readonly BearingView _bearing = new BearingView { Dock = DockStyle.Fill, Visible = false };
        Image _bearingIcon, _screwIcon, _shaftIcon, _nutIcon;
        readonly Label _status = new Label { UseMnemonic = false, Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.UiSmall, Padding = new Padding(10, 0, 6, 0) };
        readonly ToolTip _tips = new ToolTip();
        readonly System.Windows.Forms.Timer _searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
        bool _statusIsError;

        public TaskPaneControl()
        {
            Font = Theme.Ui;
            DoubleBuffered = true;
            BuildLayout();
            Theme.Changed += ApplyTheme;
            ApplyTheme();
        }

        // ================================================================== layout
        void BuildLayout()
        {
            SuspendLayout();
            _header.Controls.AddRange(new Control[] { _logo, _appName, _libName, _home, _editSel, _refresh, _themeBtn, _settingsBtn });
            _header.Resize += (s, e) => LayoutHeader();
            _header.Paint += (s, e) =>
            {
                var t = Theme.Current;
                // thin redback-red rule under the header
                using (var p = new Pen(t.Accent, 2f))
                    e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1);
            };

            _searchRow.Controls.Add(_search);
            _searchRow.Controls.Add(_filter);
            _searchRow.Resize += (s, e) =>
            {
                _filter.Bounds = new Rectangle(_searchRow.Width - 40, 10, 32, 32);
                _search.Bounds = new Rectangle(10, 10, Math.Max(40, _searchRow.Width - 56), 32);
            };
            _searchRow.Paint += (s, e) => { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, _searchRow.Height - 1, _searchRow.Width, _searchRow.Height - 1); };

            _content.Controls.Add(_list);
            _content.Controls.Add(_detail);
            _content.Controls.Add(_bearing);
            Controls.Add(_content);
            Controls.Add(_status);
            Controls.Add(_searchRow);
            Controls.Add(_programTabs);
            Controls.Add(_header);
            _programTabs.SelectedChanged += (s, e) =>
            {
                if (_ctx == null) return;
                _ctx.Settings.Program = _programTabs.Selected;
                _ctx.SaveSettings();
                _category = null;
                if (_detail.Visible || _bearing.Visible) CloseDetail(); else RefreshList();
                SetStatus($"{Filtered.Count()} {_programTabs.Selected} parts");
            };

            _tips.SetToolTip(_home, "Home");
            _tips.SetToolTip(_editSel, "Edit the selected component's options");
            _tips.SetToolTip(_refresh, "Reload library");
            _tips.SetToolTip(_settingsBtn, "Settings");
            _tips.SetToolTip(_filter, "Filter by vendor");

            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); RefreshList(); };
            _search.Box.TextChanged += (s, e) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _search.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _search.Text = ""; e.Handled = true; } };
            _home.Click += (s, e) => GoHome();
            _refresh.Click += (s, e) => ReloadCatalog();
            _settingsBtn.Click += (s, e) => OpenSettings();
            _themeBtn.Click += (s, e) => ToggleTheme();
            _editSel.Click += (s, e) => LoadFromSelection();
            _filter.Click += (s, e) => ShowVendorMenu();

            _list.ThumbFor = p =>
                p.Builtin == "bearing" ? (_bearingIcon ?? (_bearingIcon = BearingPreview.Icon(64))) :
                p.Builtin != null && p.Builtin.StartsWith("screw") ? (_screwIcon ?? (_screwIcon = ScrewIcon.Draw(64))) :
                p.Builtin == "shaft" ? (_shaftIcon ?? (_shaftIcon = ShaftIcon.Draw(64))) :
                p.Builtin != null && p.Builtin.StartsWith("nut") ? (_nutIcon ?? (_nutIcon = NutIcon.Draw(64))) :
                Thumb(p.DisplayThumbnail);
            _list.CategoryThumb = CategoryThumb;
            _list.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _list.OpenPart += p => OpenPart(p, SearchSelection(p));
            _list.InsertPart += p => DoInsert(p, SearchSelection(p) ?? VariantResolver.DefaultSelection(p), false, p.ConnectorNames.FirstOrDefault());
            _list.ToggleFavorite += ToggleFavorite;
            _list.PartMenu += ShowPartMenu;
            _list.OpenCategory += c => { _category = c; RefreshList(); };
            _list.Back += () => { _category = ParentOf(_category); RefreshList(); };
            _list.ToggleSection += r => { if (!_collapsed.Remove(r.Key)) _collapsed.Add(r.Key); RefreshList(true); };
            _list.DragPart += OnDragPart;

            _detail.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _detail.Closed += CloseDetail;
            _detail.InsertClicked += () => DoInsert(_detail.Part, _detail.Selection, false, _detail.MateBy);
            _detail.FavoriteClicked += () => ToggleFavorite(_detail.Part);
            _detail.SelectionChanged += UpdatePreview;
            _detail.MoreClicked += ShowDetailMenu;

            _bearing.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _bearing.Closed += CloseDetail;
            _bearing.FavoriteClicked += () => ToggleFavorite(_bearing.Part);
            _bearing.InsertClicked += () =>
            {
                var sel = _bearing.SelectionForInsert();
                if (sel != null) DoInsert(_bearing.Part, sel, false, _bearing.MateBy);
            };
            _bearing.MoreClicked += pt =>
            {
                var m = MenuRenderer.NewMenu();
                m.Items.Add("Replace selected component", null, (s2, e2) =>
                {
                    var sel = _bearing.SelectionForInsert();
                    if (sel != null) DoInsert(_bearing.Part, sel, true);
                });
                m.Items.Add("Load sizes from selected component", null, (s2, e2) => LoadFromSelection());
                m.Show(pt);
            };
            ResumeLayout(true);
        }

        void LayoutHeader()
        {
            _logo.Location = new Point(10, (_header.Height - _logo.Height) / 2);
            var x = _header.Width - 8;
            foreach (var b in new[] { _settingsBtn, _themeBtn, _refresh, _editSel, _home })
            {
                x -= b.Width + 2;
                b.Location = new Point(x, (_header.Height - b.Height) / 2);
            }
            // two lines next to the logo: "Redbacks Design Lib" and, smaller, the library in use
            var left = _logo.Right + 9;
            var width = Math.Max(16, _home.Left - left - 4);
            var nameH = TextRenderer.MeasureText("Ag", Theme.UiBold).Height;
            var libH = TextRenderer.MeasureText("Ag", Theme.UiSmall).Height;
            var top = (_header.Height - nameH - libH) / 2;
            _appName.AutoSize = false;
            _appName.AutoEllipsis = true;
            _appName.Bounds = new Rectangle(left, top, width, nameH);
            _libName.Bounds = new Rectangle(left, top + nameH, width, libH);
            _header.Invalidate();
        }

        void ApplyTheme()
        {
            var t = Theme.Current;
            BackColor = _content.BackColor = t.Bg;
            _header.BackColor = t.Header;
            _searchRow.BackColor = t.Bg;
            _appName.ForeColor = t.Text;
            _libName.ForeColor = t.Muted;
            _appName.BackColor = _libName.BackColor = t.Header;
            _status.BackColor = t.Bg;
            _status.ForeColor = _statusIsError ? t.Error : t.Muted;
            _themeBtn.Glyph = t == Theme.Dark ? Glyphs.Sun : Glyphs.Moon;
            _tips.SetToolTip(_themeBtn, t == Theme.Dark ? "Light theme" : "Dark theme");
            Invalidate(true);
        }

        // ================================================================= catalog
        public void Initialize(AddinContext ctx)
        {
            _ctx = ctx;
            Theme.Set(ctx.Settings.Theme);
            _programTabs.Selected = ctx.Settings.Program == "FTC" ? "FTC" : "FRC";
            ReloadCatalog();
        }

        public void ReloadCatalog()
        {
            if (_ctx == null) return;
            SetStatus("Loading library…");
            _refresh.Enabled = false;
            RunBackground(() => _ctx.LoadLibrary(), cat => { _refresh.Enabled = true; ShowCatalog(cat); },
                err =>
                {
                    _refresh.Enabled = true;
                    // the built-in parts (bearing builder) still work without a library
                    if (_catalog == null) ShowCatalog(Builtins.AddTo(new Catalog { Name = "Built-in parts" }));
                    SetStatus(Unwrap(err).Message.Split('\n')[0], true);
                    _tips.SetToolTip(_status, Unwrap(err).Message);
                });
        }

        public void ShowCatalog(Catalog cat)
        {
            _catalog = cat;
            _libName.Text = string.IsNullOrWhiteSpace(cat.Name) ? "Library" : cat.Name;
            _search.Cue = $"Search {_libName.Text}…";
            if (_category != null && !cat.Parts.Any(p => InCategory(p, _category))) _category = null;
            if (_vendor != null && !cat.Vendors.Contains(_vendor)) _vendor = null;
            ResetThumbnails();
            LayoutHeader();
            RefreshList();
            LoadThumbnailsAsync(cat);
            var lib = _ctx.Library;
            SetStatus($"{cat.Parts.Count} parts" + (lib != null && lib.LoadedFromCache ? "  ·  offline, using cached library" : ""));
            _tips.SetToolTip(_status, lib?.CatalogUri.ToString());
            if (_detail.Visible && _detail.Part != null)
            {
                var again = cat.Find(_detail.Part.Id);
                if (again != null) OpenPart(again, _detail.Selection); else CloseDetail();
            }
        }

        // ================================================================== list
        /// <summary>Parts for the selected program (FRC / FTC) and vendor filter. Untagged parts show in both.</summary>
        IEnumerable<CatalogPart> Filtered => _catalog?.Parts.Where(p => p.IsFor(_programTabs.Selected) && (_vendor == null || p.Vendor == _vendor))
                                             ?? Enumerable.Empty<CatalogPart>();

        /// <summary>
        /// While searching, the option that best matches the search ("x60" in a page of Kraken parts, "24t" in a
        /// pulley table), so opening or inserting a result picks it instead of the first option.
        /// </summary>
        IDictionary<string, string> SearchSelection(CatalogPart p)
        {
            var tokens = _search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || p.Mode != PartMode.Variants || p.Variants.Count < 2) return null;
            CatalogVariant best = null;
            int bestScore = 0;
            foreach (var v in p.Variants)
            {
                var s = string.Join(" ", v.Values.Values.Concat(new[] { v.PartNo ?? "" })).ToLowerInvariant();
                var score = tokens.Count(s.Contains);
                if (score > bestScore) { best = v; bestScore = score; }
            }
            return best == null ? null : new Dictionary<string, string>(best.Values, StringComparer.OrdinalIgnoreCase);
        }

        static bool InCategory(CatalogPart p, string cat) =>
            p.Category.Equals(cat, StringComparison.OrdinalIgnoreCase) || p.Category.StartsWith(cat + "/", StringComparison.OrdinalIgnoreCase);

        static string ParentOf(string cat) => cat == null || !cat.Contains("/") ? null : cat.Substring(0, cat.LastIndexOf('/'));
        static string LastSegment(string cat) => cat.Substring(cat.LastIndexOf('/') + 1);

        void RefreshList(bool keepScroll = false)
        {
            if (_catalog == null) return;
            var t = Theme.Current;
            var rows = new List<BrowserList.Row>();
            BrowserList.Row Section(string key, string title, string glyph, Func<Color> color = null) =>
                new BrowserList.Row { Kind = BrowserList.Kind.Section, Key = key, Title = title, Glyph = glyph, GlyphColor = color, Collapsed = _collapsed.Contains(key) };
            BrowserList.Row PartRow(CatalogPart p) => new BrowserList.Row { Kind = BrowserList.Kind.Part, Part = p };
            BrowserList.Row Empty(string text, string glyph) => new BrowserList.Row { Kind = BrowserList.Kind.Empty, Title = text, Glyph = glyph };
            var byName = StringComparer.OrdinalIgnoreCase;

            var tokens = _search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 0)
            {
                var hits = Filtered.Where(p => { var s = p.SearchText; return tokens.All(s.Contains); }).OrderBy(p => p.Name, byName).ToList();
                rows.Add(Section("search", $"Results ({hits.Count})", Glyphs.Search));
                rows.AddRange(hits.Select(PartRow));
                if (hits.Count == 0) rows.Add(Empty("No parts match your search", Glyphs.Search));
            }
            else if (_category != null)
            {
                rows.Add(new BrowserList.Row { Kind = BrowserList.Kind.Back, Title = _category.Replace("/", "  /  "), Category = _category });
                var depth = _category.Split('/').Length;
                var subcats = Filtered.Where(p => p.Category.StartsWith(_category + "/", StringComparison.OrdinalIgnoreCase))
                    .Select(p => string.Join("/", p.Category.Split('/').Take(depth + 1))).Distinct(byName).OrderBy(c => c, byName);
                rows.AddRange(subcats.Select(c => new BrowserList.Row { Kind = BrowserList.Kind.Category, Category = c, Title = LastSegment(c) }));
                var here = Filtered.Where(p => p.Category.Equals(_category, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Name, byName).ToList();
                var vendors = here.Select(p => string.IsNullOrEmpty(p.Vendor) ? "Other" : p.Vendor).Distinct(byName).ToList();
                if (here.Count > 6 && vendors.Count > 1)
                {
                    // a big folder: one collapsible section per vendor, the add-in's own builders first
                    foreach (var v in vendors.OrderBy(v => v == "Built in" ? 0 : 1).ThenBy(v => v, byName))
                    {
                        var mine = here.Where(p => byName.Equals(string.IsNullOrEmpty(p.Vendor) ? "Other" : p.Vendor, v)).ToList();
                        var sec = Section("vendor:" + _category + "/" + v, $"{v} ({mine.Count})", Glyphs.Library);
                        rows.Add(sec);
                        if (!sec.Collapsed) rows.AddRange(mine.Select(PartRow));
                    }
                }
                else rows.AddRange(here.Select(PartRow));
                if (rows.Count == 1) rows.Add(Empty("Nothing here" + (_vendor != null ? $" from {_vendor}" : ""), Glyphs.Folder));
            }
            else
            {
                var favs = Filtered.Where(p => _ctx.Settings.IsFavorite(p.Id)).OrderBy(p => p.Name, byName).ToList();
                var fav = Section(SecFavorites, "Favorites", Glyphs.HeartFill, () => Theme.Current.Heart);
                rows.Add(fav);
                if (!fav.Collapsed)
                {
                    rows.AddRange(favs.Select(PartRow));
                    if (favs.Count == 0) rows.Add(Empty("No favourites yet", Glyphs.Heart));
                }

                var lib = Section(SecLibrary, _libName.Text, Glyphs.Library);
                rows.Add(lib);
                if (!lib.Collapsed)
                {
                    var tops = Filtered.Select(p => p.Category.Split('/')[0]).Distinct(byName)
                        .OrderBy(c => { var i = Array.FindIndex(TopOrder, t => byName.Equals(t, c)); return i < 0 ? TopOrder.Length : i; })
                        .ThenBy(c => c, byName);
                    rows.AddRange(tops.Select(c => new BrowserList.Row { Kind = BrowserList.Kind.Category, Category = c, Title = c }));
                }
            }
            _list.SetRows(rows, keepScroll);
            _filter.GlyphColor = () => _vendor != null ? Theme.Current.Accent : Theme.Current.Text;
            _filter.Invalidate();
        }

        // ============================================================ thumbnails
        Image Thumb(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return null;
            if (_thumbs.TryGetValue(rel, out var img)) return img;
            LoadThumb(rel);
            return null;
        }

        /// <summary>A category tile shows its first part that has a picture (loading it on demand).</summary>
        Image CategoryThumb(string cat)
        {
            string first = null;
            foreach (var r in Filtered.Where(p => InCategory(p, cat)).Select(p => p.DisplayThumbnail).Where(r => r != null))
            {
                if (_thumbs.TryGetValue(r, out var img)) return img;
                if (first == null) first = r;
            }
            return first == null ? null : Thumb(first);
        }

        void ResetThumbnails()
        {
            _thumbCts?.Cancel();
            foreach (var img in _thumbs.Values) img.Dispose();
            _thumbs.Clear();
            _thumbLoading.Clear();
        }

        /// <summary>
        /// Small libraries: load every picture up front. Big vendor libraries (1000+ parts) load pictures only as
        /// rows scroll into view (Thumb() starts the load), so SOLIDWORKS doesn't hold hundreds of MB of images.
        /// </summary>
        void LoadThumbnailsAsync(Catalog cat)
        {
            if (cat.Parts.Count > 150) return;
            foreach (var rel in cat.Parts.Select(p => p.DisplayThumbnail).Where(r => r != null).Distinct())
                LoadThumb(rel);
        }

        void LoadThumb(string rel, Action<Image> then = null)
        {
            var lib = _ctx?.Library;
            if (lib == null || rel == null) return;
            if (_thumbs.TryGetValue(rel, out var have)) { then?.Invoke(have); return; }
            if (!_thumbLoading.Add(rel) && then == null) return;
            var cts = _thumbCts ?? (_thumbCts = new CancellationTokenSource());
            if (cts.IsCancellationRequested) cts = _thumbCts = new CancellationTokenSource();
            Task.Run(() =>
            {
                if (cts.IsCancellationRequested) return null;
                var path = lib.TryGetFile(rel);
                return path == null ? null : LoadImage(path);
            }).ContinueWith(t => SafeInvoke(() =>
            {
                var img = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                if (img == null || cts.IsCancellationRequested) { img?.Dispose(); return; }
                if (!_thumbs.ContainsKey(rel)) _thumbs[rel] = img; else img.Dispose();
                _list.Invalidate();
                then?.Invoke(_thumbs[rel]);
            }));
        }

        static Image LoadImage(string path)
        {
            try
            {
                using (var src = Image.FromFile(path))
                {
                    const int size = 192;   // sharp in the detail view, ~150 KB each in memory
                    var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        Theme.DrawFit(g, src, new Rectangle(0, 0, size, size));
                    }
                    ImageTools.RemoveBackground(bmp);
                    return bmp;
                }
            }
            catch (Exception e) { AppPaths.WriteLog($"bad thumbnail {path}: {e.Message}"); return null; }
        }

        // ============================================================ part page
        void OpenPart(CatalogPart part, IDictionary<string, string> values)
        {
            if (part.Builtin == "bearing")
            {
                _bearing.Show(part, values);
                _bearing.Visible = true;
                _detail.Visible = false;
                _list.Visible = false;
                return;
            }
            _detail.Show(part, values);
            _detail.Visible = true;
            _bearing.Visible = false;
            _list.Visible = false;
            UpdatePreview();
        }

        /// <summary>Top-level folders in the order you build a robot; anything else follows alphabetically.</summary>
        static readonly string[] TopOrder =
        {
            "Structure", "Fasteners & Hardware", "Shafts, Bearings & Spacers", "Power Transmission", "Motors & Gearboxes",
            "Wheels & Drivetrain", "Electronics", "Mechanisms", "Pneumatics", "Field & Game Elements", "Other",
        };

        /// <summary>Back to the home page from anywhere: closes a part page, leaves folders and clears the search.</summary>
        void GoHome()
        {
            _category = null;
            _searchTimer.Stop();
            if (_search.Text.Length > 0) _search.Text = "";
            _detail.Visible = false;
            _bearing.Visible = false;
            _list.Visible = true;
            RefreshList();                     // not keepScroll: home starts at the top
        }

        void CloseDetail()
        {
            _detail.Visible = false;
            _bearing.Visible = false;
            _list.Visible = true;
            RefreshList(true);
        }

        Bitmap _builtinPreview;

        void UpdatePreview()
        {
            var part = _detail.Part;
            if (part == null) return;
            if (BuiltinPreview.Handles(part))
            {
                // screws, shafts, nuts: a to-scale drawing of exactly what will be inserted (no catalog picture)
                var drawn = BuiltinPreview.Render(part, _detail.Selection, 480, 270, Theme.Current);
                if (drawn == null) return;                    // e.g. a length still being typed: keep the last one
                var old = _builtinPreview;
                _builtinPreview = drawn;
                _detail.Preview = drawn;
                old?.Dispose();
                return;
            }
            var thumb = VariantResolver.FindVariant(part, _detail.Selection)?.Thumbnail ?? part.DisplayThumbnail;
            _detail.Preview = thumb != null && _thumbs.TryGetValue(thumb, out var img) ? img : Thumb(part.DisplayThumbnail);
            if (thumb != null) LoadThumb(thumb, i => { if (_detail.Part == part) _detail.Preview = i; });
        }

        void ToggleFavorite(CatalogPart part)
        {
            if (part == null || _ctx == null) return;
            _ctx.Settings.ToggleFavorite(part.Id);
            _ctx.SaveSettings();
            if (_list.Visible) RefreshList(true);
        }

        // ================================================================= menus
        void ShowPartMenu(CatalogPart part, Point screen)
        {
            var m = MenuRenderer.NewMenu();
            m.Items.Add("Insert with defaults", null, (s, e) => DoInsert(part, VariantResolver.DefaultSelection(part), false, part.ConnectorNames.FirstOrDefault()));
            m.Items.Add("Choose options…", null, (s, e) => OpenPart(part, null));
            m.Items.Add("Replace selected component", null, (s, e) => DoInsert(part, VariantResolver.DefaultSelection(part), true));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(_ctx.Settings.IsFavorite(part.Id) ? "Remove from favourites" : "Add to favourites", null, (s, e) => ToggleFavorite(part));
            AddLinkItems(m, part);
            m.Show(screen);
        }

        void ShowDetailMenu(Point screen)
        {
            var part = _detail.Part;
            if (part == null) return;
            var m = MenuRenderer.NewMenu();
            m.Items.Add("Replace selected component", null, (s, e) => DoInsert(part, _detail.Selection, true));
            m.Items.Add("Load options from selected component", null, (s, e) => LoadFromSelection());
            AddLinkItems(m, part);
            m.Show(screen);
        }

        void AddLinkItems(ContextMenuStrip m, CatalogPart part)
        {
            if (part.ProductUrl == null && !part.Properties.ContainsKey("PartNo")) return;
            m.Items.Add(new ToolStripSeparator());
            if (part.ProductUrl != null) m.Items.Add("Open product page", null, (s, e) => Process.Start(part.ProductUrl));
            if (part.Properties.TryGetValue("PartNo", out var pn))
                m.Items.Add($"Copy part number ({pn})", null, (s, e) => Clipboard.SetText(pn));
        }

        void ShowVendorMenu()
        {
            if (_catalog == null) return;
            var m = MenuRenderer.NewMenu();
            var all = new ToolStripMenuItem("All vendors") { Checked = _vendor == null };
            all.Click += (s, e) => { _vendor = null; RefreshList(); };
            m.Items.Add(all);
            m.Items.Add(new ToolStripSeparator());
            foreach (var v in _catalog.Vendors)
            {
                var item = new ToolStripMenuItem(v) { Checked = v == _vendor };
                item.Click += (s, e) => { _vendor = v; RefreshList(); };
                m.Items.Add(item);
            }
            m.Show(_filter, new Point(_filter.Width - m.PreferredSize.Width, _filter.Height));
        }

        void ToggleTheme()
        {
            var next = Theme.Current == Theme.Dark ? "light" : "dark";
            Theme.Set(next);
            if (_ctx != null) { _ctx.Settings.Theme = next; _ctx.SaveSettings(); }
        }

        // ================================================================ actions
        void DoInsert(CatalogPart part, IDictionary<string, string> sel, bool replace, string mateBy = null)
        {
            if (part == null || _ctx == null) return;
            var selection = new Dictionary<string, string>(sel, StringComparer.OrdinalIgnoreCase);
            var problem = VariantResolver.Validate(part, selection);
            if (problem != null) { SetStatus(problem, true); return; }

            SetBusy(true, $"Getting {part.Name}…");
            RunBackground(() => _ctx.Preparer.FetchSource(part, selection), source =>
            {
                try
                {
                    SetStatus(replace ? "Replacing…" : "Inserting…");
                    Cursor.Current = Cursors.WaitCursor;
                    if (replace) _ctx.Inserter.ReplaceSelected(part, selection, source);
                    else _ctx.Inserter.Insert(part, selection, source, mateBy);
                    _ctx.Settings.AddRecent(part.Id);
                    _ctx.SaveSettings();
                    var summary = VariantResolver.Summary(selection);
                    SetStatus(_ctx.Inserter.LastNote ?? $"{(replace ? "Replaced with" : "Inserted")} {part.Name}{(summary == "" ? "" : $"  ·  {summary}")}");
                    if (_list.Visible) RefreshList(true);
                }
                catch (Exception ex) { ReportError(ex); }
                finally { SetBusy(false); }
            }, ex => { SetBusy(false); ReportError(ex); });
        }

        void OnDragPart(CatalogPart part)
        {
            var selection = _detail.Part == part ? new Dictionary<string, string>(_detail.Selection, StringComparer.OrdinalIgnoreCase)
                                                 : VariantResolver.DefaultSelection(part);
            string path;
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                SetStatus($"Preparing {part.Name}…");
                path = _ctx.Inserter.PrepareForDrop(part, selection);
            }
            catch (Exception ex) { ReportError(ex); return; }
            SetStatus(_ctx.Inserter.LastNote ?? $"Drop {part.Name} into the assembly");
            if (DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link) != DragDropEffects.None)
            {
                _ctx.Settings.AddRecent(part.Id);
                _ctx.SaveSettings();
                RefreshList(true);
            }
        }

        void LoadFromSelection()
        {
            if (_catalog == null || _ctx == null) return;
            try
            {
                var info = _ctx.Inserter.ReadSelected();
                if (info == null) { SetStatus("Select a component that was inserted with Redbacks Design Lib.", true); return; }
                var part = _catalog.Find(info.Value.id);
                if (part == null) { SetStatus($"'{info.Value.id}' isn't in the current library.", true); return; }
                OpenPart(part, info.Value.values);
                SetStatus($"Loaded {part.Name}: change options, then ⋯ › Replace selected component.");
            }
            catch (Exception ex) { ReportError(ex); }
        }

        void OpenSettings()
        {
            if (_ctx == null) return;
            using (var dlg = new SettingsForm(_ctx))
            {
                var oldSource = _ctx.Settings.CatalogSource;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _ctx.SaveSettings();
                if (!string.Equals(oldSource, _ctx.Settings.CatalogSource, StringComparison.OrdinalIgnoreCase) || dlg.CacheCleared)
                    ReloadCatalog();
            }
        }

        // ================================================================ helpers
        static Exception Unwrap(Exception ex) => ex is AggregateException agg && agg.InnerExceptions.Count == 1 ? agg.InnerException : ex;

        void ReportError(Exception ex)
        {
            ex = Unwrap(ex);
            if (ex is UserException || ex is LibraryException)
            {
                SetStatus(ex.Message.Split('\n')[0], true);
                MessageBox.Show(this, ex.Message, "Redbacks Design Lib", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                AppPaths.WriteLog("error: " + ex);
                SetStatus("Something went wrong; see the log.", true);
                MessageBox.Show(this, $"{ex.Message}\n\nDetails were written to {AppPaths.Log}", "Redbacks Design Lib", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void SetBusy(bool busy, string message = null)
        {
            _detail.InsertEnabled = !busy;
            _bearing.InsertEnabled = !busy;
            UseWaitCursor = busy;
            if (message != null) SetStatus(message);
        }

        void SetStatus(string text, bool error = false)
        {
            _statusIsError = error;
            _status.Text = text;
            _status.ForeColor = error ? Theme.Current.Error : Theme.Current.Muted;
        }

        void SafeInvoke(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { /* pane closed */ }
        }

        void RunBackground<T>(Func<T> work, Action<T> onDone, Action<Exception> onError)
        {
            Task.Run(work).ContinueWith(t => SafeInvoke(() =>
            {
                if (t.IsFaulted) onError(t.Exception);
                else onDone(t.Result);
            }));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.Changed -= ApplyTheme;
                _thumbCts?.Cancel();
                _searchTimer.Dispose();
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
