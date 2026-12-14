using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using PartLighten.Geometry;

namespace PartLighten.SolidWorks
{
    /// <summary>A target plus, in an assembly, the component it's seen through (for previews).</summary>
    public sealed class PickedTarget
    {
        public LightenTarget Target;
        public Component2 Component;   // null in a part
        /// <summary>Chosen by Part Lighten (nothing was picked), not by the student.</summary>
        public bool Automatic;
    }

    /// <summary>
    /// Turns what's selected (faces, bodies, components, sketches, sketch segments; in a part or an assembly) into
    /// faces of parts to lighten and curves in the active document's space.
    /// </summary>
    public static class Selections
    {
        public const int FaceMark = 1, RibMark = 2, KeepMark = 4;

        public static List<PickedTarget> Targets(ModelDoc2 doc, List<string> problems)
        {
            var sel = (SelectionMgr)doc.SelectionManager;
            var isAsm = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            var targets = new List<PickedTarget>();
            var n = sel.GetSelectedObjectCount2(FaceMark);
            for (var i = 1; i <= n; i++)
            {
                var obj = sel.GetSelectedObject6(i, FaceMark);
                var type = (swSelectType_e)sel.GetSelectedObjectType3(i, FaceMark);
                var comp = isAsm ? (Component2)sel.GetSelectedObjectsComponent4(i, FaceMark) : null;
                // in a part, a selected "component" is the part itself (its root component): lighten the part
                if (type == swSelectType_e.swSelCOMPONENTS) comp = isAsm ? (Component2)obj : null;
                try
                {
                    var picked = Resolve(doc, obj, type, comp, problems);
                    if (picked == null) continue;
                    // the same part picked twice (two instances, or a face and its component) is only cut once
                    if (targets.Any(t => t.Target.Part == picked.Target.Part && SameFace(t.Target.Face, picked.Target.Face)))
                    {
                        problems.Add($"{picked.Target.Name} is picked more than once (another copy of the same part): it's lightened once, and every copy changes.");
                        continue;
                    }
                    targets.Add(picked);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    problems.Add($"Couldn't use selection {i}: {e.Message}");
                    Log.Write($"resolve selection {i}: {e}");
                }
            }
            if (n == 0 && !isAsm && doc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                var face = PartBodies(doc).Select(LargestFlatFace).Where(f => f != null).OrderByDescending(f => f.GetArea()).FirstOrDefault();
                if (face != null)
                {
                    targets.Add(new PickedTarget { Target = new LightenTarget { Part = doc, Face = face, Earlier = StoredLighten.OnFace(doc, face) }, Component = null, Automatic = true });
                    problems.Add("Nothing picked, so the biggest flat face is used. Pick faces to choose others.");
                }
            }
            return targets;
        }

        /// <summary>
        /// "Both walls of a tube": adds the outside face of the opposite wall for each face, so each wall is planned
        /// from its own holes.
        /// </summary>
        public static List<PickedTarget> Expand(List<PickedTarget> targets, LightenOptions o, List<string> problems)
        {
            if (o.Depth != DepthMode.BothWalls) return targets;
            var all = new List<PickedTarget>(targets);
            foreach (var t in targets)
            {
                var frame = Frame.OfFace(t.Target.Face);
                var outline = SwRead.Outline(t.Target.Face, frame);
                Face2 far = null;
                foreach (var outer in outline.Outer)
                {
                    var q = SwRead.InteriorPoint(outer);
                    if (q == null || outline.Inner.Any(h => Inside(h, q.Value))) continue;
                    far = SwRead.FarWall(t.Target.Face, frame.ToModel(q.Value));
                    if (far != null) break;
                }
                if (far == null) { problems.Add($"{t.Target.Name}: no opposite wall found behind the face, so only this wall is cut."); continue; }
                if (all.Any(x => x.Target.Part == t.Target.Part && SameFace(x.Target.Face, far))) continue;
                all.Add(new PickedTarget
                {
                    Target = new LightenTarget { Part = t.Target.Part, Face = far, ContextToPart = t.Target.ContextToPart, Earlier = StoredLighten.OnFace(t.Target.Part, far) },
                    Component = t.Component,
                });
            }
            return all;
        }

