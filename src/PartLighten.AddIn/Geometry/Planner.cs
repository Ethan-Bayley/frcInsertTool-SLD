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
    /// Works out the pockets for one face, in the face's sketch plane (metres):
    /// pockets = (face shrunk by the wall) − (holes grown by the boss) − ribs − regions kept solid,
    /// then rounded so an end mill of the corner radius can cut them, and tiny pockets dropped.
    /// The 2D booleans and offsets are done by Clipper2 on integers (0.1 µm), so they're exact and never
    /// fail on touching or overlapping shapes; ArcFit then turns the result back into lines and arcs.
    /// </summary>
    public static class Planner
    {
        const double Scale = 1e7;            // Clipper units per metre: 0.1 µm
        const double ArcTolerance = 5.0;     // 0.5 µm: round joins hug the true arc
        public const double FitTolerance = 2e-6;

        public static PlanResult Plan(FaceOutline face, IList<Polyline> ribs, IList<Polyline> keepSolid, LightenOptions o)
        {
            var result = new PlanResult();
            if (face.Outer.Count == 0) throw new ArgumentException("The face has no outline.");

            var outer = Clipper.Union(ToPaths(face.Outer), FillRule.EvenOdd);
            var faceRegion = Clipper.Union(ToPaths(face.Outer.Concat(face.Inner)), FillRule.EvenOdd);
            result.FaceArea = Area(faceRegion);

            var allowed = Inflate(outer, -o.Wall);
            var keep = new Paths64();

            var bossed = 0; var walled = 0;
            foreach (var loop in face.Inner)
            {
                var hole = Clipper.Union(new Paths64 { ToPath(loop) }, FillRule.EvenOdd);
                var area = Area(hole);
                var eqDia = 2 * Math.Sqrt(area / Math.PI);
                var small = eqDia <= o.BossMaxHole + 1e-9;
                if (small) bossed++; else walled++;
                keep.AddRange(Inflate(hole, small ? o.Boss : o.Wall));
            }
            if (bossed > 0) result.Notes.Add($"{bossed} hole{(bossed == 1 ? "" : "s")} with a boss");
            if (walled > 0) result.Notes.Add($"{walled} large cut-out{(walled == 1 ? "" : "s")} with a wall");

            if (o.Rib > 0)
            {
                var open = new Paths64(ribs.Where(r => !r.Closed && r.Points.Count >= 2).Select(r => ToPath(r.Points)));
                var closed = new Paths64(ribs.Where(r => r.Closed && r.Points.Count >= 3).Select(r => ToPath(r.Points)));
                if (open.Count > 0) keep.AddRange(Clipper.InflatePaths(open, o.Rib / 2 * Scale, JoinType.Round, EndType.Round, 2, ArcTolerance));
                if (closed.Count > 0) keep.AddRange(Clipper.InflatePaths(closed, o.Rib / 2 * Scale, JoinType.Round, EndType.Joined, 2, ArcTolerance));

                if (o.Pattern != RibPattern.None && allowed.Count > 0)
                {
                    var lines = PatternLines(Clipper.GetBounds(allowed), o);
                    if (lines.Count > 0) keep.AddRange(Clipper.InflatePaths(lines, o.Rib / 2 * Scale, JoinType.Miter, EndType.Butt, 2, ArcTolerance));
                }
            }

            var solid = keepSolid.Where(k => k.Points.Count >= 3).ToList();
            if (solid.Count > 0)
            {
                var regions = Clipper.Union(new Paths64(solid.Select(k => ToPath(k.Points))), FillRule.EvenOdd);
                keep.AddRange(o.KeepMargin > 0 ? Inflate(regions, o.KeepMargin) : regions);
            }

            var pockets = Clipper.Difference(allowed, Clipper.Union(keep, FillRule.NonZero), FillRule.NonZero);
            // only within the face itself (a keep region or rib can't add material outside it, but be safe)
            pockets = Clipper.Intersect(pockets, faceRegion, FillRule.NonZero);

            // round the corners an end mill can't make sharp, and drop slivers it can't fit into at all
            if (o.CornerRadius > 0)
                pockets = Inflate(Inflate(pockets, -o.CornerRadius), o.CornerRadius);

            var tree = new PolyTree64();
            var c = new Clipper64();
            c.AddSubject(pockets);
            c.Execute(ClipType.Union, FillRule.NonZero, tree);

            var minArea = o.MinPocket * o.MinPocket;
            var dropped = 0;
            foreach (var p in Collect(tree))
            {
                if (p.Area < minArea) { dropped++; continue; }
                result.Pockets.Add(p);
            }
            if (dropped > 0) result.Notes.Add($"{dropped} pocket{(dropped == 1 ? "" : "s")} too small to cut, left solid");
            return result;
        }

        /// <summary>Every outer polygon of the tree, with its holes, as fitted lines and arcs.</summary>
        static IEnumerable<Pocket> Collect(PolyPath64 node)
        {
            for (var i = 0; i < node.Count; i++)
            {
                var outer = node.Child(i);
                if (outer.Polygon == null) continue;
                var pocket = new Pocket { Outer = MakeLoop(outer.Polygon) };
                for (var j = 0; j < outer.Count; j++)
                {
                    var hole = outer.Child(j);
                    if (hole.Polygon != null) pocket.Islands.Add(MakeLoop(hole.Polygon));
                    foreach (var nested in Collect(hole)) yield return nested;   // a pocket inside an island
                }
                yield return pocket;
            }
        }

        static Loop MakeLoop(Path64 path)
        {
            var pts = FromPath(path);
            return new Loop { Polygon = pts, Segs = ArcFit.Fit(pts, FitTolerance) };
        }

        // ------------------------------------------------------------------ rib patterns

        /// <summary>Centre lines of the pattern ribs, covering the bounds (they're clipped to the face later).</summary>
        static Paths64 PatternLines(Rect64 b, LightenOptions o)
        {
            var lines = new Paths64();
            var s = o.PatternSize * Scale;
            var centre = new P2((b.left + b.right) / 2.0, (b.top + b.bottom) / 2.0);
            var reach = Math.Sqrt(Math.Pow(b.right - b.left, 2) + Math.Pow(b.bottom - b.top, 2)) / 2 + s * 2;
            var angle = o.PatternAngle * Math.PI / 180;

            void Family(double dirAngle, double spacing)
            {
                var u = new P2(Math.Cos(dirAngle), Math.Sin(dirAngle));
                var n = u.Perp;
                var count = (int)Math.Ceiling(reach / spacing);
                for (var k = -count; k <= count; k++)
                {
                    var p = centre + n * (k * spacing);
                    lines.Add(Line(p - u * reach, p + u * reach));
                }
            }

            switch (o.Pattern)
            {
                case RibPattern.Triangles:
                    var h = s * Math.Sqrt(3) / 2;   // equilateral triangles of side s
                    for (var k = 0; k < 3; k++) Family(angle + k * Math.PI / 3, h);
                    break;
                case RibPattern.Squares:
                    Family(angle, s); Family(angle + Math.PI / 2, s);
                    break;
                case RibPattern.Diamonds:
                    Family(angle + Math.PI / 4, s); Family(angle - Math.PI / 4, s);
                    break;
                case RibPattern.Hexagons:
                    // flat-topped hexagons s across flats: side a, columns 1.5a apart, odd columns shifted half a cell
                    var a = s / Math.Sqrt(3);
                    var cols = (int)Math.Ceiling(reach / (1.5 * a)) + 1;
                    var rows = (int)Math.Ceiling(reach / s) + 1;
                    var cosA = Math.Cos(angle); var sinA = Math.Sin(angle);
                    P2 Rot(P2 v) => new P2(v.X * cosA - v.Y * sinA, v.X * sinA + v.Y * cosA);
                    for (var i = -cols; i <= cols; i++)
                        for (var j = -rows; j <= rows; j++)
                        {
                            var local = new P2(i * 1.5 * a, j * s + ((i & 1) != 0 ? s / 2 : 0));
                            var hc = centre + Rot(local);
                            var ring = new Path64();
                            for (var k = 0; k <= 6; k++)
                            {
                                var v = hc + Rot(new P2(a * Math.Cos(k * Math.PI / 3), a * Math.Sin(k * Math.PI / 3)));
                                ring.Add(new Point64((long)Math.Round(v.X), (long)Math.Round(v.Y)));
                            }
                            lines.Add(ring);
                        }
                    break;
            }
            return lines;
        }

        static Path64 Line(P2 a, P2 b) => new Path64 { new Point64((long)Math.Round(a.X), (long)Math.Round(a.Y)), new Point64((long)Math.Round(b.X), (long)Math.Round(b.Y)) };

        // ------------------------------------------------------------------ helpers

        static Paths64 Inflate(Paths64 p, double delta) =>
            Math.Abs(delta) < 1e-12 ? p : Clipper.InflatePaths(p, delta * Scale, JoinType.Round, EndType.Polygon, 2, ArcTolerance);

        static double Area(Paths64 p) => Math.Abs(p.Sum(x => Clipper.Area(x))) / (Scale * Scale);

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
