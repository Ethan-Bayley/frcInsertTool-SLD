using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PartLighten.Geometry;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace PartLighten.SolidWorks
{
    /// <summary>One face to lighten: the part it's in, and how to get from the picking document's space to the part's.</summary>
    public sealed class LightenTarget
    {
        public ModelDoc2 Part;
        public Face2 Face;              // in the part (not an assembly proxy)
        public Xform ContextToPart = Xform.Identity;
        public string Name => Path.GetFileNameWithoutExtension(Part?.GetPathName() ?? "") is var n && n.Length > 0 ? n : Part?.GetTitle();
    }

    /// <summary>What to cut: rib and keep-solid curves (in the picking document's space) and the settings.</summary>
    public sealed class LightenInputs
    {
        public List<Polyline3> Ribs = new List<Polyline3>();
        public List<Polyline3> Keep = new List<Polyline3>();
        public LightenOptions Options = new LightenOptions();
    }

    public sealed class FacePlan
    {
        public LightenTarget Target;
        public Frame Frame;
        public PlanResult Plan;
        public double Depth;          // how deep the cut goes (for weights), metres
        public double? Thickness;
        public string Problem;
    }

    public sealed class BuildResult
    {
        public int Pockets;
        public double MassBefore, MassAfter;   // kg
        public bool MaterialSet = true;
        public List<string> Messages = new List<string>();
        public List<string> Features = new List<string>();
    }

    /// <summary>Plans and builds lightening cuts in SOLIDWORKS parts.</summary>
    public sealed class LightenBuilder
    {
        readonly ISldWorks _sw;
        public LightenBuilder(ISldWorks sw) { _sw = sw; }

        // ------------------------------------------------------------------ planning (no changes to the model)

        public FacePlan PlanFace(LightenTarget t, LightenInputs inputs, Frame frame = null)
        {
            var fp = new FacePlan { Target = t };
            try
            {
                frame = frame ?? Frame.OfFace(t.Face);
                fp.Frame = frame;
                var outline = SwRead.Outline(t.Face, frame);
                // rib and keep curves come from wherever they were drawn: bring them into this part and flatten
                // them onto this face, so the same sketch fits each part's own outline and holes
                var ribs = inputs.Ribs.Select(r => r.Transformed(t.ContextToPart).ToPlane(frame)).ToList();
                var keepLoops = inputs.Keep.Select(k => k.Transformed(t.ContextToPart).ToPlane(frame)).ToList();
                fp.Plan = Planner.Plan(outline, ribs, keepLoops, inputs.Options);
                fp.Thickness = SwRead.Thickness(t.Face);
                var o = inputs.Options;
                switch (o.Depth)
                {
                    case DepthMode.Blind: fp.Depth = fp.Thickness.HasValue ? Math.Min(o.PocketDepth, fp.Thickness.Value) : o.PocketDepth; break;
                    case DepthMode.LeaveFloor:
                        if (fp.Thickness == null) fp.Problem = "can't tell how thick it is behind this face, so a floor can't be left (use a pocket depth instead)";
                        else if (fp.Thickness.Value - o.Floor < 1e-5) fp.Problem = $"it's only {fp.Thickness.Value * 1000:0.##} mm thick: no room for a {o.Floor * 1000:0.##} mm floor";
                        else fp.Depth = fp.Thickness.Value - o.Floor;
                        break;
                    default: fp.Depth = fp.Thickness ?? 0; break;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                fp.Problem = e.Message;
                Log.Write($"plan {t.Name}: {e}");
            }
            return fp;
        }

        /// <summary>Density of the part's material (kg/m³), and whether a material is actually set.</summary>
        public static double Density(ModelDoc2 part, out bool materialSet)
        {
            materialSet = !string.IsNullOrEmpty(((PartDoc)part).GetMaterialPropertyName2("", out _));
            try { var mp = part.Extension.CreateMassProperty(); return mp != null && mp.Density > 0 ? mp.Density : 1000; }
            catch (COMException) { return 1000; }
        }

        static double Mass(ModelDoc2 part)
        {
            try { var mp = part.Extension.CreateMassProperty(); return mp?.Mass ?? 0; }
            catch (COMException) { return 0; }
        }

        // ------------------------------------------------------------------ building

        /// <summary>
        /// Builds the cut in the target's part: a sketch on the face with the pocket outlines, a cut, a floor fillet
        /// if asked for, all in a folder named "Lighten N". The part must be the active document.
        /// </summary>
        public List<string> Build(LightenTarget t, LightenInputs inputs, BuildResult result, string name)
        {
            var doc = t.Part;
            var o = inputs.Options;
            var created = new List<Feature>();
            doc.ClearSelection2(true);
            if (!((Entity)t.Face).Select4(false, null))
                throw new LightenException($"Couldn't select the face on {t.Name}.");

            var sm = doc.SketchManager;
            sm.InsertSketch(true);
            var sketch = (Sketch)doc.GetActiveSketch2();
            if (sketch == null) throw new LightenException($"Couldn't start a sketch on the face of {t.Name}.");
            FacePlan fp;
            var addToDb = sm.AddToDB; var display = sm.DisplayWhenAdded;
            try
            {
                fp = PlanFace(t, inputs, Frame.OfSketch(sketch));
                if (fp.Problem == null && fp.Plan.Pockets.Count == 0) fp.Problem = "nothing to cut with these settings (the walls, ribs and bosses fill the face)";
                if (fp.Problem == null)
                {
                    sm.AddToDB = true; sm.DisplayWhenAdded = false;
                    foreach (var loop in fp.Plan.Pockets.SelectMany(p => p.Loops)) Draw(sm, loop);
                }
            }
            finally
            {
                sm.AddToDB = addToDb; sm.DisplayWhenAdded = display;
                sm.InsertSketch(true);   // close the sketch
            }
            var sketchFeat = (Feature)sketch;
            if (fp.Problem != null)
            {
                Delete(doc, sketchFeat);
                result.Messages.Add($"{t.Name}: {fp.Problem}.");
                return new List<string>();
            }
            sketchFeat.Name = Unique(doc, name + " sketch");
            created.Add(sketchFeat);

            var cut = Cut(doc, sketchFeat, o, fp);
            if (cut == null)
            {
                Delete(doc, sketchFeat);
                result.Messages.Add($"{t.Name}: SOLIDWORKS couldn't make the cut (the sketch is fine; this is usually a face that isn't flat all the way through).");
                return new List<string>();
            }
            cut.Name = Unique(doc, name);
            created.Add(cut);

            if (o.FloorFillet > 0 && (o.Depth == DepthMode.Blind || o.Depth == DepthMode.LeaveFloor))
            {
                var fillet = FloorFillet(doc, cut, fp.Frame.N, o.FloorFillet);
                if (fillet != null) { fillet.Name = Unique(doc, name + " fillet"); created.Add(fillet); }
                else result.Messages.Add($"{t.Name}: the floor fillet didn't fit (try a smaller radius); pockets were cut without it.");
            }

            Folder(doc, created, name);
            result.Pockets += fp.Plan.Pockets.Count;
            return created.Select(f => f.Name).ToList();
        }

        static void Draw(SketchManager sm, Geometry.Loop loop)
        {
            foreach (var seg in loop.Segs)
            {
                switch (seg)
                {
                    case ArcSeg a when a.IsCircle:
                        sm.CreateCircle(a.Center.X, a.Center.Y, 0, a.Center.X + a.Radius, a.Center.Y, 0);
                        break;
                    case ArcSeg a:
                        sm.CreateArc(a.Center.X, a.Center.Y, 0, a.Start.X, a.Start.Y, 0, a.End.X, a.End.Y, 0, (short)(a.Ccw ? 1 : -1));
                        break;
                    default:
                        sm.CreateLine(seg.Start.X, seg.Start.Y, 0, seg.End.X, seg.End.Y, 0);
                        break;
                }
            }
        }

        Feature Cut(ModelDoc2 doc, Feature sketch, LightenOptions o, FacePlan fp)
        {
            int end; double depth = 0;
            switch (o.Depth)
            {
                case DepthMode.ThroughAll: end = (int)swEndConditions_e.swEndCondThroughAll; break;
                case DepthMode.Blind: end = (int)swEndConditions_e.swEndCondBlind; depth = fp.Depth; break;
                case DepthMode.LeaveFloor: end = (int)swEndConditions_e.swEndCondBlind; depth = fp.Depth; break;
                default:
                    // "up to next" needs something behind the face; a lone plate just goes through all
                    end = (int)swEndConditions_e.swEndCondThroughNext; break;
            }
            foreach (var flip in new[] { false, true })
            {
                doc.ClearSelection2(true);
                sketch.Select2(false, 0);
                var f = doc.FeatureManager.FeatureCut4(true, false, flip, end, 0, depth, 0, false, false, false, false, 0, 0,
                    false, false, false, false, false, true, true, true, true, false,
                    (int)swStartConditions_e.swStartSketchPlane, 0, false, false);
                if (f != null) return f;
                if (end == (int)swEndConditions_e.swEndCondThroughNext)
                {
                    doc.ClearSelection2(true);
                    sketch.Select2(false, 0);
                    f = doc.FeatureManager.FeatureCut4(true, false, flip, (int)swEndConditions_e.swEndCondThroughAll, 0, 0, 0, false, false, false, false, 0, 0,
                        false, false, false, false, false, true, true, true, true, false,
                        (int)swStartConditions_e.swStartSketchPlane, 0, false, false);
                    if (f != null) return f;
                }
            }
            return null;
        }

        /// <summary>Rounds the edges where pocket walls meet pocket floors.</summary>
        static Feature FloorFillet(ModelDoc2 doc, Feature cut, V3 normal, double radius)
        {
            doc.ClearSelection2(true);
            var any = false;
            foreach (Face2 f in (object[])cut.GetFaces() ?? new object[0])
            {
                var p = Frame.PlaneOf(f);
                if (p == null || Math.Abs(p.Normal.Dot(normal)) < 0.9999) continue;   // a floor faces the same way as the face
                foreach (Edge e in (object[])f.GetEdges() ?? new object[0])
                    any |= ((Entity)e).Select4(true, null);
            }
            if (!any) return null;
            var feat = (Feature)doc.FeatureManager.FeatureFillet3(
                (int)(swFeatureFilletOptions_e.swFeatureFilletPropagate | swFeatureFilletOptions_e.swFeatureFilletUniformRadius),
                radius, 0, 0, (int)swFeatureFilletType_e.swFeatureFilletType_Simple, 0, 0, null, null, null, null, null, null, null);
            doc.ClearSelection2(true);
            return feat;
        }

        static void Folder(ModelDoc2 doc, List<Feature> feats, string name)
        {
            if (feats.Count < 2) return;
            doc.ClearSelection2(true);
            foreach (var f in feats) f.Select2(true, 0);
            var folder = doc.FeatureManager.InsertFeatureTreeFolder2((int)swFeatureTreeFolderType_e.swFeatureTreeFolder_Containing);
            if (folder != null) folder.Name = Unique(doc, name + " (lighten)");
            doc.ClearSelection2(true);
        }

        public static void Delete(ModelDoc2 doc, Feature f)
        {
            if (f == null) return;
            doc.ClearSelection2(true);
            f.Select2(false, 0);
            doc.Extension.DeleteSelection2((int)(swDeleteSelectionOptions_e.swDelete_Absorbed | swDeleteSelectionOptions_e.swDelete_Children));
            doc.ClearSelection2(true);
        }

        /// <summary>"Lighten 1", "Lighten 2", … whichever isn't taken yet in this part.</summary>
        public static string NextName(ModelDoc2 doc)
        {
            for (var i = 1; ; i++)
                if (((PartDoc)doc).FeatureByName($"Lighten {i}") == null && ((PartDoc)doc).FeatureByName($"Lighten {i} (lighten)") == null)
                    return $"Lighten {i}";
        }

        static string Unique(ModelDoc2 doc, string name)
        {
            var n = name;
            for (var i = 2; ((PartDoc)doc).FeatureByName(n) != null; i++) n = $"{name} ({i})";
            return n;
        }

        public static double PartMass(ModelDoc2 part) => Mass(part);
    }

    public sealed class LightenException : Exception
    {
        public LightenException(string message) : base(message) { }
    }

    static class Log
    {
        static string Path => System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "PartLighten", "partlighten.log");
        public static void Write(string msg)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{System.Environment.NewLine}");
            }
            catch { /* logging must never break the add-in */ }
        }
    }
}
