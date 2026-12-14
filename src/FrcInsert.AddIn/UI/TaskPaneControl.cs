using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FrcInsert.Core;
using FrcInsert.SolidWorks;

namespace FrcInsert.UI
{
    /// <summary>
    /// The Redbacks Design Lib task pane.
    ///   header:  [logo] Redbacks Design Lib | ▤ Library            ⌂ ✎ ⟳ ☀ ⚙
    ///   search:  [🔍 Search Library…                    ] [filter]
    ///   body:    sectioned list (Favourites, folded by default / Library categories) or the part page
    /// </summary>
    [ComVisible(true)]
    [Guid("CA63C73A-AB22-4D57-8431-596A945707C2")]
    [ProgId(ProgIdName)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class TaskPaneControl : UserControl
    {
        public const string ProgIdName = "FrcInsert.TaskPane";
        const string SecFavorites = "fav", SecLibrary = "lib";
        // list pictures are drawn at 36 px: decode at 2x for high-DPI screens, and only keep the most recent few hundred
        const int ListThumbSize = 72, ThumbCacheSize = 300, PreviewSize = 320;

        AddinContext _ctx;
        Catalog _catalog;
        string _category;                      // current drill-down path, null = home
        string _vendor;                        // vendor filter, null = all
        readonly HashSet<string> _collapsed = new HashSet<string> { SecFavorites };   // favourites start folded away
        readonly ThumbCache _thumbs = new ThumbCache(ThumbCacheSize);
        readonly HashSet<string> _thumbLoading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _thumbFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource _thumbCts;

        // header
        readonly Panel _header = new Panel { Dock = DockStyle.Top, Height = 48 };
        readonly Logo _logo = new Logo();
        readonly Label _appName = new Label { UseMnemonic = false, Text = "Redbacks Design Lib", AutoSize = false, AutoEllipsis = true, Font = Theme.UiBold };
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
        // the status line grows to two lines for longer messages (validation errors were cut off)
        readonly Label _status = new Label { UseMnemonic = false, Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.UiSmall, Padding = new Padding(10, 0, 6, 0) };
        readonly ToolTip _tips = new ToolTip();
        readonly System.Windows.Forms.Timer _searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
        // a lab PC's first library download: look for its catalog.json every so often and show the parts once it lands
        readonly System.Windows.Forms.Timer _waitForLibrary = new System.Windows.Forms.Timer { Interval = 60_000 };
        enum StatusKind { Info, Error, Success }
        StatusKind _statusKind;
        bool _busy, _askedUnsaved;
        string _busyName;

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
            _status.SizeChanged += (s, e) => FitStatus();
            _programTabs.SelectedChanged += (s, e) => Guard(() =>
            {
                if (_ctx == null) return;
                _ctx.Settings.Program = _programTabs.Selected;
                _ctx.SaveSettings();
                _category = null;
                if (_detail.Visible || _bearing.Visible) CloseDetail(); else RefreshList();
                SetStatus($"{Filtered.Count()} {_programTabs.Selected} parts");
            });

            _tips.SetToolTip(_home, "Home");
            _tips.SetToolTip(_editSel, "Edit the selected component's options");
            _tips.SetToolTip(_refresh, "Reload library");
            _tips.SetToolTip(_settingsBtn, "Settings");
            _tips.SetToolTip(_filter, "Filter by vendor");

            _searchTimer.Tick += (s, e) => Guard(() =>
            {
                _searchTimer.Stop();
                // typing on a part page: go back to the list, where the results are
                if ((_detail.Visible || _bearing.Visible) && _search.Text.Trim().Length > 0) ShowList();
                RefreshList();
            });
            _search.Box.TextChanged += (s, e) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _waitForLibrary.Tick += (s, e) => Guard(() => { if (!LabLibraryStillDownloading()) { _waitForLibrary.Stop(); ReloadCatalog(); } });
            _search.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _search.Text = ""; e.Handled = e.SuppressKeyPress = true; } };
            _home.Click += (s, e) => Guard(GoHome);
            _refresh.Click += (s, e) => Guard(ReloadCatalog);
            _settingsBtn.Click += (s, e) => Guard(OpenSettings);
            _themeBtn.Click += (s, e) => Guard(ToggleTheme);
            _editSel.Click += (s, e) => Guard(LoadFromSelection);
            _filter.Click += (s, e) => Guard(ShowVendorMenu);

