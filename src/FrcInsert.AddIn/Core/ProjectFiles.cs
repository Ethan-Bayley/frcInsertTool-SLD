using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>
    /// Which copy of a library part a project uses. SOLIDWORKS can't have two files with the same name open, so a robot
    /// whose subsystems each have their own COTS folder must share one copy of a part between them.
    /// </summary>
    public static class ProjectFiles
    {
        /// <summary>The project a folder belongs to: the Git repository around it, else the folder itself.</summary>
        public static string Root(string folder)
        {
            folder = Trim(folder);
            var home = Trim(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            for (var d = new DirectoryInfo(folder); d?.Parent != null; d = d.Parent)
            {
                if (string.Equals(Trim(d.FullName), home, StringComparison.OrdinalIgnoreCase)) break; // dotfiles, not a project
                var git = Path.Combine(d.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git)) return Trim(d.FullName);
            }
            return folder;
        }

        public static bool Contains(string root, string path) =>
            Path.GetFullPath(path).StartsWith(Trim(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A file of this name already in one of the project's COTS folders (any subsystem's), or null.
        /// Always the same one when there are several.
        /// </summary>
        public static string FindInCots(string root, string cotsFolder, string fileName)
        {
            var found = new List<string>();
            var todo = new Stack<(string dir, int depth)>();
            todo.Push((Trim(root), 0));
            while (todo.Count > 0)
            {
                var (dir, depth) = todo.Pop();
                string[] subs;
                try { subs = Directory.GetDirectories(dir); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { continue; }
                foreach (var sub in subs)
                {
                    var name = Path.GetFileName(sub);
                    if (string.Equals(name, cotsFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        var file = Path.Combine(sub, fileName);
                        if (File.Exists(file)) found.Add(file);
                    }
                    else if (depth < 8 && !name.StartsWith(".") && !name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                        todo.Push((sub, depth + 1));
                }
            }
            return found.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        /// <summary>"part.SLDPRT" -> "part (2).SLDPRT", "part (3).SLDPRT"... (not "-2", which could be another size) : the first one that isn't <paramref name="taken"/>.</summary>
        public static string OtherName(string path, Func<string, bool> taken)
        {
            for (var n = 2; ; n++)
            {
                var other = Path.Combine(Path.GetDirectoryName(path), $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
                if (!taken(other)) return other;
            }
        }

        /// <summary>Path from the project's folder, for messages ("CAD\Intake\COTS").</summary>
        public static string Relative(string root, string path) =>
            Contains(root, path) ? Path.GetFullPath(path).Substring(Trim(root).Length + 1) : path;

        static string Trim(string folder) =>
            Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
