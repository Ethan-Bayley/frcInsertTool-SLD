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
    /// Equation-driven nut / washer master (one per unit system): a hex nut body (hex "NutAF" with a "D" hole,
    /// "NutH" thick) and a washer body ("WOD" / "WID", "WT" thick), each its own body so "Type" (1 nut, 2 washer)
    /// can suppress either. Both sit on the front plane; the "Face" coordinate system is at the origin.
    /// </summary>
    public static class NutMaster
    {
        static string FileName(bool metric) => $"frc-nut-{(metric ? "metric" : "inch")}-master-v1.SLDPRT";

        public static string Ensure(ISldWorks sw, bool metric)
        {
            var rev = (sw.RevisionNumber() ?? "0").Split('.')[0];
            var dir = AppPaths.Ensure(Path.Combine(AppPaths.Local, "builtin", "sw" + rev));
            var path = Path.Combine(dir, FileName(metric));
            if (File.Exists(path)) return path;

            var dll = typeof(NutMaster).Assembly.Location;
            var shipped = string.IsNullOrEmpty(dll) ? null : Path.Combine(Path.GetDirectoryName(dll), "Resources", FileName(metric));
            if (shipped != null && File.Exists(shipped))
            {
                File.Copy(shipped, path, true);
                File.SetAttributes(path, FileAttributes.Normal);
                if (CanOpen(sw, path, out var error)) { AppPaths.WriteLog("using shipped nut master " + shipped); return path; }
                AppPaths.WriteLog($"shipped nut master won't open here (error {error}); building one");
                File.Delete(path);
            }
            Build(sw, path, metric);
            return path;
        }

        static void Build(ISldWorks sw, string path, bool metric)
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
                      ?? throw new UserException("Couldn't create the nut model. Set a default part template in SOLIDWORKS options.");
            try
            {
                var s = metric ? Nuts.Metric.First(x => x.Name == "M3") : Nuts.Inch.First(x => x.Name == "#10-32");
                double U(double v) => metric ? v * 0.001 : v * 0.0254;
                var front = Features(doc).First(f => f.GetTypeName2() == "RefPlane");
                var sm = doc.SketchManager;

                var sk = StartSketch(doc, front);
                var afDim = ScrewMaster.Hex(doc, U(s.NutAF));
                var holeDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(s.D) / 2), U(s.D) / 2);
                var nutSketch = EndSketch(doc, sk);
                ShaftMaster.SeparateExtrude(doc, nutSketch, U(s.NutH), "NutBody");

                sk = StartSketch(doc, front);
                var odDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(s.WasherOD) / 2), U(s.WasherOD) / 2);
                var idDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(s.WasherID) / 2), U(s.WasherID) / 2);
                var washerSketch = EndSketch(doc, sk);
                ShaftMaster.SeparateExtrude(doc, washerSketch, U(s.WasherT), "WasherBody");

                string Q(double v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + (metric ? "mm" : "in");
                var equations = new List<string>
                {
                    "\"Type\" = 1",
                    $"\"D\" = {Q(s.D)}", $"\"NutAF\" = {Q(s.NutAF)}", $"\"NutH\" = {Q(s.NutH)}",
                    $"\"WID\" = {Q(s.WasherID)}", $"\"WOD\" = {Q(s.WasherOD)}", $"\"WT\" = {Q(s.WasherT)}",
                    $"\"{afDim}@{nutSketch}\" = \"NutAF\"", $"\"{holeDim}@{nutSketch}\" = \"D\"", "\"D1@NutBody\" = \"NutH\"",
                    $"\"{odDim}@{washerSketch}\" = \"WOD\"", $"\"{idDim}@{washerSketch}\" = \"WID\"", "\"D1@WasherBody\" = \"WT\"",
                    "\"NutBody\" = IIF(\"Type\" = 1, \"unsuppressed\", \"suppressed\")",
                    "\"WasherBody\" = IIF(\"Type\" = 2, \"unsuppressed\", \"suppressed\")",
                };
                var eq = doc.GetEquationMgr();
                foreach (var e in equations)
                    if (eq.Add2(-1, e, true) < 0) AppPaths.WriteLog("nut master: equation refused: " + e);

                doc.ClearSelection2(true);
                doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
                var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
                if (cs != null) cs.Name = "Face";

                doc.ForceRebuild3(false);
                int err = 0, warn = 0;
                if (!doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref err, ref warn) || !File.Exists(path))
                    throw new UserException($"Couldn't save the nut model (error {err}).");
                AppPaths.WriteLog("built nut master " + path);
            }
            finally
            {
                sw.CloseDoc(doc.GetTitle());
                for (var i = 0; i < toggles.Length; i++) sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }
    }
}