        static bool Inside(IList<P2> poly, P2 q)
        {
            var inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].Y > q.Y) != (poly[j].Y > q.Y) && q.X < (poly[j].X - poly[i].X) * (q.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
            return inside;
        }

        static bool SameFace(Face2 a, Face2 b) => a == b || (Math.Abs(a.GetArea() - b.GetArea()) < 1e-12 && Frame.PlaneOf(a) is var pa && Frame.PlaneOf(b) is var pb &&
            pa != null && pb != null && pa.Normal.Dot(pb.Normal) > 0.999999 && Math.Abs((pa.Point - pb.Point).Dot(pa.Normal)) < 1e-9);

        static PickedTarget Resolve(ModelDoc2 doc, object obj, swSelectType_e type, Component2 comp, List<string> problems)
        {
            ModelDoc2 part;
            if (comp != null)
            {
                part = (ModelDoc2)comp.GetModelDoc2();
                if (part == null) { problems.Add($"{comp.Name2} is lightweight or suppressed: resolve it first."); return null; }
                if (part.GetType() != (int)swDocumentTypes_e.swDocPART) { problems.Add($"{comp.Name2} is a sub-assembly: pick faces of its parts instead."); return null; }
            }
            else part = doc;
            var toPart = comp != null ? Xform.From(comp.Transform2).Inverse() : Xform.Identity;

            Face2 face;
            switch (type)
            {
                case swSelectType_e.swSelFACES:
                    var picked = (Face2)obj;
                    if (Frame.PlaneOf(picked) == null) { problems.Add("A curved face was picked: only flat faces can be lightened."); return null; }
                    face = comp != null ? MatchInPart(picked, part, toPart) : picked;
                    if (face == null) { problems.Add($"Couldn't find the picked face inside {comp?.Name2}."); return null; }
                    break;
                case swSelectType_e.swSelSOLIDBODIES:
                    var body = (Body2)obj;
                    face = LargestFlatFace(comp != null ? PartBodies(part).FirstOrDefault(b => b.Name == body.Name) ?? body : body);
                    if (face == null) { problems.Add($"{body.Name} has no flat face to lighten."); return null; }
                    break;
                case swSelectType_e.swSelCOMPONENTS:
                    face = PartBodies(part).Select(LargestFlatFace).Where(f => f != null).OrderByDescending(f => f.GetArea()).FirstOrDefault();
                    if (face == null) { problems.Add($"{comp?.Name2} has no flat face to lighten."); return null; }
                    break;
                default:
                    return null;
            }
            if (part.IsOpenedReadOnly()) problems.Add($"{(comp?.Name2 ?? part.GetTitle())} is open read-only (a library part, open somewhere else, or no permission): it can't be cut. Save a copy first.");
            return new PickedTarget { Target = new LightenTarget { Part = part, Face = face, ContextToPart = toPart, Earlier = StoredLighten.OnFace(part, face) }, Component = comp };
        }

