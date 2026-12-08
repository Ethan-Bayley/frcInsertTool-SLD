using System;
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
    /// Equation-driven screw master (one for metric, one for inch). The underside of the head sits at Z = 0
    /// (the "Seat" coordinate system), the shank runs down -Z for "L", heads build up +Z, a flat head's cone
    /// goes down so its top is flush at Z = 0. "Type" (1 socket, 2 button, 3 flat) switches heads via equations.
    /// </summary>
    public static class ScrewMaster
    {
        const int Version = 1;

        static string FileName(bool metric) => $"frc-screw-{(metric ? "metric" : "inch")}-master-v{Version}.SLDPRT";

        public static string Ensure(ISldWorks sw, bool metric)
        {
            var rev = (sw.RevisionNumber() ?? "0").Split('.')[0];
            var dir = AppPaths.Ensure(Path.Combine(AppPaths.Local, "builtin", "sw" + rev));
            var path = Path.Combine(dir, FileName(metric));
            if (File.Exists(path)) return path;

            var dll = typeof(ScrewMaster).Assembly.Location;
            var shipped = string.IsNullOrEmpty(dll) ? null : Path.Combine(Path.GetDirectoryName(dll), "Resources", FileName(metric));
            if (shipped != null && File.Exists(shipped))
            {
                File.Copy(shipped, path, true);
                File.SetAttributes(path, FileAttributes.Normal);
                if (CanOpen(sw, path, out var error)) { AppPaths.WriteLog("using shipped screw master " + shipped); return path; }
                AppPaths.WriteLog($"shipped screw master won't open here (error {error}); building one");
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
                      ?? throw new UserException("Couldn't create the screw model. Set a default part template in SOLIDWORKS options.");
            try
            {
                var size = metric ? Screws.Metric.First(s => s.Name == "M3") : Screws.Inch.First(s => s.Name == "#10-32");
                double U(double v) => metric ? v * 0.001 : v * 0.0254;                 // table units -> metres
                var len = metric ? 10.0 : 0.5;
                var flatH = Screws.FlatHeadHeight(size, metric);
                var csk = Screws.CountersinkHalfAngle(metric);
                var front = Features(doc).First(f => f.GetTypeName2() == "RefPlane");
                var sm = doc.SketchManager;

                // shank (down) and flat head cone (down) first, then the flat head's socket, so its cut can only go down
                var sk = StartSketch(doc, front);
                var dDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(size.D) / 2), U(size.D) / 2);
                var shankSketch = EndSketch(doc, sk);
                ExtrudeChecked(doc, shankSketch, U(len), "Shank", down: true, draftDeg: 0);

                sk = StartSketch(doc, front);
                var fdDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(size.FlatD) / 2), U(size.FlatD) / 2);
                var flatSketch = EndSketch(doc, sk);
                ExtrudeChecked(doc, flatSketch, U(flatH), "FlatHead", down: true, draftDeg: csk);

                sk = StartSketch(doc, front);
                var fxDim = Hex(doc, U(size.FlatHex));
                var flatSocketSketch = EndSketch(doc, sk);
                CutBlind(doc, flatSocketSketch, U(size.FlatHex) * 0.6, "FlatSocket");

                sk = StartSketch(doc, front);
                var cdDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(size.CapD) / 2), U(size.CapD) / 2);
                var capSketch = EndSketch(doc, sk);
                ExtrudeChecked(doc, capSketch, U(size.CapH), "CapHead", down: false, draftDeg: 0);

                sk = StartSketch(doc, front);
                var bdDim = DimensionCircle(doc, sm.CreateCircleByRadius(0, 0, 0, U(size.BtnD) / 2), U(size.BtnD) / 2);
                var btnSketch = EndSketch(doc, sk);
                ExtrudeChecked(doc, btnSketch, U(size.BtnH), "ButtonHead", down: false, draftDeg: 38);

                var top = TopPlane(doc, front, U(size.CapH));
                sk = StartSketch(doc, top);
                var hxDim = Hex(doc, U(size.CapHex));
                var socketSketch = EndSketch(doc, sk);
                CutBlind(doc, socketSketch, U(size.CapHex) * 0.6, "Socket");

                string Q(double v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + (metric ? "mm" : "in");
                var equations = new List<string>
                {
                    $"\"D\" = {Q(size.D)}", $"\"L\" = {Q(len)}",
                    $"\"CapD\" = {Q(size.CapD)}", $"\"CapH\" = {Q(size.CapH)}", $"\"CapHex\" = {Q(size.CapHex)}",
                    $"\"BtnD\" = {Q(size.BtnD)}", $"\"BtnH\" = {Q(size.BtnH)}", $"\"BtnHex\" = {Q(size.BtnHex)}",
                    $"\"FlatD\" = {Q(size.FlatD)}", $"\"FlatH\" = {Q(flatH)}", $"\"FlatHex\" = {Q(size.FlatHex)}",
                    "\"Type\" = 1",
                    "\"HeadH\" = IIF(\"Type\" = 2, \"BtnH\", \"CapH\")",
                    "\"HexAF\" = IIF(\"Type\" = 2, \"BtnHex\", \"CapHex\")",
                    $"\"{dDim}@{shankSketch}\" = \"D\"", "\"D1@Shank\" = \"L\"",
                    $"\"{fdDim}@{flatSketch}\" = \"FlatD\"", "\"D1@FlatHead\" = \"FlatH\"",
                    $"\"{fxDim}@{flatSocketSketch}\" = \"FlatHex\"", "\"D1@FlatSocket\" = \"FlatHex\" * 0.6",
                    $"\"{cdDim}@{capSketch}\" = \"CapD\"", "\"D1@CapHead\" = \"CapH\"",
                    $"\"{bdDim}@{btnSketch}\" = \"BtnD\"", "\"D1@ButtonHead\" = \"BtnH\"",
                    "\"D1@TopPlane\" = \"HeadH\"",
                    $"\"{hxDim}@{socketSketch}\" = \"HexAF\"", "\"D1@Socket\" = \"HexAF\" * 0.6",
                    "\"CapHead\" = IIF(\"Type\" = 1, \"unsuppressed\", \"suppressed\")",
                    "\"ButtonHead\" = IIF(\"Type\" = 2, \"unsuppressed\", \"suppressed\")",
                    "\"FlatHead\" = IIF(\"Type\" = 3, \"unsuppressed\", \"suppressed\")",
                    "\"FlatSocket\" = IIF(\"Type\" = 3, \"unsuppressed\", \"suppressed\")",
                    "\"Socket\" = IIF(\"Type\" = 3, \"suppressed\", \"unsuppressed\")",
                };
                var eq = doc.GetEquationMgr();
                foreach (var e in equations)
                    if (eq.Add2(-1, e, true) < 0) AppPaths.WriteLog("screw master: equation refused: " + e);

                // "Seat": under the head (flush top for a flat head), Z along the screw, pointing out of the hole
                doc.ClearSelection2(true);
                doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
                var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
                if (cs != null) cs.Name = "Seat";

                doc.ForceRebuild3(false);
                int err = 0, warn = 0;
                if (!doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref err, ref warn) || !File.Exists(path))
                    throw new UserException($"Couldn't save the screw model (error {err}).");
                AppPaths.WriteLog("built screw master " + path);
            }
            finally
            {
                sw.CloseDoc(doc.GetTitle());
                for (var i = 0; i < toggles.Length; i++) sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }

        /// <summary>Hexagon (inscribed circle = across flats) at the origin; returns the guide circle's dimension name.</summary>
        internal static string Hex(ModelDoc2 doc, double acrossFlats)
        {
            object polyObj = doc.SketchManager.CreatePolygon(0, 0, 0, 0, acrossFlats / 2, 0, 6, true);
            var guide = ((object[])polyObj).OfType<SketchSegment>()
                .FirstOrDefault(s => s.ConstructionGeometry && s.GetType() == (int)swSketchSegments_e.swSketchARC)
                ?? throw new UserException("Couldn't build the screw's hex socket.");
            return DimensionCircle(doc, guide, acrossFlats / 2);
        }

        // which value of the extrude "reverse" flag points down (-Z) from the front plane; found on the first extrude
        static bool? _downIsReverse;

        /// <summary>
        /// Blind extrude from the front plane, up (+Z) or down (-Z). The first call (the shank, on an empty part)
        /// works out which flag means "down" from the bounding box; later calls reuse it (all sketches share the plane).
        /// </summary>
        static void ExtrudeChecked(ModelDoc2 doc, string sketchName, double depth, string name, bool down, double draftDeg)
        {
            var candidates = _downIsReverse.HasValue
                ? new[] { down ? _downIsReverse.Value : !_downIsReverse.Value }
                : new[] { true, false };
            foreach (var reverse in candidates)
            {
                SelectSketch(doc, sketchName);
                var feat = doc.FeatureManager.FeatureExtrusion2(true, false, reverse, (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                    draftDeg > 0, false, false, false, draftDeg * Math.PI / 180, 0, false, false, false, false, true, true, true, 0, 0, false);
                if (feat == null) continue;
                if (!_downIsReverse.HasValue)
                {
                    object boxObj = ((PartDoc)doc).GetPartBox(true);
                    var box = boxObj as double[];
                    var wentDown = box != null && box[2] < -depth * 0.9 && box[5] < depth * 0.1;
                    if (wentDown != down)
                    {
                        doc.ClearSelection2(true);
                        feat.Select2(false, 0);
                        doc.EditDelete();
                        continue;
                    }
                    _downIsReverse = down ? reverse : !reverse;
                }
                feat.Name = name;
                doc.ClearSelection2(true);
                return;
            }
            throw new UserException($"Couldn't build the screw ({name}).");
        }

        static Feature TopPlane(ModelDoc2 doc, Feature front, double offset)
        {
            foreach (var flip in new[] { false, true })
            {
                doc.ClearSelection2(true);
                front.Select2(false, 0);
                var opts = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance |
                           (flip ? (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip : 0);
                object o = doc.FeatureManager.InsertRefPlane(opts, offset, 0, 0, 0, 0);
                if (!(o is Feature plane)) continue;
                plane.Name = "TopPlane";
                if (PlaneZ(doc, "TopPlane") > 0) return plane;
                doc.ClearSelection2(true);
                plane.Select2(false, 0);
                doc.EditDelete();
            }
            throw new UserException("Couldn't build the screw's head plane.");
        }
    }
}
