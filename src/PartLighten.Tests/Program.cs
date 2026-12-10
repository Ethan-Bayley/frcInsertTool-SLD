using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Clipper2Lib;
using PartLighten.Geometry;

namespace PartLighten.Tests
{
    /// <summary>
    /// Checks the pocket maths without SOLIDWORKS. Run: build\lighten-tests\PartLighten.Tests.exe
    /// Pictures: PartLighten.Tests.exe render out.png [basic|ties|truss|frame|frc|all]
    /// </summary>
    static class Program
    {
        static int _failed, _passed;
        const double Mm = 0.001;
        const double Inch = 0.0254;

        static int Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "render") { Render(args[1], args.Length >= 3 ? args[2] : "basic", args.Length >= 4 ? args[3] : null); return 0; }
            Run(nameof(CircleFitsToOneCircle), CircleFitsToOneCircle);
            Run(nameof(RoundedRectangleFitsToLinesAndArcs), RoundedRectangleFitsToLinesAndArcs);
            Run(nameof(CoarsePolygonStaysLines), CoarsePolygonStaysLines);
            Run(nameof(PlateWithCrossRibsMakesFourPockets), PlateWithCrossRibsMakesFourPockets);
            Run(nameof(PocketsKeepTheWallAndBosses), PocketsKeepTheWallAndBosses);
            Run(nameof(PocketCornersFitTheEndMill), PocketCornersFitTheEndMill);
            Run(nameof(LoopsAreClosedChains), LoopsAreClosedChains);
            Run(nameof(KeepSolidRegionStaysSolid), KeepSolidRegionStaysSolid);
            Run(nameof(LargeCutOutGetsTheWallNotTheBoss), LargeCutOutGetsTheWallNotTheBoss);
            Run(nameof(LoneHoleIsTiedToTheFrameOnAThroughCut), LoneHoleIsTiedToTheFrameOnAThroughCut);
            Run(nameof(BlindAndFloorPocketsKeepTheirIslands), BlindAndFloorPocketsKeepTheirIslands);
            Run(nameof(ThroughCutsLeaveOneSolidPiece), ThroughCutsLeaveOneSolidPiece);
            Run(nameof(TieIslandsCanBeTurnedOff), TieIslandsCanBeTurnedOff);
            Run(nameof(HolesOnlyPlateIsQuickAndOnePiece), HolesOnlyPlateIsQuickAndOnePiece);
            Run(nameof(BothWallsPlansLikeThroughWall), BothWallsPlansLikeThroughWall);
            Run(nameof(PatternsMakeManyPockets), PatternsMakeManyPockets);
            Run(nameof(PatternFollowsTheFaceNotTheSketch), PatternFollowsTheFaceNotTheSketch);
            Run(nameof(PatternIsCentredOnARectangle), PatternIsCentredOnARectangle);
            Run(nameof(PatternOffsetsShiftTheLattice), PatternOffsetsShiftTheLattice);
            Run(nameof(TrussJoinsTheHolesAndCorners), TrussJoinsTheHolesAndCorners);
            Run(nameof(TrussStaysOnTheFace), TrussStaysOnTheFace);
            Run(nameof(PatternRibIsSeparateFromSketchRibs), PatternRibIsSeparateFromSketchRibs);
            Run(nameof(BossRatioGrowsBossesOnBigHoles), BossRatioGrowsBossesOnBigHoles);
            Run(nameof(OverlappingKeepRegionsDontCancel), OverlappingKeepRegionsDontCancel);
            Run(nameof(OpenKeepCurvesAreIgnoredWithANote), OpenKeepCurvesAreIgnoredWithANote);
            Run(nameof(TooFinePatternIsSkipped), TooFinePatternIsSkipped);
            Run(nameof(BigHoneycombPlateIsFast), BigHoneycombPlateIsFast);
            Run(nameof(TinyPlateGetsNoPockets), TinyPlateGetsNoPockets);
            Run(nameof(DifferentHolesGiveDifferentPockets), DifferentHolesGiveDifferentPockets);
            Run(nameof(OptionsRoundTripAndValidate), OptionsRoundTripAndValidate);
            Run(nameof(OldJsonLoadsWithDefaults), OldJsonLoadsWithDefaults);
            Run(nameof(PresetsUseFrcNumbers), PresetsUseFrcNumbers);
            Console.WriteLine(_failed == 0 ? $"All {_passed} tests passed." : $"{_failed} of {_passed + _failed} tests FAILED.");
            return _failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ pictures

