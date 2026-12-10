using System;
using System.Collections.Generic;
using System.Linq;

namespace PartLighten.Geometry
{
    /// <summary>A point or vector in the sketch plane, in metres (SOLIDWORKS' internal unit).</summary>
    public struct P2
    {
        public double X, Y;
        public P2(double x, double y) { X = x; Y = y; }
        public static P2 operator +(P2 a, P2 b) => new P2(a.X + b.X, a.Y + b.Y);
        public static P2 operator -(P2 a, P2 b) => new P2(a.X - b.X, a.Y - b.Y);
        public static P2 operator *(P2 a, double k) => new P2(a.X * k, a.Y * k);
        public double Dot(P2 b) => X * b.X + Y * b.Y;
        public double Cross(P2 b) => X * b.Y - Y * b.X;
        public double Length => Math.Sqrt(X * X + Y * Y);
        public double Dist(P2 b) => (this - b).Length;
        public P2 Unit { get { var l = Length; return l > 0 ? new P2(X / l, Y / l) : this; } }
        public P2 Perp => new P2(-Y, X);
        public override string ToString() => $"({X * 1000:0.###}, {Y * 1000:0.###}) mm";
    }

    /// <summary>A line or arc of a pocket outline, ready to draw in a sketch.</summary>
    public abstract class Seg
    {
        public P2 Start, End;
        public abstract double Length { get; }
        /// <summary>Points along the segment (for previews and checks), including both ends.</summary>
        public abstract IEnumerable<P2> Sample(double step);
    }

    public sealed class LineSeg : Seg
    {
        public LineSeg(P2 a, P2 b) { Start = a; End = b; }
        public override double Length => Start.Dist(End);
        public override IEnumerable<P2> Sample(double step)
        {
            var n = Math.Max(1, (int)Math.Ceiling(Length / step));
            for (var i = 0; i <= n; i++) yield return Start + (End - Start) * ((double)i / n);
        }
        public override string ToString() => $"Line {Start} -> {End}";
    }

    /// <summary>Arc from Start to End about Center; a full circle has Start == End and IsCircle.</summary>
    public sealed class ArcSeg : Seg
    {
        public P2 Center;
        public double Radius;
        public bool Ccw;
        public bool IsCircle;
        public double Sweep
        {
            get
            {
                if (IsCircle) return 2 * Math.PI;
                var a0 = Math.Atan2(Start.Y - Center.Y, Start.X - Center.X);
                var a1 = Math.Atan2(End.Y - Center.Y, End.X - Center.X);
                var s = Ccw ? a1 - a0 : a0 - a1;
                while (s <= 0) s += 2 * Math.PI;
                while (s > 2 * Math.PI) s -= 2 * Math.PI;
                return s;
            }
        }
        public override double Length => Radius * Sweep;
        public override IEnumerable<P2> Sample(double step)
        {
            var sweep = Sweep;
            var n = Math.Max(2, (int)Math.Ceiling(Radius * sweep / step));
            var a0 = Math.Atan2(Start.Y - Center.Y, Start.X - Center.X);
            for (var i = 0; i <= n; i++)
            {
                var a = a0 + (Ccw ? 1 : -1) * sweep * i / n;
                yield return Center + new P2(Math.Cos(a), Math.Sin(a)) * Radius;
            }
        }
        public override string ToString() => IsCircle ? $"Circle c{Center} r{Radius * 1000:0.###}" : $"Arc c{Center} r{Radius * 1000:0.###} {Start} -> {End} {(Ccw ? "ccw" : "cw")}";
    }

    /// <summary>A closed outline made of lines and arcs.</summary>
    public sealed class Loop
    {
        public List<Seg> Segs = new List<Seg>();
        /// <summary>The polygon it was fitted from (Clipper output, metres): used for previews and areas.</summary>
        public List<P2> Polygon = new List<P2>();
        public double Area => Math.Abs(Shoelace(Polygon));

        public static double Shoelace(IList<P2> pts)
        {
            double a = 0;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) a += pts[j].Cross(pts[i]);
            return a / 2;
        }
    }

    /// <summary>One pocket: an outline, and islands left standing inside it (e.g. a boss around a lone hole).</summary>
    public sealed class Pocket
    {
        public Loop Outer;
        public List<Loop> Islands = new List<Loop>();
        public double Area => Outer.Area - Islands.Sum(i => i.Area);
        public IEnumerable<Loop> Loops => new[] { Outer }.Concat(Islands);
    }

    /// <summary>A sketch curve flattened to points: a rib line (open) or a closed region.</summary>
    public sealed class Polyline
    {
        public List<P2> Points = new List<P2>();
        public bool Closed;
        public Polyline() { }
        public Polyline(IEnumerable<P2> pts, bool closed) { Points = pts.ToList(); Closed = closed; }
    }

    /// <summary>The face being lightened: its boundary loops in the sketch plane.</summary>
    public sealed class FaceOutline
    {
        /// <summary>Outer boundary loop(s) (a face has one; several are merged).</summary>
        public List<List<P2>> Outer = new List<List<P2>>();
        /// <summary>Holes and cut-outs in the face.</summary>
        public List<List<P2>> Inner = new List<List<P2>>();
    }
}
