using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace FrcInsert.Core
{
    public static class AppPaths
    {
        public static string Roaming => Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrcInsert"));
        public static string Local => Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrcInsert"));
        public static string Cache => Ensure(Path.Combine(Local, "cache"));
        public static string Converted => Ensure(Path.Combine(Local, "converted"));
        public static string Icons => Ensure(Path.Combine(Local, "icons"));
        public static string Log => Path.Combine(Local, "frcinsert.log");

        /// <summary>Where tools/vendor_library builds the vendor library (outside AppData and OneDrive).</summary>
        public static string VendorLibrary =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "RedbacksDesignLib", "vendor-library");

        /// <summary>Machine-wide folder of a lab install (scripts\install-lab.ps1): shared by every account on the PC.</summary>
        public static string Machine =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RedbacksDesignLib");

        /// <summary>The vendor library a lab install copies onto the PC for everyone.</summary>
        public static string SharedVendorLibrary => Path.Combine(Machine, "vendor-library");

        /// <summary>Defaults a lab install sets for every account (same format as settings.json); a student's own settings win.</summary>
        public static string LabSettings => Path.Combine(Machine, "lab-settings.json");

        public static string Ensure(string dir) { Directory.CreateDirectory(dir); return dir; }

        public static void WriteLog(string msg)
        {
            try { File.AppendAllText(Log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}"); }
            catch { /* logging must never break the add-in */ }
        }
    }

    /// <summary>Per-user settings, stored as JSON in %APPDATA%\FrcInsert\settings.json.</summary>
    public sealed class Settings
    {
        /// <summary>The repo's sample library on GitHub: works on a fresh install with no vendor library built.</summary>
        public const string DefaultCatalog =
            "https://raw.githubusercontent.com/Ethan-Bayley/frcInsertTool-SLD/main/samples/library/catalog.json";

        /// <summary>The default before 2026-12, which never existed on main; old settings files may still hold it.</summary>
        public const string LegacyDefaultCatalog =
            "https://raw.githubusercontent.com/Ethan-Bayley/frcInsertTool-SLD/main/library/catalog.json";

        public string CatalogSource { get; set; } = DefaultCatalog;
        public bool CopyIntoProject { get; set; } = true;
        public string CotsFolderName { get; set; } = "COTS";
        public string CotsFolder() => string.IsNullOrWhiteSpace(CotsFolderName) ? "COTS" : CotsFolderName.Trim();
        /// <summary>No longer used (list pictures have a fixed size); kept so old settings files still load.</summary>
        public int ThumbnailSize { get; set; } = 72;
        public string Theme { get; set; } = "dark";
        public string Program { get; set; } = "FRC";
        /// <summary>Unit number boxes show: "mm" (default) or "in". Any unit can still be typed ("1in", "25 mm").</summary>
        public string Units { get; set; } = "mm";
        public List<string> Favorites { get; set; } = new List<string>();
        public List<string> Recent { get; set; } = new List<string>();

        static string FilePath => Path.Combine(AppPaths.Roaming, "settings.json");

        public static Settings Load(string path = null)
        {
            var own = path != null;
            path = path ?? FilePath;
            Settings s = null;
            try
            {
                if (File.Exists(path))
                    s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path));
                // first run on a lab PC: start from the defaults the lab install set for everyone
                else if (!own && File.Exists(AppPaths.LabSettings))
                    s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(AppPaths.LabSettings));
            }
            catch (Exception e) { AppPaths.WriteLog("settings load failed: " + e.Message); }
            s = s ?? new Settings();
            // never pointed anywhere on purpose (the default, or the repo's sample library, which the vendor library
            // includes): use the vendor library if one has been built on this computer, or the lab's shared copy
            if (IsPlaceholderSource(s.CatalogSource))
            {
                var built = InstalledVendorLibrary;
                if (built != null) s.CatalogSource = built;
                else if (s.CatalogSource == LegacyDefaultCatalog) s.CatalogSource = DefaultCatalog;   // that address never existed
            }
            return s;
        }

        public static bool IsPlaceholderSource(string source) =>
            string.IsNullOrWhiteSpace(source) || source == DefaultCatalog || source == LegacyDefaultCatalog ||
            source.TrimEnd('\\', '/').EndsWith(Path.Combine("samples", "library"), StringComparison.OrdinalIgnoreCase);

        /// <summary>The vendor library on this PC: the user's own build first, else the lab install's shared copy.</summary>
        public static string InstalledVendorLibrary =>
            new[] { AppPaths.VendorLibrary, AppPaths.SharedVendorLibrary }
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "catalog.json")));

        public void Save(string path = null)
        {
            path = path ?? FilePath;
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(this));
        }

        public bool IsFavorite(string id) => Favorites.Contains(id, StringComparer.OrdinalIgnoreCase);

        public void ToggleFavorite(string id)
        {
            if (IsFavorite(id)) Favorites.RemoveAll(f => string.Equals(f, id, StringComparison.OrdinalIgnoreCase));
            else Favorites.Add(id);
        }

        public void AddRecent(string id, int max = 15)
        {
            Recent.RemoveAll(r => string.Equals(r, id, StringComparison.OrdinalIgnoreCase));
            Recent.Insert(0, id);
            if (Recent.Count > max) Recent.RemoveRange(max, Recent.Count - max);
        }
    }
}