        /// <summary>Draws example plates with their pockets (fitted lines and arcs) to a PNG, to eyeball the results.</summary>
        static void Render(string path, string set, string zoom)
        {
            var cases = new List<(string, FaceOutline, List<Polyline>, List<Polyline>, LightenOptions)>();
            if (set == "basic" || set == "all")
            {
                cases.Add(("cross ribs", Plate(), Cross(), None, new LightenOptions()));
                cases.Add(("triangles", Plate(), None, None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 40 * Mm }));
                cases.Add(("hexagons, keep a region", Plate(), None, new List<Polyline> { new Polyline(Rect(70 * Mm, 25 * Mm, 130 * Mm, 75 * Mm), true) }, new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 25 * Mm }));
                cases.Add(("squares 30 deg, big holes", Plate(12 * Mm), None, None, new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 35 * Mm, PatternAngle = 30 }));
            }
            if (set == "ties" || set == "all")
            {
                cases.Add(("only holes, through", HolesOnly(), None, None, new LightenOptions()));
                cases.Add(("ring of holes, through", RingOfHoles(), None, None, new LightenOptions()));
                cases.Add(("hole near a corner + kept region", NearCorner(), None, new List<Polyline> { new Polyline(Rect(120 * Mm, 40 * Mm, 150 * Mm, 60 * Mm), true) }, new LightenOptions()));
                cases.Add(("only holes, blind (islands stay)", HolesOnly(), None, None, new LightenOptions { Depth = DepthMode.Blind }));
            }
            if (set == "truss" || set == "all")
            {
                cases.Add(("truss, FRC preset", FrcArm(), None, None, Presets.Get(5)));
                cases.Add(("truss, plate", TrussPlate(), None, None, new LightenOptions { Pattern = RibPattern.Truss }));
                cases.Add(("truss, L plate", LPlate(), None, None, new LightenOptions { Pattern = RibPattern.Truss }));
                cases.Add(("truss + sketch rib", TrussPlate(), new List<Polyline> { Line(150, 0, 150, 150) }, None, new LightenOptions { Pattern = RibPattern.Truss, PatternRib = 4 * Mm }));
            }
            if (set == "frame" || set == "all")
            {
                var o = new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 35 * Mm, PatternAngle = 10, PatternOffsetX = 4 * Mm };
                cases.Add(("triangles 10 deg", Pentagon(), None, None, o));
                cases.Add(("same, rotated 37 + mirrored", Map(Pentagon(), Turn), None, None, o));
                var h = new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 30 * Mm };
                cases.Add(("hexagons", Pentagon(), None, None, h));
                cases.Add(("same, rotated 37 + mirrored", Map(Pentagon(), Turn), None, None, h));
            }
            if (set == "frc" || set == "all")
            {
                cases.Add(("FRC aluminium, triangles 2in", FrcArm(), None, None, With(Presets.Get(0), x => { x.Pattern = RibPattern.Triangles; x.PatternSize = 2 * Inch; })));
                cases.Add(("FRC aluminium, no pattern", FrcArm(), None, None, Presets.Get(0)));
                cases.Add(("box tube side (2 x 1), preset", TubeSide(), None, None, Presets.Get(3)));
                cases.Add(("600 x 400 honeycomb 15 mm, 40 holes", BigPlate(), None, None, new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 15 * Mm, Rib = 2 * Mm }));
            }

            const int w = 1300, rowH = 360, drawW = 760, drawH = 330;
            using (var bmp = new System.Drawing.Bitmap(w, Math.Max(1, cases.Count) * rowH))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.White);
                var fill = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(205, 225, 255));
                var y0 = 10f;
                foreach (var (name, face, ribs, keep, o) in cases)
                {
                    var sw = Stopwatch.StartNew();
                    var r = Planner.Plan(face, ribs, keep, o);
                    var ms = sw.ElapsedMilliseconds;
                    var all = face.Outer.SelectMany(l => l).ToList();
                    double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
                    if (zoom != null)
                    {
                        // "x,y,size" in mm: look closely at one spot
                        var z = zoom.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) * Mm).ToArray();
                        minX = z[0] - z[2] / 2; maxX = z[0] + z[2] / 2; minY = z[1] - z[2] / 2; maxY = z[1] + z[2] / 2;
                    }
                    g.SetClip(new System.Drawing.RectangleF(0, y0, drawW + 30, rowH));
                    var k = (float)Math.Min(drawW / (maxX - minX), drawH / (maxY - minY));
                    var top = y0;
                    System.Drawing.PointF P(P2 p) => new System.Drawing.PointF(15 + (float)(p.X - minX) * k, top + drawH - (float)(p.Y - minY) * k);

                    foreach (var pocket in r.Pockets)
                        using (var gp = new System.Drawing.Drawing2D.GraphicsPath(System.Drawing.Drawing2D.FillMode.Alternate))
                        {
                            foreach (var loop in pocket.Loops) gp.AddPolygon(loop.Polygon.Select(P).ToArray());
                            g.FillPath(fill, gp);
                        }
                    foreach (var loop in face.Outer.Concat(face.Inner))
                        g.DrawPolygon(System.Drawing.Pens.Black, loop.Select(P).ToArray());
                    foreach (var kp in keep) if (kp.Points.Count >= 3) g.DrawPolygon(System.Drawing.Pens.Green, kp.Points.Select(P).ToArray());
                    foreach (var rb in ribs) g.DrawLines(System.Drawing.Pens.Orange, rb.Points.Select(P).ToArray());
                    foreach (var loop in r.Pockets.SelectMany(p => p.Loops))
                        foreach (var seg in loop.Segs)
                            g.DrawLines(seg is ArcSeg ? System.Drawing.Pens.Red : System.Drawing.Pens.Blue, seg.Sample(0.0005).Select(P).ToArray());
                    var text = $"{name}\n{r.Pockets.Count} pockets, {r.Pockets.Sum(p => p.Loops.Sum(l => l.Segs.Count))} entities, removes {r.RemovedArea / r.FaceArea:P0}, {ms} ms\n" +
                               $"solid pieces: {SolidPieces(face, r)}\n" + string.Join("\n", r.Notes);
                    g.ResetClip();
                    g.DrawString(text, System.Drawing.SystemFonts.DefaultFont, System.Drawing.Brushes.Black, new System.Drawing.RectangleF(drawW + 40, y0 + 10, w - drawW - 50, rowH - 20));
                    y0 += rowH;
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

        static LightenOptions With(LightenOptions o, Action<LightenOptions> change) { change(o); return o; }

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

        static List<P2> Poly(params double[] mm) => Enumerable.Range(0, mm.Length / 2).Select(i => new P2(mm[2 * i] * Mm, mm[2 * i + 1] * Mm)).ToList();

        /// <summary>A 200 × 100 mm plate with a 5 mm hole near each corner.</summary>
        static FaceOutline Plate(double holeDia = 5 * Mm)
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            foreach (var (x, y) in new[] { (10, 10), (190, 10), (190, 90), (10, 90) })
                f.Inner.Add(Circle(x * Mm, y * Mm, holeDia / 2));
            return f;
        }

        /// <summary>A 200 × 100 mm plate with holes, none of them on a rib: the cut would leave floating rings.</summary>
        static FaceOutline HolesOnly()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            foreach (var (x, y, d) in new[] { (100, 50, 8), (60, 40, 5), (150, 65, 5), (30, 70, 5), (170, 25, 4) })
                f.Inner.Add(Circle(x * Mm, y * Mm, d * Mm / 2));
            return f;
        }

        /// <summary>A 600 × 400 mm plate with a ring of twelve holes round a big bearing cut-out.</summary>
        static FaceOutline RingOfHoles()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 600 * Mm, 400 * Mm));
            f.Inner.Add(Circle(300 * Mm, 200 * Mm, 40 * Mm));
            for (var i = 0; i < 12; i++)
            {
                var a = i * Math.PI / 6;
                f.Inner.Add(Circle((300 + 110 * Math.Cos(a)) * Mm, (200 + 110 * Math.Sin(a)) * Mm, 2.5 * Mm));
            }
            return f;
        }

        static FaceOutline NearCorner()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            f.Inner.Add(Circle(20 * Mm, 21 * Mm, 2.5 * Mm));
            f.Inner.Add(Circle(60 * Mm, 60 * Mm, 4 * Mm));
            return f;
        }

        /// <summary>An irregular five-sided plate with holes: no symmetry to hide a wrongly placed pattern.</summary>
        static FaceOutline Pentagon()
        {
            var f = new FaceOutline();
            f.Outer.Add(Poly(0, 0, 220, 0, 220, 90, 150, 120, 0, 120));
            foreach (var (x, y, d) in new[] { (25, 25, 5.0), (195, 20, 5.0), (60, 95, 8.0), (128, 57, 5.0) })
                f.Inner.Add(Circle(x * Mm, y * Mm, d * Mm / 2));
            return f;
        }

        static FaceOutline TrussPlate()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 300 * Mm, 150 * Mm));
            foreach (var (x, y) in new[] { (30, 30), (150, 30), (270, 30), (30, 120), (150, 120), (270, 120), (90, 75), (210, 75) })
                f.Inner.Add(Circle(x * Mm, y * Mm, 2.5 * Mm));
            return f;
        }

        static FaceOutline LPlate()
        {
            var f = new FaceOutline();
            f.Outer.Add(Poly(0, 0, 250, 0, 250, 60, 60, 60, 60, 220, 0, 220));
            foreach (var (x, y) in new[] { (30, 30), (220, 30), (30, 190), (130, 30), (30, 110) })
                f.Inner.Add(Circle(x * Mm, y * Mm, 2.5 * Mm));
            return f;
        }

        /// <summary>An FRC arm plate: 16 × 4.5 in, rounded ends, a 1.125 in bearing at each end, #10 bolt holes on a 1/2 in grid.</summary>
        static FaceOutline FrcArm()
        {
            var f = new FaceOutline();
            var w = 16 * Inch; var h = 4.5 * Inch;
            f.Outer.Add(RoundedRect(w, h, 0.5 * Inch, 12));
            f.Inner.Add(Circle(1.5 * Inch, h / 2, 1.125 * Inch / 2));
            f.Inner.Add(Circle(w - 1.5 * Inch, h / 2, 1.125 * Inch / 2));
            foreach (var cx in new[] { 1.5 * Inch, w - 1.5 * Inch })
                for (var k = 0; k < 6; k++)
                {
                    var a = k * Math.PI / 3 + Math.PI / 6;
                    f.Inner.Add(Circle(cx + 0.95 * Inch * Math.Cos(a), h / 2 + 0.95 * Inch * Math.Sin(a), 0.196 * Inch / 2, 40));
                }
            foreach (var x in new[] { 6.0, 6.5, 9.5, 10.0 })
                foreach (var y in new[] { 1.75, 2.75 })
                    f.Inner.Add(Circle(x * Inch, y * Inch, 0.196 * Inch / 2, 40));
            return f;
        }

        /// <summary>The 2 in side of a 2 × 1 box tube, 20 in long, with #10 holes for gussets at each end and the middle.</summary>
        static FaceOutline TubeSide()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 20 * Inch, 2 * Inch));
            foreach (var x in new[] { 0.5, 1.0, 9.75, 10.25, 19.0, 19.5 })
                f.Inner.Add(Circle(x * Inch, 1 * Inch, 0.196 * Inch / 2, 40));
            return f;
        }

        /// <summary>A 600 × 400 mm plate with 40 holes in a scatter.</summary>
        static FaceOutline BigPlate()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 600 * Mm, 400 * Mm));
            var rnd = new Random(7);
            var placed = new List<(double x, double y, double r)>();
            while (placed.Count < 40)
            {
                var (x, y, r) = (30 + rnd.NextDouble() * 540, 30 + rnd.NextDouble() * 340, 2 + rnd.NextDouble() * 4);
                if (placed.Any(h => Math.Sqrt((h.x - x) * (h.x - x) + (h.y - y) * (h.y - y)) < h.r + r + 2)) continue;   // holes never overlap in a real part
                placed.Add((x, y, r));
                f.Inner.Add(Circle(x * Mm, y * Mm, r * Mm, 64));
            }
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

        /// <summary>Rotate 37° about the origin, mirror left-right, then move: how a different sketch would see the same face.</summary>
        static P2 Turn(P2 p)
        {
            var c = Math.Cos(37 * Math.PI / 180); var s = Math.Sin(37 * Math.PI / 180);
            return new P2(-(p.X * c - p.Y * s) + 0.3, (p.X * s + p.Y * c) - 0.1);
        }

        static FaceOutline Map(FaceOutline f, Func<P2, P2> t) => new FaceOutline
        {
            Outer = f.Outer.Select(l => l.Select(t).ToList()).ToList(),
            Inner = f.Inner.Select(l => l.Select(t).ToList()).ToList(),
        };

        static P2 Centroid(IList<P2> pts)
        {
            double a = 0, cx = 0, cy = 0;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                var cr = pts[j].Cross(pts[i]);
                a += cr; cx += (pts[j].X + pts[i].X) * cr; cy += (pts[j].Y + pts[i].Y) * cr;
            }
            return new P2(cx / (3 * a), cy / (3 * a));
        }

        static bool InPocket(PlanResult r, P2 p)
        {
            foreach (var pocket in r.Pockets)
            {
                var inside = false;
                foreach (var loop in pocket.Loops)
                    if (Clipper.PointInPolygon(ToPoint(p), ToPath(loop.Polygon)) == PointInPolygonResult.IsInside) inside = !inside;
                if (inside) return true;
            }
            return false;
        }

        static Point64 ToPoint(P2 p) => new Point64((long)Math.Round(p.X * 1e7), (long)Math.Round(p.Y * 1e7));
        static Path64 ToPath(IEnumerable<P2> pts) => new Path64(pts.Select(ToPoint));

        /// <summary>How many separate pieces of material are left: the face less every pocket (and island).</summary>
        static int SolidPieces(FaceOutline f, PlanResult r)
        {
            var face = Clipper.Union(new Paths64(f.Outer.Concat(f.Inner).Select(ToPath)), FillRule.EvenOdd);
            var pockets = Clipper.Union(new Paths64(r.Pockets.SelectMany(p => p.Loops).Select(l => ToPath(l.Polygon))), FillRule.EvenOdd);
            var tree = new PolyTree64();
            var c = new Clipper64();
            c.AddSubject(face); c.AddClip(pockets);
            c.Execute(ClipType.Difference, FillRule.EvenOdd, tree);
            int Count(PolyPath64 node)
            {
                var n = 0;
                for (var i = 0; i < node.Count; i++)
                {
                    var ch = node.Child(i);
                    if (!ch.IsHole) n++;

                    n += Count(ch);
                }
                return n;
            }
            return Count(tree);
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
            foreach (var o in new[]
            {
                new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 30 * Mm },
                new LightenOptions { Pattern = RibPattern.Truss },
                new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 30 * Mm, PatternAngle = 17 },
            })
            {
                var r = Planner.Plan(HolesOnly(), Cross(), None, o);
                foreach (var loop in r.Pockets.SelectMany(p => p.Loops))
                {
                    var s = loop.Segs;
                    if (s.Count == 1 && s[0] is ArcSeg c && c.IsCircle) continue;
                    for (var i = 0; i < s.Count; i++)
                    {
                        var next = s[(i + 1) % s.Count];
                        True(s[i].End.Dist(next.Start) < 1e-9, $"{o.Pattern}: gap between {s[i]} and {next}");
                        if (s[i] is ArcSeg a)
                            True(Math.Abs(a.Start.Dist(a.Center) - a.End.Dist(a.Center)) < 1e-9, $"arc ends not on one circle: {a}");
                    }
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
            True(SolidPieces(f, r) == 1, "the window's wall must be tied to the frame");
        }

        static FaceOutline LoneHole()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 100 * Mm, 100 * Mm));
            f.Inner.Add(Circle(50 * Mm, 50 * Mm, 2.5 * Mm));
            return f;
        }

        static void LoneHoleIsTiedToTheFrameOnAThroughCut()
        {
            var o = new LightenOptions();
            var r = Planner.Plan(LoneHole(), None, None, o);
            True(r.Pockets.Count == 1 && r.Pockets[0].Islands.Count == 0, $"expected 1 pocket with no island, got {r.Pockets.Count} / {r.Pockets.FirstOrDefault()?.Islands.Count}");
            True(r.Notes.Contains("1 hole boss tied to the frame with a rib"), "note: " + string.Join("; ", r.Notes));
            True(SolidPieces(LoneHole(), r) == 1, "the boss is still loose");
            // the tie is one rib of the rib thickness, straight to the nearest side (40.5 mm from the boss)
            var plain = Planner.Plan(LoneHole(), None, None, new LightenOptions { TieIslands = false });
            var extra = plain.RemovedArea - r.RemovedArea;
            True(extra > 40 * Mm * o.Rib && extra < 41 * Mm * o.Rib + 4 * o.CornerRadius * o.CornerRadius, $"the tie took {extra * 1e6:0.#} mm² (expected about {40.5 * o.Rib * 1000:0.#})");
            // the boss itself stays a 5.5 mm radius ring
            foreach (var p in PocketPoints(r)) True(p.Dist(new P2(50 * Mm, 50 * Mm)) >= 5.5 * Mm - 0.01 * Mm, $"{p} is in the boss");
        }

        static void BlindAndFloorPocketsKeepTheirIslands()
        {
            foreach (var d in new[] { DepthMode.Blind, DepthMode.LeaveFloor })
            {
                var r = Planner.Plan(LoneHole(), None, None, new LightenOptions { Depth = d });
                True(r.Pockets.Count == 1 && r.Pockets[0].Islands.Count == 1, $"{d}: expected 1 pocket with a boss island, got {r.Pockets.Count} / {r.Pockets.FirstOrDefault()?.Islands.Count}");
                var island = r.Pockets[0].Islands[0].Segs;
                True(island.Count == 1 && island[0] is ArcSeg c && Math.Abs(c.Radius - 5.5 * Mm) < 0.01 * Mm, "boss island should be a 5.5 mm radius circle: " + string.Join("; ", island));
                True(!r.Notes.Any(n => n.Contains("tied")), $"{d}: nothing should be tied");
            }
        }

        static void ThroughCutsLeaveOneSolidPiece()
        {
            var keepMiddle = new List<Polyline> { new Polyline(Rect(120 * Mm, 40 * Mm, 150 * Mm, 60 * Mm), true) };
            var cases = new (string, FaceOutline, List<Polyline>, List<Polyline>, LightenOptions)[]
            {
                ("only holes", HolesOnly(), None, None, new LightenOptions()),
                ("ring of holes", RingOfHoles(), None, None, new LightenOptions()),
                ("hole near a corner, kept region", NearCorner(), None, keepMiddle, new LightenOptions()),
                ("lone hole", LoneHole(), None, None, new LightenOptions()),
                ("cross ribs", HolesOnly(), Cross(), None, new LightenOptions()),
                ("hexagons", HolesOnly(), None, None, new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 30 * Mm }),
                ("squares", RingOfHoles(), None, None, new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 60 * Mm, PatternAngle = 20 }),
                ("triangles", Pentagon(), None, None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 35 * Mm }),
                ("truss", TrussPlate(), None, None, new LightenOptions { Pattern = RibPattern.Truss }),
                ("FRC arm", FrcArm(), None, None, Presets.Get(0)),
                ("FRC arm truss", FrcArm(), None, None, Presets.Get(5)),
                ("box tube", TubeSide(), None, None, Presets.Get(3)),
                ("no rib thickness", HolesOnly(), None, None, new LightenOptions { Rib = 0 }),
            };
            foreach (var (name, face, ribs, keep, opt) in cases)
                foreach (var d in new[] { DepthMode.ThroughWall, DepthMode.ThroughAll, DepthMode.BothWalls })
                {
                    var o = opt.Clone(); o.Depth = d;
                    var r = Planner.Plan(face, ribs, keep, o);
                    True(r.Pockets.Count > 0, $"{name}, {d}: no pockets");
                    True(r.Pockets.All(p => p.Islands.Count == 0), $"{name}, {d}: a pocket still has an island");
                    var pieces = SolidPieces(face, r);
                    True(pieces == 1, $"{name}, {d}: the cut leaves {pieces} separate pieces");
                }
        }

        static void HolesOnlyPlateIsQuickAndOnePiece()
        {
            // froze PlanFace in SOLIDWORKS once: 180 × 90 mm, four 4 mm holes 8 mm in from the corners, default options
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 180 * Mm, 90 * Mm));
            foreach (var (x, y) in new[] { (8, 8), (172, 8), (172, 82), (8, 82) })
                f.Inner.Add(Circle(x * Mm, y * Mm, 2 * Mm));
            var o = new LightenOptions { TieIslands = true, Depth = DepthMode.ThroughWall };
            Planner.Plan(f, None, None, o);   // warm up (JIT)
            var sw = Stopwatch.StartNew();
            var r = Planner.Plan(f, None, None, o);
            var ms = sw.ElapsedMilliseconds;
            True(ms < 200, $"took {ms} ms");
            True(r.Pockets.Count >= 1, "no pockets");
            True(SolidPieces(f, r) == 1, $"{SolidPieces(f, r)} separate pieces");
        }

        static void TieIslandsCanBeTurnedOff()
        {
            var r = Planner.Plan(HolesOnly(), None, None, new LightenOptions { TieIslands = false });
            True(r.Pockets.Sum(p => p.Islands.Count) == 5, $"expected 5 islands, got {r.Pockets.Sum(p => p.Islands.Count)}");
            True(SolidPieces(HolesOnly(), r) == 6, "the frame and five loose bosses");
        }

        static void BothWallsPlansLikeThroughWall()
        {
            var a = Planner.Plan(HolesOnly(), None, None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 30 * Mm });
            var b = Planner.Plan(HolesOnly(), None, None, new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 30 * Mm, Depth = DepthMode.BothWalls });
            True(a.Pockets.Count == b.Pockets.Count && Math.Abs(a.RemovedArea - b.RemovedArea) < 1e-12, "BothWalls should give the same pockets as ThroughWall");
            True(DepthMode.BothWalls.IsThrough() && DepthMode.ThroughAll.IsThrough() && !DepthMode.Blind.IsThrough() && !DepthMode.LeaveFloor.IsThrough(), "IsThrough");
            True((int)DepthMode.BothWalls == 4 && (int)RibPattern.Truss == 5 && (int)DepthMode.LeaveFloor == 3 && (int)RibPattern.Hexagons == 4, "enum values are saved as numbers: never renumber");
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

        static void PatternFollowsTheFaceNotTheSketch()
        {
            // the same face seen from a sketch turned 37° and mirrored must get the same pockets in the same places
            var face = Pentagon();
            var turned = Map(face, Turn);
            var fa = Planner.PatternFrameOf(face, new LightenOptions());
            var fb = Planner.PatternFrameOf(turned, new LightenOptions());
            var origin = Turn(new P2(0, 0));
            True(Turn(fa.Origin).Dist(fb.Origin) < 1e-9, $"frame origin {fa.Origin} maps to {Turn(fa.Origin)}, not {fb.Origin}");
            True((Turn(fa.U) - origin).Dist(fb.U) < 1e-9 && (Turn(fa.V) - origin).Dist(fb.V) < 1e-9, "frame axes don't map onto each other");
            True(Math.Abs(fa.U.Y) < 1e-12 && fa.V.Y > 0.99, $"0° should run along the 220 mm bottom edge, into the plate: U {fa.U.X:0.###},{fa.U.Y:0.###} V {fa.V.X:0.###},{fa.V.Y:0.###}");

            foreach (var o in new[]
            {
                new LightenOptions { Pattern = RibPattern.Triangles, PatternSize = 35 * Mm, PatternAngle = 10, PatternOffsetX = 4 * Mm, PatternOffsetY = -3 * Mm },
                new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 30 * Mm },
                new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 40 * Mm, PatternAngle = 25, PatternOffsetX = 7 * Mm },
                new LightenOptions { Pattern = RibPattern.Diamonds, PatternSize = 40 * Mm },
                new LightenOptions { Pattern = RibPattern.Truss },
            })
            {
                var a = Planner.Plan(face, None, None, o);
                var b = Planner.Plan(turned, None, None, o);
                True(a.Pockets.Count == b.Pockets.Count, $"{o.Pattern}: {a.Pockets.Count} pockets, turned {b.Pockets.Count}");
                var areasA = a.Pockets.Select(p => p.Area).OrderBy(x => x).ToList();
                var areasB = b.Pockets.Select(p => p.Area).OrderBy(x => x).ToList();
                for (var i = 0; i < areasA.Count; i++)
                    True(Math.Abs(areasA[i] - areasB[i]) < 2e-4 * areasA[i] + 2e-8, $"{o.Pattern}: pocket areas differ: {areasA[i] * 1e6:0.###} vs {areasB[i] * 1e6:0.###} mm²");
                foreach (var p in a.Pockets)
                {
                    var c = Turn(Centroid(p.Outer.Polygon));
                    var match = b.Pockets.OrderBy(q => Centroid(q.Outer.Polygon).Dist(c)).First();
                    True(Centroid(match.Outer.Polygon).Dist(c) < 0.05 * Mm && Math.Abs(match.Area - p.Area) < 2e-4 * p.Area + 2e-8,
                        $"{o.Pattern}: the pocket at {Centroid(p.Outer.Polygon)} has no twin at {c} in the turned plan");
                }
            }
        }

        static void PatternIsCentredOnARectangle()
        {
            // a plain rectangle: the lattice is symmetric about both centre lines, so the pockets are too
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            foreach (var pattern in new[] { RibPattern.Triangles, RibPattern.Squares, RibPattern.Hexagons, RibPattern.Diamonds })
            {
                var r = Planner.Plan(f, None, None, new LightenOptions { Pattern = pattern, PatternSize = 30 * Mm });
                foreach (var p in r.Pockets)
                {
                    var c = Centroid(p.Outer.Polygon);
                    foreach (var m in new[] { new P2(200 * Mm - c.X, c.Y), new P2(c.X, 100 * Mm - c.Y) })
                        True(r.Pockets.Any(q => Centroid(q.Outer.Polygon).Dist(m) < 0.02 * Mm && Math.Abs(q.Area - p.Area) < 1e-3 * p.Area),
                            $"{pattern}: pocket at {c} has no mirror image at {m}");
                }
            }
        }

        static void PatternOffsetsShiftTheLattice()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            var o = new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 30 * Mm };
            var a = Planner.Plan(f, None, None, o);
            var whole = With(o.Clone(), x => { x.PatternOffsetX = 30 * Mm; x.PatternOffsetY = -60 * Mm; });
            var b = Planner.Plan(f, None, None, whole);
            True(Math.Abs(a.RemovedArea - b.RemovedArea) < 1e-9, "shifting by whole cells should change nothing");
            var half = Planner.Plan(f, None, None, With(o.Clone(), x => x.PatternOffsetX = 15 * Mm));
            True(Math.Abs(a.RemovedArea - half.RemovedArea) > 1e-6 || a.Pockets.Count != half.Pockets.Count, "shifting by half a cell should move the ribs");
            // a rib now runs where a pocket was (along the 200 mm edge, 15 mm right of the middle)
            True(InPocket(a, new P2(115 * Mm, 50 * Mm + 7 * Mm)) && !InPocket(half, new P2(115 * Mm, 57 * Mm)), "the shifted rib isn't at x = 115 mm");
        }

        static void TrussJoinsTheHolesAndCorners()
        {
            var face = TrussPlate();
            var o = new LightenOptions { Pattern = RibPattern.Truss };
            var ribs = Planner.TrussRibs(face, o);
            True(ribs.Count >= 15, $"only {ribs.Count} truss ribs");
            // no two ribs cross
            for (var i = 0; i < ribs.Count; i++)
                for (var j = i + 1; j < ribs.Count; j++)
                {
                    var (a, b) = ribs[i]; var (c, d) = ribs[j];
                    if (a.Dist(c) < 1e-9 || a.Dist(d) < 1e-9 || b.Dist(c) < 1e-9 || b.Dist(d) < 1e-9) continue;
                    var cross = (b - a).Cross(c - a) * (b - a).Cross(d - a) < 0 && (d - c).Cross(a - c) * (d - c).Cross(b - c) < 0;
                    True(!cross, $"ribs {a}-{b} and {c}-{d} cross");
                }
            var r = Planner.Plan(face, None, None, o);
            True(r.Pockets.Count >= 10, $"only {r.Pockets.Count} pockets");
            True(r.Notes.Any(n => n.StartsWith("truss of")), "truss note");
            // neighbouring holes are joined: the middle between them is solid
            foreach (var (x, y) in new[] { (90, 30), (210, 30), (90, 120), (60, 52.5), (150, 75) })
                True(!InPocket(r, new P2(x * Mm, y * Mm)), $"({x}, {y}) mm should be on a rib");
            // every hole has a rib to it
            foreach (var h in face.Inner)
            {
                var c = Centroid(h);
                True(ribs.Any(t => t.Item1.Dist(c) < 1e-6 || t.Item2.Dist(c) < 1e-6), $"no rib to the hole at {c}");
            }
            // the plate's corners are nodes too
            True(ribs.Any(t => t.Item1.Dist(new P2(0, 0)) < 1e-6 || t.Item2.Dist(new P2(0, 0)) < 1e-6), "no rib to the corner (0, 0)");
            True(SolidPieces(face, r) == 1, "truss plate in pieces");
        }

        static void TrussStaysOnTheFace()
        {
            // an L plate: holes on both arms see each other across the missing corner, but no rib may go outside
            var face = LPlate();
            var ribs = Planner.TrussRibs(face, new LightenOptions { Pattern = RibPattern.Truss });
            True(ribs.Count > 5, $"only {ribs.Count} truss ribs");
            var outline = ToPath(face.Outer[0]);
            foreach (var (a, b) in ribs)
                for (var t = 0.0; t <= 1.0; t += 0.01)
                    True(Clipper.PointInPolygon(ToPoint(a + (b - a) * t), outline) != PointInPolygonResult.IsOutside, $"rib {a}-{b} leaves the L plate");

            // nor across a big cut-out
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            f.Inner.Add(Rect(70 * Mm, 20 * Mm, 130 * Mm, 80 * Mm));
            f.Inner.Add(Circle(40 * Mm, 50 * Mm, 2.5 * Mm));
            f.Inner.Add(Circle(160 * Mm, 50 * Mm, 2.5 * Mm));
            foreach (var (a, b) in Planner.TrussRibs(f, new LightenOptions { Pattern = RibPattern.Truss }))
                for (var t = 0.0; t <= 1.0; t += 0.01)
                {
                    var p = a + (b - a) * t;
                    True(!(p.X > 70.01 * Mm && p.X < 129.99 * Mm && p.Y > 20.01 * Mm && p.Y < 79.99 * Mm), $"rib {a}-{b} crosses the cut-out");
                }
        }

        static void PatternRibIsSeparateFromSketchRibs()
        {
            var thin = Planner.Plan(Plate(), Cross(), None, new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 30 * Mm, Rib = 3 * Mm });
            var thick = Planner.Plan(Plate(), Cross(), None, new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 30 * Mm, Rib = 3 * Mm, PatternRib = 6 * Mm });
            True(thick.RemovedArea < thin.RemovedArea - 1e-4, "thicker pattern ribs should remove less");
            // the sketch ribs stay 3 mm: pockets come within 1.5 mm (+ a little) of the diagonal somewhere
            var nearest = PocketPoints(thick).Min(p => Cross().Min(rb => DistToSegment(p, rb.Points[0], rb.Points[1])));
            True(nearest < 1.6 * Mm, $"sketch rib is {2 * nearest * 1000:0.##} mm thick, expected 3");
            // and the pattern ribs are 6 mm: nothing within 3 mm of the lattice line through the middle (y = 50 mm)
            True(PocketPoints(thick).All(p => Math.Abs(p.Y - 50 * Mm) >= 3 * Mm - 0.01 * Mm), "pattern rib thinner than 6 mm");
            True(new LightenOptions { Rib = 0, PatternRib = 2 * Mm, Pattern = RibPattern.Squares }.Validate() == null, "pattern rib alone is enough for a pattern");
        }

        static void BossRatioGrowsBossesOnBigHoles()
        {
            var f = new FaceOutline();
            f.Outer.Add(Rect(0, 0, 200 * Mm, 100 * Mm));
            f.Inner.Add(Circle(100 * Mm, 50 * Mm, 10 * Mm));   // 20 mm hole
            f.Inner.Add(Circle(30 * Mm, 50 * Mm, 2 * Mm));    // 4 mm hole
            var o = new LightenOptions { Boss = 3 * Mm, BossRatio = 0.5, Depth = DepthMode.Blind };
            True(Math.Abs(o.BossFor(20 * Mm) - 10 * Mm) < 1e-12 && Math.Abs(o.BossFor(4 * Mm) - 3 * Mm) < 1e-12, "BossFor");
            var r = Planner.Plan(f, None, None, o);
            var tol = 0.01 * Mm;
            foreach (var p in PocketPoints(r))
            {
                True(p.Dist(new P2(100 * Mm, 50 * Mm)) >= 20 * Mm - tol, $"{p} is in the 10 mm boss");
                True(p.Dist(new P2(30 * Mm, 50 * Mm)) >= 5 * Mm - tol, $"{p} is in the 3 mm boss");
            }
            var big = r.Pockets.SelectMany(p => p.Islands).SelectMany(l => l.Segs).OfType<ArcSeg>().Max(a => a.Radius);
            True(Math.Abs(big - 20 * Mm) < 0.01 * Mm, $"big boss radius {big * 1000:0.###} mm");
        }

        static void OverlappingKeepRegionsDontCancel()
        {
            // two overlapping rectangles: the overlap stays solid too
            var keep = new List<Polyline>
            {
                new Polyline(Rect(60 * Mm, 30 * Mm, 110 * Mm, 70 * Mm), true),
                new Polyline(Rect(90 * Mm, 40 * Mm, 140 * Mm, 60 * Mm).AsEnumerable().Reverse(), true),   // drawn the other way round
            };
            var r = Planner.Plan(Plate(), None, keep, new LightenOptions());
            foreach (var p in new[] { new P2(100 * Mm, 50 * Mm), new P2(70 * Mm, 35 * Mm), new P2(130 * Mm, 50 * Mm) })
                True(!InPocket(r, p), $"{p} is kept solid but in a pocket");
            True(!r.Notes.Any(n => n.Contains("ignored")), "nothing should be ignored");
        }

        static void OpenKeepCurvesAreIgnoredWithANote()
        {
            var keep = new List<Polyline>
            {
                new Polyline(Rect(60 * Mm, 30 * Mm, 110 * Mm, 70 * Mm), false),   // three sides of a box, not closed
                Line(10, 10, 50, 50),
                new Polyline(new[] { new P2(0.1, 0.05), new P2(0.12, 0.05), new P2(0.1, 0.05) }, true),   // flat
                new Polyline(Rect(150 * Mm, 30 * Mm, 170 * Mm, 70 * Mm), true),
            };
            var r = Planner.Plan(Plate(), None, keep, new LightenOptions());
            True(r.Notes.Contains("3 open curves in the keep-solid sketch were ignored (only closed shapes count)"), "note: " + string.Join("; ", r.Notes));
            True(InPocket(r, new P2(80 * Mm, 50 * Mm)), "an open curve kept material solid");
            True(!InPocket(r, new P2(160 * Mm, 50 * Mm)), "the closed shape wasn't kept");
            // a chain whose ends meet counts as closed
            var looped = Rect(60 * Mm, 30 * Mm, 110 * Mm, 70 * Mm); looped.Add(looped[0]);
            var r2 = Planner.Plan(Plate(), None, new List<Polyline> { new Polyline(looped, false) }, new LightenOptions());
            True(!InPocket(r2, new P2(80 * Mm, 50 * Mm)) && !r2.Notes.Any(n => n.Contains("ignored")), "a chain that closes should count");
        }

        static void TooFinePatternIsSkipped()
        {
            var sw = Stopwatch.StartNew();
            var r = Planner.Plan(BigPlate(), None, None, new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 4 * Mm, Rib = 1 * Mm });
            True(r.Notes.Any(n => n.StartsWith("Pattern too fine for this face (about ") && n.EndsWith(" cells): make the cell size bigger.")), "note: " + string.Join("; ", r.Notes));
            True(r.Pockets.Count < 5, $"{r.Pockets.Count} pockets: the pattern wasn't skipped");
            True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
        }

        static void BigHoneycombPlateIsFast()
        {
            var face = BigPlate();
            var o = new LightenOptions { Pattern = RibPattern.Hexagons, PatternSize = 15 * Mm, Rib = 2 * Mm };
            var r = Planner.Plan(face, None, None, o);   // warm up (JIT)
            var best = long.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                r = Planner.Plan(face, None, None, o);
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            True(r.Pockets.Count > 500, $"only {r.Pockets.Count} pockets");
            True(best < 300, $"600 × 400 mm honeycomb took {best} ms");
            Console.WriteLine($"  (600 x 400 mm, 15 mm honeycomb, 40 holes: {r.Pockets.Count} pockets in {best} ms)");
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
            var o = new LightenOptions
            {
                Wall = 0.006, Pattern = RibPattern.Truss, Depth = DepthMode.BothWalls, Floor = 0.002, TieIslands = false,
                PatternOffsetX = 0.011, PatternOffsetY = -0.004, PatternRib = 0.0045, BossRatio = 0.35, PatternAngle = 12.5,
            };
            var back = LightenOptions.FromJson(o.ToJson());
            True(back.Wall == 0.006 && back.Pattern == RibPattern.Truss && back.Depth == DepthMode.BothWalls && back.Floor == 0.002, "JSON round trip");
            True(!back.TieIslands && back.PatternOffsetX == 0.011 && back.PatternOffsetY == -0.004 && back.PatternRib == 0.0045 && back.BossRatio == 0.35 && back.PatternAngle == 12.5, "JSON round trip of the new settings");
            True(LightenOptions.FromJson("not json").Wall == new LightenOptions().Wall, "bad JSON falls back to defaults");
            True(new LightenOptions().Validate() == null, "defaults are valid");
            True(new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 0.004, Rib = 0.003 }.Validate() != null, "cells smaller than ribs are rejected");
            True(new LightenOptions { Pattern = RibPattern.Squares, PatternSize = 0.01, Rib = 0.003, PatternRib = 0.006 }.Validate() != null, "cells smaller than pattern ribs are rejected");
            True(new LightenOptions { Pattern = RibPattern.Truss, PatternSize = 0.001 }.Validate() == null, "the truss has no cell size");
            True(new LightenOptions { Pattern = RibPattern.Truss, Rib = 0 }.Validate() != null, "a truss needs a rib thickness");
            True(new LightenOptions { Depth = DepthMode.LeaveFloor, Floor = 0 }.Validate() != null, "zero floor is rejected");
            True(new LightenOptions { Depth = DepthMode.BothWalls }.Validate() == null, "both walls needs no depth");
            True(new LightenOptions { BossRatio = -1 }.Validate() != null && new LightenOptions { PatternRib = -1 }.Validate() != null, "negatives are rejected");
            True(new LightenOptions { Depth = (DepthMode)99 }.Validate() != null && new LightenOptions { Pattern = (RibPattern)99 }.Validate() != null, "unknown enum values are rejected");
            for (var i = 0; i < Presets.Names.Length; i++) True(Presets.Get(i).Validate() == null, $"preset {Presets.Names[i]} is invalid");
        }

        static void OldJsonLoadsWithDefaults()
        {
            // written by the first version, before tie islands, offsets, pattern rib and boss ratio
            const string old = "{\"Wall\":0.004,\"Boss\":0.003,\"BossMaxHole\":0.03,\"Rib\":0.002,\"Pattern\":4,\"PatternSize\":0.02,\"PatternAngle\":0,\"KeepMargin\":0," +
                               "\"CornerRadius\":0.0015,\"MinPocket\":0.004,\"Depth\":3,\"PocketDepth\":0.003,\"Floor\":0.001,\"FloorFillet\":0.0005}";
            var o = LightenOptions.FromJson(old);
            var d = new LightenOptions();
            True(o.Rib == 0.002 && o.Pattern == RibPattern.Hexagons && o.Depth == DepthMode.LeaveFloor && o.FloorFillet == 0.0005, "old settings");
            True(o.TieIslands == d.TieIslands && o.TieIslands && o.PatternOffsetX == 0 && o.PatternOffsetY == 0 && o.PatternRib == 0 && o.BossRatio == 0, "new settings get their defaults");
            True(o.PatternRibThickness() == 0.002, "pattern ribs default to the rib thickness");
            True(o.Validate() == null, "old settings are still valid");
        }

        static void PresetsUseFrcNumbers()
        {
            True(Presets.Names.Length == 6 && Presets.Names[0].StartsWith("FRC aluminium") && Presets.Names[3].StartsWith("Box tube") && Presets.Names[5] == "FRC truss (connect the holes)", "preset order (indexes are remembered)");
            var al = Presets.Get(0);
            True(Math.Abs(al.Boss - 0.14 * Inch) < 1e-12 && Math.Abs(al.Rib - 0.125 * Inch) < 1e-12 && Math.Abs(al.CornerRadius - 0.125 * Inch) < 1e-12, "FRC aluminium numbers");
            foreach (var i in new[] { 0, 1, 3, 5 })
                True(Presets.Get(i).BossMaxHole >= 1.125 * Inch, $"{Presets.Names[i]}: a 1.125\" bearing hole should get a boss");
            True(Presets.Get(3).Depth == DepthMode.BothWalls && Presets.Get(3).Pattern == RibPattern.Triangles && Math.Abs(Presets.Get(3).PatternSize - 1.5 * Inch) < 1e-12, "box tube preset");
            True(Presets.Get(5).Pattern == RibPattern.Truss && Presets.Get(5).Wall == al.Wall && Presets.Get(5).Boss == al.Boss, "truss preset");
            True(Math.Abs(Presets.Get(2).BossMaxHole - 0.03) < 1e-12, "FTC boss max hole");
            True(Presets.Get(4).Pattern == RibPattern.Hexagons && Presets.Get(4).Depth == DepthMode.LeaveFloor, "3D print preset unchanged");
        }
    }
}
