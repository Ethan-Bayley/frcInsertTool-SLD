using System;
using System.Collections.Generic;
using System.Linq;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.SolidWorks
{
    /// <summary>
    /// Cuts an imported shaft, tube or rail to length: a plane across it and a cut through everything past the plane
    /// ("CutPlane", "CutToLength"). The end that stays is the one with something on it (an E-clip).
    /// </summary>
    static class StockCutter
    {
        /// <remarks>The document must be visible: SOLIDWORKS crashes when a sketch is drawn in a hidden one.</remarks>
        /// <param name="sold">Length the vendor gives for this piece, metres: says which way the stock runs.</param>
        /// <param name="length">Length to cut it to, metres.</param>
        public static void Cut(ISldWorks sw, ModelDoc2 doc, double sold, double length, string what)
        {
            if (!doc.Visible) throw new InvalidOperationException("StockCutter needs a visible document.");
            var bodies = Bodies(doc);
            if (bodies.Count == 0) throw new UserException($"{what}: there's nothing to cut in the vendor's model.");
            var main = bodies.OrderByDescending(Volume).First();

            // it runs along the axis that measures what the vendor says it does
            var extents = Enumerable.Range(0, 3).Select(a => Extent(main, a)).ToArray();
            var axis = Enumerable.Range(0, 3).OrderBy(a => Math.Abs(extents[a].max - extents[a].min - sold)).First();
            var (lo, hi) = extents[axis];
            if (Math.Abs(hi - lo - sold) > Math.Max(0.001, sold * 0.02))
                throw new UserException($"{what}: the vendor's model is {(hi - lo) * 1000:0.##} mm long, not {sold * 1000:0.##} mm, so it can't be cut to an exact length.");
            if (hi - lo < length - 1e-6)
                throw new UserException($"{what}: the vendor's model is only {(hi - lo) * 1000:0.##} mm long.");

            // keep the end nearest the other bodies (the clip); a bare shaft is the same at both ends
            var others = bodies.Where(b => !ReferenceEquals(b, main)).Select(b => Extent(b, axis)).ToList();
            var keepHigh = others.Count > 0 && others.Average(e => (e.min + e.max) / 2) > (lo + hi) / 2;
            var at = keepHigh ? hi - length : lo + length;

            var toggles = new[] { swUserPreferenceToggle_e.swSketchInference, swUserPreferenceToggle_e.swSnapToPoints };
            var previous = toggles.Select(t => sw.GetUserPreferenceToggle((int)t)).ToArray();
            foreach (var t in toggles) sw.SetUserPreferenceToggle((int)t, false);
            try
            {
                var plane = PlaneAcross(doc, axis, at, what);
                // a circle well past the stock on every side, wherever it sits around the origin
                var reach = 2 * bodies.SelectMany(b => Enumerable.Range(0, 3).Where(a => a != axis).Select(a => Extent(b, a)))
                                      .Max(e => Math.Max(Math.Abs(e.min), Math.Abs(e.max))) + 0.02;
                var sketch = BearingMaster.StartSketch(doc, plane);
                if (doc.SketchManager.CreateCircleByRadius(0, 0, 0, reach) == null) throw new UserException($"{what}: couldn't draw the cut.");
                var name = BearingMaster.EndSketch(doc, sketch);

                foreach (var reverse in new[] { false, true })
                {
                    BearingMaster.SelectSketch(doc, name);
                    var feat = doc.FeatureManager.FeatureCut4(true, false, reverse, (int)swEndConditions_e.swEndCondThroughAll, 0, 0, 0,
                        false, false, false, false, 0, 0, false, false, false, false, false, false, true, false, false, false, 0, 0, false, false);
                    doc.ClearSelection2(true);
                    if (feat == null) continue;
                    if (IsCut(doc, axis, keepHigh ? at : lo, keepHigh ? hi : at))
                    {
                        feat.Name = "CutToLength";
                        Hide(doc, plane);
                        return;
                    }
                    feat.Select2(false, 0);                     // it took the wrong side off
                    doc.EditDelete();
                }
                throw new UserException($"{what}: SOLIDWORKS couldn't cut it to {length * 1000:0.###} mm.");
            }
            finally
            {
                for (var i = 0; i < toggles.Length; i++) sw.SetUserPreferenceToggle((int)toggles[i], previous[i]);
            }
        }

        static bool IsCut(ModelDoc2 doc, int axis, double min, double max)
        {
            var bodies = Bodies(doc);
            if (bodies.Count == 0) return false;
            var e = Extent(bodies.OrderByDescending(Volume).First(), axis);
            return Math.Abs(e.min - min) < 1e-6 && Math.Abs(e.max - max) < 1e-6;
        }

        static List<Body2> Bodies(ModelDoc2 doc)
        {
            object o = ((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, false);
            return ((object[])o ?? new object[0]).OfType<Body2>().ToList();
        }

        static double Volume(Body2 b)
        {
            object o = b.GetMassProperties(1);
            return o is double[] m && m.Length > 3 ? m[3] : 0;
        }

        /// <summary>Exact reach of a body along an axis (a body's bounding box can be a little loose).</summary>
        static (double min, double max) Extent(Body2 b, int axis)
        {
            double At(int sign)
            {
                b.GetExtremePoint(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0, out var x, out var y, out var z);
                return axis == 0 ? x : axis == 1 ? y : z;
            }
            return (At(-1), At(1));
        }

        /// <summary>The plane square to an axis at a position along it, offset from the part's own front, top or right plane.</summary>
        static Feature PlaneAcross(ModelDoc2 doc, int axis, double at, string what)
        {
            var from = BearingMaster.Features(doc).Where(f => f.GetTypeName2() == "RefPlane")
                .FirstOrDefault(f => Place(f) is double[] p && Math.Abs(Math.Abs(p[3 + axis]) - 1) < 1e-6)
                ?? throw new UserException($"{what}: couldn't find a plane across it.");
            var distance = at - Place(from)[axis];
            if (Math.Abs(distance) < 1e-7) return from;
            foreach (var flip in new[] { false, true })
            {
                doc.ClearSelection2(true);
                from.Select2(false, 0);
                var opts = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance |
                           (flip ? (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip : 0);
                object o = doc.FeatureManager.InsertRefPlane(opts, Math.Abs(distance), 0, 0, 0, 0);
                doc.ClearSelection2(true);
                if (!(o is RefPlane made)) continue;
                var plane = (Feature)made;
                if (Place(plane) is double[] p && Math.Abs(p[axis] - at) < 1e-7) { plane.Name = "CutPlane"; return plane; }
                plane.Select2(false, 0);
                doc.EditDelete();
            }
            throw new UserException($"{what}: couldn't place the cut.");
        }

        /// <summary>A plane's origin (first three) and normal (last three) in the part, or null.</summary>
        static double[] Place(Feature plane)
        {
            object spec = plane.GetSpecificFeature2();
            if (!(spec is RefPlane rp)) return null;
            object t = rp.Transform?.ArrayData;
            return t is double[] m ? new[] { m[9], m[10], m[11], m[6], m[7], m[8] } : null;
        }

        static void Hide(ModelDoc2 doc, Feature plane)
        {
            if (plane.Name != "CutPlane") return;
            plane.Select2(false, 0);
            doc.BlankRefGeom();
            doc.ClearSelection2(true);
        }
    }
}
