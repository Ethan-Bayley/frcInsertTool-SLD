using System;
using System.Web.Script.Serialization;

namespace PartLighten.Geometry
{
    /// <summary>Rib pattern laid over the face. Saved as numbers: only ever add new values at the end.</summary>
    public enum RibPattern
    {
        None,
        Triangles,
        Squares,
        Diamonds,
        Hexagons,
        /// <summary>Ribs joining the bossed holes to each other and to the outline's corners (an FRC-style truss).</summary>
        Truss,
    }

    /// <summary>How deep the pockets go. Saved as numbers: only ever add new values at the end.</summary>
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
        /// <summary>Both walls of a tube, each planned from its own holes (each wall is cut through like ThroughWall).</summary>
        BothWalls,
    }

    public static class DepthModes
    {
        /// <summary>True when the pockets go right through the material, so anything they surround would fall out.</summary>
        public static bool IsThrough(this DepthMode d) => d == DepthMode.ThroughWall || d == DepthMode.ThroughAll || d == DepthMode.BothWalls;
    }

    /// <summary>
    /// Every setting of one lighten. Lengths in metres, angles in degrees. Saved as JSON (the last used settings, and
    /// the options string of the API); settings missing from older JSON get the defaults below.
    /// </summary>
    public sealed class LightenOptions
    {
        /// <summary>Solid band left around the outside of the face.</summary>
        public double Wall { get; set; } = 0.004;
        /// <summary>Solid ring left around each hole.</summary>
        public double Boss { get; set; } = 0.003;
        /// <summary>Boss as a fraction of the hole diameter (0 = off): each boss is max(Boss, BossRatio × hole diameter).</summary>
        public double BossRatio { get; set; } = 0;
        /// <summary>Holes bigger than this (equivalent diameter) are treated as cut-outs and get the wall thickness instead.</summary>
        public double BossMaxHole { get; set; } = 0.03;
        /// <summary>Thickness of the sketch ribs (and of pattern ribs when PatternRib is 0).</summary>
        public double Rib { get; set; } = 0.003;

        public RibPattern Pattern { get; set; } = RibPattern.None;
        /// <summary>Pattern cell size: triangle side, square side, hexagon across flats (not used by Truss).</summary>
        public double PatternSize { get; set; } = 0.05;
        /// <summary>Pattern angle, from the face's longest straight edge (so it doesn't depend on how the sketch is oriented).</summary>
        public double PatternAngle { get; set; } = 0;
        /// <summary>Shift of the pattern along the longest straight edge (the pattern is centred on the face at 0).</summary>
        public double PatternOffsetX { get; set; } = 0;
        /// <summary>Shift of the pattern across the longest straight edge, into the face.</summary>
        public double PatternOffsetY { get; set; } = 0;
        /// <summary>Thickness of pattern and truss ribs (0 = the same as Rib).</summary>
        public double PatternRib { get; set; } = 0;

        /// <summary>
        /// Through cuts only: join every island left inside a pocket (a hole's boss no rib reaches, a kept region)
        /// to the frame with a straight rib, so the cut doesn't leave loose rings.
        /// </summary>
        public bool TieIslands { get; set; } = true;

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

        /// <summary>The thickness pattern and truss ribs are actually given.</summary>
        public double PatternRibThickness() => PatternRib > 0 ? PatternRib : Rib;

        /// <summary>The boss left around a hole of this (equivalent) diameter.</summary>
        public double BossFor(double holeDiameter) => Math.Max(Boss, BossRatio * holeDiameter);

        public LightenOptions Clone() => FromJson(ToJson());

        public string ToJson() => new JavaScriptSerializer().Serialize(this);

        public static LightenOptions FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new LightenOptions();
            try { return new JavaScriptSerializer().Deserialize<LightenOptions>(json) ?? new LightenOptions(); }
            catch (ArgumentException) { return new LightenOptions(); }
            catch (InvalidOperationException) { return new LightenOptions(); }
            catch (FormatException) { return new LightenOptions(); }
            catch (OverflowException) { return new LightenOptions(); }
        }

        /// <summary>A problem with the numbers, in words a student understands, or null.</summary>
        public string Validate()
        {
            const double tiny = 1e-5;
            if (!Enum.IsDefined(typeof(RibPattern), Pattern)) return "Unknown rib pattern: pick one from the list.";
            if (!Enum.IsDefined(typeof(DepthMode), Depth)) return "Unknown depth: pick one from the list.";
            if (Wall < 0) return "Outer wall can't be negative.";
            if (Boss < 0) return "Boss around holes can't be negative.";
            if (BossRatio < 0) return "Boss ratio can't be negative.";
            if (Rib < 0) return "Rib thickness can't be negative.";
            if (PatternRib < 0) return "Pattern rib thickness can't be negative.";
            var patRib = PatternRibThickness();
            if (Pattern != RibPattern.None && patRib < tiny) return "Set a rib thickness above 0 (Rib thickness or Pattern rib thickness).";
            if (Pattern != RibPattern.None && Pattern != RibPattern.Truss && PatternSize <= patRib * 2) return "Cell size must be more than twice the pattern rib thickness: make the cells bigger or the ribs thinner.";
            if (KeepMargin < 0) return "Extra margin can't be negative.";
            if (CornerRadius < 0) return "End mill diameter can't be negative.";
            if (MinPocket < 0) return "Smallest pocket can't be negative.";
            if (Depth == DepthMode.Blind && PocketDepth < tiny) return "Pocket depth must be more than 0.";
            if (Depth == DepthMode.LeaveFloor && Floor < tiny) return "Floor thickness must be more than 0 (or choose a through cut).";
            if (FloorFillet < 0) return "Floor fillet can't be negative.";
            return null;
        }
    }

    /// <summary>Starting points students can pick from, then tweak. New presets go at the END (the list index is remembered).</summary>
    public static class Presets
    {
        public static readonly string[] Names =
        {
            "FRC aluminium plate (1/4\" end mill)",
            "FRC polycarbonate / thin plate",
            "FTC / small plate (1/8\" end mill)",
            "Box tube side (1/4\" end mill)",
            "3D print (honeycomb)",
            "FRC truss (connect the holes)",
        };

        public static LightenOptions Get(int i)
        {
            const double inch = 0.0254;
            switch (i)
            {
                case 0: return FrcAluminium();
                case 1: return new LightenOptions { Wall = 0.25 * inch, Boss = 0.15 * inch, BossMaxHole = 1.2 * inch, Rib = 0.2 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.5 * inch };
                case 2: return new LightenOptions { Wall = 0.003, Boss = 0.0025, BossMaxHole = 0.03, Rib = 0.0025, CornerRadius = 0.0625 * inch, MinPocket = 0.006 };
                case 3: return new LightenOptions { Wall = 0.25 * inch, Boss = 0.125 * inch, BossMaxHole = 1.2 * inch, Rib = 0.125 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.4 * inch, Pattern = RibPattern.Triangles, PatternSize = 1.5 * inch, Depth = DepthMode.BothWalls };
                case 4: return new LightenOptions { Wall = 0.003, Boss = 0.003, Rib = 0.0015, CornerRadius = 0.0005, MinPocket = 0.004, Pattern = RibPattern.Hexagons, PatternSize = 0.015, Depth = DepthMode.LeaveFloor, Floor = 0.0012 };
                case 5: { var o = FrcAluminium(); o.Pattern = RibPattern.Truss; return o; }
                default: return new LightenOptions();
            }

            // 1/8" and 1/4" plate on a router with a 1/4" end mill; a 1.125" bearing hole still gets a boss
            LightenOptions FrcAluminium() => new LightenOptions { Wall = 0.15 * inch, Boss = 0.14 * inch, BossMaxHole = 1.2 * inch, Rib = 0.125 * inch, CornerRadius = 0.125 * inch, MinPocket = 0.4 * inch };
        }
    }
}
