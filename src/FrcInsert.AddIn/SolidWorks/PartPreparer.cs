using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.SolidWorks
{
    public sealed class PreparedPart
    {
        public string Path;
        public string Configuration;
        public bool IsAssembly;
    }

    /// <summary>Thrown for problems the user can fix; shown as a message, not a stack trace.</summary>
    public sealed class UserException : Exception
    {
        public UserException(string message) : base(message) { }
    }

    /// <summary>
    /// Turns a catalog selection into a SolidWorks file ready to insert:
    ///  - exported variants (.x_t/.step): import once, save as .sldprt in the user's SW version, cache
    ///  - native variants (.sldprt): copy to an id-prefixed name (SW can't open two files with the same name)
    ///  - parametric masters: copy, drive dimensions / global variables / configuration, rebuild, save
    /// Every produced file is named "&lt;partId&gt;__&lt;variant&gt;" and carries FrcInsert custom properties.
    /// </summary>
    public sealed class PartPreparer
    {
        static readonly string[] Importable = { ".x_t", ".x_b", ".xmt_txt", ".xmt_bin", ".step", ".stp", ".igs", ".iges" };
        public const string PropId = "FrcInsertId";
        public const string PropValues = "FrcInsertValues";

        readonly ISldWorks _sw;
        readonly Func<Library> _library;

        public PartPreparer(ISldWorks sw, Func<Library> library)
        {
            _sw = sw;
            _library = library;
            try { _rev = Revision(); } catch { /* asked again when first needed */ }
        }

        string _rev;
        // SOLIDWORKS' major version ("33" = 2025), read once on the SOLIDWORKS thread: FetchSource runs off it
        string Revision() => _rev ?? (_rev = (_sw.RevisionNumber() ?? "0").Split('.')[0]);

        Library Lib => _library() ?? throw new UserException("The parts library hasn't loaded yet.");

        string OutputDir(CatalogPart part)
        {
            var rev = Revision();
            if (part.Builtin != null)
                return AppPaths.Ensure(Path.Combine(AppPaths.Converted, "builtin", "sw" + rev, SafeName(part.Id)));
            return AppPaths.Ensure(Path.Combine(AppPaths.Converted, Library.ShortHash(Lib.CatalogUri.AbsoluteUri), "sw" + rev, SafeName(part.Id)));
        }

        /// <summary>
        /// Where imported vendor files are kept as .sldprt: a local library's own "converted" folder (so a library
        /// pre-converted by the thumbnail tool, or shared on a lab PC or network drive, gives instant inserts to everyone),
        /// then the per-user cache. Null for a remote library or one without that folder that can't be written.
        /// </summary>
        string LibraryImportDir(CatalogPart part)
        {
            if (Lib.IsRemote) return null;
            try
            {
                var rev = Revision();
                var root = Path.GetDirectoryName(Lib.CatalogUri.LocalPath);
                return AppPaths.Ensure(Path.Combine(root, "converted", "sw" + rev, SafeName(part.Id)));
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException) { return null; }
        }

        static bool Writable(string dir)
        {
            try
            {
                var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException) { return false; }
        }

        /// <summary>Downloads the source file for a selection. Safe to call off the SolidWorks thread.</summary>
        public string FetchSource(CatalogPart part, IDictionary<string, string> selection)
        {
            if (part.Builtin != null) return null; // built on the SOLIDWORKS thread in Prepare
            if (part.Mode == PartMode.Parametric) return Lib.GetFile(part.File, part.Sha256);
            var v = VariantResolver.FindVariant(part, selection) ?? throw new UserException("That combination isn't in the library.");
            // a lab PC's library may hold only the converted part, not the STEP file it was made from
            var local = Lib.LocalPathFor(v.File);
            if (!Lib.IsRemote && !File.Exists(local) && ExistingConverted(part, local) != null) return local;
            return Lib.GetFile(v.File, v.Sha256);
        }

        /// <summary>
        /// The converted copy of a vendor file already on this PC (the library's converted folder, then this user's
        /// cache): one newer than its source, or any copy when the source isn't here (lab PCs get converted parts only).
        /// </summary>
        string ExistingConverted(CatalogPart part, string source)
        {
            var haveSource = File.Exists(source);
            foreach (var dir in new[] { LibraryImportDir(part), OutputDir(part) }.Where(d => d != null))
            {
                var found = Library.FindConverted(dir, part.Id, source);
                if (found != null && (!haveSource || UpToDate(found, source))) return found;
            }
            return null;
        }

        /// <summary>
        /// True when preparing this selection needs no STEP import: built-ins, equation-driven parts, SOLIDWORKS files,
        /// or a vendor file already converted (in the library's converted folder or this user's cache; the same lookup as
        /// <see cref="PrepareVariant"/>). Never downloads or imports; used to warn before a slow first insert.
        /// </summary>
        public bool IsConverted(CatalogPart part, IDictionary<string, string> selection)
        {
            try
            {
                if (part.Builtin != null || part.Mode == PartMode.Parametric) return true;
                var v = VariantResolver.FindVariant(part, selection);
                if (v == null || string.IsNullOrEmpty(v.File)) return true;      // nothing to import; Validate explains
                var ext = Path.GetExtension(v.File).ToLowerInvariant();
                if (!Importable.Contains(ext)) return true;                     // .sldprt / .sldasm: just copied
                var source = Lib.LocalPathFor(v.File);
                // a source still to be downloaded is newer than any converted copy, so it gets imported again
                if (Lib.IsRemote && !File.Exists(source)) return false;
                return ExistingConverted(part, source) != null;
            }
            catch (Exception e) { AppPaths.WriteLog($"IsConverted {part.Id}: {e.Message}"); return true; }
        }

        /// <summary>
        /// True when the selection can be prepared at once, without a download or a STEP import (so a drag can start
        /// without freezing the task pane). Built-ins are always ready.
        /// </summary>
        public bool IsReady(CatalogPart part, IDictionary<string, string> selection)
        {
            if (part.Builtin != null) return true;
            if (!IsConverted(part, selection)) return false;
            try
            {
                var file = part.Mode == PartMode.Parametric ? part.File : VariantResolver.FindVariant(part, selection)?.File;
                if (string.IsNullOrEmpty(file)) return true;
                var path = Lib.LocalPathFor(file);
                return File.Exists(path) || (part.Mode != PartMode.Parametric && !Lib.IsRemote && ExistingConverted(part, path) != null);
            }
            catch (Exception e) { AppPaths.WriteLog($"IsReady {part.Id}: {e.Message}"); return true; }
        }

        /// <summary>Must run on the SolidWorks thread.</summary>
        /// <param name="projectDir">COTS folder of the target assembly, or null to keep the file in the cache.</param>
        public PreparedPart Prepare(CatalogPart part, IDictionary<string, string> selection, string source = null, string projectDir = null)
        {
            selection = new Dictionary<string, string>(selection, StringComparer.OrdinalIgnoreCase);
            part.Upgrade(selection);
            var problem = VariantResolver.Validate(part, selection);
            if (problem != null) throw new UserException(problem);
            if (part.Builtin == "bearing") source = BearingMaster.Ensure(_sw);
            if (part.Builtin == "screw-metric" || part.Builtin == "screw-inch")
            {
                source = ScrewMaster.Ensure(_sw, part.Builtin == "screw-metric");
                // the designation ("M3x10 SHCS") becomes the configuration's part number
                selection = new Dictionary<string, string>(selection, StringComparer.OrdinalIgnoreCase)
                    { ["Code"] = VariantResolver.ConfigurationName(part, selection) };
            }
            if (part.Builtin == "nut-metric" || part.Builtin == "nut-inch")
            {
                source = NutMaster.Ensure(_sw, part.Builtin == "nut-metric");
                selection = new Dictionary<string, string>(selection, StringComparer.OrdinalIgnoreCase)
                    { ["Code"] = Nuts.ConfigurationName(selection) };
            }
            if (part.Builtin == "shaft")
            {
                source = ShaftMaster.Ensure(_sw);
                selection = new Dictionary<string, string>(selection, StringComparer.OrdinalIgnoreCase)
                    { ["Code"] = Shafts.ConfigurationName(selection) };
            }
            source = source ?? FetchSource(part, selection);
            return part.Mode == PartMode.Parametric
                ? PrepareParametric(part, selection, source, projectDir)
                : part.Cut?.NeedsCut(selection) == true ? PrepareCut(part, selection, source)
                : PrepareVariant(part, selection, source);
        }

        // ------------------------------------------------------------- cut to length
        /// <summary>
        /// Vendor stock at a length that isn't sold: a copy of the next longer piece with one end cut off square
        /// ("CutToLength"). Its own file per length, like every other vendor option.
        /// </summary>
        PreparedPart PrepareCut(CatalogPart part, IDictionary<string, string> selection, string source)
        {
            var cut = part.Cut;
            var uncut = PrepareVariant(part, cut.Uncut(selection), source);
            if (uncut.IsAssembly) throw new UserException($"{part.Name} is an assembly, so it can't be cut to length.");
            var target = Path.Combine(OutputDir(part), SafeName(part.Id) + "__" + cut.FileSuffix(selection) + ".SLDPRT");
            if (UpToDate(target, uncut.Path)) return new PreparedPart { Path = target };

            cut.TryLength(selection, out var length);
            var metres = Units.Convert(length, cut.Unit, "m");
            var sold = Units.Convert(cut.Find(selection).Length, cut.Unit, "m");
            // cut under another name, so a failed cut never leaves a wrong-length file behind that looks finished
            var work = Path.Combine(OutputDir(part), "cutting-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".SLDPRT");
            File.Copy(uncut.Path, work, true);
            File.SetAttributes(work, FileAttributes.Normal);
            const int type = (int)swDocumentTypes_e.swDocPART;
            ModelDoc2 doc = null;
            _sw.DocumentVisible(false, type);
            try
            {
                int e = 0, w = 0;
                doc = _sw.OpenDoc6(work, type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w)
                      ?? throw new UserException($"Couldn't open {Path.GetFileName(uncut.Path)} to cut it (error {e}).");
                // drawing the cut in a hidden document crashes SOLIDWORKS: show it for a moment
                doc.Visible = true;
                _sw.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e);
                StockCutter.Cut(_sw, doc, sold, metres, part.Name);
                WriteProperties(doc, part, selection);
                if (!doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w))
                    throw new UserException($"Couldn't save the cut {part.Name} (error {e}).");
                _sw.CloseDoc(doc.GetTitle());
                doc = null;
                if (File.Exists(target)) File.Delete(target);
                File.Move(work, target);
                AppPaths.WriteLog($"{part.Id}: cut {uncut.Path} to {Units.Format(length, cut.Unit)} -> {target}");
                return new PreparedPart { Path = target };
            }
            finally
            {
                if (doc != null) _sw.CloseDoc(doc.GetTitle());
                _sw.DocumentVisible(true, type);
                try { if (File.Exists(work)) File.Delete(work); } catch (IOException) { /* a leftover in the cache */ }
            }
        }

        // ------------------------------------------------------------------ variants
        PreparedPart PrepareVariant(CatalogPart part, IDictionary<string, string> selection, string source)
        {
            var variant = VariantResolver.FindVariant(part, selection);
            var ext = Path.GetExtension(source).ToLowerInvariant();
            var libDir = LibraryImportDir(part);
            // already converted, in the library (maybe read-only for this student) or this user's cache
            if (ext != ".sldprt" && ext != ".sldasm")
            {
                var existing = ExistingConverted(part, source);
                if (existing != null)
                    return new PreparedPart { Path = existing, IsAssembly = existing.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase) };
            }
            var outDir = libDir != null && Writable(libDir) ? libDir : OutputDir(part);
            var baseName = Library.ConvertedName(outDir, part.Id, source);

            if (ext == ".sldprt" || ext == ".sldasm")
            {
                var target = Path.Combine(outDir, baseName + ext.ToUpperInvariant());
                if (!UpToDate(target, source))
                {
                    File.Copy(source, target, true);
                    File.SetAttributes(target, FileAttributes.Normal);
                }
                return new PreparedPart { Path = target, Configuration = variant?.Configuration, IsAssembly = ext == ".sldasm" };
            }

            if (!Importable.Contains(ext))
                throw new UserException($"Don't know how to insert '{ext}' files ({Path.GetFileName(source)}).");

            return Import(part, selection, source, outDir, baseName);
        }

        PreparedPart Import(CatalogPart part, IDictionary<string, string> selection, string source, string outDir, string baseName)
        {
            var diagToggle = (int)swUserPreferenceToggle_e.swImportAutoRunImportDiagnostics;
            var prevDiag = _sw.GetUserPreferenceToggle(diagToggle);
            _sw.SetUserPreferenceToggle(diagToggle, false);
            // vendor STEP files are usually assemblies (a motor is dozens of bodies): bring them in as ONE
            // multibody part, so a COTS item is one file in the COTS folder and one line in the BOM
            var mapping = (int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping;
            var prevMapping = _sw.GetUserPreferenceIntegerValue(mapping);
            _sw.SetUserPreferenceIntegerValue(mapping, (int)swImportNeutralAssemblyStructureMapping_e.swImportNeutralAssemblyStructureMapping_MultibodyPart);
            _sw.DocumentVisible(false, (int)swDocumentTypes_e.swDocPART);
            _sw.DocumentVisible(false, (int)swDocumentTypes_e.swDocASSEMBLY);
            ModelDoc2 doc = null;
            try
            {
                int err = 0;
                object importData = _sw.GetImportFileData(source);
                doc = _sw.LoadFile4(source, "r", importData, ref err);
                if (doc == null)
                    throw new UserException($"SolidWorks couldn't import {Path.GetFileName(source)} (error {err}).");

                var isAsm = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
                var target = Path.Combine(outDir, baseName + (isAsm ? ".SLDASM" : ".SLDPRT"));
                WriteProperties(doc, part, selection);
                if (!isAsm)
                {
                    // Onshape mate connectors -> coordinate systems (the variant's own, else the part's)
                    var variant = VariantResolver.FindVariant(part, selection);
                    var connectors = variant?.Connectors.Any(c => c.HasFrame) == true ? variant.Connectors : part.Connectors;
                    var made = Connectors.Build(doc, connectors);
                    if (made > 0) AppPaths.WriteLog($"{part.Id}: {made} coordinate system(s) from mate connectors");
                }

                int errors = 0, warnings = 0;
                var options = (int)swSaveAsOptions_e.swSaveAsOptions_Silent;
                if (isAsm) options |= (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced;
                // a project's copy of this part is open: SOLIDWORKS won't save a second file with that name, so rename it after
                var saveAs = !isAsm && OpenFileWithSameName(target) != null
                    ? Path.Combine(outDir, "importing-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".SLDPRT") : target;
                if (!doc.Extension.SaveAs3(saveAs, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, options, null, null, ref errors, ref warnings))
                    throw new UserException($"Couldn't save converted part to {target} (error {errors}).");
                if (saveAs != target)
                {
                    _sw.CloseDoc(doc.GetTitle());
                    doc = null;
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(saveAs, target);
                }
                AppPaths.WriteLog($"converted {source} -> {target}");
                return new PreparedPart { Path = target, IsAssembly = isAsm };
            }
            finally
            {
                if (doc != null) _sw.CloseDoc(doc.GetTitle());
                _sw.DocumentVisible(true, (int)swDocumentTypes_e.swDocPART);
                _sw.DocumentVisible(true, (int)swDocumentTypes_e.swDocASSEMBLY);
                _sw.SetUserPreferenceToggle(diagToggle, prevDiag);
                _sw.SetUserPreferenceIntegerValue(mapping, prevMapping);
            }
        }

        // ---------------------------------------------------------------- parametric
        /// <summary>
        /// Equation-driven parts live in ONE file per library part ("&lt;partId&gt;.SLDPRT", in the project's COTS
        /// folder when there is one). Each selection becomes a configuration in that file whose global variables /
        /// dimensions are set for that configuration only. Re-inserting the same selection reuses its configuration.
        /// </summary>
        PreparedPart PrepareParametric(CatalogPart part, IDictionary<string, string> selection, string master, string projectDir)
        {
            try { return PrepareParametricInto(part, selection, master, projectDir, null); }
            catch (OutdatedFileException old)
            {
                // the project's file was made from an older built-in master (e.g. a shaft from before end options):
                // leave it and its configurations alone and start "<part>-v4.SLDPRT" from the current master
                var tag = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(master), "-master-(v\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var fresh = Path.Combine(Path.GetDirectoryName(old.Path), SafeName(part.Id) + "-" + (tag.Success ? tag.Groups[1].Value : "new") + Path.GetExtension(old.Path));
                AppPaths.WriteLog($"{part.Id}: {old.Path} is missing {old.Missing}; using {fresh}");
                try { return PrepareParametricInto(part, selection, master, projectDir, fresh); }
                catch (OutdatedFileException again) { throw new UserException($"{part.Name}: {Path.GetFileName(again.Path)} is missing {again.Missing}."); }
            }
        }

        /// <summary>Custom property a built-in master records its model version in (missing = 1).</summary>
        public const string MasterVersionProperty = "RedbacksMasterVersion";

        /// <summary>Model version of a master from its file name ("frc-shaft-master-v5.SLDPRT" -> 5), 1 if none.</summary>
        static int MasterVersion(string master)
        {
            var m = Regex.Match(Path.GetFileName(master ?? ""), "-master-v(\\d+)", RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value) : 1;
        }

        static int FileVersion(ModelDoc2 doc)
        {
            doc.Extension.CustomPropertyManager[""].Get6(MasterVersionProperty, false, out var val, out var resolved, out _, out _);
            return int.TryParse(string.IsNullOrEmpty(resolved) ? val : resolved, out var v) ? v : 1;
        }

        sealed class OutdatedFileException : Exception
        {
            public readonly string Path, Missing;
            public OutdatedFileException(string path, string missing) : base(missing) { Path = path; Missing = missing; }
        }

        /// <summary>Global variables the plan sets that the document doesn't have.</summary>
        static List<string> MissingVariables(ModelDoc2 doc, VariantResolver.ParametricPlan plan)
        {
            var eq = doc.GetEquationMgr();
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < eq.GetCount(); i++)
            {
                var m = Regex.Match(eq.Equation[i] ?? "", "^\\s*\"([^\"@]+)\"\\s*=");
                if (m.Success) have.Add(m.Groups[1].Value);
            }
            return plan.Assignments.Where(a => !a.IsDimension && !have.Contains(a.Target)).Select(a => a.Target).ToList();
        }

        PreparedPart PrepareParametricInto(CatalogPart part, IDictionary<string, string> selection, string master, string projectDir, string forcedTarget)
        {
            VariantResolver.ParametricPlan plan;
            try { plan = VariantResolver.Plan(part, selection); }
            catch (FormatException e) { throw new UserException(e.Message); }

            var ext = Path.GetExtension(master).ToUpperInvariant();
            var isAsm = ext == ".SLDASM";
            var docType = (int)(isAsm ? swDocumentTypes_e.swDocASSEMBLY : swDocumentTypes_e.swDocPART);
            var dir = projectDir ?? OutputDir(part);
            var target = Path.Combine(dir, SafeName(part.Id) + ext);
            // After Pack and Go the part's file may sit next to the assembly (flattened) or have a prefix/suffix:
            // keep adding configurations to that file rather than starting a second one
            var inProject = forcedTarget == null && projectDir != null ? FindProjectCopy(part, projectDir, ext) : null;
            if (inProject != null) target = inProject;
            if (forcedTarget != null) target = forcedTarget;
            // SOLIDWORKS can't open two files with the same name: if this part's file from another folder
            // (e.g. a project's COTS copy) is already open, add the configuration there instead of the cache.
            // One file per project: another subsystem's copy is shared too.
            var root = projectDir != null ? ProjectFiles.Root(Path.GetDirectoryName(Path.GetFullPath(projectDir))) : null;
            var twin = OpenFileWithSameName(target);
            if (twin != null && (root == null || ProjectFiles.Contains(root, twin))) target = twin;
            // open from another project or the cache: this project gets its own file, under another name
            else if (twin != null) target = ProjectFiles.OtherName(target, p => OpenFileWithSameName(p) != null);
            else if (root != null && !File.Exists(target))
                target = ProjectFiles.FindInCots(root, Path.GetFileName(projectDir), Path.GetFileName(target)) ?? target;
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(dir);
                File.Copy(master, target);
                File.SetAttributes(target, FileAttributes.Normal);
                AppPaths.WriteLog($"{part.Id}: new part file {target}");
            }
            var result = new PreparedPart { Path = target, Configuration = plan.ConfigurationName, IsAssembly = isAsm };

            object already = _sw.GetOpenDocumentByName(target);
            var wasOpen = already != null;
            ModelDoc2 doc = null;
            var madeVisible = false;
            _sw.DocumentVisible(false, docType);
            try
            {
                int e = 0, w = 0;
                doc = wasOpen ? (ModelDoc2)already
                              : _sw.OpenDoc6(target, docType, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
                if (doc == null) throw new UserException($"Couldn't open {Path.GetFileName(target)} (error {e}).");
                var missing = part.Builtin != null ? MissingVariables(doc, plan) : new List<string>();
                if (missing.Count > 0) throw new OutdatedFileException(target, string.Join(", ", missing.Select(m => "\"" + m + "\"")));
                // made from an older version of the built-in model (e.g. v4 shafts with off-centre holes): start fresh
                if (part.Builtin != null && FileVersion(doc) < MasterVersion(master))
                    throw new OutdatedFileException(target, $"the current model (it's v{FileVersion(doc)}, the add-in has v{MasterVersion(master)})");

                object rawNames = doc.GetConfigurationNames();
                var names = ((object[])rawNames ?? new object[0]).Cast<string>().ToList();
                if (names.Contains(plan.ConfigurationName, StringComparer.OrdinalIgnoreCase))
                    return result; // this size/option combination already exists in the file

                // SOLIDWORKS refuses equation edits on hidden documents: show it for a moment
                if (!doc.Visible) { doc.Visible = true; madeVisible = true; }
                _sw.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e);

                if (plan.BaseConfiguration != null)
                {
                    if (!names.Contains(plan.BaseConfiguration, StringComparer.OrdinalIgnoreCase))
                        throw new UserException($"{part.Name}: configuration '{plan.BaseConfiguration}' isn't in the master file.");
                    doc.ShowConfiguration2(plan.BaseConfiguration);
                }
                var summary = VariantResolver.Summary(selection);
                var cfg = doc.ConfigurationManager.AddConfiguration2(plan.ConfigurationName, "Added by Redbacks Design Lib", "", 0, "",
                    string.IsNullOrEmpty(summary) ? part.Name : $"{part.Name} ({summary})", true);
                if (cfg == null) throw new UserException($"{part.Name}: couldn't add configuration '{plan.ConfigurationName}'.");
                doc.ShowConfiguration2(plan.ConfigurationName);

                foreach (var a in plan.Assignments)
                    if (a.IsDimension) SetDimension(doc, a, part);
                    else SetConfigurationVariable(doc, a, part);

                doc.GetEquationMgr().EvaluateAll();
                doc.ForceRebuild3(false);
                doc.EditRebuild3();
                WriteProperties(doc, part, selection, plan.ConfigurationName);
                if (!doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w))
                    throw new UserException($"Couldn't save {Path.GetFileName(target)} (error {e}).");
                AppPaths.WriteLog($"{part.Id}: added configuration '{plan.ConfigurationName}' to {target}: {string.Join("; ", plan.Assignments)}");
                return result;
            }
            finally
            {
                _sw.DocumentVisible(true, docType);
                if (doc != null)
                {
                    if (!wasOpen) _sw.CloseDoc(doc.GetTitle());   // stays loaded if an assembly references it
                    else if (madeVisible) doc.Visible = false;
                }
            }
        }

        /// <summary>
        /// This part's existing file in the project (its Git repository, else the assembly's folder and below): an open document
        /// whose part-id property matches (so Pack and Go prefixes/suffixes don't matter), else a file with the usual
        /// name in the assembly's folder (where a flattened Pack and Go puts it). Null when there is none.
        /// </summary>
        string FindProjectCopy(CatalogPart part, string projectDir, string ext)
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(projectDir));
            if (string.IsNullOrEmpty(root)) return null;
            var project = ProjectFiles.Root(root);
            object docs = _sw.GetDocuments();
            foreach (var o in (object[])docs ?? new object[0])
            {
                if (!(o is ModelDoc2 d)) continue;
                var path = d.GetPathName();
                if (string.IsNullOrEmpty(path) || !path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ||
                    !ProjectFiles.Contains(project, path)) continue;
                d.Extension.CustomPropertyManager[""].Get6(PropId, false, out var val, out var resolved, out _, out _);
                if (string.Equals(string.IsNullOrEmpty(resolved) ? val : resolved, part.Id, StringComparison.OrdinalIgnoreCase)) return path;
            }
            var flat = Path.Combine(root, SafeName(part.Id) + ext);
            return File.Exists(flat) ? flat : null;
        }

        /// <summary>Path of an open document with the same file name as <paramref name="path"/> but in another folder.</summary>
        public string OpenFileWithSameName(string path)
        {
            bool Twin(string open) => !string.IsNullOrEmpty(open) &&
                string.Equals(Path.GetFileName(open), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetFullPath(open), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

            object docs = _sw.GetDocuments();
            var open = ((object[])docs ?? new object[0]).OfType<ModelDoc2>().ToList();
            foreach (var d in open)
                if (Twin(d.GetPathName())) return d.GetPathName();
            // lightweight components hold their file's name too, but aren't listed as documents
            foreach (var asm in open.Where(d => d.Visible).OfType<AssemblyDoc>())
            {
                object comps = asm.GetComponents(false);
                foreach (var c in ((object[])comps ?? new object[0]).OfType<Component2>())
                    if (c.GetSuppression2() != (int)swComponentSuppressionState_e.swComponentSuppressed && Twin(c.GetPathName()))
                        return c.GetPathName();
            }
            return null;
        }

        /// <summary>Activates a configuration and saves, so a dropped file opens in that configuration.</summary>
        public void MakeActiveConfiguration(PreparedPart prepared)
        {
            if (string.IsNullOrEmpty(prepared.Configuration)) return;
            object already = _sw.GetOpenDocumentByName(prepared.Path);
            var type = (int)(prepared.IsAssembly ? swDocumentTypes_e.swDocASSEMBLY : swDocumentTypes_e.swDocPART);
            int e = 0, w = 0;
            _sw.DocumentVisible(false, type);
            ModelDoc2 doc = null;
            try
            {
                doc = already != null ? (ModelDoc2)already
                                      : _sw.OpenDoc6(prepared.Path, type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
                if (doc == null) return;
                object active = doc.GetActiveConfiguration();
                if ((active as Configuration)?.Name == prepared.Configuration) return;
                doc.ShowConfiguration2(prepared.Configuration);
                doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w);
            }
            finally
            {
                _sw.DocumentVisible(true, type);
                if (doc != null && already == null) _sw.CloseDoc(doc.GetTitle());
            }
        }

        static void SetDimension(ModelDoc2 doc, VariantResolver.Assignment a, CatalogPart part)
        {
            object found = doc.Parameter(a.Target);
            var dim = found as Dimension ?? throw new UserException($"{part.Name}: dimension '{a.Target}' isn't in the master file.");
            if (!a.SystemValue.HasValue) throw new UserException($"{part.Name}: '{a.Rhs}' isn't a value for {a.Target}.");
            dim.SetSystemValue3(a.SystemValue.Value, (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null);
        }

        /// <summary>Sets a global variable for the ACTIVE configuration only ("this configuration" in the Equations dialog).</summary>
        static void SetConfigurationVariable(ModelDoc2 doc, VariantResolver.Assignment a, CatalogPart part)
        {
            // the equation manager must be fetched after switching configuration, or edits land in the old one
            var eq = doc.GetEquationMgr();
            var pattern = new Regex("^\\s*\"" + Regex.Escape(a.Target) + "\"\\s*=", RegexOptions.IgnoreCase);
            var i = FindEquation(eq, pattern);
            if (i < 0) throw new UserException($"{part.Name}: global variable \"{a.Target}\" isn't in the master file.");
            var text = $"\"{a.Target}\" = {a.Rhs}";
            var rc = eq.SetEquationAndConfigurationOption(i, text, (int)swInConfigurationOpts_e.swThisConfiguration, null);
            if (rc < 0)
                throw new UserException($"{part.Name}: couldn't set \"{a.Target}\" for this configuration (SOLIDWORKS error {rc}).");
        }

        static int FindEquation(EquationMgr eq, Regex pattern)
        {
            for (var i = 0; i < eq.GetCount(); i++)
                if (pattern.IsMatch(eq.Equation[i] ?? "")) return i;
            return -1;
        }

        // ---------------------------------------------------------------- properties
        /// <summary>
        /// File-level: id, vendor, category and catalog properties. Configuration-level (when
        /// <paramref name="configuration"/> is given): description and chosen values, so each configuration
        /// shows its own size in a BOM.
        /// </summary>
        public static void WriteProperties(ModelDoc2 doc, CatalogPart part, IDictionary<string, string> selection, string configuration = null)
        {
            var file = doc.Extension.CustomPropertyManager[""];
            var config = configuration != null ? doc.Extension.CustomPropertyManager[configuration] : file;
            void Set(CustomPropertyManager mgr, string name, string value)
            {
                if (value == null) return;
                mgr.Add3(name, (int)swCustomInfoType_e.swCustomInfoText, value,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            }
            var summary = VariantResolver.Summary(selection);
            Set(file, PropId, part.Id);
            Set(file, "Vendor", part.Vendor);
            Set(file, "Category", part.Category);
            foreach (var kv in part.Properties) Set(file, kv.Key, kv.Value);
            Set(config, PropValues, new JavaScriptSerializer().Serialize(selection));
            if (selection.TryGetValue("Code", out var code) && !string.IsNullOrWhiteSpace(code)) Set(config, "PartNo", code.Trim());
            else if (part.Mode == PartMode.Variants && VariantResolver.FindVariant(part, selection)?.PartNo is string pn && pn != "")
                Set(file, "PartNo", part.Cut?.NeedsCut(selection) == true ? $"{pn} cut to {CutLengthText(part, selection)}" : pn);   // each vendor option is its own file, so its part number is file-level
            Set(config, "Description", string.IsNullOrEmpty(summary) ? part.Name : $"{part.Name} ({summary})");
        }

        static string CutLengthText(CatalogPart part, IDictionary<string, string> selection)
        {
            part.Cut.TryLength(selection, out var l);
            return Units.Format(l, part.Cut.Unit);
        }

        public static (string id, Dictionary<string, string> values)? ReadProperties(ModelDoc2 doc, string configuration = null)
        {
            if (doc == null) return null;
            var file = doc.Extension.CustomPropertyManager[""];
            var config = string.IsNullOrEmpty(configuration) ? null : doc.Extension.CustomPropertyManager[configuration];
            string Get(CustomPropertyManager mgr, string name)
            {
                if (mgr == null) return null;
                mgr.Get6(name, false, out var val, out var resolved, out _, out _);
                return string.IsNullOrEmpty(resolved) ? val : resolved;
            }
            var id = Get(file, PropId);
            if (string.IsNullOrEmpty(id)) return null;
            var json = Get(config, PropValues);
            if (string.IsNullOrEmpty(json)) json = Get(file, PropValues);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (new JavaScriptSerializer().DeserializeObject(json ?? "{}") is Dictionary<string, object> d)
                    foreach (var kv in d) values[kv.Key] = Catalog.ValueToString(kv.Value);
            }
            catch (ArgumentException) { /* malformed: return id only */ }
            return (id, values);
        }

        // ------------------------------------------------------------------- helpers
        static bool UpToDate(string target, string source) =>
            File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source);

        public static string SafeName(string s) => Regex.Replace(s ?? "", "[^A-Za-z0-9._-]+", "-").Trim('-');
    }
}
