using System;
using System.Collections.Generic;
using System.Linq;
using PartLighten.Geometry;

namespace PartLighten.Tests
{
    /// <summary>Checks the pocket maths without SOLIDWORKS. Run: build\lighten-tests\PartLighten.Tests.exe</summary>
    static class Program
    {
        static int _failed, _passed;
        const double Mm = 0.001;

        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "render") { Render(args[1]); return 0; }
            Run(nameof(CircleFitsToOneCircle), CircleFitsToOneCircle);
            Run(nameof(RoundedRectangleFitsToLinesAndArcs), RoundedRectangleFitsToLinesAndArcs);
            Run(nameof(CoarsePolygonStaysLines), CoarsePolygonStaysLines);
            Run(nameof(PlateWithCrossRibsMakesFourPockets), PlateWithCrossRibsMakesFourPockets);
            Run(nameof(PocketsKeepTheWallAndBosses), PocketsKeepTheWallAndBosses);
            Run(nameof(PocketCornersFitTheEndMill), PocketCornersFitTheEndMill);
            Run(nameof(LoopsAreClosedChains), LoopsAreClosedChains);
            Run(nameof(KeepSolidRegionStaysSolid), KeepSolidRegionStaysSolid);
            Run(nameof(LargeCutOutGetsTheWallNotTheBoss), LargeCutOutGetsTheWallNotTheBoss);
            Run(nameof(LoneHoleBecomesAnIsland), LoneHoleBecomesAnIsland);
            Run(nameof(PatternsMakeManyPockets), PatternsMakeManyPockets);
            Run(nameof(TinyPlateGetsNoPockets), TinyPlateGetsNoPockets);
            Run(nameof(DifferentHolesGiveDifferentPockets), DifferentHolesGiveDifferentPockets);
            Run(nameof(OptionsRoundTripAndValidate), OptionsRoundTripAndValidate);
            Console.WriteLine(_failed == 0 ? $"All {_passed} tests passed." : $"{_failed} of {_passed + _failed} tests FAILED.");
            return _failed == 0 ? 0 : 1;
        }

        /// <summary>Draws example plates with their pockets (fitted lines and arcs) to a PNG, to eyeball the results.</summary>
        static void Render(string path)
        {
            var cases = new (string, FaceOutline, List<Polyline>, List<Polyline>, LightenOptions)[]
            {
                ("cross ribs", Plate(), Cross(), None, new LightenOptions()),
                ("triangles", Plate(), None, None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 40 * Mm }),
                ("hexagons, keep a region", Plate(), None, new List<Polyline> { new Polyline(Rect(70 * Mm, 25 * Mm, 130 * Mm, 75 * Mm), true) }, new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 25 * Mm }),
                ("squares 30 deg, big holes", Plate(12 * Mm), None, None, new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 35 * Mm, PatternAngle = 30 }),
            };
            const float k = 3000f;   // px per metre
            using (var bmp = new System.Drawing.Bitmap(1300, 4 * 340))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.White);
                var y0 = 10f;
                foreach (var (name, face, ribs, keep, o) in cases)
                {
                    var r = Planner.Plan(face, ribs, keep, o);
                    System.Drawing.PointF P(P2 p) => new System.Drawing.PointF(20 + (float)p.X * k, y0 + 300 - (float)p.Y * k);
                    foreach (var loop in face.Outer.Concat(face.Inner))
                        g.DrawPolygon(System.Drawing.Pens.Black, loop.Select(P).ToArray());
                    foreach (var kp in keep) g.DrawPolygon(System.Drawing.Pens.Green, kp.Points.Select(P).ToArray());
                    foreach (var loop in r.Pockets.SelectMany(p => p.Loops))
                        foreach (var seg in loop.Segs)
                            g.DrawLines(seg is ArcSeg ? System.Drawing.Pens.Red : System.Drawing.Pens.Blue, seg.Sample(0.0005).Select(P).ToArray());
                    g.DrawString($"{name}: {r.Pockets.Count} pockets, {r.Pockets.Sum(p => p.Loops.Sum(l => l.Segs.Count))} entities, removes {r.RemovedArea / r.FaceArea:P0}; {string.Join(", ", r.Notes)}",
                        System.Drawing.SystemFonts.DefaultFont, System.Drawing.Brushes.Black, 640, y0 + 10);
                    y0 += 340;
                }
                bmp.Save(path);
            }
        }

        static void Run(string name, Action test)
        {
            try { test(); _passed++; }
            catch (Exception e) { _failed++; Console.WriteLine($"FAIL {name}: {e.Message}"); }
        }

        static void True(bool ok, string what) { if (!ok) throw new Exception(what); }

        // ------------------------------------------------------------------ shapes

        static List<P2> Rect(double x0, double y0, double x1, double y1) =>
            new List<P2> { new P2(x0, y0), new P2(x1, y0), new P2(x1, y1), new P2(x0, y1) };

        static List<P2> Circle(double cx, double cy, double r, int n = 180) =>
            Enumerable.Range(0, n).Select(i => new P2(cx + r * Math.Cos(2 * Math.PI * i / n), cy + r * Math.Sin(2 * Math.PI * i / n))).ToList();

        static List<P2> RoundedRect(double w, double h, double r, int perCorner = 40)
        {
            var pts = new List<P2>();
            var centres = new[] { new P2(w - r, r), new P2(w - r, h - r), new P2(r, h - r), new P2(r, r) };
            for (var c = 0; c < 4; c++)
                for (var i = 0; i <= perCorner; i++)
                {
                    var a = (c - 1) * Math.PI / 2 + Math.PI / 2 * i / perCorner;
                    pts.Add(centres[c] + new P2(Math.Cos(a), Math.Sin(a)) * r);
                }
            return pts;
        }

        /// <summary>A 200 × 100 mm plate with a 5 mm hole near each corner.</summary>
        static FaceOutline Plate(double holeDia = 5 * Mm)
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            foreach (var (x, y) in new[] { (10, 10), (190, 10), (190, 90), (10, 90) })
                f.Inner.Add(Circle(x * Mm, y * Mm, holeDia / 2));
            return f;
        }

        static Polyline Line(double x0, double y0, double x1, double y1) =>
            new Polyline(new[] { new P2(x0 * Mm, y0 * Mm), new P2(x1 * Mm, y1 * Mm) }, false);

        static List<Polyline> Cross() => new List<Polyline> { Line(0, 0, 200, 100), Line(0, 100, 200, 0) };

        static readonly List<Polyline> None = new List<Polyline>();

        static IEnumerable<P2> PocketPoints(PlanResult r) =>
            r.Pockets.SelectMany(p => p.Loops).SelectMany(l => l.Segs).SelectMany(s => s.Sample(0.2 * Mm));

        static double DistToSegment(P2 p, P2 a, P2 b)
        {
            var d = b - a; var t = Math.Max(0, Math.Min(1, (p - a).Dot(d) / Math.Max(d.Dot(d), 1e-30)));
            return p.Dist(a + d * t);
        }

        // ------------------------------------------------------------------ arc fitting

        static void CircleFitsToOneCircle()
        {
            var segs = ArcFit.Fit(Circle(0.01, 0.02, 0.004), 2e-6);
            True(segs.Count == 1 && segs[0] is ArcSeg c && c.IsCircle, $"expected one circle, got {segs.Count}: {string.Join("; ", segs)}");
            var circle = (ArcSeg)segs[0];
            True(Math.Abs(circle.Radius - 0.004) < 1e-5, $"radius {circle.Radius}");
            True(circle.Center.Dist(new P2(0.01, 0.02)) < 1e-5, $"centre {circle.Center}");
        }

        static void RoundedRectangleFitsToLinesAndArcs()
        {
            var segs = ArcFit.Fit(RoundedRect(0.05, 0.03, 0.005), 2e-6);
            var arcs = segs.OfType<ArcSeg>().ToList();
            True(segs.Count == 8 && arcs.Count == 4, $"expected 4 lines + 4 arcs, got {string.Join("; ", segs)}");
            True(arcs.All(a => Math.Abs(a.Radius - 0.005) < 1e-5), "corner radii");
        }

        static void CoarsePolygonStaysLines()
        {
            // a hexagon's corners are on a circle, but it must stay six lines
            var hex = Enumerable.Range(0, 6).Select(i => new P2(0.01 * Math.Cos(i * Math.PI / 3), 0.01 * Math.Sin(i * Math.PI / 3))).ToList();
            var segs = ArcFit.Fit(hex, 2e-6);
            True(segs.Count == 6 && segs.All(s => s is LineSeg), $"hexagon became {string.Join("; ", segs)}");
        }

        // ------------------------------------------------------------------ planning

        static void PlateWithCrossRibsMakesFourPockets()
        {
            var r = Planner.Plan(Plate(), Cross(), None, new LightenOptions());
            True(r.Pockets.Count == 4, $"expected 4 pockets, got {r.Pockets.Count}");
            True(r.RemovedArea > 0.4 * r.FaceArea && r.RemovedArea < r.FaceArea, $"removed {r.RemovedArea / r.FaceArea:P0}");
        }

        static void PocketsKeepTheWallAndBosses()
        {
            var o = new LightenOptions { Wall = 4 * Mm, Boss = 3 * Mm };
            var r = Planner.Plan(Plate(), Cross(), None, o);
            var tol = 0.01 * Mm;
            foreach (var p in PocketPoints(r))
            {
                True(p.X >= o.Wall - tol && p.X <= 200 * Mm - o.Wall + tol && p.Y >= o.Wall - tol && p.Y <= 100 * Mm - o.Wall + tol, $"{p} is in the wall");
                foreach (var (x, y) in new[] { (10, 10), (190, 10), (190, 90), (10, 90) })
                    True(p.Dist(new P2(x * Mm, y * Mm)) >= 2.5 * Mm + o.Boss - tol, $"{p} is in a boss");
                foreach (var rib in Cross())
                    True(DistToSegment(p, rib.Points[0], rib.Points[1]) >= o.Rib / 2 - tol, $"{p} is in a rib");
            }
        }

        static void PocketCornersFitTheEndMill()
        {
            var o = new LightenOptions { CornerRadius = 0.125 * 0.0254 };
            var r = Planner.Plan(Plate(), Cross(), None, o);
            var arcs = r.Pockets.SelectMany(p => p.Outer.Segs).OfType<ArcSeg>().ToList();
            True(arcs.Count >= 12, $"expected rounded corners, got {arcs.Count} arcs");
            // the outline is convex-rounded everywhere: no arc tighter than the end mill
            True(arcs.All(a => a.Radius >= o.CornerRadius - 0.01 * Mm), "an arc is tighter than the end mill: " +
                string.Join(", ", arcs.Where(a => a.Radius < o.CornerRadius - 0.01 * Mm).Select(a => (a.Radius * 1000).ToString("0.###"))));
            // and a handful of entities, not thousands of tiny lines
            var segs = r.Pockets.Sum(p => p.Loops.Sum(l => l.Segs.Count));
            True(segs < 60, $"{segs} sketch entities for 4 pockets");
        }

        static void LoopsAreClosedChains()
        {
            var r = Planner.Plan(Plate(), Cross(), None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 30 * Mm });
            foreach (var loop in r.Pockets.SelectMany(p => p.Loops))
            {
                var s = loop.Segs;
                if (s.Count == 1 && s[0] is ArcSeg c && c.IsCircle) continue;
                for (var i = 0; i < s.Count; i++)
                {
                    var next = s[(i + 1) % s.Count];
                    True(s[i].End.Dist(next.Start) < 1e-9, $"gap between {s[i]} and {next}");
                    if (s[i] is ArcSeg a)
                        True(Math.Abs(a.Start.Dist(a.Center) - a.End.Dist(a.Center)) < 1e-9, $"arc ends not on one circle: {a}");
                }
            }
        }

        static void KeepSolidRegionStaysSolid()
        {
            var keep = new List<Polyline> { new Polyline(Rect(80 * Mm, 30 * Mm, 120 * Mm, 70 * Mm), true) };
            var without = Planner.Plan(Plate(), None, None, new LightenOptions());
            var with = Planner.Plan(Plate(), None, keep, new LightenOptions());
            True(with.RemovedArea < without.RemovedArea - 0.039 * 0.039, "keeping a 40 × 40 mm region didn't keep it");
            foreach (var p in PocketPoints(with))
                True(!(p.X > 80.01 * Mm && p.X < 119.99 * Mm && p.Y > 30.01 * Mm && p.Y < 69.99 * Mm), $"{p} is inside the kept region");
            // the kept region has no wall of its own around it: pockets come right up to it
            var closest = PocketPoints(with).Where(p => p.Y > 40 * Mm && p.Y < 60 * Mm && p.X < 80.01 * Mm).Max(p => p.X);
            True(closest > 79.9 * Mm, $"pocket stops at {closest * 1000:0.##} mm, not at the region (80 mm)");
        }

        static void LargeCutOutGetsTheWallNotTheBoss()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            f.Inner.Add(Rect(80 * Mm, 30 * Mm, 120 * Mm, 70 * Mm));   // a 40 mm square window
            var o = new LightenOptions { Wall = 5 * Mm, Boss = 2 * Mm, BossMaxHole = 30 * Mm };
            var r = Planner.Plan(f, None, None, o);
            var tol = 0.01 * Mm;
            foreach (var p in PocketPoints(r))
            {
                var dx = Math.Max(0, Math.Max(80 * Mm - p.X, p.X - 120 * Mm));
                var dy = Math.Max(0, Math.Max(30 * Mm - p.Y, p.Y - 70 * Mm));
                True(Math.Sqrt(dx * dx + dy * dy) >= o.Wall - tol, $"{p} is closer than the wall to the cut-out");
            }
        }

        static void LoneHoleBecomesAnIsland()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 100 * Mm, 100 * Mm));
            f.Inner.Add(Circle(50 * Mm, 50 * Mm, 2.5 * Mm));
            var r = Planner.Plan(f, None, None, new LightenOptions());
            True(r.Pockets.Count == 1 && r.Pockets[0].Islands.Count == 1, $"expected 1 pocket with a boss island, got {r.Pockets.Count} / {r.Pockets.FirstOrDefault()?.Islands.Count}");
            var island = r.Pockets[0].Islands[0].Segs;
            True(island.Count == 1 && island[0] is ArcSeg c && Math.Abs(c.Radius - 5.5 * Mm) < 0.01 * Mm, "boss island should be a 5.5 mm radius circle: " + string.Join("; ", island));
        }

        static void PatternsMakeManyPockets()
        {
            foreach (var pattern in new[] { RibPattern.Triangles, RibPattern.Squares, RibPattern.Diamonds, RibPattern.Hexagons })
            {
                var r = Planner.Plan(Plate(), None, None, new LightenOptions { Pattern = pattern, PatternSize = 25 * Mm });
                True(r.Pockets.Count >= 8, $"{pattern}: only {r.Pockets.Count} pockets");
                True(r.RemovedArea > 0.3 * r.FaceArea, $"{pattern}: removed only {r.RemovedArea / r.FaceArea:P0}");
            }
        }

        static void TinyPlateGetsNoPockets()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 12 * Mm, 12 * Mm));
            var r = Planner.Plan(f, None, None, new LightenOptions { Wall = 4 * Mm });
            True(r.Pockets.Count == 0, $"a 12 mm plate with 4 mm walls got {r.Pockets.Count} pockets");
        }

        static void DifferentHolesGiveDifferentPockets()
        {
            // same rib sketch on two plates whose holes differ: each pocket follows its own plate's holes
            var a = Planner.Plan(Plate(5 * Mm), Cross(), None, new LightenOptions());
            var b = Planner.Plan(Plate(9 * Mm), Cross(), None, new LightenOptions());
            True(b.RemovedArea < a.RemovedArea - 1e-6, "bigger holes should leave bigger bosses (less removed)");
        }

        static void OptionsRoundTripAndValidate()
        {
            var o = new LightenOptions { Wall = 0.006, Pattern = RibPattern.Hexagons, Depth = DepthMode.LeaveFloor, Floor = 0.002 };
            var back = LightenOptions.FromJson(o.ToJson());
            True(back.Wall == 0.006 && back.Pattern == RibPattern.Hexagons && back.Depth == DepthMode.LeaveFloor && back.Floor == 0.002, "JSON round trip");
            True(LightenOptions.FromJson("not json").Wall == new LightenOptions().Wall, "bad JSON falls back to defaults");
            True(new LightenOptions().Validate() == null, "defaults are valid");
            True(new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 0.004, Rib = 0.003 }.Validate() != null, "cells smaller than ribs are rejected");
            True(new LightenOptions { Depth = DepthMode.LeaveFloor, Floor = 0 }.Validate() != null, "zero floor is rejected");
            for (var i = 0; i < Presets.Names.Length; i++) True(Presets.Get(i).Validate() == null, $"preset {Presets.Names[i]} is invalid");
        }
    }
}
