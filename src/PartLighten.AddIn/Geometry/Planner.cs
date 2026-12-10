using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;

namespace PartLighten.Geometry
{
    public sealed class PlanResult
    {
        public List<Pocket> Pockets = new List<Pocket>();
        /// <summary>Area of the face before lightening (m²).</summary>
        public double FaceArea;
        /// <summary>Area removed by the pockets (m²).</summary>
        public double RemovedArea => Pockets.Sum(p => p.Area);
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Where a rib pattern is laid out: taken from the face itself (not from the sketch's axes), so the same face
    /// gets the same pattern whichever way round its sketch is.
    /// </summary>
    public struct PatternFrame
    {
        /// <summary>A lattice point: the centre of the face's outer outline, moved by the pattern offsets.</summary>
        public P2 Origin;
        /// <summary>0°: along the outline's longest straight edge.</summary>
        public P2 U;
        /// <summary>90°: across that edge, into the face.</summary>
        public P2 V;
        public P2 ToPlane(double along, double across) => Origin + U * along + V * across;
    }

    /// <summary>
    /// Works out the pockets for one face, in the face's sketch plane (metres):
    /// pockets = (face shrunk by the wall) − (holes grown by the boss) − ribs − regions kept solid,
    /// then rounded so an end mill of the corner radius can cut them, and tiny pockets dropped.
    /// On a through cut, anything left standing inside a pocket is then tied to the frame with a rib and the
    /// pockets worked out again, so nothing falls out.
    /// The 2D booleans and offsets are done by Clipper2 on integers (0.1 µm), so they're exact and never
    /// fail on touching or overlapping shapes; ArcFit then turns the result back into lines and arcs.
    /// </summary>
    public static class Planner
    {
        const double Scale = 1e7;            // Clipper units per metre: 0.1 µm
        const double ArcTolerance = 5.0;     // 0.5 µm: round joins hug the true arc
        /// <summary>The rounded pocket corners may sag a little more (1.5 µm): still well inside what ArcFit accepts, with far fewer points.</summary>
        const double CornerArcTolerance = 15.0;
        public const double FitTolerance = 2e-6;
        /// <summary>A lattice pattern with more cells than this on one face is skipped (it would take too long and can't be machined anyway).</summary>
        public const int MaxPatternCells = 4000;
        const int MaxTiePasses = 4;

        sealed class Hole
        {
            public List<P2> Points;
            public P2 Centre;
            public double Diameter;
            public bool Bossed;
        }

        public static PlanResult Plan(FaceOutline face, IList<Polyline> ribs, IList<Polyline> keepSolid, LightenOptions o)
        {
            if (face == null) throw new ArgumentNullException(nameof(face));
            o = o ?? new LightenOptions();
            ribs = ribs ?? new List<Polyline>();
            keepSolid = keepSolid ?? new List<Polyline>();
            var result = new PlanResult();

            var outerLoops = OuterLoops(face);
            if (outerLoops.Count == 0) throw new ArgumentException("The face has no outline.");
            var innerLoops = InnerLoops(face);

            var outer = Clipper.Union(ToPaths(outerLoops), FillRule.EvenOdd);
            var faceRegion = Clipper.Union(ToPaths(outerLoops.Concat(innerLoops)), FillRule.EvenOdd);
            result.FaceArea = Area(faceRegion);

            var allowed = Inflate(outer, -o.Wall);
            var keep = new Paths64();

            // ---- holes: small ones get a boss, big cut-outs the wall
            var holes = Holes(innerLoops, o);
            foreach (var h in holes)
                keep.AddRange(Inflate(Clipper.Union(new Paths64 { ToPath(h.Points) }, FillRule.EvenOdd), h.Bossed ? o.BossFor(h.Diameter) : o.Wall));
            var bossed = holes.Count(h => h.Bossed); var walled = holes.Count - bossed;
            if (bossed > 0) result.Notes.Add($"{bossed} hole{(bossed == 1 ? "" : "s")} with a boss");
            if (walled > 0) result.Notes.Add($"{walled} large cut-out{(walled == 1 ? "" : "s")} with a wall");

            // ---- ribs drawn in the rib sketch
            if (o.Rib > 0)
            {
                var open = new Paths64(ribs.Where(r => r?.Points != null && !r.Closed && r.Points.Count >= 2).Select(r => ToPath(r.Points)));
                var closed = new Paths64(ribs.Where(r => r?.Points != null && r.Closed && r.Points.Count >= 3).Select(r => ToPath(r.Points)));
                if (open.Count > 0) keep.AddRange(Clipper.InflatePaths(open, o.Rib / 2 * Scale, JoinType.Round, EndType.Round, 2, ArcTolerance));
                if (closed.Count > 0) keep.AddRange(Clipper.InflatePaths(closed, o.Rib / 2 * Scale, JoinType.Round, EndType.Joined, 2, ArcTolerance));
            }

            // ---- pattern or truss ribs
            var patRib = o.PatternRibThickness();
            if (o.Pattern != RibPattern.None && patRib > 0 && allowed.Count > 0)
            {
                if (o.Pattern == RibPattern.Truss)
                {
                    var truss = TrussRibs(outerLoops, holes, o, patRib);
                    if (truss.Count > 0)
                    {
                        keep.AddRange(Clipper.InflatePaths(new Paths64(truss.Select(t => Line(t.Item1 * Scale, t.Item2 * Scale))),
                            patRib / 2 * Scale, JoinType.Round, EndType.Round, 2, ArcTolerance));
                        result.Notes.Add($"truss of {truss.Count} rib{(truss.Count == 1 ? "" : "s")}");
                    }
                }
                else if (Enum.IsDefined(typeof(RibPattern), o.Pattern) && o.PatternSize > 0)
                {
                    var cells = Area(allowed) / CellArea(o.Pattern, o.PatternSize);
                    if (cells > MaxPatternCells)
                        result.Notes.Add($"Pattern too fine for this face (about {Math.Round(cells / 100) * 100:0} cells): make the cell size bigger.");
                    else
                    {
                        var lines = PatternLines(allowed, Frame(outerLoops, innerLoops, o), o);
                        if (lines.Count > 0) keep.AddRange(Clipper.InflatePaths(lines, patRib / 2 * Scale, JoinType.Miter, EndType.Butt, 2, ArcTolerance));
                    }
                }
            }

            // ---- regions kept solid
            var regions = KeepRegions(keepSolid, out var ignored);
            if (ignored > 0)
                result.Notes.Add(ignored == 1
                    ? "1 open curve in the keep-solid sketch was ignored (only closed shapes count)"
                    : $"{ignored} open curves in the keep-solid sketch were ignored (only closed shapes count)");
            if (regions.Count > 0) keep.AddRange(o.KeepMargin > 0 ? Inflate(regions, o.KeepMargin) : regions);

            var keepUnion = Clipper.Union(keep, FillRule.NonZero);
            var shapes = Pockets(allowed, keepUnion, o);
            var minArea = o.MinPocket * o.MinPocket;

            // ---- through cuts: tie every island to the frame so nothing falls out
            if (o.TieIslands && o.Depth.IsThrough())
            {
                var tieRib = o.Rib > 0 ? o.Rib : o.Wall;
                if (tieRib > 0)
                {
                    var tied = 0;
                    for (var pass = 0; pass < MaxTiePasses; pass++)
                    {
                        var ties = TieIslands(shapes, minArea);
                        if (ties.Count == 0) break;
                        tied += ties.Count;
                        var tiePaths = new Paths64(ties.Select(t => Line(t.Item1, t.Item2)));
                        keepUnion = Clipper.Union(keepUnion, Clipper.InflatePaths(tiePaths, tieRib / 2 * Scale, JoinType.Round, EndType.Round, 2, ArcTolerance), FillRule.NonZero);
                        shapes = Pockets(allowed, keepUnion, o);
                    }
                    if (tied > 0) result.Notes.Add($"{tied} hole boss{(tied == 1 ? "" : "es")} tied to the frame with {(tied == 1 ? "a rib" : "ribs")}");
                    var left = CountIslands(shapes, minArea);
                    if (left > 0) result.Notes.Add($"{left} island{(left == 1 ? "" : "s")} could not be tied to the frame: add a rib by hand");
                }
            }

            var dropped = 0;
            foreach (var s in shapes)
            {
                if (s.Area < minArea) { dropped++; continue; }
                result.Pockets.Add(MakePocket(s));
            }
            if (dropped > 0) result.Notes.Add($"{dropped} pocket{(dropped == 1 ? "" : "s")} too small to cut, left solid");
            return result;
        }

        static List<List<P2>> OuterLoops(FaceOutline face) => face.Outer.Where(l => l != null && l.Count >= 3).ToList();
        static List<List<P2>> InnerLoops(FaceOutline face) => face.Inner.Where(l => l != null && l.Count >= 3).ToList();

        static List<Hole> Holes(List<List<P2>> innerLoops, LightenOptions o)
        {
            var holes = new List<Hole>();
            foreach (var loop in innerLoops)
            {
                var area = Math.Abs(Loop.Shoelace(loop));
                if (area < 1e-12) continue;
                var eqDia = 2 * Math.Sqrt(area / Math.PI);
                holes.Add(new Hole { Points = loop, Centre = Centroid(loop), Diameter = eqDia, Bossed = eqDia <= o.BossMaxHole + 1e-9 });
            }
            return holes;
        }

        /// <summary>A pocket as Clipper paths: its outline and the islands inside it.</summary>
        sealed class Shape
        {
            public Path64 Outer;
            public Paths64 Islands = new Paths64();
            /// <summary>Area less the islands, m².</summary>
            public double Area => (Math.Abs(Clipper.Area(Outer)) - Islands.Sum(h => Math.Abs(Clipper.Area(h)))) / (Scale * Scale);
        }

        /// <summary>
        /// allowed − keep, with corners an end mill can cut. Each pocket is rounded on its own: most (every cell of a
        /// pattern) shrink to one convex piece, which grows back cleanly without the costly clean-up union.
        /// </summary>
        static List<Shape> Pockets(Paths64 allowed, Paths64 keepUnion, LightenOptions o)
        {
            // (the holes themselves are always in keep, so this stays inside the face)
            var tree = new PolyTree64();
            var c = new Clipper64();
            c.AddSubject(allowed);
            c.AddClip(keepUnion);
            c.Execute(ClipType.Difference, FillRule.NonZero, tree);
            var raw = Shapes(tree);
            if (o.CornerRadius <= 0) return raw;

            var result = new List<Shape>(raw.Count);
            foreach (var s in raw)
            {
                // round the corners an end mill can't make sharp, and drop slivers it can't fit into at all
                var paths = new Paths64(s.Islands.Count + 1) { s.Outer };
                paths.AddRange(s.Islands);
                var shrunk = (s.Islands.Count == 0 ? ShrinkConvex(s.Outer, o.CornerRadius) : null) ?? Inflate(paths, -o.CornerRadius);
                if (shrunk.Count == 0) continue;
                var (grown, fill) = OffsetRaw(shrunk, o.CornerRadius, CornerArcTolerance);
                if (shrunk.Count == 1 && grown.Count == 1 && IsConvex(shrunk[0]))
                {
                    // one convex piece grows back into one convex piece: nothing to clean up
                    if (!Clipper.IsPositive(grown[0])) grown[0].Reverse();
                    result.Add(new Shape { Outer = grown[0] });
                    continue;
                }
                // clean up, and (to be safe) never let the rounded pocket out of the pocket it came from
                var t2 = new PolyTree64();
                var c2 = new Clipper64();
                c2.AddSubject(grown);
                if (fill == FillRule.Positive) { c2.AddClip(paths); c2.Execute(ClipType.Intersection, FillRule.Positive, t2); }
                else c2.Execute(ClipType.Union, fill, t2);
                result.AddRange(Shapes(t2));
            }
            return result;
        }

        /// <summary>Every outer polygon of the tree with its holes, pockets inside islands included.</summary>
        static List<Shape> Shapes(PolyPath64 node, List<Shape> into = null)
        {
            into = into ?? new List<Shape>();
            for (var i = 0; i < node.Count; i++)
            {
                var outer = node.Child(i);
                if (outer.Polygon == null) continue;
                var s = new Shape { Outer = outer.Polygon };
                for (var j = 0; j < outer.Count; j++)
                {
                    var hole = outer.Child(j);
                    if (hole.Polygon != null) s.Islands.Add(hole.Polygon);
                    Shapes(hole, into);   // a pocket inside an island
                }
                into.Add(s);
            }
            return into;
        }

        /// <summary>
        /// A convex polygon shrunk by r, when that's simply every edge moved in (each corner where its neighbours' offset
        /// edges cross, no edge used up): no clean-up union needed. Null when it isn't that simple.
        /// </summary>
        static Paths64 ShrinkConvex(Path64 path, double r)
        {
            if (!IsConvex(path)) return null;
            var (raw, _) = OffsetRaw(new Paths64 { path }, -r, ArcTolerance);
            if (raw.Count != 1 || raw[0].Count != path.Count) return null;   // a corner needed more than one point
            var q = raw[0];
            var n = path.Count;
            for (var i = 0; i < n; i++)
            {
                // every edge still runs the same way (an edge that flipped round was used up)
                var a0 = path[i]; var a1 = path[(i + 1) % n];
                var b0 = q[i]; var b1 = q[(i + 1) % n];
                double ux = a1.X - a0.X, uy = a1.Y - a0.Y, vx = b1.X - b0.X, vy = b1.Y - b0.Y;
                var dot = ux * vx + uy * vy;
                if (dot <= 0 || dot * dot < 0.25 * (ux * ux + uy * uy) * (vx * vx + vy * vy)) return null;
            }
            if (Clipper.Area(q) * Clipper.Area(path) <= 0 || !IsConvex(q)) return null;
            return new Paths64 { q };
        }

        /// <summary>No inside turns (allowing for rounding to Clipper's grid on straight runs).</summary>
        static bool IsConvex(Path64 path)
        {
            var n = path.Count;
            if (n < 3) return false;
            var sign = Clipper.Area(path) >= 0 ? 1.0 : -1.0;
            for (var i = 0; i < n; i++)
            {
                var a = path[(i + n - 1) % n]; var b = path[i]; var q = path[(i + 1) % n];
                double ux = b.X - a.X, uy = b.Y - a.Y, vx = q.X - b.X, vy = q.Y - b.Y;
                var cross = (ux * vy - uy * vx) * sign;
                if (cross < -2 * Math.Max(Math.Sqrt(ux * ux + uy * uy), Math.Sqrt(vx * vx + vy * vy))) return false;
            }
            return true;
        }

        static Pocket MakePocket(Shape s)
        {
            var pocket = new Pocket { Outer = MakeLoop(s.Outer) };
            foreach (var h in s.Islands) pocket.Islands.Add(MakeLoop(h));
            return pocket;
        }

        static Loop MakeLoop(Path64 path)
        {
            var pts = FromPath(path);
            return new Loop { Polygon = pts, Segs = ArcFit.Fit(pts, FitTolerance) };
        }

        // ------------------------------------------------------------------ tying islands

        static int CountIslands(List<Shape> pockets, double minArea) => pockets.Where(s => s.Islands.Count > 0 && s.Area >= minArea).Sum(s => s.Islands.Count);

        /// <summary>
        /// For every pocket that will be cut and has islands in it: the shortest straight ribs that join all its islands to
        /// its outline (a minimum spanning tree over the islands and the outline, so an island hangs off a neighbour
        /// only when that's shorter than going to the frame). Segments in Clipper units.
        /// </summary>
        static List<(P2, P2)> TieIslands(List<Shape> pockets, double minArea)
        {
            var ties = new List<(P2, P2)>();
            foreach (var pocket in pockets)
            {
                if (pocket.Islands.Count == 0 || pocket.Area < minArea) continue;
                var islands = pocket.Islands.Where(h => h.Count >= 3).Select(h => h.Select(p => new P2(p.X, p.Y)).ToList()).ToList();
                var frame = pocket.Outer.Select(p => new P2(p.X, p.Y)).ToList();
                ties.AddRange(SpanningTies(frame, islands));
            }
            return ties;
        }

        static IEnumerable<(P2, P2)> SpanningTies(List<P2> frame, List<List<P2>> islands)
        {
            var k = islands.Count;
            var edges = new List<(double d, int a, int b, P2 pa, P2 pb)>();
            var toFrame = new double[k];
            var centre = new P2[k]; var radius = new double[k];
            for (var i = 0; i < k; i++)
            {
                var (d, pa, pb) = Closest(islands[i], frame);
                toFrame[i] = d;
                edges.Add((d, i, k, pa, pb));
                var c = new P2(islands[i].Average(p => p.X), islands[i].Average(p => p.Y));
                centre[i] = c; radius[i] = islands[i].Max(p => p.Dist(c));
            }
            for (var i = 0; i < k; i++)
                for (var j = i + 1; j < k; j++)
                {
                    // an island-to-island tie longer than both ties to the frame is never part of the shortest tree
                    var limit = Math.Max(toFrame[i], toFrame[j]);
                    if (centre[i].Dist(centre[j]) - radius[i] - radius[j] > limit) continue;
                    var (d, pa, pb) = Closest(islands[i], islands[j]);
                    if (d < limit) edges.Add((d, i, j, pa, pb));
                }
            var parent = Enumerable.Range(0, k + 1).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            foreach (var e in edges.OrderBy(e => e.d).ThenBy(e => e.a).ThenBy(e => e.b))
            {
                int ra = Find(e.a), rb = Find(e.b);
                if (ra == rb) continue;
                parent[ra] = rb;
                yield return (e.pa, e.pb);
            }
        }

        /// <summary>
        /// The closest pair of points between two closed polygons' outlines (Clipper units). Where two straight edges
        /// face each other the pair is taken from the middle of the stretch where they're closest, not from one end.
        /// </summary>
        static (double d, P2 pa, P2 pb) Closest(List<P2> a, List<P2> b)
        {
            const double slack = 20;   // 2 µm
            double ax0 = double.MaxValue, ay0 = double.MaxValue, ax1 = double.MinValue, ay1 = double.MinValue;
            foreach (var p in a) { ax0 = Math.Min(ax0, p.X); ax1 = Math.Max(ax1, p.X); ay0 = Math.Min(ay0, p.Y); ay1 = Math.Max(ay1, p.Y); }
            // b's edges, nearest first by how close their bounding box comes to a's (a lower bound for anything on them)
            var nb = b.Count; var na = a.Count;
            var gaps = new double[nb]; var order = new int[nb];
            for (var i = 0; i < nb; i++)
            {
                var s0 = b[i]; var s1 = b[(i + 1) % nb];
                var gx = Math.Max(0, Math.Max(Math.Min(s0.X, s1.X) - ax1, ax0 - Math.Max(s0.X, s1.X)));
                var gy = Math.Max(0, Math.Max(Math.Min(s0.Y, s1.Y) - ay1, ay0 - Math.Max(s0.Y, s1.Y)));
                gaps[i] = Math.Sqrt(gx * gx + gy * gy); order[i] = i;
            }
            Array.Sort(gaps, order);

            var best = double.MaxValue;
            var near = new List<(double d, P2 pa, P2 pb)>();
            double Limit() => best + slack + best * 1e-4;
            void Consider(P2 pa, P2 pb)
            {
                var dx = pa.X - pb.X; var dy = pa.Y - pb.Y;
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d > Limit()) return;
                if (d < best) best = d;
                near.Add((d, pa, pb));
            }
            for (var g = 0; g < nb && gaps[g] <= Limit(); g++)
            {
                var i = order[g];
                var s0 = b[i]; var s1 = b[(i + 1) % nb];
                foreach (var p in a) Consider(p, NearestOnSegment(p, s0, s1));                     // a's points to this edge
                for (var j = 0; j < na; j++) Consider(NearestOnSegment(s0, a[j], a[(j + 1) % na]), s0);   // this edge's start to a's edges
            }
            var top = near.OrderBy(x => x.d).First();
            if (top.d < 1) return top;
            // where straight edges face each other, tie from the middle of the closest stretch
            var dir = (top.pb - top.pa).Unit;
            var cosLimit = Math.Cos(2 * Math.PI / 180);
            var cluster = near.Where(x => x.d <= Limit() && (x.pb - x.pa).Unit.Dot(dir) > cosLimit).ToList();
            var ma = new P2(cluster.Average(x => x.pa.X), cluster.Average(x => x.pa.Y));
            var mb = new P2(cluster.Average(x => x.pb.X), cluster.Average(x => x.pb.Y));
            // (only if the middle really is on both outlines: two separate close spots average to somewhere in between)
            if (DistToPolygon(ma, a) > 5 || DistToPolygon(mb, b) > 5) return top;
            return (ma.Dist(mb), ma, mb);
        }

        static double DistToPolygon(P2 p, List<P2> poly)
        {
            var best = double.MaxValue;
            for (var i = 0; i < poly.Count; i++) best = Math.Min(best, DistToSegment(p, poly[i], poly[(i + 1) % poly.Count]));
            return best;
        }

        static P2 NearestOnSegment(P2 p, P2 a, P2 b)
        {
            var dx = b.X - a.X; var dy = b.Y - a.Y;
            var l2 = dx * dx + dy * dy;
            if (l2 <= 0) return a;
            var t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2;
            if (t <= 0) return a;
            if (t >= 1) return b;
            return new P2(a.X + dx * t, a.Y + dy * t);
        }

        static double DistToSegment(P2 p, P2 a, P2 b) => p.Dist(NearestOnSegment(p, a, b));

        // ------------------------------------------------------------------ keep-solid regions

        /// <summary>The union of the closed keep-solid shapes (overlaps add up, they never cancel); open curves are counted and ignored.</summary>
        static Paths64 KeepRegions(IList<Polyline> keepSolid, out int ignored)
        {
            ignored = 0;
            var loops = new Paths64();
            foreach (var k in keepSolid)
            {
                var pts = k?.Points;
                if (pts == null || pts.Count == 0) { ignored++; continue; }
                var closed = k.Closed || (pts.Count >= 4 && pts[0].Dist(pts[pts.Count - 1]) < 1e-6);
                if (!closed || pts.Count < 3) { ignored++; continue; }
                var path = ToPath(pts);
                var area = Clipper.Area(path);
                if (Math.Abs(area) < 1e-10 * Scale * Scale) { ignored++; continue; }   // flat: a line drawn there and back
                if (area < 0) path.Reverse();
                loops.Add(path);
            }
            return loops.Count == 0 ? loops : Clipper.Union(loops, FillRule.NonZero);
        }

        // ------------------------------------------------------------------ pattern frame

        /// <summary>The frame the lattice patterns are laid out in for this face (see <see cref="PatternFrame"/>).</summary>
        public static PatternFrame PatternFrameOf(FaceOutline face, LightenOptions o)
        {
            var outerLoops = OuterLoops(face);
            if (outerLoops.Count == 0) throw new ArgumentException("The face has no outline.");
            return Frame(outerLoops, InnerLoops(face), o ?? new LightenOptions());
        }

        static PatternFrame Frame(List<List<P2>> outerLoops, List<List<P2>> innerLoops, LightenOptions o)
        {
            var loop = Clean(outerLoops.OrderByDescending(l => Math.Abs(Loop.Shoelace(l))).First());
            var signed = Loop.Shoelace(loop);
            var ccw = signed > 0;
            var c0 = Centroid(loop);

            // centroid of the face with its holes: breaks ties between equal edges when the holes aren't symmetric
            var area = Math.Abs(signed);
            var moment = c0 * area;
            foreach (var h in innerLoops)
            {
                var a = Math.Abs(Loop.Shoelace(h));
                if (a >= area * 0.999) continue;
                moment -= Centroid(h) * a; area -= a;
            }
            var fc = area > 0 ? moment * (1 / area) : c0;

            var runs = StraightRuns(loop, 1e-5);
            var longest = runs.Max(r => r.Item1.Dist(r.Item2));
            (P2, P2) edge = runs[0]; var bestKey = double.MinValue;
            foreach (var r in runs)
            {
                if (r.Item1.Dist(r.Item2) < longest * (1 - 1e-6) - 1e-9) continue;
                var key = ((r.Item1 + r.Item2) * 0.5).Dist(fc);
                if (key > bestKey + 1e-7) { bestKey = key; edge = r; }
            }

            var u = (edge.Item2 - edge.Item1).Unit;
            var v = ccw ? u.Perp : u.Perp * -1;   // the outline runs with the face on its left when anticlockwise
            var mid = (edge.Item1 + edge.Item2) * 0.5;
            // point 0° the way the face (or the outline) extends further from the middle of the edge
            var s = (fc - mid).Dot(u);
            if (Math.Abs(s) < 1e-7) s = (c0 - mid).Dot(u);
            if (s < -1e-7) u = u * -1;

            return new PatternFrame { Origin = c0 + u * o.PatternOffsetX + v * o.PatternOffsetY, U = u, V = v };
        }

        /// <summary>The outline as straight runs: neighbouring segments that lie on one line (within tol) are merged.</summary>
        static List<(P2, P2)> StraightRuns(List<P2> pts, double tol)
        {
            var n = pts.Count;
            P2 At(int i) => pts[((i % n) + n) % n];
            // start at the sharpest corner, so the list doesn't split a straight edge in two
            var start = 0; var sharpest = -1.0;
            for (var i = 0; i < n; i++)
            {
                var a = (At(i) - At(i - 1)).Unit; var b = (At(i + 1) - At(i)).Unit;
                var turn = Math.Abs(Math.Atan2(a.Cross(b), a.Dot(b)));
                if (turn > sharpest + 1e-9) { sharpest = turn; start = i; }
            }
            var runs = new List<(P2, P2)>();
            var at = 0;
            while (at < n)
            {
                // a "sleeve": every point must stay within tol of one line through the run's first point
                var a = At(start + at);
                var dir = (At(start + at + 1) - a).Unit;
                double lo = double.MinValue, hi = double.MaxValue, along = 0;
                var end = at + 1;
                for (var j = at + 1; j <= n; j++)
                {
                    var d = At(start + j) - a;
                    var r = d.Length;
                    var t = d.Dot(dir);
                    if (r < 1e-12 || t <= along) break;
                    var ang = Math.Atan2(dir.Cross(d), dir.Dot(d));
                    if (ang < lo || ang > hi) break;
                    var half = r > tol ? Math.Asin(tol / r) : Math.PI;
                    lo = Math.Max(lo, ang - half); hi = Math.Min(hi, ang + half);
                    along = t; end = j;
                }
                runs.Add((a, At(start + end)));
                at = end;
            }
            return runs;
        }

        // ------------------------------------------------------------------ rib patterns

        static double CellArea(RibPattern p, double s)
        {
            switch (p)
            {
                case RibPattern.Triangles: return Math.Sqrt(3) / 4 * s * s;
                case RibPattern.Hexagons: return Math.Sqrt(3) / 2 * s * s;
                default: return s * s;
            }
        }

        /// <summary>Centre lines of the pattern ribs, covering the region (they're clipped to the face later).</summary>
        static Paths64 PatternLines(Paths64 region, PatternFrame f, LightenOptions o)
        {
            var lines = new Paths64();
            var s = o.PatternSize;
            var th = o.PatternAngle * Math.PI / 180;
            // the pattern's own axes: the frame turned by the pattern angle
            var ax = f.U * Math.Cos(th) + f.V * Math.Sin(th);
            var ay = f.U * -Math.Sin(th) + f.V * Math.Cos(th);
            P2 W(P2 local) => (f.Origin + ax * local.X + ay * local.Y) * Scale;

            // the region's bounds in those axes, with a cell to spare
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var path in region)
                foreach (var pt in path)
                {
                    var d = new P2(pt.X / Scale, pt.Y / Scale) - f.Origin;
                    var x = d.Dot(ax); var y = d.Dot(ay);
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            if (x0 > x1) return lines;
            x0 -= s; y0 -= s; x1 += s; y1 += s;
            var corners = new[] { new P2(x0, y0), new P2(x1, y0), new P2(x1, y1), new P2(x0, y1) };

            void Family(double dirAngle, double spacing)
            {
                var u = new P2(Math.Cos(dirAngle), Math.Sin(dirAngle));
                var n = u.Perp;
                var nMin = corners.Min(c => c.Dot(n)); var nMax = corners.Max(c => c.Dot(n));
                var uMin = corners.Min(c => c.Dot(u)); var uMax = corners.Max(c => c.Dot(u));
                for (var k = (int)Math.Floor(nMin / spacing); k <= (int)Math.Ceiling(nMax / spacing); k++)
                {
                    var p = n * (k * spacing);   // every family has a line through the origin
                    lines.Add(Line(W(p + u * uMin), W(p + u * uMax)));
                }
            }

            switch (o.Pattern)
            {
                case RibPattern.Triangles:
                    var h = s * Math.Sqrt(3) / 2;   // equilateral triangles of side s
                    for (var k = 0; k < 3; k++) Family(k * Math.PI / 3, h);
                    break;
                case RibPattern.Squares:
                    Family(0, s); Family(Math.PI / 2, s);
                    break;
                case RibPattern.Diamonds:
                    Family(Math.PI / 4, s); Family(-Math.PI / 4, s);
                    break;
                case RibPattern.Hexagons:
                    // flat-topped hexagons s across flats, one centred on the origin: side a, columns 1.5a apart,
                    // odd columns shifted half a cell. Each hexagon draws 3 of its 6 sides; its neighbours draw the rest.
                    var a = s / Math.Sqrt(3);
                    for (var i = (int)Math.Floor(x0 / (1.5 * a)) - 1; i <= (int)Math.Ceiling(x1 / (1.5 * a)) + 1; i++)
                        for (var j = (int)Math.Floor(y0 / s) - 1; j <= (int)Math.Ceiling(y1 / s) + 1; j++)
                        {
                            var hc = new P2(i * 1.5 * a, j * s + ((i & 1) != 0 ? s / 2 : 0));
                            var path = new Path64(4);
                            for (var k = 0; k <= 3; k++)
                            {
                                var v = W(hc + new P2(a * Math.Cos(k * Math.PI / 3), a * Math.Sin(k * Math.PI / 3)));
                                path.Add(new Point64((long)Math.Round(v.X), (long)Math.Round(v.Y)));
                            }
                            lines.Add(path);
                        }
                    break;
            }
            return lines;
        }

        // ------------------------------------------------------------------ truss

        /// <summary>
        /// The centre lines (metres) of the truss ribs Plan would add for this face: the bossed holes' centres and the
        /// outline's corners joined greedily, shortest first, without crossings and without leaving the face.
        /// </summary>
        public static List<(P2, P2)> TrussRibs(FaceOutline face, LightenOptions o)
        {
            if (face == null) throw new ArgumentNullException(nameof(face));
            o = o ?? new LightenOptions();
            var outerLoops = OuterLoops(face);
            if (outerLoops.Count == 0) return new List<(P2, P2)>();
            return TrussRibs(outerLoops, Holes(InnerLoops(face), o), o, o.PatternRibThickness());
        }

        static List<(P2, P2)> TrussRibs(List<List<P2>> outerLoops, List<Hole> holes, LightenOptions o, double rib)
        {
            var result = new List<(P2, P2)>();
            var nodes = new List<P2>();
            var holeR = new List<double>();   // > 0 for a hole, 0 for an outline corner
            foreach (var h in holes.Where(h => h.Bossed)) { nodes.Add(h.Centre); holeR.Add(h.Diameter / 2); }
            var mergeDist = Math.Max(4 * rib, 2 * o.CornerRadius);
            foreach (var loop in outerLoops)
                foreach (var c in Corners(loop, Math.Max(0.0005, o.Wall / 2), mergeDist))
                {
                    // a corner right next to a hole: the hole is the node
                    if (Enumerable.Range(0, nodes.Count).Any(i => holeR[i] > 0 && nodes[i].Dist(c) < holeR[i] + mergeDist / 2)) continue;
                    nodes.Add(c); holeR.Add(0);
                }
            var n = nodes.Count;
            if (n < 2) return result;

            // the solid face: the outline less the big cut-outs
            var boundary = outerLoops.Select(Clean).Concat(holes.Where(h => !h.Bossed).Select(h => Clean(h.Points))).Where(l => l.Count >= 3).ToList();

            // candidate edges: every pair on a small face, the nearest few of each node on a big one
            var candidates = new HashSet<long>();
            for (var i = 0; i < n; i++)
            {
                var others = Enumerable.Range(0, n).Where(j => j != i);
                if (n > 40) others = others.OrderBy(j => nodes[i].Dist(nodes[j])).Take(12);
                foreach (var j in others) candidates.Add(Math.Min(i, j) * (long)n + Math.Max(i, j));
            }
            var ordered = candidates.Select(key => (i: (int)(key / n), j: (int)(key % n)))
                .Select(e => (e.i, e.j, len: nodes[e.i].Dist(nodes[e.j])))
                .OrderBy(e => e.len).ThenBy(e => e.i).ThenBy(e => e.j).ToList();

            var accepted = new List<(int i, int j)>();
            var dirs = Enumerable.Range(0, n).Select(_ => new List<P2>()).ToArray();
            var minAngle = Math.Cos(15 * Math.PI / 180);
            foreach (var (i, j, len) in ordered)
            {
                if (len < 1e-9) continue;
                var a = nodes[i]; var b = nodes[j];
                var dir = (b - a) * (1 / len);
                // the edge must leave the hole's boss before it's any use, and not hug another rib
                if (holeR[i] + holeR[j] + rib >= len) continue;
                if (dirs[i].Any(d => d.Dot(dir) > minAngle) || dirs[j].Any(d => d.Dot(dir * -1) > minAngle)) continue;
                var crosses = false;
                foreach (var (p, q) in accepted)
                {
                    if (p == i || p == j || q == i || q == j) continue;
                    if (ProperCross(a, b, nodes[p], nodes[q])) { crosses = true; break; }
                }
                if (crosses) continue;
                var blocked = false;
                for (var k = 0; k < n && !blocked; k++)
                    if (k != i && k != j && DistToSegment(nodes[k], a, b) < holeR[k] + rib / 2) blocked = true;
                if (blocked) continue;
                if (!InsideFace(a, b, holeR[i], holeR[j], boundary)) continue;
                accepted.Add((i, j));
                dirs[i].Add(dir); dirs[j].Add(dir * -1);
                result.Add((a, b));
            }
            return result;
        }

        /// <summary>The outline's real corners: simplified, near-straight points dropped, close ones merged.</summary>
        static List<P2> Corners(List<P2> loop, double tol, double mergeDist)
        {
            var pts = Clean(loop);
            if (pts.Count < 3) return new List<P2>();
            // split the loop at the point furthest from the first and simplify each half
            var far = 0; var farD = -1.0;
            for (var i = 1; i < pts.Count; i++) { var d = pts[i].Dist(pts[0]); if (d > farD) { farD = d; far = i; } }
            var keep = new bool[pts.Count];
            keep[0] = keep[far] = true;
            Simplify(pts, 0, far, tol, keep);
            Simplify(pts, far, pts.Count, tol, keep);
            var simple = pts.Where((p, i) => keep[i]).ToList();

            double Turn(List<P2> l, int i)
            {
                var m = l.Count;
                var a = (l[i] - l[(i + m - 1) % m]).Unit; var b = (l[(i + 1) % m] - l[i]).Unit;
                return Math.Abs(Math.Atan2(a.Cross(b), a.Dot(b)));
            }
            const double minTurn = 20 * Math.PI / 180;
            while (simple.Count > 3)
            {
                var weakest = Enumerable.Range(0, simple.Count).OrderBy(i => Turn(simple, i)).First();
                if (Turn(simple, weakest) >= minTurn) break;
                simple.RemoveAt(weakest);
            }
            // two corners close together (a chamfer, both ends of a rounded corner): keep the sharper
            var changed = true;
            while (changed && simple.Count > 3)
            {
                changed = false;
                for (var i = 0; i < simple.Count && !changed; i++)
                {
                    var j = (i + 1) % simple.Count;
                    if (simple[i].Dist(simple[j]) >= mergeDist) continue;
                    var mid = (simple[i] + simple[j]) * 0.5;
                    simple[i] = mid; simple.RemoveAt(j);
                    changed = true;
                }
            }
            return simple;
        }

        /// <summary>Douglas–Peucker between pts[i] and pts[j % n] (j may be n for the closing point).</summary>
        static void Simplify(List<P2> pts, int i, int j, double tol, bool[] keep)
        {
            if (j - i < 2) return;
            var a = pts[i]; var b = pts[j % pts.Count];
            var worst = -1; var worstD = tol;
            for (var k = i + 1; k < j; k++)
            {
                var d = DistToSegment(pts[k], a, b);
                if (d > worstD) { worstD = d; worst = k; }
            }
            if (worst < 0) return;
            keep[worst] = true;
            Simplify(pts, i, worst, tol, keep);
            Simplify(pts, worst, j, tol, keep);
        }

        static bool ProperCross(P2 a, P2 b, P2 c, P2 d)
        {
            var ab = b - a; var cd = d - c;
            var eps = 1e-9 * ab.Length * cd.Length;
            var d1 = ab.Cross(c - a); var d2 = ab.Cross(d - a);
            var d3 = cd.Cross(a - c); var d4 = cd.Cross(b - c);
            return ((d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps)) && ((d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps));
        }

        /// <summary>Does the segment stay on the face (not across a cut-out, not outside a concave outline)? The ends inside holes don't count.</summary>
        static bool InsideFace(P2 a, P2 b, double skipA, double skipB, List<List<P2>> boundary)
        {
            foreach (var loop in boundary)
                for (var i = 0; i < loop.Count; i++)
                    if (ProperCross(a, b, loop[i], loop[(i + 1) % loop.Count])) return false;
            var len = a.Dist(b);
            const int samples = 24;
            for (var m = 0; m < samples; m++)
            {
                var t = (m + 0.5) / samples;
                if (t * len < skipA || (1 - t) * len < skipB) continue;
                var p = a + (b - a) * t;
                if (OnBoundary(p, boundary, 1e-7)) continue;
                var inside = false;
                foreach (var loop in boundary) if (InPolygon(p, loop)) inside = !inside;
                if (!inside) return false;
            }
            return true;
        }

        static bool OnBoundary(P2 p, List<List<P2>> loops, double tol)
        {
            foreach (var loop in loops)
                for (var i = 0; i < loop.Count; i++)
                    if (DistToSegment(p, loop[i], loop[(i + 1) % loop.Count]) < tol) return true;
            return false;
        }

        static bool InPolygon(P2 p, List<P2> poly)
        {
            var inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var a = poly[i]; var b = poly[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            return inside;
        }

        // ------------------------------------------------------------------ helpers

        static Path64 Line(P2 a, P2 b) => new Path64 { new Point64((long)Math.Round(a.X), (long)Math.Round(a.Y)), new Point64((long)Math.Round(b.X), (long)Math.Round(b.Y)) };

        static Paths64 Inflate(Paths64 p, double delta) =>
            Math.Abs(delta) < 1e-12 ? p : Clipper.InflatePaths(p, delta * Scale, JoinType.Round, EndType.Polygon, 2, ArcTolerance);

        /// <summary>
        /// Offsets closed polygons like Clipper.InflatePaths(Round, Polygon), returning the raw outlines and the fill rule
        /// of the clean-up union they still need. Where the offset edges of an inside turn meet cleanly (as along the many
        /// short edges of an arc) they're joined at their crossing point; Clipper instead draws a "spike" back to the vertex
        /// there for the union to remove, and along a finely divided arc thousands of overlapping spikes make that union
        /// very slow. Sharp inside turns still get the spike. Used to grow pockets back after shrinking them (whose inside
        /// turns are arcs of at least the offset radius), and on convex polygons (whose result is checked).
        /// </summary>
        static (Paths64, FillRule) OffsetRaw(Paths64 paths, double delta, double arcTolerance)
        {
            var d = delta * Scale;
            // which way round the outer outlines run, as Clipper decides it: by the biggest path
            double biggest = 0;
            foreach (var path in paths) { var a = Clipper.Area(path); if (Math.Abs(a) > Math.Abs(biggest)) biggest = a; }
            var reversed = biggest < 0;
            if (reversed) d = -d;
            var absD = Math.Abs(d);
            var stepsPerRad = Math.PI / Math.Acos(1 - Math.Min(arcTolerance, absD / 2) / absD) / (2 * Math.PI);

            var raw = new Paths64(paths.Count);
            foreach (var src in paths)
            {
                var pts = new List<Point64>(src.Count);
                foreach (var p in src) if (pts.Count == 0 || pts[pts.Count - 1] != p) pts.Add(p);
                while (pts.Count > 1 && pts[0] == pts[pts.Count - 1]) pts.RemoveAt(pts.Count - 1);
                var n = pts.Count;
                if (n < 3) continue;
                var nx = new double[n]; var ny = new double[n]; var len = new double[n];
                for (var i = 0; i < n; i++)
                {
                    double dx = pts[(i + 1) % n].X - pts[i].X, dy = pts[(i + 1) % n].Y - pts[i].Y;
                    var l = Math.Sqrt(dx * dx + dy * dy);
                    len[i] = l; nx[i] = dy / l; ny[i] = -dx / l;   // right-hand normal: outward for a positive outline
                }
                var outPath = new Path64(n * 2);
                void Add(double x, double y) => outPath.Add(new Point64((long)Math.Round(x), (long)Math.Round(y)));
                for (var j = 0; j < n; j++)
                {
                    var k = (j + n - 1) % n;   // the edge coming in
                    double px = pts[j].X, py = pts[j].Y;
                    var sinA = nx[k] * ny[j] - ny[k] * nx[j];
                    var cosA = nx[k] * nx[j] + ny[k] * ny[j];
                    if (sinA * d > 0 || cosA < -0.999)
                    {
                        // outside of the turn: an arc of the offset distance
                        var angle = Math.Atan2(sinA, cosA);
                        var steps = (int)Math.Ceiling(stepsPerRad * Math.Abs(angle));
                        double vx = nx[k] * d, vy = ny[k] * d;
                        Add(px + vx, py + vy);
                        if (steps > 1)
                        {
                            var step = angle / steps;
                            double c = Math.Cos(step), s = Math.Sin(step);
                            for (var i = 1; i < steps; i++)
                            {
                                var t = vx * c - vy * s; vy = vx * s + vy * c; vx = t;
                                Add(px + vx, py + vy);
                            }
                        }
                        Add(px + nx[j] * d, py + ny[j] * d);
                    }
                    else if (Math.Abs(sinA) < 1e-12)
                        Add(px + nx[j] * d, py + ny[j] * d);   // straight on
                    else
                    {
                        // inside of the turn: the two offset edges cross this far along each from the vertex
                        var back = absD * Math.Abs(sinA) / (1 + cosA);
                        if (2 * back <= Math.Min(len[k], len[j]))
                        {
                            var f = d / (1 + cosA);
                            Add(px + (nx[k] + nx[j]) * f, py + (ny[k] + ny[j]) * f);
                        }
                        else
                        {
                            Add(px + nx[k] * d, py + ny[k] * d);
                            Add(px, py);
                            Add(px + nx[j] * d, py + ny[j] * d);
                        }
                    }
                }
                raw.Add(outPath);
            }
            return (raw, reversed ? FillRule.Negative : FillRule.Positive);
        }

        static double Area(Paths64 p) =>Math.Abs(p.Sum(x => Clipper.Area(x))) / (Scale * Scale);

        /// <summary>Area centroid of a closed polygon (the average of its points if it has no area).</summary>
        static P2 Centroid(IList<P2> pts)
        {
            double a = 0, cx = 0, cy = 0;
            var o = pts[0];   // about the first point, for accuracy
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                var p = pts[j] - o; var q = pts[i] - o;
                var cr = p.Cross(q);
                a += cr; cx += (p.X + q.X) * cr; cy += (p.Y + q.Y) * cr;
            }
            if (Math.Abs(a) < 1e-18) return new P2(pts.Average(p => p.X), pts.Average(p => p.Y));
            return o + new P2(cx / (3 * a), cy / (3 * a));
        }

        /// <summary>Drops repeated points (and the closing duplicate).</summary>
        static List<P2> Clean(List<P2> polygon)
        {
            var pts = new List<P2>(polygon.Count);
            foreach (var p in polygon)
                if (pts.Count == 0 || pts[pts.Count - 1].Dist(p) > 1e-9) pts.Add(p);
            while (pts.Count > 1 && pts[0].Dist(pts[pts.Count - 1]) <= 1e-9) pts.RemoveAt(pts.Count - 1);
            return pts;
        }

        static Path64 ToPath(IEnumerable<P2> pts)
        {
            var path = new Path64();
            foreach (var p in pts) path.Add(new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale)));
            return path;
        }

        static Paths64 ToPaths(IEnumerable<List<P2>> loops) => new Paths64(loops.Where(l => l.Count >= 3).Select(ToPath));

        static List<P2> FromPath(Path64 path) => path.Select(p => new P2(p.X / Scale, p.Y / Scale)).ToList();
    }
}