            _list.ThumbFor = p =>
                p.Builtin == "bearing" ? (_bearingIcon ?? (_bearingIcon = BearingPreview.Icon(64))) :
                p.Builtin != null && p.Builtin.StartsWith("screw") ? (_screwIcon ?? (_screwIcon = ScrewIcon.Draw(64))) :
                p.Builtin == "shaft" ? (_shaftIcon ?? (_shaftIcon = ShaftIcon.Draw(64))) :
                p.Builtin != null && p.Builtin.StartsWith("nut") ? (_nutIcon ?? (_nutIcon = NutIcon.Draw(64))) :
                Thumb(p.DisplayThumbnail);
            _list.CategoryThumb = CategoryThumb;
            _list.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _list.OpenPart += p => Guard(() => OpenPart(p, SearchSelection(p)));
            _list.InsertPart += p => Guard(() => DoInsert(p, SearchSelection(p) ?? VariantResolver.DefaultSelection(p), false, p.ConnectorNames.FirstOrDefault()));
            _list.ToggleFavorite += p => Guard(() => ToggleFavorite(p));
            _list.PartMenu += (p, pt) => Guard(() => ShowPartMenu(p, pt));
            _list.OpenCategory += c => Guard(() => { _category = c; RefreshList(); });
            _list.Back += () => Guard(() => { _category = ParentOf(_category); RefreshList(); });
            _list.ToggleSection += r => Guard(() => { if (!_collapsed.Remove(r.Key)) _collapsed.Add(r.Key); RefreshList(true); });
            _list.DragPart += p => Guard(() => OnDragPart(p));

            _detail.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _detail.Closed += () => Guard(CloseDetail);
            // after ✎ (edit mode) the main button replaces the selected component instead of adding another
            _detail.InsertClicked += () => Guard(() => DoInsert(_detail.Part, _detail.Selection, _detail.EditMode, _detail.MateBy, _detail.MateChosen));
            _detail.FavoriteClicked += () => Guard(() => ToggleFavorite(_detail.Part));
            _detail.SelectionChanged += () => Guard(UpdatePreview);
            _detail.MoreClicked += pt => Guard(() => ShowDetailMenu(pt));

