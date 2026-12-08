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
        public const string DefaultCatalog =
            "https://raw.githubusercontent.com/Ethan-Bayley/frcInsertTool-SLD/main/library/catalog.json";

        public string CatalogSource { get; set; } = DefaultCatalog;
        public bool CopyIntoProject { get; set; } = true;
        public string CotsFolderName { get; set; } = "COTS";
        public int ThumbnailSize { get; set; } = 72;
        public string Theme { get; set; } = "dark";
        public string Program { get; set; } = "FRC";
        public List<string> Favorites { get; set; } = new List<string>();
        public List<string> Recent { get; set; } = new List<string>();

        static string FilePath => Path.Combine(AppPaths.Roaming, "settings.json");

        public static Settings Load(string path = null)
        {
            path = path ?? FilePath;
            try
            {
                if (File.Exists(path))
                    return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings();
            }
            catch (Exception e) { AppPaths.WriteLog("settings load failed: " + e.Message); }
            return new Settings();
        }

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
