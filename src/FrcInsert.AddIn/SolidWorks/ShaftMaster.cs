using System.Collections.Generic;
using System.IO;
using System.Linq;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static FrcInsert.SolidWorks.BearingMaster;

namespace FrcInsert.SolidWorks
{
    /// <summary>
    /// Equation-driven shaft master: a hex extrude and a round extrude from the front plane, both "L" long, with
    /// "Type" (1 hex, 2 round) suppressing one of them and "S" setting across-flats / diameter. The "End"
    /// coordinate system is at the origin, on the shaft's axis at one end.
    /// </summary>
    public static class ShaftMaster
    {
        const string FileName = "frc-shaft-master-v3.SLDPRT";

        public static string Ensure(ISldWorks sw)
        {
            var rev = (sw.RevisionNumber() ?? "0").Split('.')[0];
            var dir = AppPaths.Ensure(Path.Combine(AppPaths.Local, "builtin", "sw" + rev));
            var path = Path.Combine(dir, FileName);
            if (File.Exists(path)) return path;

            var dll = typeof(ShaftMaster).Assembly.Location;
            var shipped = string.IsNullOrEmpty(dll) ? null : Path.Combine(Path.GetDirectoryName(dll), "Resources", FileName);
            if (shipped != null && File.Exists(shipped))
            {
                File.Copy(shipped, path, true);
                File.SetAttributes(path, FileAttributes.Normal);
                if (CanOpen(sw, path, out var error)) { AppPaths.WriteLog("using shipped shaft master " + shipped); return path; }
                AppPaths.WriteLog($"shipped shaft master won't open here (error {error}); building one");
                File.Delete(path);
            }
            Build(sw, path);
            return path;
        }

        /// <summary>
        /// Extrude as its own body ("merge result" off). Merged, the round boss would be a child of the hex body,
        /// and suppressing the hex for a round shaft would suppress the round too.
        /// </summary>
        internal static void SeparateExtrude(ModelDoc2 doc, string sketchName, double depth, string name)
        {
            SelectSketch(doc, sketchName);
            var feat = doc.FeatureManager.FeatureExtrusion2(true, false, false, (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                false, false, false, false, 0, 0, false, false, false, false, false, true, true, 0, 0, false)
                ?? throw new UserException($"Couldn't build the shaft ({name}).");
            feat.Name = name;
            doc.ClearSelection2(true);
        }

        static void Build(ISldWorks sw, string path)
        {
            var toggles = new[]
            {
                swUserPreferenceToggle_e.swSketchInference, swUserPreferenceToggle_e.swSnapToPoints,
                swUserPreferenceToggle_e.swInputDimValOnCreate,
            };
            var previous = toggles.Select(t => sw.GetUserPreferenceToggle((int)t)).ToArray();
            foreach (var t in toggles) sw.SetUserPreferenceToggle((int)t, false);

            var template = sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            var doc = sw.NewDocument(template, 0, 0, 0) as ModelDoc2
                      ?? throw new UserException("Couldn't create the shaft model. Set a default part template in SOLIDWORKS options.");
            try
            {
                const double inch = 0.0254, size = 0.5 * inch, len = 6 * inch;
                var front = Features(doc).First(f => f.GetTypeName2() == "RefPlane");

                var sk = StartSketch(doc, front);
                var hexDim = ScrewMaster.Hex(doc, size);
                var hexSketch = EndSketch(doc, sk);
                SeparateExtrude(doc, hexSketch, len, "HexStock");

                sk = StartSketch(doc, front);
                var dDim = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, size / 2), size / 2);
                var roundSketch = EndSketch(doc, sk);
                SeparateExtrude(doc, roundSketch, len, "RoundStock");

                var equations = new List<string>
                {
                    "\"Type\" = 1", "\"S\" = 0.5in", "\"L\" = 6in",
                    $"\"{hexDim}@{hexSketch}\" = \"S\"", "\"D1@HexStock\" = \"L\"",
                    $"\"{dDim}@{roundSketch}\" = \"S\"", "\"D1@RoundStock\" = \"L\"",
                    "\"HexStock\" = IIF(\"Type\" = 1, \"unsuppressed\", \"suppressed\")",
                    "\"RoundStock\" = IIF(\"Type\" = 2, \"unsuppressed\", \"suppressed\")",
                };
                var eq = doc.GetEquationMgr();
                foreach (var e in equations)
                    if (eq.Add2(-1, e, true) < 0) AppPaths.WriteLog("shaft master: equation refused: " + e);

                doc.ClearSelection2(true);
                doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
                var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
                if (cs != null) cs.Name = "End";

                doc.ForceRebuild3(false);
                int err = 0, warn = 0;
                if (!doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref err, ref warn) || !File.Exists(path))
                    throw new UserException($"Couldn't save the shaft model (error {err}).");
                AppPaths.WriteLog("built shaft master " + path);
            }
            finally
            {
                sw.CloseDoc(doc.GetTitle());
                for (var i = 0; i < toggles.Length; i++) sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }
    }
}