            _bearing.IsFavorite = p => _ctx?.Settings.IsFavorite(p.Id) == true;
            _bearing.Closed += () => Guard(CloseDetail);
            _bearing.FavoriteClicked += () => Guard(() => ToggleFavorite(_bearing.Part));
            _bearing.InsertClicked += () => Guard(() =>
            {
                var sel = _bearing.SelectionForInsert();
                if (sel != null) DoInsert(_bearing.Part, sel, _bearing.EditMode, _bearing.MateBy, _bearing.MateChosen);
            });
            _bearing.MoreClicked += pt => Guard(() =>
            {
                var m = MenuRenderer.NewMenu();
                if (_bearing.EditMode)
                    Item(m, "Insert as a new component", () =>
                    {
                        var sel = _bearing.SelectionForInsert();
                        if (sel != null) DoInsert(_bearing.Part, sel, false, _bearing.MateBy, _bearing.MateChosen);
                    });
                else
                    Item(m, "Replace selected component", () =>
                    {
                        var sel = _bearing.SelectionForInsert();
                        if (sel != null) DoInsert(_bearing.Part, sel, true);
                    });
                Item(m, "Load sizes from selected component", LoadFromSelection);
                m.Show(pt);
            });
            ResumeLayout(true);
        }

        void LayoutHeader()
        {
            var x = _header.Width - 8;
            foreach (var b in new[] { _settingsBtn, _themeBtn, _refresh, _editSel, _home })
            {
                x -= b.Width + 2;
                b.Location = new Point(x, (_header.Height - b.Height) / 2);
            }
            // a narrow pane drops the logo before it cuts the name short (the name still ellipsises, with a tooltip, below that)
            var nameW = TextRenderer.MeasureText(_appName.Text, Theme.UiBold).Width;
            _logo.Visible = _home.Left - 4 - (10 + _logo.Width + 9) >= nameW;
            _logo.Location = new Point(10, (_header.Height - _logo.Height) / 2);
            // two lines next to the logo: "Redbacks Design Lib" and, smaller, the library in use
            var left = _logo.Visible ? _logo.Right + 9 : 10;
            var width = Math.Max(16, _home.Left - left - 4);
            var nameH = TextRenderer.MeasureText("Ag", Theme.UiBold).Height;
            var libH = TextRenderer.MeasureText("Ag", Theme.UiSmall).Height;
            var top = (_header.Height - nameH - libH) / 2;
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
            _status.ForeColor = StatusColor;
            _themeBtn.Glyph = t == Theme.Dark ? Glyphs.Sun : Glyphs.Moon;
            _tips.SetToolTip(_themeBtn, t == Theme.Dark ? "Light theme" : "Dark theme");
            // builder drawings bake the theme's colours in: redraw, or their captions vanish on the new background
            if (_detail.Visible) UpdatePreview();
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
                    if (LabLibraryStillDownloading())
                    {
                        SetStatus("Vendor parts are still downloading to this PC (first time only): they appear here by themselves when done.");
                        _tips.SetToolTip(_status, "Progress: " + Path.Combine(AppPaths.Machine, "updater.log") + "\nThe built-in parts work now.");
                        _waitForLibrary.Start();
                        return;
                    }
                    SetStatus(Unwrap(err).Message.Split('\n')[0], true);
                    _tips.SetToolTip(_status, Unwrap(err).Message);
                });
        }

        /// <summary>
        /// True on a lab PC whose first library download hasn't finished: the updater (scripts\lab-updater.ps1) writes
        /// catalog.json last, so until then the library folder has no catalog.
        /// </summary>
        bool LabLibraryStillDownloading()
        {
            var source = _ctx?.Settings.CatalogSource;
            if (string.IsNullOrWhiteSpace(source) || source.Contains("://")) return false;
            try
            {
                var catalog = source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? source : Path.Combine(source, "catalog.json");
                return !File.Exists(catalog) && File.Exists(Path.Combine(AppPaths.Machine, "updater.json"));
            }
            catch (ArgumentException) { return false; }   // not a usable path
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
                if (again != null) OpenPart(again, _detail.Selection, _detail.EditMode); else CloseDetail();
            }
        }

        /// <summary>An exception no handler caught (see SwAddin): show it in the status line rather than crash SOLIDWORKS.</summary>
        public void ReportUnhandled(Exception ex)
        {
            if (IsDisposed) return;
            SetStatus("Something went wrong: " + Unwrap(ex).Message.Split('\n')[0] + " (details in the log)", true);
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
            var builder = BuilderSelection(p);
            if (builder != null) return builder;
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

        /// <summary>A bearing code ("6205ZZ") or metric screw ("M5x12") typed in search: that builder, already filled in.</summary>
        IDictionary<string, string> BuilderSelection(CatalogPart p)
        {
            var text = _search.Text.Trim();
            if (text.Length < 2 || p.Builtin == null) return null;
            if (p.Builtin == "bearing")
            {
                var m = Bearings.Parse(text);
                return m == null ? null : Bearings.ToSelection(m.Spec, m.Code);
            }
            if (p.Builtin == "screw-metric")
            {
                var m = Regex.Match(text, "^(M\\d+(?:\\.\\d+)?)\\s*[x×]\\s*(\\d+(?:\\.\\d+)?)$", RegexOptions.IgnoreCase);
                var size = m.Success ? p.Parameters.FirstOrDefault(x => x.Key == "Size")?.Options
                    .FirstOrDefault(o => o.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) : null;
                if (size == null) return null;
                var sel = VariantResolver.DefaultSelection(p);
                sel["Size"] = size;
                sel["Length"] = m.Groups[2].Value;
                return sel;
            }
            return null;
        }

        static bool InCategory(CatalogPart p, string cat) =>
            p.Category.Equals(cat, StringComparison.OrdinalIgnoreCase) || p.Category.StartsWith(cat + "/", StringComparison.OrdinalIgnoreCase);

        static string ParentOf(string cat) => cat == null || !cat.Contains("/") ? null : cat.Substring(0, cat.LastIndexOf('/'));
        static string LastSegment(string cat) => cat.Substring(cat.LastIndexOf('/') + 1);

        void RefreshList(bool keepScroll = false)
        {
            if (_catalog == null) return;
            var rows = new List<BrowserList.Row>();
            BrowserList.Row Section(string key, string title, string glyph, Func<Color> color = null) =>
                new BrowserList.Row { Kind = BrowserList.Kind.Section, Key = key, Title = title, Glyph = glyph, GlyphColor = color, Collapsed = _collapsed.Contains(key) };
            BrowserList.Row PartRow(CatalogPart p) => new BrowserList.Row { Kind = BrowserList.Kind.Part, Part = p };
            BrowserList.Row Empty(string text, string glyph) => new BrowserList.Row { Kind = BrowserList.Kind.Empty, Title = text, Glyph = glyph };
            var byName = StringComparer.OrdinalIgnoreCase;
            var program = _programTabs.Selected;

            // the vendor filter shows as a chip, so a filtered list is never mistaken for the whole library
            if (_vendor != null)
                rows.Add(new BrowserList.Row
                {
                    Kind = BrowserList.Kind.Hint, Glyph = Glyphs.Filter, Title = $"Vendor: {_vendor}   ✕",
                    Click = () => { _vendor = null; RefreshList(); },
                });

            var tokens = _search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 0)
            {
                bool Match(CatalogPart p) { var s = p.SearchText; return tokens.All(s.Contains) || BuilderSelection(p) != null; }
                var hits = Filtered.Where(Match).OrderBy(p => p.Builtin != null && BuilderSelection(p) != null ? 0 : 1).ThenBy(p => p.Name, byName).ToList();
                rows.Add(new BrowserList.Row { Kind = BrowserList.Kind.Section, Key = "search", Title = $"Results ({hits.Count})", Glyph = Glyphs.Search, Collapsible = false });
                rows.AddRange(hits.Select(PartRow));
                if (hits.Count == 0)
                {
                    // say where the matches are rather than leave "nothing" when a tab or a filter hides them
                    var empty = Empty("No parts match your search", Glyphs.Search);
                    var other = program == "FRC" ? "FTC" : "FRC";
                    var otherVendors = _vendor == null ? 0 : _catalog.Parts.Count(p => p.IsFor(program) && Match(p));
                    var otherProgram = _catalog.Parts.Count(p => p.IsFor(other) && Match(p));
                    string Matches(int n) => n == 1 ? "1 match" : $"{n} matches";
                    if (otherVendors > 0)
                    {
                        empty.Subtitle = $"{Matches(otherVendors)} from other vendors – click to show all";
                        empty.Click = () => { _vendor = null; RefreshList(); };
                    }
                    else if (otherProgram > 0)
                    {
                        empty.Subtitle = $"{Matches(otherProgram)} in {other} – click to switch";
                        empty.Click = () => { _vendor = null; _programTabs.Selected = other; };
                    }
                    rows.Add(empty);
                }
            }
            else if (_category != null)
            {
                rows.Add(new BrowserList.Row { Kind = BrowserList.Kind.Back, Title = _category.Replace("/", "  /  "), Category = _category });
                var first = rows.Count;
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
                if (rows.Count == first) rows.Add(Empty("Nothing here" + (_vendor != null ? $" from {_vendor}" : ""), Glyphs.Folder));
            }
            else
            {
                // favourites from every tab and vendor: a favourite never "disappears" behind a filter
                var favs = _catalog.Parts.Where(p => _ctx.Settings.IsFavorite(p.Id)).OrderBy(p => p.Name, byName).ToList();
                var fav = Section(SecFavorites, "Favourites", Glyphs.HeartFill, () => Theme.Current.Heart);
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
                // only the built-in builders: no library loaded (first run, or the address is wrong)
                if (_catalog.Parts.All(p => p.Builtin != null))
                {
                    var none = Empty("No parts library yet", Glyphs.Library);
                    none.Subtitle = "Open ⚙ Settings to choose one";
                    none.Click = () => SafeInvoke(OpenSettings);
                    rows.Add(none);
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
            if (_thumbs.TryGet(rel, out var img)) return img;
            LoadThumb(rel);
            return null;
        }

        /// <summary>A category tile shows its first part that has a picture (loading it on demand).</summary>
        Image CategoryThumb(string cat)
        {
            string first = null;
            foreach (var r in Filtered.Where(p => InCategory(p, cat)).Select(p => p.DisplayThumbnail).Where(r => r != null))
            {
                if (_thumbs.TryGet(r, out var img)) return img;
                if (first == null && !_thumbFailed.Contains(r)) first = r;
            }
            return first == null ? null : Thumb(first);
        }

        void ResetThumbnails()
        {
            _thumbCts?.Cancel();
            _thumbs.Clear();
            _thumbLoading.Clear();
            _thumbFailed.Clear();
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

        void LoadThumb(string rel)
        {
            var lib = _ctx?.Library;
            if (lib == null || rel == null || _thumbs.Contains(rel) || _thumbFailed.Contains(rel)) return;
            if (!_thumbLoading.Add(rel)) return;
            var cts = _thumbCts ?? (_thumbCts = new CancellationTokenSource());
            if (cts.IsCancellationRequested) cts = _thumbCts = new CancellationTokenSource();
            Task.Run(() =>
            {
                if (cts.IsCancellationRequested) return null;
                var path = lib.TryGetFile(rel);
                return path == null ? null : LoadImage(path, ListThumbSize);
            }).ContinueWith(t => SafeInvoke(() =>
            {
                var img = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                if (cts.IsCancellationRequested) { img?.Dispose(); return; }
                _thumbLoading.Remove(rel);                     // so it can load again after the cache drops it
                if (img == null) { _thumbFailed.Add(rel); return; }
                _thumbs.Add(rel, img);
                _list.Invalidate();
            }));
        }

        static Image LoadImage(string path, int size)
        {
            try
            {
                using (var src = Image.FromFile(path))
                {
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

        /// <summary>List-size pictures; past the cap the least recently drawn are disposed (and reload if scrolled back to).</summary>
        sealed class ThumbCache
        {
            readonly int _cap;
            readonly LinkedList<KeyValuePair<string, Image>> _order = new LinkedList<KeyValuePair<string, Image>>();
            readonly Dictionary<string, LinkedListNode<KeyValuePair<string, Image>>> _map =
                new Dictionary<string, LinkedListNode<KeyValuePair<string, Image>>>(StringComparer.OrdinalIgnoreCase);

            public ThumbCache(int cap) { _cap = cap; }

            public bool Contains(string key) => _map.ContainsKey(key);

            public bool TryGet(string key, out Image img)
            {
                img = null;
                if (!_map.TryGetValue(key, out var node)) return false;
                _order.Remove(node);
                _order.AddFirst(node);
                img = node.Value.Value;
                return true;
            }

            public void Add(string key, Image img)
            {
                if (_map.ContainsKey(key)) { img.Dispose(); return; }
                _map[key] = _order.AddFirst(new KeyValuePair<string, Image>(key, img));
                while (_order.Count > _cap)
                {
                    var last = _order.Last;
                    _order.RemoveLast();
                    _map.Remove(last.Value.Key);
                    last.Value.Value.Dispose();
                }
            }

            public void Clear()
            {
                foreach (var kv in _order) kv.Value.Dispose();
                _order.Clear();
                _map.Clear();
            }
        }

        // ============================================================ part page
        /// <param name="edit">Opened by ✎ from a selected component: the main button replaces it.</param>
        void OpenPart(CatalogPart part, IDictionary<string, string> values, bool edit = false)
        {
            if (part.Builtin == "bearing")
            {
                _bearing.Show(part, values);
                _bearing.EditMode = edit;
                _bearing.Visible = true;
                _detail.Visible = false;
                _list.Visible = false;
                return;
            }
            _detail.Show(part, values);
            _detail.EditMode = edit;
            _detail.Visible = true;
            _bearing.Visible = false;
            _list.Visible = false;
            UpdatePreview();
        }

        /// <summary>Top-level folders in FRCDesignApp's order (its FRCDesignLib groups); anything else follows alphabetically.</summary>
        static readonly string[] TopOrder =
        {
            "Fasteners", "Bearings & Bushings", "Gears", "Pulleys & Belt Accessories", "Sprockets & Chain Accessories", "Wheels",
            "Gearboxes", "Spacers & Standoffs", "Shaft & Bearing Accessories", "Control System", "Sensors & Cameras",
            "Motors & Servos", "Pneumatics", "Structure", "Extrusions & Shafts", "Swerve", "Linear Mechanism Components",
            "Mechanisms", "Field & Game Elements", "Other",
        };

        /// <summary>Back to the home page from anywhere: closes a part page, leaves folders, clears the search and vendor filter.</summary>
        void GoHome()
        {
            _category = null;
            _vendor = null;
            _searchTimer.Stop();
            if (_search.Text.Length > 0) _search.Text = "";
            ShowList();
            RefreshList();                     // not keepScroll: home starts at the top
        }

        void ShowList()
        {
            _detail.Visible = false;
            _bearing.Visible = false;
            _list.Visible = true;
        }

        void CloseDetail()
        {
            ShowList();
            RefreshList(true);
        }

        Bitmap _builtinPreview;
        Image _previewImage;                   // the part page's own, large picture (never one from the list cache)
        string _previewRel;
        CatalogPart _previewPart;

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
            var rel = VariantResolver.FindVariant(part, _detail.Selection)?.Thumbnail ?? part.DisplayThumbnail;
            if (rel == _previewRel && part == _previewPart && _previewImage != null) { _detail.Preview = _previewImage; return; }
            // another part: don't show the last part's picture while this one loads (another option of the same part: keep it)
            if (part != _previewPart) _detail.Preview = null;
            _previewRel = rel;
            _previewPart = part;
            var lib = _ctx?.Library;
            if (rel == null || lib == null) { SetPreviewImage(null); return; }
            Task.Run(() =>
            {
                var path = lib.TryGetFile(rel);
                return path == null ? null : LoadImage(path, PreviewSize);
            }).ContinueWith(t => SafeInvoke(() =>
            {
                var img = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                if (_previewRel != rel || _previewPart != part || _detail.Part != part) { img?.Dispose(); return; }
                SetPreviewImage(img);
            }));
        }

        void SetPreviewImage(Image img)
        {
            var old = _previewImage;
            _previewImage = img;
            _detail.Preview = img;
            if (old != null && old != img) old.Dispose();
        }

        void ToggleFavorite(CatalogPart part)
        {
            if (part == null || _ctx == null) return;
            _ctx.Settings.ToggleFavorite(part.Id);
            _ctx.SaveSettings();
            if (_list.Visible) RefreshList(true);
        }

        // ================================================================= menus
        /// <summary>
        /// Adds a menu item whose action runs once the menu has closed (a message box or a drag started inside a menu
        /// click confuses the menu, which disposes itself on closing), guarded so an error can't crash SOLIDWORKS.
        /// </summary>
        void Item(ContextMenuStrip m, string text, Action action)
        {
            var item = new ToolStripMenuItem(text.Replace("&", "&&"));
            item.Click += (s, e) => SafeInvoke(() => Guard(action));
            m.Items.Add(item);
        }

        void ShowPartMenu(CatalogPart part, Point screen)
        {
            var m = MenuRenderer.NewMenu();
            Item(m, "Insert with defaults", () => DoInsert(part, VariantResolver.DefaultSelection(part), false, part.ConnectorNames.FirstOrDefault()));
            Item(m, "Choose options…", () => OpenPart(part, null));
            Item(m, "Replace selected component", () => DoInsert(part, VariantResolver.DefaultSelection(part), true));
            m.Items.Add(new ToolStripSeparator());
            Item(m, _ctx.Settings.IsFavorite(part.Id) ? "Remove from favourites" : "Add to favourites", () => ToggleFavorite(part));
            AddLinkItems(m, part);
            m.Show(screen);
        }

        void ShowDetailMenu(Point screen)
        {
            var part = _detail.Part;
            if (part == null) return;
            var m = MenuRenderer.NewMenu();
            // in edit mode the main button replaces, so plain Insert lives here (and the other way round)
            if (_detail.EditMode) Item(m, "Insert as a new component", () => DoInsert(part, _detail.Selection, false, _detail.MateBy, _detail.MateChosen));
            else Item(m, "Replace selected component", () => DoInsert(part, _detail.Selection, true));
            Item(m, "Load options from selected component", LoadFromSelection);
            AddLinkItems(m, part);
            m.Show(screen);
        }

        void AddLinkItems(ContextMenuStrip m, CatalogPart part)
        {
            if (part.ProductUrl == null && !part.Properties.ContainsKey("PartNo")) return;
            m.Items.Add(new ToolStripSeparator());
            if (part.ProductUrl != null)
                Item(m, "Open product page", () =>
                {
                    try { Process.Start(part.ProductUrl); }
                    catch (Exception e) { SetStatus($"Couldn't open {part.ProductUrl}: {e.Message}", true); }
                });
            if (part.Properties.TryGetValue("PartNo", out var pn))
                Item(m, $"Copy part number ({pn})", () =>
                {
                    try { Clipboard.SetText(pn); SetSuccess($"Copied {pn}"); }
                    catch (Exception e) { SetStatus("Couldn't use the clipboard (another program has it open): " + e.Message, true); }
                });
        }

        void ShowVendorMenu()
        {
            if (_catalog == null) return;
            var m = MenuRenderer.NewMenu();
            var all = new ToolStripMenuItem("All vendors") { Checked = _vendor == null };
            all.Click += (s, e) => Guard(() => { _vendor = null; RefreshList(); });
            m.Items.Add(all);
            m.Items.Add(new ToolStripSeparator());
            foreach (var v in _catalog.Vendors)
            {
                var item = new ToolStripMenuItem(v.Replace("&", "&&")) { Checked = v == _vendor };
                item.Click += (s, e) => Guard(() => { _vendor = v; RefreshList(); });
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
        /// <param name="mateChosen">The student picked the connector on the part page (not a list insert's default),
        /// so if nothing was selected to mate to, a tip says how.</param>
        void DoInsert(CatalogPart part, IDictionary<string, string> sel, bool replace, string mateBy = null, bool mateChosen = false)
        {
            if (part == null || _ctx == null) return;
            // one insert at a time: a second click while SOLIDWORKS is still importing would insert twice
            if (_busy) { SetStatus($"Still inserting {_busyName}…"); return; }
            var selection = new Dictionary<string, string>(sel, StringComparer.OrdinalIgnoreCase);
            var problem = VariantResolver.Validate(part, selection);
            if (problem != null) { SetStatus(problem, true); return; }

            // nothing open to insert into: say so now, not after a download and a minute of importing
            (bool isAssembly, bool saved, bool copiesIntoProject) target;
            try { target = _ctx.Inserter.CheckTarget(); }
            catch (UserException ex) { SetStatus(ex.Message, true); return; }
            if (replace && !target.isAssembly) { SetStatus("Replace works in assemblies: select the component you want to swap.", true); return; }
            if (!target.saved && target.copiesIntoProject && !InsertIntoUnsaved(target.isAssembly)) return;

            var importing = $"Importing {part.Name} from STEP (first time only, can take a minute)…";
            SetBusy(true, part.Name, _ctx.Preparer.IsConverted(part, selection) ? $"Getting {part.Name}…" : importing);
            RunBackground(() => _ctx.Preparer.FetchSource(part, selection), source =>
            {
                try
                {
                    // the import / configuration runs here on SOLIDWORKS' thread and blocks the pane: say so first
                    SetStatus(!_ctx.Preparer.IsConverted(part, selection) ? importing : replace ? $"Replacing with {part.Name}…" : $"Inserting {part.Name}…");
                    _status.Update();
                    Cursor.Current = Cursors.WaitCursor;
                    if (replace) _ctx.Inserter.ReplaceSelected(part, selection, source);
                    else _ctx.Inserter.Insert(part, selection, source, mateBy);
                    _ctx.Settings.AddRecent(part.Id);
                    _ctx.SaveSettings();
                    var summary = VariantResolver.Summary(selection);
                    var text = $"{(replace ? "Replaced with" : "Inserted")} {part.Name}{(summary == "" ? "" : $"  ·  {summary}")}";
                    var ins = _ctx.Inserter;
                    if (ins.LastNote != null) text += "  ·  " + ins.LastNote;
                    if (ins.MateProblem != null) SetStatus(text + "  ·  not mated: " + ins.MateProblem, true);
                    else if (mateChosen && ins.MateSkipped)
                        SetSuccess(text + $"  ·  Tip: select a coordinate system in the assembly first to snap '{mateBy}' onto it");
                    else SetSuccess(text);
                    if (_list.Visible) RefreshList(true);
                }
                catch (Exception ex) { ReportError(ex); }
                finally { SetBusy(false); }
            }, ex => { SetBusy(false); ReportError(ex); });
        }

        /// <summary>
        /// The first insert (per session) into a document that was never saved: its parts can't go into a COTS folder
        /// next to it, so they'd link to this PC's cache and be missing on every other computer. Offer to stop and save.
        /// </summary>
        bool InsertIntoUnsaved(bool isAssembly)
        {
            if (_askedUnsaved) return true;
            var doc = isAssembly ? "assembly" : "part";
            var folder = string.IsNullOrWhiteSpace(_ctx.Settings.CotsFolderName) ? "COTS" : _ctx.Settings.CotsFolderName.Trim();
            var answer = MessageBox.Show(this,
                $"This {doc} hasn't been saved yet, so inserted parts can't go into its {folder} folder. They'd link to files " +
                $"on this PC only, and be missing on other computers.\n\nSave the {doc} first?\n\n" +
                $"Yes: stop here, so you can save it (Ctrl+S) and insert again.\nNo: insert anyway.",
                "Redbacks Design Lib", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) { SetStatus($"Save the {doc} (Ctrl+S), then insert again."); return false; }
            _askedUnsaved = true;                       // "insert anyway" once is enough for this session
            return true;
        }

        void OnDragPart(CatalogPart part)
        {
            if (_ctx == null) return;
            if (_busy) { SetStatus($"Still inserting {_busyName}…"); return; }
            var selection = _detail.Part == part ? new Dictionary<string, string>(_detail.Selection, StringComparer.OrdinalIgnoreCase)
                                                 : new Dictionary<string, string>(SearchSelection(part) ?? VariantResolver.DefaultSelection(part), StringComparer.OrdinalIgnoreCase);
            var problem = VariantResolver.Validate(part, selection);
            if (problem != null) { SetStatus(problem, true); return; }

            if (!_ctx.Preparer.IsReady(part, selection))
            {
                // downloading or importing now would freeze the pane mid-drag (and the drop then quietly fails):
                // get it ready in the background, then they drag again
                var importing = $"Importing {part.Name} from STEP (first time only, can take a minute)… drag again when it's ready";
                SetBusy(true, part.Name, _ctx.Preparer.IsConverted(part, selection) ? $"Preparing {part.Name}… drag again in a moment" : importing);
                RunBackground(() => _ctx.Preparer.FetchSource(part, selection), source =>
                {
                    try
                    {
                        if (!_ctx.Preparer.IsConverted(part, selection))
                        {
                            SetStatus(importing);
                            _status.Update();
                            Cursor.Current = Cursors.WaitCursor;
                            _ctx.Preparer.Prepare(part, selection, source);
                        }
                        SetSuccess($"{part.Name} is ready: drag it in again, or click Insert");
                    }
                    catch (Exception ex) { ReportError(ex); }
                    finally { SetBusy(false); }
                }, ex => { SetBusy(false); ReportError(ex); });
                return;
            }

            string path;
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                SetStatus($"Preparing {part.Name}…");
                _status.Update();
                path = _ctx.Inserter.PrepareForDrop(part, selection);
            }
            catch (Exception ex) { ReportError(ex); return; }
            SetStatus($"Drop {part.Name} into the assembly" + (_ctx.Inserter.LastNote != null ? "  ·  " + _ctx.Inserter.LastNote : ""));
            if (DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link) != DragDropEffects.None)
            {
                _ctx.Settings.AddRecent(part.Id);
                _ctx.SaveSettings();
                SetSuccess($"Dropped {part.Name}");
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
                OpenPart(part, info.Value.values, edit: true);
                SetStatus($"Loaded {part.Name}: change options, then Replace.");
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
                // Default units may have changed: rebuild the open page so its boxes show the new unit
                else if (_detail.Visible && _detail.Part != null)
                    OpenPart(_detail.Part, _detail.Selection, _detail.EditMode);
            }
        }

        // ================================================================ helpers
        static Exception Unwrap(Exception ex) => ex is AggregateException agg && agg.InnerExceptions.Count == 1 ? agg.InnerException : ex;

        /// <summary>Runs a click handler; an error goes to the log and the status line instead of .NET's crash dialog.</summary>
        void Guard(Action a)
        {
            try { a(); }
            catch (Exception ex)
            {
                AppPaths.WriteLog("error: " + ex);
                SetStatus("Something went wrong: " + Unwrap(ex).Message.Split('\n')[0] + " (details in the log)", true);
            }
        }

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

        void SetBusy(bool busy, string name = null, string message = null)
        {
            _busy = busy;
            _busyName = busy ? name : null;
            _detail.InsertEnabled = !busy;
            _bearing.InsertEnabled = !busy;
            UseWaitCursor = busy;
            if (message != null)
            {
                SetStatus(message);
                _status.Update();                      // paint now: SOLIDWORKS may be busy for a while
            }
        }

        Color StatusColor => _statusKind == StatusKind.Error ? Theme.Current.Error : _statusKind == StatusKind.Success ? Theme.Current.Success : Theme.Current.Muted;

        void SetStatus(string text, bool error = false) => ShowStatus(text, error ? StatusKind.Error : StatusKind.Info);

        void SetSuccess(string text) => ShowStatus("✓ " + text, StatusKind.Success);

        void ShowStatus(string text, StatusKind kind)
        {
            _statusKind = kind;
            _status.Text = text;
            _status.ForeColor = StatusColor;
            FitStatus();
        }

        /// <summary>One line, or two when the message needs it (the rest still ellipsises; the log has everything).</summary>
        void FitStatus()
        {
            var width = Math.Max(40, _status.Width - _status.Padding.Horizontal);
            var needed = TextRenderer.MeasureText(_status.Text ?? "", _status.Font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            var h = needed > _status.Font.Height * 3 / 2 ? 40 : 24;
            if (_status.Height != h) _status.Height = h;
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
                _thumbs.Clear();
                _previewImage?.Dispose();
                _builtinPreview?.Dispose();
                _searchTimer.Dispose();
                _waitForLibrary.Dispose();
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
