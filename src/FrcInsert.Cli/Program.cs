using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using FrcInsert.Core;
using FrcInsert.SolidWorks;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.Cli
{
    /// <summary>A problem to report as {"ok":false,"error":...}.</summary>
    sealed class CliException : Exception { public CliException(string message) : base(message) { } }

    /// <summary>
    /// The parts library from the command line, for scripts: search it, and insert into an assembly that is open in
    /// SOLIDWORKS without touching the panel, the mouse or the window in front. Prints one JSON object; exit code 0 = ok.
    /// </summary>
    static class Program
    {
        const string Usage = @"RedbacksParts: the Redbacks parts library from the command line. Prints JSON.

  RedbacksParts search <words> [--library FRC|FTC] [--vendor <name>] [--limit 20]
      Parts that contain every word. ""suggested"" is the option the words mean (""hex 96mm"").
  RedbacksParts options <partId>
      Every option of a part, its units and limits, and the combinations sold.
  RedbacksParts insert <partId> --into <open assembly.SLDASM> [options]
      The panel's Insert button: same file names, same COTS folder. Goes in at the origin. Doesn't save the assembly.
      --keep-selection   put it at the point selected in the assembly, like the panel does
  RedbacksParts get <partId> --folder <folder> [options]
      Only the file: saved into the folder (or the project's own copy, if it has one). No assembly is touched.
  RedbacksParts status
      The library in use, and each running SOLIDWORKS with its open assemblies.

  options for insert and get:
      --set ""Key=Value""  one option; repeat for more. The rest keep their defaults. Units and sums work: ""Length=19*2 mm""
      --part-no <number>  the vendor's part number instead of --set
      --timeout 600       seconds to wait for SOLIDWORKS
      --pid <number>      which SOLIDWORKS, when more than one is running (insert finds the one with the assembly)";

        static readonly string[] Flags = { "keep-selection" };
        static readonly string[] Values = { "library", "vendor", "limit", "into", "folder", "set", "part-no", "timeout", "pid" };

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                if (args.Length == 0 || args[0] == "help" || args.Contains("--help")) { Console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
                var (words, opts) = Parse(args.Skip(1).ToArray());
                RunningSolidWorks.RetryWhenBusy();
                Print(Run(args[0], words, opts));
                return 0;
            }
            catch (Exception e)
            {
                if (!(e is CliException || e is FormatException || e is LibraryException || e is UserException)) AppPaths.WriteLog("command line: " + e);
                Print(new { ok = false, error = e.Message });
                return 1;
            }
        }

        static (List<string>, Dictionary<string, List<string>>) Parse(string[] args)
        {
            var words = new List<string>();
            var opts = new Dictionary<string, List<string>>();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) { words.Add(args[i]); continue; }
                var name = args[i].Substring(2);
                if (!opts.TryGetValue(name, out var list)) opts[name] = list = new List<string>();
                if (Flags.Contains(name)) continue;
                if (!Values.Contains(name)) throw new CliException($"Unknown option --{name}. Run RedbacksParts help.");
                if (++i >= args.Length) throw new CliException($"--{name} needs a value.");
                list.Add(args[i]);
            }
            return (words, opts);
        }

        static string One(Dictionary<string, List<string>> o, string name, string what = null) =>
            o.TryGetValue(name, out var l) ? l.Last() : what == null ? null : throw new CliException($"Say {what} with --{name}.");

        static int Number(Dictionary<string, List<string>> o, string name, int otherwise) =>
            One(o, name) is string s ? int.TryParse(s, out var n) && n > 0 ? n : throw new CliException($"--{name}: {s} isn't a number above 0.") : otherwise;

        static object Run(string command, List<string> words, Dictionary<string, List<string>> o)
        {
            switch (command)
            {
                case "search": return Search(string.Join(" ", words), o);
                case "options": return Options(Part(words));
                case "insert": return Insert(Part(words), o);
                case "get": return Get(Part(words), o);
                case "status": return Status();
                default: throw new CliException($"Unknown command {command}. Run RedbacksParts help.");
            }
        }

        // ------------------------------------------------------------------------- library
        static Settings _settings;
        static Library _library;

        static Catalog LoadCatalog()
        {
            _settings = Settings.Load();
            Units.Preferred = _settings.Units;
            _library = new Library(_settings.CatalogSource);
            _library.Load();
            return Builtins.AddTo(_library.Catalog);
        }

        static CatalogPart Part(List<string> words)
        {
            if (words.Count != 1) throw new CliException("Give one part id (from search).");
            return LoadCatalog().Find(words[0]) ?? throw new CliException($"No part \"{words[0]}\" in the library. Use search to find its id.");
        }

        static Dictionary<string, string> Selection(CatalogPart part, Dictionary<string, List<string>> o)
        {
            var picks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (o.TryGetValue("set", out var sets))
                foreach (var s in sets)
                {
                    var at = s.IndexOf('=');
                    if (at < 1) throw new CliException($"--set {s}: write it as \"Key=Value\".");
                    picks[s.Substring(0, at).Trim()] = s.Substring(at + 1).Trim();
                }
            return PartSearch.Complete(part, picks, One(o, "part-no"));
        }

        static object Search(string text, Dictionary<string, List<string>> o)
        {
            var catalog = LoadCatalog();
            var program = One(o, "library");
            if (program != null && program != "FRC" && program != "FTC")
                program = program.ToUpperInvariant() is string up && (up == "FRC" || up == "FTC") ? up : throw new CliException("--library is FRC or FTC.");
            var vendor = One(o, "vendor");
            var hits = PartSearch.Find(catalog.Parts.Where(p => p.IsFor(program) && (vendor == null || VariantResolver.Same(p.Vendor, vendor))), text);
            return new
            {
                ok = true, total = hits.Count,
                parts = hits.Take(Number(o, "limit", 20)).Select(p => new
                {
                    id = p.Id, name = p.Name, vendor = p.Vendor, category = p.Category,
                    libraries = p.Programs.Count > 0 ? p.Programs : new List<string> { "FRC", "FTC" },
                    options = p.Parameters.Select(x => Describe(x, 12)),
                    suggested = PartSearch.Selection(p, text),
                }).ToList(),
            };
        }

        static object Options(CatalogPart p) => new
        {
            ok = true, id = p.Id, name = p.Name, vendor = p.Vendor, url = p.ProductUrl, cutToAnyLength = p.Cut != null,
            options = p.Parameters.Select(x => Describe(x, int.MaxValue)),
            defaults = VariantResolver.DefaultSelection(p),
            variants = p.Variants.Select(v => new { values = v.Values, partNo = v.PartNo }),
        };

        static object Describe(CatalogParameter p, int most)
        {
            if (p.IsNumeric) return new { key = p.Key, label = p.Label, type = "number", unit = p.Unit, min = p.Min, max = p.Max, @default = p.Default };
            return new { key = p.Key, label = p.Label, type = p.Type == ParamType.Boolean ? "boolean" : p.Options.Count == 0 ? "text" : "choice", count = p.Options.Count, choices = p.Options.Take(most) };
        }

        // ---------------------------------------------------------------------- SOLIDWORKS
        static List<ModelDoc2> OpenDocuments(ISldWorks sw)
        {
            object docs = sw.GetDocuments();
            return ((object[])docs ?? new object[0]).OfType<ModelDoc2>().ToList();
        }

        static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        static List<RunningSolidWorks> Running(Dictionary<string, List<string>> o)
        {
            var pid = One(o, "pid") != null ? Number(o, "pid", 0) : 0;
            var all = RunningSolidWorks.All().Where(s => pid == 0 || s.Pid == pid).ToList();
            return all.Count > 0 ? all : throw new CliException(pid == 0 ? "SOLIDWORKS isn't running." : $"No SOLIDWORKS with process id {pid}.");
        }

        static bool CanFillFolder(RunningSolidWorks s)
        {
            // asked by name, not by version: the add-in's version number never changes (it's registered by it)
            try { return s.Addin != null && Marshal.GetIDispatchForObject(s.Addin) is IntPtr d && HasMember(d, "PrepareIntoDeferred"); }
            catch (Exception e) when (e is COMException || e is InvalidCastException) { return false; }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetIDsOfNames(IntPtr self, ref Guid iid, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] names, int count, int lcid, out int id);

        static bool HasMember(IntPtr dispatch, string name)
        {
            try
            {
                var slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(dispatch), 5 * IntPtr.Size);   // IUnknown 0-2, GetTypeInfoCount, GetTypeInfo, GetIDsOfNames
                var none = Guid.Empty;
                return ((GetIDsOfNames)Marshal.GetDelegateForFunctionPointer(slot, typeof(GetIDsOfNames)))(dispatch, ref none, new[] { name }, 1, 0, out _) == 0;
            }
            finally { Marshal.Release(dispatch); }
        }

        /// <summary>A document's path, or its title while it has never been saved.</summary>
        static string Named(ModelDoc2 d) => d == null ? null : string.IsNullOrEmpty(d.GetPathName()) ? d.GetTitle() + " (never saved)" : d.GetPathName();

        static object Status()
        {
            var catalog = LoadCatalog();
            return new
            {
                ok = true, library = _library.CatalogUri.IsFile ? _library.CatalogUri.LocalPath : _library.CatalogUri.ToString(), parts = catalog.Parts.Count,
                cotsFolder = _settings.CotsFolder(), copiesIntoProject = _settings.CopyIntoProject,
                solidworks = RunningSolidWorks.All().Select(s => new
                {
                    pid = s.Pid, addin = s.Addin != null, getWorksForBuilderParts = CanFillFolder(s),
                    active = Named(s.Sw.ActiveDoc as ModelDoc2),
                    assemblies = OpenDocuments(s.Sw).Where(d => d.Visible && d.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                        .Select(d => new { path = Named(d), unsavedChanges = d.GetSaveFlag() }).ToList(),
                }).ToList(),
            };
        }

        /// <summary>One at a time: the add-in has one "last result", and two inserts would both switch documents.</summary>
        static T Alone<T>(Func<T> work)
        {
            using (var mutex = new Mutex(false, @"Local\RedbacksParts"))
            {
                try { if (!mutex.WaitOne(TimeSpan.FromMinutes(10))) throw new CliException("Another RedbacksParts command is still running."); }
                catch (AbandonedMutexException) { /* it was stopped: ours now */ }
                try { return work(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static string Json(object o) => new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o);
        static void Print(object o) => Console.WriteLine(Json(o));

        static List<Component2> Components(ModelDoc2 asm)
        {
            object all = ((AssemblyDoc)asm).GetComponents(true);
            return ((object[])all ?? new object[0]).OfType<Component2>().ToList();
        }

        static object Insert(CatalogPart part, Dictionary<string, List<string>> o)
        {
            var path = Path.GetFullPath(One(o, "into", "which assembly"));
            var sel = Selection(part, o);
            var timeout = Number(o, "timeout", 600);
            return Alone(() =>
            {
                RunningSolidWorks host = null;
                ModelDoc2 asm = null;
                foreach (var s in Running(o))
                {
                    asm = OpenDocuments(s.Sw).FirstOrDefault(d => SamePath(d.GetPathName(), path));
                    if (asm != null) { host = s; break; }
                }
                if (asm == null) throw new CliException($"{path} isn't open in SOLIDWORKS.");
                if (asm.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY) throw new CliException($"{Path.GetFileName(path)} isn't an assembly.");
                if (host.Addin == null) host.Call("");      // says what to do

                var before = host.Sw.ActiveDoc as ModelDoc2;
                var switched = before == null || !SamePath(before.GetPathName(), path);
                var had = new HashSet<string>(Components(asm).Select(c => c.Name2));
                int err = 0;
                try
                {
                    // the add-in inserts into the active document; this doesn't bring SOLIDWORKS to the front
                    if (switched) host.Sw.ActivateDoc3(asm.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
                    if (!(host.Sw.ActiveDoc is ModelDoc2 now) || !SamePath(now.GetPathName(), path))
                        throw new CliException($"Couldn't switch SOLIDWORKS to {Path.GetFileName(path)}. Is a command or dialog open in it?");
                    if (!o.ContainsKey("keep-selection")) asm.ClearSelection2(true);
                    var file = host.Run(timeout, "InsertDeferred", part.Id, Json(sel));
                    var added = Components(asm).Where(c => !had.Contains(c.Name2) && SamePath(c.GetPathName(), file)).ToList();
                    if (added.Count == 0) throw new CliException($"SOLIDWORKS reported {file} as inserted, but the assembly has no new component.");
                    return (object)new
                    {
                        ok = true, component = added[0].Name2, file, configuration = added[0].ReferencedConfiguration,
                        assembly = path, part = part.Id, options = sel, assemblySaved = false,
                    };
                }
                finally
                {
                    if (switched && before != null)
                        host.Sw.ActivateDoc3(before.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
                }
            });
        }

        static object Get(CatalogPart part, Dictionary<string, List<string>> o)
        {
            var folder = Path.GetFullPath(One(o, "folder", "where to save it"));
            var sel = Selection(part, o);
            var timeout = Number(o, "timeout", 600);
            return Alone(() =>
            {
                var running = Running(o);
                var host = running.FirstOrDefault(s => s.Addin != null) ?? running[0];
                string file, note = null, configuration = null;
                if (part.Mode == PartMode.Parametric)
                {
                    // the folder's file may hold sizes other parts use, so SOLIDWORKS has to add to it, not replace it
                    if (host.Addin != null && !CanFillFolder(host))
                        throw new CliException($"{part.Name}: the add-in running in SOLIDWORKS is older than this tool. Restart SOLIDWORKS after updating it, or use insert, which works now.");
                    file = host.Run(timeout, "PrepareIntoDeferred", part.Id, Json(sel), folder);
                    configuration = VariantResolver.ConfigurationName(part, sel);
                }
                else
                {
                    var prepared = host.Run(timeout, "PrepareDeferred", part.Id, Json(sel));
                    if (prepared.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase))
                        throw new CliException($"{part.Name} is an assembly, so it can't be saved as one file. It's at {prepared}.");
                    var service = new InsertService(host.Sw, new PartPreparer(host.Sw, () => _library), () => _settings);
                    file = service.PlaceInFolder(folder, prepared, ProjectFiles.Root(folder));
                    note = service.LastNote;
                }
                return (object)new { ok = true, file, configuration, inFolderAsked = SamePath(Path.GetDirectoryName(file), folder), note, part = part.Id, options = sel };
            });
        }
    }
}
