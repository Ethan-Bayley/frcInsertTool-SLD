using System;
using System.Collections.Generic;
using System.Linq;

namespace PartLighten.Geometry
{
    /// <summary>
    /// Turns a closed polygon (Clipper's output, where every round corner and hole boss is a run of short
    /// segments) back into true lines and arcs, so the sketch has a handful of clean entities a CAM program
    /// and a student can work with, instead of thousands of tiny lines.
    /// </summary>
    public static class ArcFit
    {
        /// <summary>Largest step between neighbouring points that can still be part of an arc.</summary>
        const double MaxStepAngle = 25 * Math.PI / 180;
        const double MaxRadius = 20;      // metres: flatter than this is a line
        const double MinRadius = 2e-5;
        const double TinyStep = 0.002;   // radians
        /// <summary>
        /// How far an edge's midpoint may sag inside the arc: a little more than the point tolerance (Clipper merges
        /// nearly straight edges, so a step can be a few degrees), still far less than any coarse polygon's sag.
        /// </summary>
        static double SagLimit(double radius, double tol) => 3 * tol;

        public static List<Seg> Fit(IList<P2> polygon, double tol)
        {
            var pts = Clean(polygon, tol);
            var n = pts.Count;
            if (n < 3) return new List<Seg>();

            if (n >= 8 && TryCircle(pts, tol, out var circle)) return new List<Seg> { circle };

            // start at a real corner (or the start of the longest straight edge) so no arc is split in two
            var start = StartIndex(pts);
            var ring = new List<P2>(n + 1);
            for (var i = 0; i <= n; i++) ring.Add(pts[(start + i) % n]);

            var segs = new List<Seg>();
            var at = 0;
            while (at < n)
            {
                var lineEnd = at + 1;
                while (lineEnd + 1 <= n && LineFits(ring, at, lineEnd + 1, tol)) lineEnd++;

                var arcEnd = -1;
                ArcSeg arc = null;
                for (var k = at + 3; k <= n; k++)
                {
                    if (TryArc(ring, at, k, tol, out var a)) { arcEnd = k; arc = a; }
                    else if (arcEnd > 0 || k > at + 4) break;
                }

                if (arc != null && arcEnd > lineEnd) { segs.Add(arc); at = arcEnd; }
                else { segs.Add(new LineSeg(ring[at], ring[lineEnd])); at = lineEnd; }
            }
            return MergeArcs(segs, tol);
        }

        /// <summary>Drops repeated points (and the closing duplicate).</summary>
        static List<P2> Clean(IList<P2> polygon, double eps)
        {
            var pts = new List<P2>();
            foreach (var p in polygon)
                if (pts.Count == 0 || pts[pts.Count - 1].Dist(p) > eps) pts.Add(p);
            while (pts.Count > 1 && pts[0].Dist(pts[pts.Count - 1]) <= eps) pts.RemoveAt(pts.Count - 1);
            return pts;
        }

        static int StartIndex(List<P2> pts)
        {
            var n = pts.Count;
            int best = 0; double bestTurn = 0;
            for (var i = 0; i < n; i++)
            {
                var a = (pts[i] - pts[(i + n - 1) % n]).Unit;
                var b = (pts[(i + 1) % n] - pts[i]).Unit;
                var turn = Math.Abs(Math.Atan2(a.Cross(b), a.Dot(b)));
                if (turn > bestTurn) { bestTurn = turn; best = i; }
            }
            if (bestTurn > MaxStepAngle) return best;
            // smooth all round (e.g. a stadium): start where the longest edge starts, which is a straight
            var longest = 0; double len = 0;
            for (var i = 0; i < n; i++)
            {
                var l = pts[i].Dist(pts[(i + 1) % n]);
                if (l > len) { len = l; longest = i; }
            }
            return longest;
        }

        static bool LineFits(List<P2> r, int i, int j, double tol)
        {
            var a = r[i]; var b = r[j];
            var d = b - a; var len = d.Length;
            if (len < 1e-12) return false;
            var u = d * (1 / len);
            for (var k = i + 1; k < j; k++)
            {
                var v = r[k] - a;
                if (Math.Abs(u.Cross(v)) > tol) return false;
                var t = u.Dot(v);
                if (t < -tol || t > len + tol) return false;
            }
            return true;
        }

