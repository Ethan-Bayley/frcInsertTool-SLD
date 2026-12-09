using System;
using System.Web.Script.Serialization;

namespace PartLighten.Geometry
{
    public enum RibPattern { None, Triangles, Squares, Diamonds, Hexagons }

    public enum DepthMode
    {
        /// <summary>Through the wall the face belongs to (stops at the next face: a plate, one side of a tube).</summary>
        ThroughWall,
        /// <summary>Through everything (both sides of a tube).</summary>
        ThroughAll,
        /// <summary>A pocket of a set depth.</summary>
        Blind,
        /// <summary>A pocket that leaves a floor of a set thickness.</summary>
        LeaveFloor,
    }

    /// <summary>Every setting of one lighten. Lengths in metres, angles in degrees. Saved as JSON with the part.</summary>
    public sealed class LightenOptions
    {
        /// <summary>Solid band left around the outside of the face.</summary>
        public double Wall { get; set; } = 0.004;
        /// <summary>Solid ring left around each hole.</summary>
        public double Boss { get; set; } = 0.003;
        /// <summary>Holes bigger than this (equivalent diameter) are treated as cut-outs and get the wall thickness instead.</summary>
        public double BossMaxHole { get; set; } = 0.03;
        /// <summary>Thickness of every rib (sketch ribs and pattern ribs).</summary>
        public double Rib { get; set; } = 0.003;

        public RibPattern Pattern { get; set; } = RibPattern.None;
        /// <summary>Pattern cell size: triangle side, square side, hexagon across flats.</summary>
        public double PatternSize { get; set; } = 0.05;
        public double PatternAngle { get; set; } = 0;

        /// <summary>Extra solid margin around regions kept solid (0 = exactly the drawn region).</summary>
        public double KeepMargin { get; set; } = 0;

        /// <summary>Inside corner radius of the pockets: the radius of the end mill that will cut them.</summary>
        public double CornerRadius { get; set; } = 0.003175;
        /// <summary>Pockets smaller than a square of this size (by area) are left solid.</summary>
        public double MinPocket { get; set; } = 0.008;

        public DepthMode Depth { get; set; } = DepthMode.ThroughWall;
        /// <summary>Pocket depth for DepthMode.Blind.</summary>
        public double PocketDepth { get; set; } = 0.003;
        /// <summary>Floor left for DepthMode.LeaveFloor.</summary>
        public double Floor { get; set; } = 0.001;
        /// <summary>Fillet between pocket walls and floor (blind pockets), 0 = none.</summary>
        public double FloorFillet { get; set; } = 0;

        public LightenOptions Clone() => FromJson(ToJson());

        public string ToJson() => new JavaScriptSerializer().Serialize(this);

        public static LightenOptions FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new LightenOptions();
            try { return new JavaScriptSerializer().Deserialize<LightenOptions>(json) ?? new LightenOptions(); }
            catch (ArgumentException) { return new LightenOptions(); }
            catch (InvalidOperationException) { return new LightenOptions(); }
        }

        /// <summary>A problem with the numbers, in words a student understands, or null.</summary>
        public string Validate()
        {
            const double tiny = 1e-5;
            if (Wall < 0) return "Outer wall can't be negative.";
            if (Boss < 0) return "Boss around holes can't be negative.";
            if (Rib < tiny && Pattern != RibPattern.None) return "Ribs need a thickness for the pattern.";
            if (Rib < 0) return "Rib thickness can't be negative.";
            if (Pattern != RibPattern.None && PatternSize <= Rib * 2) return "Pattern cells must be more than twice the rib thickness.";
            if (CornerRadius < 0) return "Corner radius can't be negative.";
            if (Depth == DepthMode.Blind && PocketDepth < tiny) return "Pocket depth must be more than 0.";
            if (Depth == DepthMode.LeaveFloor && Floor < tiny) return "Floor thickness must be more than 0 (or choose a through cut).";
            return null;
        }
    }

    /// <summary>Starting points students can pick from, then tweak.</summary>
    public static class Presets
    {
        public static readonly string[] Names =
        {
            "FRC aluminium plate (1/4\" end mill)",
            "FRC polycarbonate / thin plate",
            "FTC / small plate (1/8\" end mill)",
            "Box tube side (1/4\" end mill)",
            "3D print (honeycomb)",
        };

        public static LightenOptions Get(int i)
        {
            const double inch = 0.0254;
            switch (i)
            {
                case 0: return new LightenOptions { Wall = 0.15 * inch, Boss = 0.1 * inch, Rib = 0.1 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.4 * inch };
                case 1: return new LightenOptions { Wall = 0.2 * inch, Boss = 0.125 * inch, Rib = 0.125 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.5 * inch };
                case 2: return new LightenOptions { Wall = 0.003, Boss = 0.0025, Rib = 0.0025, CornerRadius = 0.0625 * inch, MinPocket = 0.006 };
                case 3: return new LightenOptions { Wall = 0.25 * inch, Boss = 0.125 * inch, Rib = 0.125 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.4 * inch, Pattern = RibPattern.Triangles, PatternSize = 1.5 * inch, Depth = DepthMode.ThroughWall };
                case 4: return new LightenOptions { Wall = 0.003, Boss = 0.003, Rib = 0.0015, CornerRadius = 0.0005, MinPocket = 0.004, Pattern = RibPattern.Hexagons, PatternSize = 0.015, Depth = DepthMode.LeaveFloor, Floor = 0.0012 };
                default: return new LightenOptions();
            }
        }
    }
}