        static IEnumerable<Body2> PartBodies(ModelDoc2 part) =>
            ((object[])((PartDoc)part).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0]).Cast<Body2>();

        /// <summary>The biggest flat face of a body: for a plate, one of its two sides.</summary>
        public static Face2 LargestFlatFace(Body2 body) =>
            ((object[])body?.GetFaces() ?? new object[0]).Cast<Face2>().Where(f => Frame.PlaneOf(f) != null).OrderByDescending(f => f.GetArea()).FirstOrDefault();

        /// <summary>
        /// The part's own face for a face picked through a component. The picked face may report its geometry in the
        /// assembly's space or the part's, so both are tried; the match must have the same area and plane.
        /// </summary>
        static Face2 MatchInPart(Face2 proxy, ModelDoc2 part, Xform asmToPart)
        {
            var plane = Frame.PlaneOf(proxy);
            var area = proxy.GetArea();
            var loop = ((object[])proxy.GetLoops())?.Cast<Loop2>().FirstOrDefault();
            var sample = loop != null ? SwRead.LoopPoints(loop).FirstOrDefault() : plane.Point;
            foreach (var x in new[] { asmToPart, Xform.Identity })
            {
                var n = x.Vector(plane.Normal).Unit;
                var p = x.Point(sample);
                foreach (var body in PartBodies(part))
                    foreach (Face2 f in (object[])body.GetFaces() ?? new object[0])
                    {
                        if (Math.Abs(f.GetArea() - area) > Math.Max(1e-10, area * 1e-6)) continue;
                        var fp = Frame.PlaneOf(f);
                        if (fp == null || fp.Normal.Dot(n) < 0.99999) continue;
                        var closest = (double[])f.GetClosestPointOn(p.X, p.Y, p.Z);
                        if (closest != null && (new V3(closest) - p).Length < 1e-6) return f;
                    }
            }
            return null;
        }

        // ------------------------------------------------------------------ rib / keep curves

        /// <summary>Curves of the selected sketches and sketch segments, in the active document's space.</summary>
        public static List<Polyline3> Curves(ModelDoc2 doc, int mark)
        {
            var sel = (SelectionMgr)doc.SelectionManager;
            var isAsm = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            var curves = new List<Polyline3>();
            var n = sel.GetSelectedObjectCount2(mark);
            for (var i = 1; i <= n; i++)
            {
                var obj = sel.GetSelectedObject6(i, mark);
                var comp = isAsm ? (Component2)sel.GetSelectedObjectsComponent4(i, mark) : null;
                var toContext = comp != null ? Xform.From(comp.Transform2) : Xform.Identity;
                switch ((swSelectType_e)sel.GetSelectedObjectType3(i, mark))
                {
                    case swSelectType_e.swSelSKETCHES:
                        var sketch = (Sketch)((Feature)obj).GetSpecificFeature2();
                        if (sketch != null) curves.AddRange(SwRead.SketchCurves(sketch).Select(c => c.Transformed(toContext)));
                        break;
                    case swSelectType_e.swSelSKETCHREGION:
                        foreach (var loop in RegionLoops((SketchRegion)obj))
                            curves.Add(new Polyline3 { Points = SwRead.LoopPoints(loop), Closed = true }.Transformed(toContext));
                        break;
                    case swSelectType_e.swSelSKETCHCONTOUR:
                        var contour = (SketchContour)obj;
                        var cs = (Sketch)contour.Sketch;
                        var parts = ((object[])contour.GetSketchSegments() ?? new object[0]).Cast<SketchSegment>()
                            .Select(sg => SwRead.SegmentPoints(sg, SwRead.SketchToModel(cs))).Where(c => c != null).ToList();
                        var loops = SwRead.ClosedLoops(parts);
                        curves.AddRange((loops.Count > 0 ? loops : parts).Select(c => c.Transformed(toContext)));
                        break;
                    case swSelectType_e.swSelSKETCHSEGS:
                    case swSelectType_e.swSelEXTSKETCHSEGS:
                        var seg = (SketchSegment)obj;
                        var c2 = SwRead.SegmentPoints(seg, SwRead.SketchToModel((Sketch)seg.GetSketch()));
                        if (c2 != null) curves.Add(c2.Transformed(toContext));
                        break;
                }
            }
            return curves;
        }

        /// <summary>A sketch region's outside loop (its holes don't make it any less solid).</summary>
        static IEnumerable<Loop2> RegionLoops(SketchRegion region)
        {
            for (var loop = region.GetFirstLoop(); loop != null; loop = (Loop2)loop.GetNext())
                if (loop.IsOuter()) yield return loop;
        }

        /// <summary>A short description of what's in a selection box, for the page.</summary>
        public static int Count(ModelDoc2 doc, int mark) => ((SelectionMgr)doc.SelectionManager).GetSelectedObjectCount2(mark);
    }
}
