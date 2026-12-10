using System;
using System.Collections.Generic;
using System.Linq;
using PartLighten.Geometry;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace PartLighten.SolidWorks
{
    /// <summary>A 3D point or vector in metres.</summary>
    public struct V3
    {
        public double X, Y, Z;
        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public V3(double[] a, int i = 0) { X = a[i]; Y = a[i + 1]; Z = a[i + 2]; }
        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator *(V3 a, double k) => new V3(a.X * k, a.Y * k, a.Z * k);
        public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
        public V3 Cross(V3 b) => new V3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public double Length => Math.Sqrt(Dot(this));
        public V3 Unit { get { var l = Length; return l > 0 ? this * (1 / l) : this; } }
        public double[] ToArray() => new[] { X, Y, Z };
    }

    /// <summary>A rigid transform (rotation + translation), applied as R·p + T.</summary>
    public sealed class Xform
    {
        public double[] R = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };   // row-major
        public V3 T;
        public static readonly Xform Identity = new Xform();

        public V3 Point(V3 p) => new V3(R[0] * p.X + R[1] * p.Y + R[2] * p.Z, R[3] * p.X + R[4] * p.Y + R[5] * p.Z, R[6] * p.X + R[7] * p.Y + R[8] * p.Z) + T;
        public V3 Vector(V3 v) => new V3(R[0] * v.X + R[1] * v.Y + R[2] * v.Z, R[3] * v.X + R[4] * v.Y + R[5] * v.Z, R[6] * v.X + R[7] * v.Y + R[8] * v.Z);

        public Xform Inverse()
        {
            var inv = new Xform { R = new[] { R[0], R[3], R[6], R[1], R[4], R[7], R[2], R[5], R[8] } };
            inv.T = inv.Vector(T) * -1;
            return inv;
        }

        /// <summary>this ∘ other: apply other first, then this.</summary>
        public Xform After(Xform other)
        {
            var r = new double[9];
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                    r[i * 3 + j] = R[i * 3] * other.R[j] + R[i * 3 + 1] * other.R[3 + j] + R[i * 3 + 2] * other.R[6 + j];
            return new Xform { R = r, T = Point(other.T) };
        }

        /// <summary>
        /// From a SOLIDWORKS MathTransform. Its ArrayData is a 3×3 rotation applied to row vectors
        /// (p' = p·M + T, times a scale), so R here is M transposed.
        /// </summary>
        public static Xform From(MathTransform t)
        {
            if (t == null) return Identity;
            var a = (double[])t.ArrayData;
            var s = a.Length > 12 && a[12] != 0 ? a[12] : 1;
            return new Xform
            {
                R = new[] { a[0] * s, a[3] * s, a[6] * s, a[1] * s, a[4] * s, a[7] * s, a[2] * s, a[5] * s, a[8] * s },
                T = new V3(a[9], a[10], a[11]),
            };
        }
    }

    /// <summary>A plane with 2D axes: model points ⇄ sketch-plane points.</summary>
    public sealed class Frame
    {
        public V3 Origin, U, V, N;

        public P2 ToPlane(V3 p) { var d = p - Origin; return new P2(d.Dot(U), d.Dot(V)); }
        public V3 ToModel(P2 p) => Origin + U * p.X + V * p.Y;

        /// <summary>The frame of an open sketch (sketch coordinates are what SketchManager draws in).</summary>
        public static Frame OfSketch(Sketch sketch)
        {
            var toModel = Xform.From(sketch.ModelToSketchTransform).Inverse();
            return new Frame
            {
                Origin = toModel.Point(new V3(0, 0, 0)),
                U = toModel.Vector(new V3(1, 0, 0)).Unit,
                V = toModel.Vector(new V3(0, 1, 0)).Unit,
                N = toModel.Vector(new V3(0, 0, 1)).Unit,
            };
        }

        /// <summary>A frame on a planar face, for previews (no sketch needed).</summary>
        public static Frame OfFace(Face2 face)
        {
            var plane = PlaneOf(face) ?? throw new InvalidOperationException("Not a flat face.");
            var n = plane.Normal;
            var u = Math.Abs(n.X) < 0.9 ? new V3(1, 0, 0).Cross(n).Unit : new V3(0, 1, 0).Cross(n).Unit;
            return new Frame { Origin = plane.Point, N = n, U = u, V = n.Cross(u).Unit };
        }

        public sealed class PlaneInfo { public V3 Point, Normal; }

        /// <summary>The plane of a flat face, with the normal pointing out of the material; null if not flat.</summary>
        public static PlaneInfo PlaneOf(Face2 face)
        {
            var surf = (Surface)face.GetSurface();
            if (surf == null || !surf.IsPlane()) return null;
            var p = (double[])surf.PlaneParams;   // normal xyz, root point xyz
            var n = new V3(p, 0).Unit;
            // the face's own normal points out of the material; the surface's may not
            var fn = (double[])face.Normal;
            if (fn != null && new V3(fn).Dot(n) < 0) n = n * -1;
            return new PlaneInfo { Normal = n, Point = new V3(p, 3) };
        }
    }

    /// <summary>Reads faces, edges and sketches as point lists.</summary>
    public static class SwRead
    {
        /// <summary>Sampling: chord error at most this on arcs (well under the fit tolerance).</summary>
        const double ChordTol = 0.5e-6;

        /// <summary>Points along an edge, in model space of the edge's document, from its start to its end.</summary>
        public static List<V3> EdgePoints(Edge edge)
        {
            var curve = (Curve)edge.GetCurve();
            var data = edge.GetCurveParams3();
            double t0 = data.UMinValue, t1 = data.UMaxValue;
            var pts = new List<V3>();
            if (curve.IsLine())
            {
                pts.Add(new V3((double[])data.StartPoint));
                pts.Add(new V3((double[])data.EndPoint));
                return pts;
            }
            var length = Math.Abs(curve.GetLength3(t0, t1));
            int n;
            if (curve.IsCircle())
            {
                var cp = (double[])curve.CircleParams;   // centre, axis, radius
                var r = cp[6];
                var step = 2 * Math.Acos(Math.Max(-1, 1 - ChordTol / r));
                n = (int)Math.Ceiling(length / r / Math.Max(step, 1e-4));
            }
            else n = (int)Math.Ceiling(length / 0.0002);
            n = Math.Max(4, Math.Min(n, 4000));
            for (var i = 0; i <= n; i++)
            {
                var v = (double[])curve.Evaluate2(t0 + (t1 - t0) * i / n, 0);
                pts.Add(new V3(v));
            }
            return pts;
        }

        /// <summary>A face loop as one closed polyline, edges chained end to end whatever their direction.</summary>
        public static List<V3> LoopPoints(Loop2 loop)
        {
            var edges = ((object[])loop.GetEdges() ?? new object[0]).Cast<Edge>().Select(EdgePoints).ToList();
            return Chain(edges);
        }

        /// <summary>Joins polylines that follow each other (in any direction) into one closed ring.</summary>
        public static List<V3> Chain(List<List<V3>> parts)
        {
            var ring = new List<V3>();
            if (parts.Count == 0) return ring;
            if (parts.Count == 1) { ring.AddRange(parts[0]); return ring; }
            var left = parts.ToList();
            var first = left[0]; left.RemoveAt(0);
            // orient the first so its end meets one of the others
            var firstEnd = first[first.Count - 1]; var firstStart = first[0];
            double Best(V3 p) => left.Min(l => Math.Min((l[0] - p).Length, (l[l.Count - 1] - p).Length));
            if (Best(firstStart) < Best(firstEnd)) first.Reverse();
            ring.AddRange(first);
            while (left.Count > 0)
            {
                var end = ring[ring.Count - 1];
                int bi = 0; bool rev = false; double bd = double.MaxValue;
                for (var i = 0; i < left.Count; i++)
                {
                    var l = left[i];
                    var d0 = (l[0] - end).Length; var d1 = (l[l.Count - 1] - end).Length;
                    if (d0 < bd) { bd = d0; bi = i; rev = false; }
                    if (d1 < bd) { bd = d1; bi = i; rev = true; }
                }
                var next = left[bi]; left.RemoveAt(bi);
                if (rev) next = Enumerable.Reverse(next).ToList();
                ring.AddRange(next.Skip(1));
            }
            return ring;
        }

        /// <summary>
        /// The face's outline in the plane of the frame: outer loop and holes. With <paramref name="cutFaces"/> (the faces
        /// of earlier Lighten cuts on this face) the face is read as it was before them: their pocket loops are left out,
        /// and holes inside bosses they left as separate islands are put back.
        /// </summary>
        public static FaceOutline Outline(Face2 face, Frame frame, Xform toFrameSpace = null, ICollection<Face2> cutFaces = null)
        {
            var outline = new FaceOutline();
            bool FromCut(Loop2 loop) => cutFaces != null && cutFaces.Count > 0 &&
                ((object[])loop.GetEdges() ?? new object[0]).Cast<Edge>().Any(e => ((object[])e.GetTwoAdjacentFaces2() ?? new object[0]).Cast<Face2>().Any(f => cutFaces.Any(c => c.IsSame(f))));
            List<P2> Points(Loop2 loop) => LoopPoints(loop).Select(p => frame.ToPlane(toFrameSpace?.Point(p) ?? p)).ToList();
            foreach (Loop2 loop in (object[])face.GetLoops() ?? new object[0])
            {
                if (!loop.IsOuter() && FromCut(loop)) continue;
                var pts = Points(loop);
                if (pts.Count < 3) continue;
                (loop.IsOuter() ? outline.Outer : outline.Inner).Add(pts);
            }
            if (cutFaces != null && cutFaces.Count > 0)
            {
                // islands: other faces on the same plane whose outside was made by the cut; their holes are real holes
                var plane = Frame.PlaneOf(face);
                foreach (Face2 other in (object[])((Body2)face.GetBody()).GetFaces() ?? new object[0])
                {
                    if (other.IsSame(face)) continue;
                    var op = Frame.PlaneOf(other);
                    if (op == null || op.Normal.Dot(plane.Normal) < 0.999999 || Math.Abs((op.Point - plane.Point).Dot(plane.Normal)) > 1e-8) continue;
                    var loops = ((object[])other.GetLoops() ?? new object[0]).Cast<Loop2>().ToList();
                    var outer = loops.FirstOrDefault(l => l.IsOuter());
                    if (outer == null || !FromCut(outer)) continue;
                    foreach (var hole in loops.Where(l => !l.IsOuter() && !FromCut(l)))
                    {
                        var pts = Points(hole);
                        if (pts.Count >= 3) outline.Inner.Add(pts);
                    }
                }
            }
            return outline;
        }

        /// <summary>A point inside a closed polygon (not on its edge), or null for a degenerate one.</summary>
        public static P2? InteriorPoint(IList<P2> poly)
        {
            if (poly.Count < 3) return null;
            double minY = poly.Min(q => q.Y), maxY = poly.Max(q => q.Y);
            foreach (var f in new[] { 0.5, 0.37, 0.63, 0.21, 0.79 })
            {
                var y = minY + (maxY - minY) * f;
                var xs = new List<double>();
                for (var i = 0; i < poly.Count; i++)
                {
                    var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                    if ((a.Y <= y) != (b.Y <= y)) xs.Add(a.X + (y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
                }
                xs.Sort();
                for (var i = 0; i + 1 < xs.Count; i += 2)
                    if (xs[i + 1] - xs[i] > 1e-6) return new P2((xs[i] + xs[i + 1]) / 2, y);
            }
            return null;
        }

        // ------------------------------------------------------------------ sketches

        /// <summary>A sketch segment as points in its document's model space; null for construction/text/points.</summary>
        public static Polyline3 SegmentPoints(SketchSegment seg, Xform sketchToModel)
        {
            if (seg.ConstructionGeometry) return null;
            var type = (swSketchSegments_e)seg.GetType();
            var pts2 = new List<P2>();
            var closed = false;
            switch (type)
            {
                case swSketchSegments_e.swSketchLINE:
                {
                    var l = (SketchLine)seg;
                    var a = (SketchPoint)l.GetStartPoint2(); var b = (SketchPoint)l.GetEndPoint2();
                    pts2.Add(new P2(a.X, a.Y)); pts2.Add(new P2(b.X, b.Y));
                    break;
                }
                case swSketchSegments_e.swSketchARC:
                {
                    var arc = (SketchArc)seg;
                    var c = (SketchPoint)arc.GetCenterPoint2(); var s = (SketchPoint)arc.GetStartPoint2(); var e = (SketchPoint)arc.GetEndPoint2();
                    var centre = new P2(c.X, c.Y);
                    var r = arc.GetRadius();
                    var a0 = Math.Atan2(s.Y - c.Y, s.X - c.X); var a1 = Math.Atan2(e.Y - c.Y, e.X - c.X);
                    var ccw = arc.GetRotationDir() == 1;
                    double sweep;
                    if (arc.IsCircle() == 1) { sweep = 2 * Math.PI; closed = true; ccw = true; }
                    else { sweep = ccw ? a1 - a0 : a0 - a1; while (sweep <= 0) sweep += 2 * Math.PI; }
                    var step = 2 * Math.Acos(Math.Max(-1, 1 - ChordTol / r));
                    var n = Math.Max(4, Math.Min(4000, (int)Math.Ceiling(sweep / Math.Max(step, 1e-4))));
                    for (var i = 0; i <= (closed ? n - 1 : n); i++)
                    {
                        var ang = a0 + (ccw ? 1 : -1) * sweep * i / n;
                        pts2.Add(centre + new P2(Math.Cos(ang), Math.Sin(ang)) * r);
                    }
                    break;
                }
                case swSketchSegments_e.swSketchSPLINE:
                case swSketchSegments_e.swSketchELLIPSE:
                case swSketchSegments_e.swSketchPARABOLA:
                {
                    // the segment's curve is in sketch space: sample it along its length
                    var curve = (Curve)seg.GetCurve();
                    if (curve == null) return null;
                    curve.GetEndParams(out var t0, out var t1, out var isClosed, out _);
                    var n = Math.Max(16, Math.Min(4000, (int)Math.Ceiling(seg.GetLength() / 0.0002)));
                    for (var i = 0; i <= n; i++)
                    {
                        var v = (double[])curve.Evaluate2(t0 + (t1 - t0) * i / n, 0);
                        pts2.Add(new P2(v[0], v[1]));
                    }
                    closed = isClosed;
                    if (closed) pts2.RemoveAt(pts2.Count - 1);
                    break;
                }
                default:
                    return null;
            }
            return new Polyline3 { Points = pts2.Select(p => sketchToModel.Point(new V3(p.X, p.Y, 0))).ToList(), Closed = closed };
        }

        public static Xform SketchToModel(Sketch sketch) => Xform.From(sketch.ModelToSketchTransform).Inverse();

        /// <summary>Every drawn (non-construction) segment of a sketch, in its document's model space.</summary>
        public static List<Polyline3> SketchCurves(Sketch sketch)
        {
            var toModel = SketchToModel(sketch);
            return ((object[])sketch.GetSketchSegments() ?? new object[0]).Cast<SketchSegment>()
                .Select(s => SegmentPoints(s, toModel)).Where(p => p != null && p.Points.Count >= 2).ToList();
        }

        /// <summary>
        /// Closed regions drawn with these curves: circles and closed splines as they are, and lines/arcs joined end
        /// to end into loops. Loops inside loops make holes (like a SOLIDWORKS sketch region).
        /// </summary>
        public static List<Polyline3> ClosedLoops(List<Polyline3> curves, double tol = 1e-6)
        {
            var loops = curves.Where(c => c.Closed).ToList();
            var open = curves.Where(c => !c.Closed).Select(c => c.Points.ToList()).ToList();
            while (open.Count > 0)
            {
                var chain = open[0]; open.RemoveAt(0);
                var grew = true;
                while (grew && (chain[0] - chain[chain.Count - 1]).Length > tol)
                {
                    grew = false;
                    for (var i = 0; i < open.Count; i++)
                    {
                        var o = open[i];
                        var end = chain[chain.Count - 1]; var start = chain[0];
                        if ((o[0] - end).Length <= tol) { chain.AddRange(o.Skip(1)); }
                        else if ((o[o.Count - 1] - end).Length <= tol) { chain.AddRange(Enumerable.Reverse(o).Skip(1)); }
                        else if ((o[o.Count - 1] - start).Length <= tol) { chain.InsertRange(0, o.Take(o.Count - 1)); }
                        else if ((o[0] - start).Length <= tol) { chain.InsertRange(0, Enumerable.Reverse(o).Take(o.Count - 1)); }
                        else continue;
                        open.RemoveAt(i); grew = true; break;
                    }
                }
                if (chain.Count >= 4 && (chain[0] - chain[chain.Count - 1]).Length <= tol)
                {
                    chain.RemoveAt(chain.Count - 1);
                    loops.Add(new Polyline3 { Points = chain, Closed = true });
                }
            }
            return loops;
        }

        // ------------------------------------------------------------------ thickness

        /// <summary>
        /// How thick the material is behind a flat face, measured straight through at the sample points (model space,
        /// on the face): the thinnest and thickest spot. Without samples, or if none hit, the nearest flat face of the
        /// same body facing the other way. Null if there's nothing flat behind it (e.g. a curved back).
        /// </summary>
        public static (double Min, double Max)? Thickness(Face2 face, IEnumerable<V3> samples = null)
        {
            var plane = Frame.PlaneOf(face);
            if (plane == null) return null;
            var backs = BackFaces(face, plane);
            if (backs.Count == 0) return null;
            double? lo = null, hi = null;
            foreach (var p in samples ?? Enumerable.Empty<V3>())
            {
                // the first back face straight behind this point
                foreach (var (f, d) in backs)
                {
                    var q = p - plane.Normal * d;
                    var c = (double[])f.GetClosestPointOn(q.X, q.Y, q.Z);
                    if (c == null || (new V3(c) - q).Length > 1e-7) continue;
                    lo = lo == null ? d : Math.Min(lo.Value, d);
                    hi = hi == null ? d : Math.Max(hi.Value, d);
                    break;
                }
            }
            if (lo != null) return (lo.Value, hi.Value);
            return (backs[0].Distance, backs[0].Distance);
        }

        /// <summary>Flat faces of the same body facing the other way, behind the face, nearest first.</summary>
        static List<(Face2 Face, double Distance)> BackFaces(Face2 face, Frame.PlaneInfo plane)
        {
            var list = new List<(Face2, double)>();
            foreach (Face2 f in (object[])((Body2)face.GetBody()).GetFaces() ?? new object[0])
            {
                var p = Frame.PlaneOf(f);
                if (p == null || p.Normal.Dot(plane.Normal) > -0.9999) continue;
                var d = (plane.Point - p.Point).Dot(plane.Normal);
                if (d > 1e-6) list.Add((f, d));
            }
            return list.OrderBy(x => x.Item2).ToList();
        }

        /// <summary>
        /// For a wall of a tube or channel: the outside face of the opposite wall (parallel, facing the other way,
        /// the farthest one straight behind the sample point). Null if there isn't one.
        /// </summary>
        public static Face2 FarWall(Face2 face, V3 sample)
        {
            var plane = Frame.PlaneOf(face);
            if (plane == null) return null;
            Face2 best = null; double bestD = 0;
            foreach (var (f, d) in BackFaces(face, plane))
            {
                var q = sample - plane.Normal * d;
                var c = (double[])f.GetClosestPointOn(q.X, q.Y, q.Z);
                if (c == null || (new V3(c) - q).Length > 1e-7) continue;
                if (d > bestD) { best = f; bestD = d; }
            }
            // the near wall's own back face isn't the far wall
            var near = Thickness(face, new[] { sample });
            return best != null && near != null && bestD > near.Value.Max + 1e-6 ? best : null;
        }
    }

    /// <summary>Points in 3D (model space of some document), open or closed.</summary>
    public sealed class Polyline3
    {
        public List<V3> Points = new List<V3>();
        public bool Closed;

        public Polyline3 Transformed(Xform x) => new Polyline3 { Points = Points.Select(x.Point).ToList(), Closed = Closed };
        public Polyline ToPlane(Frame f) => new Polyline(Points.Select(f.ToPlane), Closed);
    }
}