        static bool Circumcentre(P2 a, P2 b, P2 c, out P2 centre)
        {
            var d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
            centre = default;
            if (Math.Abs(d) < 1e-30) return false;
            var a2 = a.X * a.X + a.Y * a.Y; var b2 = b.X * b.X + b.Y * b.Y; var c2 = c.X * c.X + c.Y * c.Y;
            centre = new P2((a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d,
                            (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
            return true;
        }

        /// <summary>Do points i..j (inclusive) lie on one arc, turning one way in small steps?</summary>
        static bool TryArc(List<P2> r, int i, int j, double tol, out ArcSeg arc)
        {
            arc = null;
            var a = r[i]; var b = r[j];
            if (!Circumcentre(a, r[(i + j) / 2], b, out var c)) return false;
            // put the centre exactly on the bisector of the chord, so both ends are exactly on the arc
            var mid = (a + b) * 0.5;
            var chord = b - a;
            if (chord.Length > 1e-12)
            {
                var nrm = chord.Perp.Unit;
                c = mid + nrm * (c - mid).Dot(nrm);
            }
            var rad = a.Dist(c);
            if (rad > MaxRadius || rad < MinRadius) return false;

            var dir = 0;
            double swept = 0;
            for (var k = i; k <= j; k++)
            {
                if (Math.Abs(r[k].Dist(c) - rad) > tol) return false;
                if (k == j) break;
                var p = r[k] - c; var q = r[k + 1] - c;
                var step = Math.Atan2(p.Cross(q), p.Dot(q));
                if (Math.Abs(step) > MaxStepAngle) return false;
                // rounding to Clipper's grid can make a tiny step go backwards: only real steps set the direction
                var s = Math.Abs(step) < TinyStep ? 0 : Math.Sign(step);
                if (dir == 0) dir = s; else if (s != 0 && s != dir) return false;
                swept += Math.Abs(step);
                // the straight edge between points must hug the arc too (rules out coarse regular polygons)
                var m = (r[k] + r[k + 1]) * 0.5;
                if (rad - m.Dist(c) > SagLimit(rad, tol)) return false;
            }
            if (swept >= 2 * Math.PI - 1e-6) return false;
            if (dir == 0) return false;
            arc = new ArcSeg { Start = a, End = b, Center = c, Radius = rad, Ccw = dir > 0 };
            return true;
        }

        static bool TryCircle(List<P2> pts, double tol, out ArcSeg circle)
        {
            circle = null;
            var n = pts.Count;
            if (!LeastSquaresCircle(pts, out var c, out var rad)) return false;
            if (rad > MaxRadius || rad < MinRadius) return false;
            var dir = 0;
            for (var k = 0; k < n; k++)
            {
                var p = pts[k]; var q = pts[(k + 1) % n];
                if (Math.Abs(p.Dist(c) - rad) > tol) return false;
                var step = Math.Atan2((p - c).Cross(q - c), (p - c).Dot(q - c));
                if (Math.Abs(step) > MaxStepAngle) return false;
                var s = Math.Abs(step) < TinyStep ? 0 : Math.Sign(step);
                if (dir == 0) dir = s; else if (s != 0 && s != dir) return false;
                if (rad - ((p + q) * 0.5).Dist(c) > SagLimit(rad, tol)) return false;
            }
            var start = c + new P2(rad, 0);
            circle = new ArcSeg { Start = start, End = start, Center = c, Radius = rad, Ccw = true, IsCircle = true };
            return true;
        }

        /// <summary>Best-fit circle through all the points (Kåsa's algebraic fit, about their centroid for accuracy).</summary>
        static bool LeastSquaresCircle(List<P2> pts, out P2 centre, out double radius)
        {
            centre = default; radius = 0;
            var mx = pts.Average(p => p.X); var my = pts.Average(p => p.Y);
            double suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
            foreach (var p in pts)
            {
                double u = p.X - mx, v = p.Y - my;
                suu += u * u; svv += v * v; suv += u * v;
                suuu += u * u * u; svvv += v * v * v; suvv += u * v * v; svuu += v * u * u;
            }
            var det = suu * svv - suv * suv;
            if (Math.Abs(det) < 1e-40) return false;
            var r1 = (suuu + suvv) / 2; var r2 = (svvv + svuu) / 2;
            var uc = (r1 * svv - r2 * suv) / det;
            var vc = (r2 * suu - r1 * suv) / det;
            centre = new P2(uc + mx, vc + my);
            var c = centre;
            radius = pts.Average(p => p.Dist(c));
            return true;
        }

        /// <summary>Neighbouring arcs of the same circle (split by the start point) become one.</summary>
        static List<Seg> MergeArcs(List<Seg> segs, double tol)
        {
            var outSegs = new List<Seg>();
            foreach (var s in segs)
            {
                if (outSegs.Count > 0 && outSegs[outSegs.Count - 1] is ArcSeg prev && s is ArcSeg cur &&
                    prev.Ccw == cur.Ccw && prev.Center.Dist(cur.Center) < tol && Math.Abs(prev.Radius - cur.Radius) < tol &&
                    prev.Sweep + cur.Sweep < 2 * Math.PI - 0.01)
                {
                    prev.End = cur.End;
                    continue;
                }
                outSegs.Add(s);
            }
            // first and last can be the same arc too (the loop started part-way along it)
            if (outSegs.Count > 2 && outSegs[0] is ArcSeg first && outSegs[outSegs.Count - 1] is ArcSeg last &&
                first.Ccw == last.Ccw && first.Center.Dist(last.Center) < tol && Math.Abs(first.Radius - last.Radius) < tol &&
                first.Sweep + last.Sweep < 2 * Math.PI - 0.01)
            {
                last.End = first.End;
                outSegs.RemoveAt(0);
            }
            return outSegs;
        }
    }
}
