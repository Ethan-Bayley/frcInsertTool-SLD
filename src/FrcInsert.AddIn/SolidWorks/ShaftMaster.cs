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
    /// "Type" (1 hex, 2 round) suppressing one of them and "S" setting across-flats / diameter. Each end ("End1",
    /// "End2": 0 plain, 1 tapped, 2 bolt + washer) has tapped-hole cuts (one per stock body) and a washer and
    /// button-head bodies. The "End" coordinate system is at the origin, on the shaft's axis at end 1.
    /// </summary>
    public static class ShaftMaster
    {
        const string FileName = "frc-shaft-master-v5.SLDPRT";
        public const int Version = 5;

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
                var p = Shafts.Make(true, 12.7);                                // 1/2" hex, metric (M6) ends
                var screw = Screws.Metric.First(x => x.Name == p.Thread);
                var washer = Nuts.Metric.First(x => x.Name == p.Thread);
                const double mm = 0.001;
                double tapD = p.TapDrill * mm, tapDepth = p.TapDepth * mm, headD = screw.BtnD * mm, headH = screw.BtnH * mm,
                       washOD = washer.WasherOD * mm, washT = washer.WasherT * mm;
                var front = Features(doc).First(f => f.GetTypeName2() == "RefPlane");

                // stock: hex and round, each its own body so the "Type" equation can suppress either
                var sk = StartSketch(doc, front);
                var hexDim = ScrewMaster.Hex(doc, size);
                FixCentres(doc);
                var hexSketch = EndSketch(doc, sk);
                SeparateExtrude(doc, hexSketch, len, "HexStock");
                object boxObj = ((PartDoc)doc).GetPartBox(true);
                var box = (double[])boxObj;
                var up = box[5] > len * 0.5 ? 1 : -1;                          // the shaft runs +Z or -Z from the front plane

                sk = StartSketch(doc, front);
                var dDim = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, size / 2), size / 2);
                FixCentres(doc);
                var roundSketch = EndSketch(doc, sk);
                SeparateExtrude(doc, roundSketch, len, "RoundStock");

                // planes: the far end, and the washers' outer faces at both ends
                var endPlane = OffsetPlane(doc, front, len, "EndPlane", up * len);
                var washFace1 = OffsetPlane(doc, front, washT, "WasherFace1", -up * washT);
                var washFace2 = OffsetPlane(doc, endPlane, washT, "WasherFace2", up * (len + washT));

                var hexBody = BodyOf(doc, "HexStock");
                var roundBody = BodyOf(doc, "RoundStock");
                var dims = new List<string>();
                // tapped holes: one cut per stock body (a cut on both would be a child of both and vanish with either)
                foreach (var (end, plane) in new[] { (1, front), (2, endPlane) })
                    foreach (var (stock, body) in new[] { ("Hex", hexBody), ("Round", roundBody) })
                    {
                        sk = StartSketch(doc, plane);
                        var hd = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, tapD / 2), tapD / 2);
                        FixCentres(doc);
                        var hs = EndSketch(doc, sk);
                        var name = $"Hole{end}{stock}";
                        ScopedCut(doc, hs, tapDepth, name, body);
                        dims.Add($"\"{hd}@{hs}\" = \"TapD\"");
                        dims.Add($"\"D1@{name}\" = \"TapDepth\"");
                    }
                // washer and button head of the retaining bolt at each end, outside the shaft, each its own body
                foreach (var (end, plane, face, farZ) in new[] { (1, front, washFace1, -up), (2, endPlane, washFace2, up) })
                {
                    sk = StartSketch(doc, plane);
                    var od = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, washOD / 2), washOD / 2);
                    var id = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, tapD / 2), tapD / 2);
                    FixCentres(doc);
                    var ws = EndSketch(doc, sk);
                    OutwardExtrude(doc, ws, washT, $"Washer{end}", farZ, end == 1 ? 0 : up * len);
                    dims.Add($"\"{od}@{ws}\" = \"WasherOD\""); dims.Add($"\"{id}@{ws}\" = \"TapD\""); dims.Add($"\"D1@Washer{end}\" = \"WasherT\"");

                    sk = StartSketch(doc, face);
                    var hd = DimensionCircle(doc, doc.SketchManager.CreateCircleByRadius(0, 0, 0, headD / 2), headD / 2);
                    FixCentres(doc);
                    var bs = EndSketch(doc, sk);
                    OutwardExtrude(doc, bs, headH, $"Head{end}", farZ, end == 1 ? -up * washT : up * (len + washT));
                    dims.Add($"\"{hd}@{bs}\" = \"HeadD\""); dims.Add($"\"D1@Head{end}\" = \"HeadH\"");
                }

                string Q(double v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + "mm";
                var equations = new List<string>
                {
                    "\"Type\" = 1", "\"S\" = 0.5in", "\"L\" = 6in", "\"End1\" = 0", "\"End2\" = 0",
                    $"\"TapD\" = {Q(p.TapDrill)}", $"\"TapDepth\" = {Q(p.TapDepth)}", $"\"HeadD\" = {Q(screw.BtnD)}",
                    $"\"HeadH\" = {Q(screw.BtnH)}", $"\"WasherOD\" = {Q(washer.WasherOD)}", $"\"WasherT\" = {Q(washer.WasherT)}",
                    $"\"{hexDim}@{hexSketch}\" = \"S\"", "\"D1@HexStock\" = \"L\"",
                    $"\"{dDim}@{roundSketch}\" = \"S\"", "\"D1@RoundStock\" = \"L\"",
                    "\"D1@EndPlane\" = \"L\"", "\"D1@WasherFace1\" = \"WasherT\"", "\"D1@WasherFace2\" = \"WasherT\"",
                    "\"HexStock\" = IIF(\"Type\" = 1, \"unsuppressed\", \"suppressed\")",
                    "\"RoundStock\" = IIF(\"Type\" = 2, \"unsuppressed\", \"suppressed\")",
                };
                equations.AddRange(dims);
                foreach (var end in new[] { 1, 2 })
                {
                    equations.Add($"\"Hole{end}Hex\" = IIF(\"End{end}\" > 0, IIF(\"Type\" = 1, \"unsuppressed\", \"suppressed\"), \"suppressed\")");
                    equations.Add($"\"Hole{end}Round\" = IIF(\"End{end}\" > 0, IIF(\"Type\" = 2, \"unsuppressed\", \"suppressed\"), \"suppressed\")");
                    equations.Add($"\"Washer{end}\" = IIF(\"End{end}\" = 2, \"unsuppressed\", \"suppressed\")");
                    equations.Add($"\"Head{end}\" = IIF(\"End{end}\" = 2, \"unsuppressed\", \"suppressed\")");
                }
                var eq = doc.GetEquationMgr();
                foreach (var e in equations)
                    if (eq.Add2(-1, e, true) < 0) AppPaths.WriteLog("shaft master: equation refused: " + e);

                doc.ClearSelection2(true);
                doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 1, null, 0);
                var cs = doc.FeatureManager.InsertCoordinateSystem(false, false, false);
                if (cs != null) cs.Name = "End";

                doc.Extension.CustomPropertyManager[""].Add3(PartPreparer.MasterVersionProperty, (int)swCustomInfoType_e.swCustomInfoText,
                    Version.ToString(), (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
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

        /// <summary>
        /// Fixes the centre of every circle (including a polygon's construction circle) in the active sketch, so
        /// resizing it from an equation can't let it drift off the shaft's axis.
        /// </summary>
        static void FixCentres(ModelDoc2 doc)
        {
            object skObj = doc.SketchManager.ActiveSketch;
            if (!(skObj is Sketch sketch)) return;
            object segs = sketch.GetSketchSegments();
            doc.ClearSelection2(true);
            var any = false;
            foreach (var seg in ((object[])segs ?? new object[0]).OfType<SketchSegment>())
            {
                if (seg.GetType() != (int)swSketchSegments_e.swSketchARC) continue;
                object c = ((SketchArc)seg).GetCenterPoint2();
                if (c is SketchPoint pt) any |= pt.Select4(true, null);
            }
            if (any) doc.SketchAddConstraints("sgFIXED");
            doc.ClearSelection2(true);
        }

        /// <summary>Plane offset from <paramref name="from"/> by <paramref name="distance"/>, on whichever side puts it at Z ≈ <paramref name="wantZ"/>.</summary>
        static Feature OffsetPlane(ModelDoc2 doc, Feature from, double distance, string name, double wantZ)
        {
            foreach (var flip in new[] { false, true })
            {
                doc.ClearSelection2(true);
                from.Select2(false, 0);
                var opts = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance |
                           (flip ? (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip : 0);
                object o = doc.FeatureManager.InsertRefPlane(opts, distance, 0, 0, 0, 0);
                if (!(o is Feature plane)) continue;
                plane.Name = name;
                if (System.Math.Abs(PlaneZ(doc, name) - wantZ) < 1e-6) return plane;
                doc.ClearSelection2(true);
                plane.Select2(false, 0);
                doc.EditDelete();
            }
            throw new UserException($"Couldn't build the shaft ({name}).");
        }

        static Body2 BodyOf(ModelDoc2 doc, string featureName)
        {
            var feat = Features(doc).First(f => f.Name == featureName);
            object faces = feat.GetFaces();
            return ((object[])faces).OfType<Face2>().Select(f => { object b = f.GetBody(); return (Body2)b; }).First();
        }

        /// <summary>Blind cut into one body only (feature scope), trying both directions.</summary>
        static void ScopedCut(ModelDoc2 doc, string sketchName, double depth, string name, Body2 body)
        {
            // feature-scope bodies are pre-selected with a selection mark; try the ones the API has used
            foreach (var mark in new[] { 4, 2, 1, 8, 0 })
                foreach (var reverse in new[] { false, true })
                {
                    SelectSketch(doc, sketchName);
                    object selObj = doc.SelectionManager;
                    var sel = (SelectionMgr)selObj;
                    object dataObj = sel.CreateSelectData();
                    var data = (SelectData)dataObj;
                    data.Mark = mark;
                    var picked = body.Select2(true, data);
                    var feat = doc.FeatureManager.FeatureCut4(true, false, reverse, (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                        false, false, false, false, 0, 0, false, false, false, false, false, true, false, false, false, false, 0, 0, false, false);
                    doc.ClearSelection2(true);
                    if (feat == null) continue;
                    if (feat.GetErrorCode2(out _) == 0)
                    {
                        feat.Name = name;
                        AppPaths.WriteLog($"shaft master: {name} scoped with mark {mark} (body picked: {picked})");
                        return;
                    }
                    feat.Select2(false, 0);
                    doc.EditDelete();
                }
            throw new UserException($"Couldn't build the shaft ({name}).");
        }

        /// <summary>Extrudes a separate body away from the shaft: checks the new body reaches past <paramref name="fromZ"/> in the <paramref name="farZ"/> direction.</summary>
        static void OutwardExtrude(ModelDoc2 doc, string sketchName, double depth, string name, int farZ, double fromZ)
        {
            foreach (var reverse in new[] { false, true })
            {
                SelectSketch(doc, sketchName);
                var feat = doc.FeatureManager.FeatureExtrusion2(true, false, reverse, (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                    false, false, false, false, 0, 0, false, false, false, false, false, true, true, 0, 0, false);
                doc.ClearSelection2(true);
                if (feat == null) continue;
                object faces = feat.GetFaces();
                var zs = ((object[])faces ?? new object[0]).OfType<Face2>().SelectMany(f => { object b = f.GetBox(); var a = (double[])b; return new[] { a[2], a[5] }; }).ToList();
                var outward = zs.Count > 0 && (farZ > 0 ? zs.Max() > fromZ + depth * 0.5 : zs.Min() < fromZ - depth * 0.5);
                if (outward) { feat.Name = name; return; }
                feat.Select2(false, 0);
                doc.EditDelete();
            }
            throw new UserException($"Couldn't build the shaft ({name}).");
        }
    }
}
