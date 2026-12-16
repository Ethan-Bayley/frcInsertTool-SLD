using System;
using System.Collections.Generic;
using System.IO;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.SolidWorks
{
    /// <summary>Puts prepared parts into the active assembly or part. All methods run on the SolidWorks thread.</summary>
    public sealed class InsertService
    {
        readonly ISldWorks _sw;
        readonly PartPreparer _preparer;
        readonly Func<Settings> _settings;

        public InsertService(ISldWorks sw, PartPreparer preparer, Func<Settings> settings)
        {
            _sw = sw;
            _preparer = preparer;
            _settings = settings;
        }

        /// <summary>Extra information about the last insert (mated, or where the file went), shown after the success text.</summary>
        public string LastNote { get; private set; }

        /// <summary>The last insert had a connector to mate by but no coordinate system was selected in the assembly.</summary>
        public bool MateSkipped { get; private set; }

        /// <summary>Why the last insert couldn't be mated (it was still inserted), or null.</summary>
        public string MateProblem { get; private set; }

        /// <summary>What an insert would go into right now. Throws UserException when there is nothing to insert into.</summary>
        public (bool isAssembly, bool saved, bool copiesIntoProject) CheckTarget()
        {
            var doc = ActiveDoc();
            return (doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY, !string.IsNullOrEmpty(doc.GetPathName()), _settings().CopyIntoProject);
        }

        ModelDoc2 ActiveDoc()
        {
            var doc = _sw.ActiveDoc as ModelDoc2 ?? throw new UserException("Open a part or assembly first.");
            if (doc.GetType() == (int)swDocumentTypes_e.swDocDRAWING)
                throw new UserException("Parts can only be inserted into a part or an assembly, not a drawing.");
            return doc;
        }

        /// <summary>Insert into the active document. Returns the file that was inserted.</summary>
        /// <param name="mateBy">Connector (coordinate system) of the new part to snap onto the coordinate system
        /// selected in the assembly. Ignored when nothing suitable is selected.</param>
        public string Insert(CatalogPart part, IDictionary<string, string> selection, string source = null, string mateBy = null)
        {
            LastNote = MateProblem = null;
            MateSkipped = false;
            var doc = ActiveDoc();
            var isAsm = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            // remember the target before preparing (opening files can clear the selection)
            var target = isAsm && !string.IsNullOrEmpty(mateBy) ? Connectors.SelectedCoordinateSystem(doc) : null;
            // a saved part gets its own COTS folder too, so inserted bodies don't link to this PC's cache
            var prepared = _preparer.Prepare(part, selection, source, ParametricProjectDir(doc, part));
            Reactivate(doc);

            if (isAsm)
            {
                var path = PlaceInProject(doc, prepared, part);
                var point = SelectionPoint(doc) ?? new double[] { 0, 0, 0 };
                EnsureLoaded(path, prepared.IsAssembly, doc);
                var comp = ((AssemblyDoc)doc).AddComponent5(path,
                    (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
                    "", false, prepared.Configuration ?? "", point[0], point[1], point[2]);
                if (comp == null) throw new UserException($"SolidWorks couldn't add {Path.GetFileName(path)} to the assembly.");
                if (target != null)
                {
                    var problem = Connectors.Mate(doc, target, comp, mateBy);
                    if (problem != null) MateProblem = problem;
                    else LastNote = $"mated by '{mateBy}' to {target.Name}";
                }
                else MateSkipped = !string.IsNullOrEmpty(mateBy);
                doc.ClearSelection2(true);
                comp.Select4(false, null, false);
                doc.GraphicsRedraw2();
                return path;
            }

            if (prepared.IsAssembly) throw new UserException($"{part.Name} is an assembly; insert it into an assembly instead.");
            var placed = PlaceInProject(doc, prepared, part);
            var feat = ((PartDoc)doc).InsertPart3(placed,
                (int)swInsertPartOptions_e.swInsertPartImportSolids, prepared.Configuration ?? "");
            if (feat == null) throw new UserException($"SolidWorks couldn't insert {part.Name} into this part.");
            doc.GraphicsRedraw2();
            return placed;
        }

        /// <summary>Replace every selected component (or the one owning the selected face/edge) with this selection.</summary>
        public string ReplaceSelected(CatalogPart part, IDictionary<string, string> selection, string source = null)
        {
            LastNote = MateProblem = null;
            MateSkipped = false;
            var doc = ActiveDoc();
            if (doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                throw new UserException("Replace works in assemblies: select the component you want to swap.");
            var comp = SelectedComponent(doc) ?? throw new UserException("Select the component to replace first.");

            var prepared = _preparer.Prepare(part, selection, source, ParametricProjectDir(doc, part));
            Reactivate(doc);
            var path = PlaceInProject(doc, prepared, part);
            EnsureLoaded(path, prepared.IsAssembly, doc);

            // same file (equation-driven part): just switch the component to the new configuration
            if (!string.IsNullOrEmpty(prepared.Configuration) &&
                string.Equals(Path.GetFullPath(comp.GetPathName()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                comp.ReferencedConfiguration = prepared.Configuration;
                doc.EditRebuild3();
                doc.GraphicsRedraw2();
                return path;
            }

            doc.ClearSelection2(true);
            comp.Select4(false, null, false);
            var useConfig = !string.IsNullOrEmpty(prepared.Configuration);
            var ok = ((AssemblyDoc)doc).ReplaceComponents2(path, prepared.Configuration ?? "", false,
                useConfig ? (int)swReplaceComponentsConfiguration_e.swReplaceComponentsConfiguration_ManuallySelect
                          : (int)swReplaceComponentsConfiguration_e.swReplaceComponentsConfiguration_MatchName,
                true);
            if (!ok) throw new UserException("SolidWorks couldn't replace the selected component.");
            doc.GraphicsRedraw2();
            return path;
        }

        /// <summary>Prepare a file for drag-and-drop from the task pane.</summary>
        public string PrepareForDrop(CatalogPart part, IDictionary<string, string> selection, string source = null)
        {
            LastNote = null;
            var doc = _sw.ActiveDoc as ModelDoc2;
            var isAsm = doc != null && doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            var prepared = _preparer.Prepare(part, selection, source, isAsm ? ParametricProjectDir(doc, part) : null);
            // a dropped file opens in its saved configuration, so make the chosen one active
            _preparer.MakeActiveConfiguration(prepared);
            if (doc != null) Reactivate(doc);
            return isAsm ? PlaceInProject(doc, prepared, part) : _preparer.OpenFileWithSameName(prepared.Path) ?? prepared.Path;
        }

        /// <summary>Reads which library part/values the selected component came from.</summary>
        public (string id, Dictionary<string, string> values)? ReadSelected()
        {
            var doc = _sw.ActiveDoc as ModelDoc2;
            if (doc == null) return null;
            if (doc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                object active = doc.GetActiveConfiguration();
                return PartPreparer.ReadProperties(doc, (active as Configuration)?.Name);
            }
            var comp = SelectedComponent(doc);
            if (comp == null) return null;
            if (comp.GetSuppression2() == (int)swComponentSuppressionState_e.swComponentLightweight)
                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            object model = comp.GetModelDoc2();
            return PartPreparer.ReadProperties(model as ModelDoc2, comp.ReferencedConfiguration);
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>
        /// The document's COTS folder ("&lt;assembly or part folder&gt;\COTS\"), so parts travel with the project
        /// (Git / GrabCAD / OneDrive). Null when copying is off or the document hasn't been saved yet.
        /// </summary>
        string CotsDir(ModelDoc2 asm)
        {
            var settings = _settings();
            if (!settings.CopyIntoProject) return null;
            var asmPath = asm.GetPathName();
            if (string.IsNullOrEmpty(asmPath))
            {
                LastNote = "kept in this PC's cache (the document isn't saved yet)";
                return null;
            }
            return Path.Combine(Path.GetDirectoryName(asmPath), settings.CotsFolder());
        }

        /// <summary>Equation-driven parts are created directly in the COTS folder (one file, many configurations).</summary>
        string ParametricProjectDir(ModelDoc2 asm, CatalogPart part) => part.Mode == PartMode.Parametric ? CotsDir(asm) : null;

        /// <summary>
        /// Puts a per-variant file into the project (parametric files are already there). One copy per project: a copy
        /// another subsystem already has is used instead, since SOLIDWORKS can't open two files with the same name.
        /// </summary>
        string PlaceInProject(ModelDoc2 asm, PreparedPart prepared, CatalogPart part)
        {
            if (part.Mode == PartMode.Parametric || prepared.IsAssembly) return prepared.Path;
            var dir = CotsDir(asm);
            if (dir == null) return _preparer.OpenFileWithSameName(prepared.Path) ?? prepared.Path;
            return PlaceInFolder(dir, prepared.Path, ProjectFiles.Root(Path.GetDirectoryName(dir)));
        }

        /// <summary>
        /// Copies a prepared vendor file into a folder of the project at <paramref name="root"/>, or finds the project's own
        /// copy. Returns the file to use; <see cref="LastNote"/> says when it is another folder's.
        /// </summary>
        public string PlaceInFolder(string dir, string prepared, string root)
        {
            var target = Path.Combine(dir, Path.GetFileName(prepared));

            var twin = _preparer.OpenFileWithSameName(target);
            if (twin != null && ProjectFiles.Contains(root, twin)) return Shared(root, twin);
            // the open one belongs to another project (or this PC's cache): this project gets its own, under another name
            if (twin != null) target = ProjectFiles.OtherName(target, p => _preparer.OpenFileWithSameName(p) != null);
            else if (!File.Exists(target))
            {
                var cots = _settings().CotsFolder();
                var shared = ProjectFiles.FindInCots(root, cots, Path.GetFileName(target));
                if (shared == null && !VariantResolver.Same(Path.GetFileName(dir), cots))      // saved to a folder with another name
                    shared = ProjectFiles.FindInCots(root, Path.GetFileName(dir), Path.GetFileName(target));
                if (shared != null) return Shared(root, shared);
            }

            if (File.Exists(target))
            {
                // never touch a file SolidWorks has open (it's locked); the existing copy is used instead
                if (IsOpen(target)) return target;
                try
                {
                    if (Library.Sha256(target) == Library.Sha256(prepared)) return target;
                }
                catch (IOException) { return target; } // locked by something else: keep using it
            }
            AppPaths.Ensure(dir);
            File.Copy(prepared, target, true);
            File.SetAttributes(target, FileAttributes.Normal);
            return target;
        }

        string Shared(string root, string path)
        {
            AppPaths.WriteLog($"using the project's copy {path}");
            LastNote = $"shared from {ProjectFiles.Relative(root, Path.GetDirectoryName(path))}";
            return path;
        }

        // Typed as object on purpose: with embedded interop an `object` return is `dynamic`, and dynamic
        // calls go through IDispatch type info, which is broken on some SOLIDWORKS installs.
        bool IsOpen(string path)
        {
            object doc = _sw.GetOpenDocumentByName(path);
            return doc != null;
        }

        void EnsureLoaded(string path, bool isAssembly, ModelDoc2 returnTo)
        {
            if (IsOpen(path)) return;
            var type = isAssembly ? (int)swDocumentTypes_e.swDocASSEMBLY : (int)swDocumentTypes_e.swDocPART;
            _sw.DocumentVisible(false, type);
            try
            {
                int e = 0, w = 0;
                if (_sw.OpenDoc6(path, type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w) == null)
                    throw new UserException((e & (int)swFileLoadError_e.swFileWithSameTitleAlreadyOpen) != 0
                        ? $"Another file named {Path.GetFileName(path)} is open, and SOLIDWORKS can't open two with the same name. Close the other one and insert again."
                        : $"Couldn't open {Path.GetFileName(path)} (error {e}).");
            }
            finally
            {
                _sw.DocumentVisible(true, type);
            }
            Reactivate(returnTo);
        }

        void Reactivate(ModelDoc2 doc)
        {
            if (ReferenceEquals((object)_sw.ActiveDoc, doc)) return;
            int err = 0;
            _sw.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
        }

        static double[] SelectionPoint(ModelDoc2 doc)
        {
            var sm = (SelectionMgr)(object)doc.SelectionManager;
            if (sm == null || sm.GetSelectedObjectCount2(-1) < 1) return null;
            return sm.GetSelectionPoint2(1, -1) is double[] p && p.Length >= 3 ? p : null;
        }

        static Component2 SelectedComponent(ModelDoc2 doc)
        {
            var sm = (SelectionMgr)(object)doc.SelectionManager;
            if (sm == null) return null;
            for (var i = 1; i <= sm.GetSelectedObjectCount2(-1); i++)
                if (sm.GetSelectedObjectsComponent4(i, -1) is Component2 c) return c;
            return null;
        }
    }
}
