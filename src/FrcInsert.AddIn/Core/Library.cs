using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace FrcInsert.Core
{
    /// <summary>
    /// A parts library at a URL (e.g. GitHub raw) or a local/network folder.
    /// Remote files are cached under %LOCALAPPDATA%\FrcInsert\cache\&lt;source-hash&gt;\.
    /// </summary>
    public sealed class Library
    {
        static readonly HttpClient Http;

        static Library()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("FrcInsert/1.0");
        }

        public string Source { get; }
        public Uri CatalogUri { get; }
        public bool IsRemote => CatalogUri.Scheme == Uri.UriSchemeHttp || CatalogUri.Scheme == Uri.UriSchemeHttps;
        public string CacheDir { get; }
        public Catalog Catalog { get; private set; }
        public bool LoadedFromCache { get; private set; }

        public Library(string source, string cacheRoot = null)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("No library location set. Open Settings and choose one.");
            Source = source.Trim().Trim('"');
            CatalogUri = ResolveCatalogUri(Source);
            CacheDir = AppPaths.Ensure(Path.Combine(cacheRoot ?? AppPaths.Cache, ShortHash(CatalogUri.AbsoluteUri)));
        }

        public static Uri ResolveCatalogUri(string source)
        {
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var u = source.EndsWith("/") ? source + "catalog.json" : source;
                return new Uri(u);
            }
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(source));
            if (Directory.Exists(full)) full = Path.Combine(full, "catalog.json");
            return new Uri(full);
        }

        /// <summary>Loads the catalog. Remote: falls back to the last cached copy when offline.</summary>
        public Catalog Load()
        {
            var cachedCatalog = Path.Combine(CacheDir, "catalog.json");
            string json;
            LoadedFromCache = false;
            if (IsRemote)
            {
                try
                {
                    using (var resp = Http.GetAsync(CatalogUri).GetAwaiter().GetResult())
                    {
                        // a 404 isn't a connection problem: nothing is published at that address
                        if (resp.StatusCode == HttpStatusCode.NotFound)
                            throw new LibraryException($"No library at this address – ⚙ › Library to choose one.\n{CatalogUri}");
                        resp.EnsureSuccessStatusCode();
                        json = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                    Catalog.Parse(json); // validate before overwriting the good cached copy
                    File.WriteAllText(cachedCatalog, json, Encoding.UTF8);
                }
                catch (Exception e) when (File.Exists(cachedCatalog))
                {
                    AppPaths.WriteLog($"catalog download failed ({e.Message}); using cached copy");
                    json = File.ReadAllText(cachedCatalog);
                    LoadedFromCache = true;
                }
                catch (Exception e) when (IsTimeout(e))
                {
                    throw new LibraryException(TimeoutMessage("the catalog"), e);
                }
                catch (HttpRequestException e)
                {
                    throw new LibraryException(
                        $"Couldn't download the catalog from {CatalogUri}.\n{e.Message}\n\n" +
                        "Check your internet connection, or point Settings at a local library folder.", e);
                }
            }
            else
            {
                if (!File.Exists(CatalogUri.LocalPath))
                    throw new LibraryException($"No catalog.json found at {CatalogUri.LocalPath}.");
                json = File.ReadAllText(CatalogUri.LocalPath);
            }
            Catalog = Catalog.Parse(json);
            return Catalog;
        }

        /// <summary>Returns a local path for a library-relative file, downloading + verifying it if needed.</summary>
        public string GetFile(string relativePath, string expectedSha256 = null)
        {
            if (string.IsNullOrEmpty(relativePath)) throw new LibraryException("Catalog entry has no file path.");
            var uri = new Uri(CatalogUri, relativePath);
            if (!IsRemote)
            {
                if (!File.Exists(uri.LocalPath)) throw new LibraryException($"Library file missing: {uri.LocalPath}");
                return uri.LocalPath;
            }

            var local = LocalPathFor(relativePath);
            if (File.Exists(local) && (expectedSha256 == null || Sha256(local) == expectedSha256.ToLowerInvariant()))
                return local;

            Directory.CreateDirectory(Path.GetDirectoryName(local));
            var tmp = local + ".download";
            try
            {
                // headers only: the body streams to disk, so a big STEP file isn't cut off by the request timeout
                using (var resp = Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new LibraryException($"Download failed ({(int)resp.StatusCode}) for {uri}");
                    using (var fs = File.Create(tmp))
                        resp.Content.CopyToAsync(fs).GetAwaiter().GetResult();
                }
                if (expectedSha256 != null && Sha256(tmp) != expectedSha256.ToLowerInvariant())
                    throw new LibraryException($"Checksum mismatch for {relativePath}. The library may be mid-update; try again.");
                if (File.Exists(local)) File.Delete(local);
                File.Move(tmp, local);
                return local;
            }
            catch (Exception e) when (IsTimeout(e))
            {
                throw new LibraryException(TimeoutMessage(Path.GetFileName(relativePath)), e);
            }
            catch (HttpRequestException e)
            {
                throw new LibraryException($"Couldn't download {uri}: {e.Message}", e);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        /// <summary>Where a library file is (local library) or would be once downloaded (remote): never downloads.</summary>
        public string LocalPathFor(string relativePath) =>
            IsRemote ? Path.Combine(CacheDir, "files", SafeRelative(relativePath)) : new Uri(CatalogUri, relativePath).LocalPath;

        // HttpClient reports its timeout as a cancelled task ("A task was canceled."), which means nothing to a student
        static bool IsTimeout(Exception e) => e is TaskCanceledException || e is WebException;

        static string TimeoutMessage(string what) =>
            $"Timed out downloading {what}. Check the connection or school proxy, then try again (⟳), " +
            "or point ⚙ › Library at a local library folder.";

        /// <summary>Like GetFile but never throws (for thumbnails).</summary>
        public string TryGetFile(string relativePath)
        {
            try { return string.IsNullOrEmpty(relativePath) ? null : GetFile(relativePath); }
            catch (Exception e) { AppPaths.WriteLog($"thumbnail {relativePath}: {e.Message}"); return null; }
        }

        public void ClearCache()
        {
            var files = Path.Combine(CacheDir, "files");
            if (Directory.Exists(files)) Directory.Delete(files, true);
        }

        static string SafeRelative(string rel)
        {
            var parts = rel.Replace('\\', '/').Split('/')
                .Where(p => p.Length > 0 && p != "." && p != "..")
                .Select(p => string.Concat(p.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));
            return Path.Combine(parts.ToArray());
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// "&lt;partId&gt;__&lt;file&gt;", shortened (with a hash, so it stays unique and stable) when the full path would pass
        /// Windows' 260-character limit: some vendor parts have very long ids and file names, and SOLIDWORKS can't save there.
        /// </summary>
        public static string ConvertedName(string outDir, string partId, string source)
        {
            const int MaxPath = 240;                       // leaves room for ".SLDPRT" and SOLIDWORKS' temp files
            var file = Safe(Path.GetFileNameWithoutExtension(source));
            var full = Safe(partId) + "__" + file;
            if (outDir.Length + 1 + full.Length + 7 <= MaxPath) return full;
            var hash = ShortHash(full);
            var room = MaxPath - outDir.Length - 1 - 7 - hash.Length - 1;   // the folder already names the part
            var stem = file.Length > room ? file.Substring(0, Math.Max(8, room)).TrimEnd('-', '.') : file;
            return stem + "-" + hash;
        }

        /// <summary>
        /// The converted .SLDPRT/.SLDASM of a source file in <paramref name="dir"/>, or null. Also finds one named for a
        /// different folder: a library converted on another PC and copied to a longer or shorter path (a lab PC's
        /// C:\ProgramData) has its long names shortened differently, but the hash at the end is the same.
        /// </summary>
        public static string FindConverted(string dir, string partId, string source)
        {
            if (dir == null || !Directory.Exists(dir)) return null;
            var full = Safe(partId) + "__" + Safe(Path.GetFileNameWithoutExtension(source));
            foreach (var ext in new[] { ".SLDPRT", ".SLDASM" })
            {
                foreach (var name in new[] { ConvertedName(dir, partId, source), full })
                    if (File.Exists(Path.Combine(dir, name + ext))) return Path.Combine(dir, name + ext);
                var other = Directory.GetFiles(dir, "*-" + ShortHash(full) + ext).FirstOrDefault();
                if (other != null) return other;
            }
            return null;
        }

        static string Safe(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", "[^A-Za-z0-9._-]+", "-").Trim('-');

        public static string ShortHash(string s)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 12).ToLowerInvariant();
        }
    }

    public sealed class LibraryException : Exception
    {
        public LibraryException(string message, Exception inner = null) : base(message, inner) { }
    }
}
