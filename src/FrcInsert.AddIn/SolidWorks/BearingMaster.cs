using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.SolidWorks
{
    /// <summary>
    /// Builds (once per SOLIDWORKS version) the equation-driven bearing master used by the bearing builder.
    /// Global variables: OD, ID, W, FlangeOD, FlangeW, Flanged (1/0), Hex (1/0). Equations suppress the
    /// flange and pick the round or hex bore, so every bearing is just a configuration of this one part.
    /// </summary>
    public static class BearingMaster
    {
        const int Version = 1; // bump when the model changes so a new master gets built
        const double MM = 0.001;

        static string FileName => $"frc-bearing-master-v{Version}.SLDPRT";

        /// <summary>The master shipped next to the add-in DLL (Resources folder), if installed.</summary>
        static string ShippedPath
        {
            get
            {
                var dll = typeof(BearingMaster).Assembly.Location;
                return string.IsNullOrEmpty(dll) ? null : Path.Combine(Path.GetDirectoryName(dll), "Resources", FileName);
            }
        }

        /// <summary>
        /// Path of a bearing master this SOLIDWORKS can use. Prefers the copy shipped with the add-in; builds one
        /// only if there isn't one or this SOLIDWORKS can't open it (e.g. an older version than it was saved in).
        /// </summary>
        public static string Ensure(ISldWorks sw)
        {
            var rev = (sw.RevisionNumber() ?? "0").Split('.')[0];
            var dir = AppPaths.Ensure(Path.Combine(AppPaths.Local, "builtin", "sw" + rev));
            var path = Path.Combine(dir, FileName);
            if (File.Exists(path)) return path;

            var shipped = ShippedPath;
            if (shipped != null && File.Exists(shipped))
            {
                File.Copy(shipped, path, true);
                File.SetAttributes(path, FileAttributes.Normal);
                if (CanOpen(sw, path, out var error))
                {
                    AppPaths.WriteLog("using shipped bearing master " + shipped);
                    return path;
                }
                AppPaths.WriteLog($"shipped bearing master won't open here (error {error}); building one");
                File.Delete(path);
            }
            Build(sw, path);
            return path;
        }

        /// <summary>Opens the file hidden and read-only to check this SOLIDWORKS version can load it.</summary>
        internal static bool CanOpen(ISldWorks sw, string path, out int error)
        {
            int warn = 0;
            error = 0;
            sw.DocumentVisible(false, (int)swDocumentTypes_e.swDocPART);
            try
            {
                var doc = sw.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART,
                    (int)(swOpenDocOptions_e.swOpenDocOptions_Silent | swOpenDocOptions_e.swOpenDocOptions_ReadOnly), "", ref error, ref warn);
                if (doc == null) return false;
                sw.CloseDoc(doc.GetTitle());
                return true;
            }
            finally
            {
                sw.DocumentVisible(true, (int)swDocumentTypes_e.swDocPART);
            }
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
                      ?? throw new UserException("Couldn't create the bearing model. Set a default part template in SOLIDWORKS options.");
            try
            {
                // start as a 608 with a flange: 8 x 22 x 7, flange 25 x 1.5
                double od = 22, id = 8, w = 7, fod = 25, fw = 1.5;
                var front = Features(doc).First(f => f.GetTypeName2() == "RefPlane");
                var sm = doc.SketchManager;

                var sk = StartSketch(doc, front);
                var odDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, od / 2 * MM), od / 2 * MM);
                var bodySketch = EndSketch(doc, sk);
                var body = Extrude(doc, bodySketch, w * MM, "Body");

                sk = StartSketch(doc, front);
                var fodDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, fod / 2 * MM), fod / 2 * MM);
                var flangeSketch = EndSketch(doc, sk);
                Extrude(doc, flangeSketch, fw * MM, "Flange");

                sk = StartSketch(doc, front);
                var idDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, id / 2 * MM), id / 2 * MM);
                var roundSketch = EndSketch(doc, sk);
                CutThrough(doc, roundSketch, "RoundBore");
                // the hex's flats are tangent to the round hole, which SOLIDWORKS can't cut; only one bore is
                // ever active (equations below), so build the hex with the round bore suppressed
                doc.ClearSelection2(true);
                Features(doc).First(f => f.Name == "RoundBore").Select2(false, 0);
                doc.EditSuppress2();

                sk = StartSketch(doc, front);
                object polyObj = sm.CreatePolygon(0, 0, 0, 0, id / 2 * MM, 0, 6, true);
                var poly = ((object[])polyObj).OfType<SketchSegment>().ToList();
                var guide = poly.FirstOrDefault(s => s.ConstructionGeometry && s.GetType() == (int)swSketchSegments_e.swSketchARC)
                            ?? throw new UserException("Couldn't build the hex bore sketch.");
                var hexDim = DimensionCircle(doc, guide, id / 2 * MM);
                var hexSketch = EndSketch(doc, sk);
                CutThrough(doc, hexSketch, "HexBore");

                doc.ClearSelection2(true);
                front.Select2(false, 0);
                object planeObj = doc.FeatureManager.InsertRefPlane((int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance,
                    w * MM, 0, 0, 0, 0);
                var plane = planeObj as Feature ?? throw new UserException("Couldn't build the bearing's back plane.");
                plane.Name = "BackPlane";
                var planeFlipped = Math.Abs(PlaneZ(doc, "BackPlane") + w * MM) < 1e-6; // ended up at -W?

                var equations = new List<string>
                {
                    $"\"OD\" = {od}mm", $"\"ID\" = {id}mm", $"\"W\" = {w}mm", $"\"FlangeOD\" = {fod}mm", $"\"FlangeW\" = {fw}mm",
                    "\"Flanged\" = 1", "\"Hex\" = 0",
                    $"\"{odDim}@{bodySketch}\" = \"OD\"", $"\"{fodDim}@{flangeSketch}\" = \"FlangeOD\"",
                    $"\"{idDim}@{roundSketch}\" = \"ID\"", $"\"{hexDim}@{hexSketch}\" = \"ID\"",
                    $"\"D1@{body}\" = \"W\"", "\"D1@Flange\" = \"FlangeW\"",
                    $"\"D1@BackPlane\" = \"W\"",
                };

                // face grooves where the races meet (cosmetic; skipped if SOLIDWORKS refuses them)
                foreach (var (name, planeName) in new[] { ("FrontGroove", (string)null), ("BackGroove", "BackPlane") })
                {
                    try
                    {
                        var on = planeName == null ? front : Features(doc).First(f => f.Name == planeName);
                        sk = StartSketch(doc, on);
                        var gIn = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, (id + (od - id) * 0.3) / 2 * MM), (id + (od - id) * 0.3) / 2 * MM);
                        var gOut = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, (od - (od - id) * 0.22) / 2 * MM), (od - (od - id) * 0.22) / 2 * MM);
                        var gSketch = EndSketch(doc, sk);
                        if (CutBlind(doc, gSketch, w * 0.05 * MM, name) == null) continue;
                        equations.Add($"\"{gIn}@{gSketch}\" = \"ID\" + (\"OD\" - \"ID\") * 0.3");
                        equations.Add($"\"{gOut}@{gSketch}\" = \"OD\" - (\"OD\" - \"ID\") * 0.22");
                        equations.Add($"\"D1@{name}\" = \"W\" * 0.05");
                    }
                    catch (Exception e) { AppPaths.WriteLog($"bearing master: {name} skipped ({e.Message})"); }
                }

                equations.Add("\"Flange\" = IIF(\"Flanged\" = 1, \"unsuppressed\", \"suppressed\")");
                equations.Add("\"RoundBore\" = IIF(\"Hex\" = 1, \"suppressed\", \"unsuppressed\")");
                equations.Add("\"HexBore\" = IIF(\"Hex\" = 1, \"unsuppressed\", \"suppressed\")");

                var eq = doc.GetEquationMgr();
                foreach (var e in equations)
                    if (eq.Add2(-1, e, true) < 0) AppPaths.WriteLog("bearing master: equation refused: " + e);
                if (planeFlipped) AppPaths.WriteLog("bearing master: back plane was created on the -Z side");

                // "Face" coordinate system on the flange face, Z along the bore
                doc.ClearSelection2(true);
                doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
                var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
                if (cs != null) cs.Name = "Face";

                doc.ForceRebuild3(false);
                int err = 0, warn = 0;
                if (!doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref err, ref warn) || !File.Exists(path))
                    throw new UserException($"Couldn't save the bearing model (error {err}).");
                AppPaths.WriteLog("built bearing master " + path);
            }
            finally
            {
                sw.CloseDoc(doc.GetTitle());
                for (var i = 0; i < toggles.Length; i++) sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }

        // ------------------------------------------------------------------ helpers
        internal static IEnumerable<Feature> Features(ModelDoc2 doc)
        {
            for (var f = ((object)doc.FirstFeature()) as Feature; f != null; f = ((object)f.GetNextFeature()) as Feature) yield return f;
        }

        internal static Feature StartSketch(ModelDoc2 doc, Feature plane)
        {
            doc.ClearSelection2(true);
            plane.Select2(false, 0);
            doc.SketchManager.InsertSketch(true);
            return (Feature)doc.SketchManager.ActiveSketch;
        }

        internal static string EndSketch(ModelDoc2 doc, Feature sketch)
        {
            var name = sketch.Name;
            doc.SketchManager.InsertSketch(true);
            doc.ClearSelection2(true);
            return name;
        }

        internal static string DimensionCircle(ModelDoc2 doc, SketchSegment circle, double radius)
        {
            doc.ClearSelection2(true);
            circle.Select4(false, null);
            var dd = doc.AddDimension2(radius * 1.2 + 0.002, radius * 1.2 + 0.002, 0) as DisplayDimension
                     ?? throw new UserException("Couldn't dimension the bearing sketch.");
            return dd.GetDimension2(0).Name;
        }

        internal static Feature SelectSketch(ModelDoc2 doc, string sketchName)
        {
            doc.ClearSelection2(true);
            var f = Features(doc).Last(x => x.Name == sketchName);
            f.Select2(false, 0);
            return f;
        }

        internal static string Extrude(ModelDoc2 doc, string sketchName, double depth, string name)
        {
            SelectSketch(doc, sketchName);
            var feat = doc.FeatureManager.FeatureExtrusion2(true, false, false, 0, 0, depth, 0, false, false, false, false,
                0, 0, false, false, false, false, true, true, true, 0, 0, false)
                ?? throw new UserException($"Couldn't build the bearing ({name}).");
            feat.Name = name;
            return name;
        }

        internal static void CutThrough(ModelDoc2 doc, string sketchName, string name)
        {
            SelectSketch(doc, sketchName);
            var feat = doc.FeatureManager.FeatureCut4(false, false, false,
                (int)swEndConditions_e.swEndCondThroughAll, (int)swEndConditions_e.swEndCondThroughAll, 0.01, 0.01,
                false, false, false, false, 0, 0, false, false, false, false, false, true, true, false, false, false, 0, 0, false, false)
                ?? throw new UserException($"Couldn't build the bearing ({name}).");
            feat.Name = name;
        }

        /// <summary>Blind cut into the material; tries both directions.</summary>
        internal static Feature CutBlind(ModelDoc2 doc, string sketchName, double depth, string name)
        {
            foreach (var reverse in new[] { false, true })
            {
                SelectSketch(doc, sketchName);
                var feat = doc.FeatureManager.FeatureCut4(true, false, reverse, (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                    false, false, false, false, 0, 0, false, false, false, false, false, true, true, false, false, false, 0, 0, false, false);
                if (feat == null) continue;
                if (feat.GetErrorCode2(out _) == 0) { feat.Name = name; return feat; }
                doc.ClearSelection2(true);
                feat.Select2(false, 0);
                doc.EditDelete();
            }
            AppPaths.WriteLog($"bearing master: couldn't cut {name}");
            return null;
        }

        internal static double PlaneZ(ModelDoc2 doc, string planeName)
        {
            var plane = Features(doc).First(f => f.Name == planeName);
            object spec = plane.GetSpecificFeature2();
            if (!(spec is RefPlane rp)) return 0;
            object t = rp.Transform;
            return t is MathTransform mt && mt.ArrayData is double[] a ? a[11] : 0;
        }
    }
}
