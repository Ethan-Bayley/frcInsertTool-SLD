using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using FrcInsert.Core;
using FrcInsert.SolidWorks;

namespace FrcInsert.UI
{
    public sealed class SettingsForm : Form
    {
        readonly AddinContext _ctx;
        readonly TextBox _source = new TextBox { Dock = DockStyle.Fill };
        readonly CheckBox _copy = new CheckBox { Text = "Copy inserted parts into a folder next to the assembly", AutoSize = true };
        readonly TextBox _cots = new TextBox { Width = 120 };
        readonly NumericUpDown _thumb = new NumericUpDown { Minimum = 32, Maximum = 128, Increment = 8, Width = 60 };
        readonly ComboBox _units = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };

        public bool CacheCleared { get; private set; }

        public SettingsForm(AddinContext ctx)
        {
            _ctx = ctx;
            TextKeys.Attach(_source);
            TextKeys.Attach(_cots);
            Text = "Redbacks Design Lib Settings";
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 300);
            Padding = new Padding(12);

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var browse = new Button { Text = "Folder…", AutoSize = true };
            var reset = new Button { Text = "Default", AutoSize = true };
            browse.Click += (s, e) => BrowseFolder();
            reset.Click += (s, e) => _source.Text = Settings.DefaultCatalog;

            AddRow(grid, "Library", _source, browse);
            AddRow(grid, "", new Label
            {
                Text = "A URL to catalog.json (e.g. GitHub raw) or a local/network folder that contains catalog.json.",
                AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = SystemColors.GrayText,
            }, reset);
            AddRow(grid, "", _copy, null);
            AddRow(grid, "Folder name", _cots, null);
            AddRow(grid, "Thumbnail size", _thumb, null);
            _units.Items.AddRange(new object[] { "Metric (mm)", "Inch (in)" });
            AddRow(grid, "Default units", _units, null);

            var clear = new Button { Text = "Clear cache", AutoSize = true };
            var openLog = new Button { Text = "Open log folder", AutoSize = true };
            clear.Click += (s, e) => ClearCache();
            openLog.Click += (s, e) => Process.Start("explorer.exe", AppPaths.Local);
            var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            tools.Controls.AddRange(new Control[] { clear, openLog });
            AddRow(grid, "", tools, null);

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 80 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80 };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
            bottom.Controls.AddRange(new Control[] { cancel, ok });
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(grid);
            Controls.Add(bottom);

            var st = ctx.Settings;
            _source.Text = st.CatalogSource;
            _copy.Checked = st.CopyIntoProject;
            _cots.Text = st.CotsFolderName;
            _thumb.Value = Math.Max(_thumb.Minimum, Math.Min(_thumb.Maximum, st.ThumbnailSize));
            _units.SelectedIndex = string.Equals(st.Units, "in", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _copy.CheckedChanged += (s, e) => _cots.Enabled = _copy.Checked;
            _cots.Enabled = _copy.Checked;
            FormClosing += OnClosing;
        }

        static void AddRow(TableLayoutPanel grid, string label, Control main, Control extra)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 0) }, 0, row);
            grid.Controls.Add(main, 1, row);
            if (extra != null) grid.Controls.Add(extra, 2, row);
        }

        void BrowseFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choose the folder that contains catalog.json" })
            {
                if (Directory.Exists(_source.Text)) dlg.SelectedPath = _source.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) _source.Text = dlg.SelectedPath;
            }
        }

        void ClearCache()
        {
            if (MessageBox.Show(this,
                    "Delete downloaded library files and converted parts?\n\n" +
                    "Parts already copied into your projects' COTS folders are not touched. " +
                    "Assemblies saved without a COTS copy will need parts re-inserted.",
                    "Clear cache", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                foreach (var dir in new[] { AppPaths.Cache, AppPaths.Converted })
                    foreach (var sub in Directory.GetDirectories(dir)) Directory.Delete(sub, true);
                CacheCleared = true;
                MessageBox.Show(this, "Cache cleared.", "Redbacks Design Lib");
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Some files couldn't be deleted (close any open parts first):\n" + e.Message, "Redbacks Design Lib");
            }
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (DialogResult != DialogResult.OK) return;
            var src = _source.Text.Trim();
            try { Library.ResolveCatalogUri(src); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "That library location isn't valid:\n" + ex.Message, "Redbacks Design Lib");
                e.Cancel = true;
                return;
            }
            var st = _ctx.Settings;
            st.CatalogSource = src;
            st.CopyIntoProject = _copy.Checked;
            st.CotsFolderName = string.IsNullOrWhiteSpace(_cots.Text) ? "COTS" : _cots.Text.Trim();
            st.ThumbnailSize = (int)_thumb.Value;
            st.Units = _units.SelectedIndex == 1 ? "in" : "mm";
            FrcInsert.Core.Units.Preferred = st.Units;
        }
    }
}
