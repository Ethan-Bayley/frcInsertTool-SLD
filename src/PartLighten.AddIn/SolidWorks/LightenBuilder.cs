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
        /// <summary>Earlier Lighten runs on this face (they're replaced).</summary>
        public List<StoredLighten> Earlier = new List<StoredLighten>();
        public string Name => Path.GetFileNameWithoutExtension(Part?.GetPathName() ?? "") is var n && n.Length > 0 ? n : Part?.GetTitle();
    }

    /// <summary>What to cut: rib and keep-solid curves (in the picking document's space) and the settings.</summary>
    public sealed class LightenInputs
    {
        public List<Polyline3> Ribs = new List<Polyline3>();
        public List<Polyline3> Keep = new List<Polyline3>();
        public LightenOptions Options = new LightenOptions();
        /// <summary>When nothing new is picked, reuse the ribs and keep regions an earlier Lighten of the face used.</summary>
        public bool ReuseEarlierCurves = true;
    }

    public sealed class FacePlan
    {
        public LightenTarget Target;
        public Frame Frame;
        public PlanResult Plan;
        public double Depth;          // how deep the cut goes (for weights), metres
        public (double Min, double Max)? Thickness;
        public List<Polyline> Ribs, Keep;   // in the frame, as planned (stored with the result)
        public string Problem;
    }

    public sealed class BuildResult
    {
        public int Pockets, Parts, Replaced;
        public double MassBefore, MassAfter;   // kg
        public bool MaterialSet = true;
        public bool Inches;
        public List<string> Messages = new List<string>();
        public List<string> Features = new List<string>();
    }

    /// <summary>Plans and builds lightening cuts in SOLIDWORKS parts.</summary>
    public sealed class LightenBuilder
    {
        readonly ISldWorks _sw;
        public LightenBuilder(ISldWorks sw) { _sw = sw; }

        // ------------------------------------------------------------------ planning (no changes to the model)

        /// <summary>
        /// Plans the pockets of one face, always in the face's own frame (the preview and the final cut use the same
        /// plan). The face is read as it was before any earlier Lighten that's being replaced.
        /// </summary>
        public FacePlan PlanFace(LightenTarget t, LightenInputs inputs)
        {
            var fp = new FacePlan { Target = t };
            try
            {
                var frame = Frame.OfFace(t.Face);
                fp.Frame = frame;
                var cutFaces = t.Earlier.SelectMany(e => e.CutFaces(t.Part)).ToList();
                var outline = SwRead.Outline(t.Face, frame, null, cutFaces);
                // rib and keep curves come from wherever they were drawn: bring them into this part and flatten
                // them onto this face, so the same sketch fits each part's own outline and holes
                fp.Ribs = inputs.Ribs.Select(r => r.Transformed(t.ContextToPart).ToPlane(frame)).ToList();
                fp.Keep = inputs.Keep.Select(k => k.Transformed(t.ContextToPart).ToPlane(frame)).ToList();
                var earlier = t.Earlier.LastOrDefault();
                if (inputs.ReuseEarlierCurves && earlier != null)
                {
                    if (fp.Ribs.Count == 0) fp.Ribs = earlier.RibsIn(frame);
                    if (fp.Keep.Count == 0) fp.Keep = earlier.KeepIn(frame);
                }
                var o = inputs.Options;
                fp.Plan = Planner.Plan(outline, fp.Ribs, fp.Keep, o);
                // measure the thickness straight behind the pockets (stepped parts, L brackets, ribbed prints)
                var samples = fp.Plan.Pockets.Select(pk => SwRead.InteriorPoint(pk.Outer.Polygon)).Where(q => q.HasValue).Select(q => frame.ToModel(q.Value)).Take(60).ToList();
                fp.Thickness = SwRead.Thickness(t.Face, samples);
                var mm = Units.Of(t.Part);
                switch (o.Depth)
                {
                    case DepthMode.Blind: fp.Depth = fp.Thickness.HasValue ? Math.Min(o.PocketDepth, fp.Thickness.Value.Max) : o.PocketDepth; break;
                    case DepthMode.LeaveFloor:
                        if (fp.Thickness == null) fp.Problem = "can't tell how thick it is behind this face, so a floor can't be left (use a pocket depth instead)";
                        else if (fp.Thickness.Value.Min - o.Floor < 1e-5) fp.Problem = $"it's only {mm.Len(fp.Thickness.Value.Min)} thick there: no room for a {mm.Len(o.Floor)} floor";
                        else fp.Depth = fp.Thickness.Value.Min - o.Floor;
                        break;
                    case DepthMode.ThroughAll: fp.Depth = Extent(t.Face, frame.N) ?? fp.Thickness?.Max ?? 0; break;
                    default: fp.Depth = fp.Thickness?.Max ?? 0; break;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                fp.Problem = e.Message;
                Log.Write($"plan {t.Name}: {e}");
            }
            return fp;
        }

        /// <summary>How far the face's body reaches behind the face (for "through all" weights).</summary>
        static double? Extent(Face2 face, V3 n)
        {
            try
            {
                var body = (Body2)face.GetBody();
                var plane = Frame.PlaneOf(face);
                body.GetExtremePoint(-n.X, -n.Y, -n.Z, out var x, out var y, out var z);
                var d = (plane.Point - new V3(x, y, z)).Dot(n);
                return d > 1e-6 ? d : (double?)null;
            }
            catch (COMException) { return null; }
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

        public static double PartMass(ModelDoc2 part) => Mass(part);

        // ------------------------------------------------------------------ building

        /// <summary>
        /// Builds the cut in the target's part: a sketch on the face with the pocket outlines, a cut, a floor fillet
        /// if asked for, all in a folder named "Lighten N", with the settings stored in the part so a later run on the
        /// same face replaces it. Earlier Lighten runs on the face are removed first. The part must be the active document.
        /// </summary>
        public List<string> Build(LightenTarget t, LightenInputs inputs, BuildResult result)
        {
            var doc = t.Part;
            var o = inputs.Options;
            var mm = Units.Of(doc);

            // replace earlier runs on this face: plan from the face as it was, then delete them and find the face again
            if (t.Earlier.Count > 0)
            {
                var before = PlanFace(t, inputs);
                if (before.Problem != null) { result.Messages.Add($"{t.Name}: {before.Problem}."); return new List<string>(); }
                var plane = Frame.PlaneOf(t.Face);
                foreach (var e in t.Earlier) { e.Remove(doc); result.Replaced++; }
                doc.EditRebuild3();
                t.Face = FaceOnPlane(doc, plane) ?? throw new LightenException($"Couldn't find the face again on {t.Name} after removing the earlier Lighten.");
                // the earlier curves were read from the store before it was removed
                inputs = new LightenInputs { Options = o, Ribs = inputs.Ribs, Keep = inputs.Keep, ReuseEarlierCurves = false };
                var plan2 = new LightenTarget { Part = t.Part, Face = t.Face, ContextToPart = t.ContextToPart, Earlier = new List<StoredLighten>() };
                return BuildPlanned(plan2, inputs, result, Retarget(before, plan2), mm);
            }
            var fp = PlanFace(t, inputs);
            return BuildPlanned(t, inputs, result, fp, mm);
        }

        /// <summary>The same plan, re-measured on the face found again (same plane, so the 2D plan still fits).</summary>
        FacePlan Retarget(FacePlan fp, LightenTarget t)
        {
            var frame = Frame.OfFace(t.Face);
            var samples = fp.Plan.Pockets.Select(pk => SwRead.InteriorPoint(pk.Outer.Polygon)).Where(q => q.HasValue).Select(q => fp.Frame.ToModel(q.Value)).Take(60).ToList();
            return new FacePlan { Target = t, Frame = fp.Frame, Plan = fp.Plan, Depth = fp.Depth, Thickness = SwRead.Thickness(t.Face, samples) ?? fp.Thickness, Ribs = fp.Ribs, Keep = fp.Keep };
        }

        List<string> BuildPlanned(LightenTarget t, LightenInputs inputs, BuildResult result, FacePlan fp, Units mm)
        {
            var doc = t.Part;
            var o = inputs.Options;
            var name = NextName(doc);
            if (fp.Problem == null && fp.Plan.Pockets.Count == 0) fp.Problem = "nothing to cut with these settings (the walls, ribs and bosses fill the face)";
            if (fp.Problem != null) { result.Messages.Add($"{t.Name}: {fp.Problem}."); return new List<string>(); }

            var created = new List<Feature>();
            doc.ClearSelection2(true);
            if (!((Entity)t.Face).Select4(false, null))
                throw new LightenException($"Couldn't select the face on {t.Name}.");
            var sm = doc.SketchManager;
            sm.InsertSketch(true);
            var sketch = (Sketch)doc.GetActiveSketch2();
            if (sketch == null) throw new LightenException($"Couldn't start a sketch on the face of {t.Name}.");
            var addToDb = sm.AddToDB; var display = sm.DisplayWhenAdded;
            Frame skFrame;
            try
            {
                skFrame = Frame.OfSketch(sketch);
                sm.AddToDB = true; sm.DisplayWhenAdded = false;
                // the plan is in the face's frame: draw it in the sketch's own coordinates
                var mirror = skFrame.N.Dot(fp.Frame.N) < 0;
                P2 Map(P2 q) => skFrame.ToPlane(fp.Frame.ToModel(q));
                foreach (var loop in fp.Plan.Pockets.SelectMany(pk => pk.Loops)) Draw(sm, loop, Map, mirror);
            }
            finally
            {
                sm.AddToDB = addToDb; sm.DisplayWhenAdded = display;
                sm.InsertSketch(true);   // close the sketch
            }
            var sketchFeat = (Feature)sketch;
            sketchFeat.Name = Unique(doc, name + " sketch");
            created.Add(sketchFeat);

            var massBefore = Mass(doc);
            var cut = Cut(doc, sketchFeat, o, fp, skFrame, massBefore, out var note);
            if (cut == null)
            {
                Delete(doc, sketchFeat);
                result.Messages.Add($"{t.Name}: SOLIDWORKS couldn't make the cut (usually the face isn't flat all the way through, or the sketch crosses an edge).");
                return new List<string>();
            }
            if (note != null) result.Messages.Add($"{t.Name}: {note}");
            cut.Name = Unique(doc, name + " cut");
            created.Add(cut);

            if (o.FloorFillet > 0 && (o.Depth == DepthMode.Blind || o.Depth == DepthMode.LeaveFloor))
            {
                var fillet = FloorFillet(doc, cut, fp.Frame.N, o.FloorFillet);
                if (fillet != null) { fillet.Name = Unique(doc, name + " fillet"); created.Add(fillet); }
                else result.Messages.Add($"{t.Name}: the {mm.Len(o.FloorFillet)} floor fillet didn't fit (try a smaller radius); pockets were cut without it.");
            }

            var folder = Folder(doc, created, name);
            StoredLighten.Save(doc, folder?.Name ?? name, created.Select(f => f.Name).ToList(), Frame.PlaneOf(t.Face) ?? new Frame.PlaneInfo { Point = fp.Frame.Origin, Normal = fp.Frame.N }, fp, o);
            result.Pockets += fp.Plan.Pockets.Count;
            if (fp.Plan.Notes.Count > 0) result.Messages.AddRange(fp.Plan.Notes.Select(n => $"{t.Name}: {n}"));
            return created.Select(f => f.Name).ToList();
        }

        /// <summary>The biggest flat face of the part on this plane, facing the same way.</summary>
        static Face2 FaceOnPlane(ModelDoc2 part, Frame.PlaneInfo plane) =>
            ((object[])((PartDoc)part).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0]).Cast<Body2>()
                .SelectMany(b => ((object[])b.GetFaces() ?? new object[0]).Cast<Face2>())
                .Where(f => Frame.PlaneOf(f) is var p && p != null && p.Normal.Dot(plane.Normal) > 0.999999 && Math.Abs((p.Point - plane.Point).Dot(plane.Normal)) < 1e-8)
                .OrderByDescending(f => f.GetArea()).FirstOrDefault();

        static void Draw(SketchManager sm, Geometry.Loop loop, Func<P2, P2> map, bool mirror)
        {
            foreach (var seg in loop.Segs)
            {
                switch (seg)
                {
                    case ArcSeg a when a.IsCircle:
                    {
                        var c = map(a.Center);
                        sm.CreateCircleByRadius(c.X, c.Y, 0, a.Radius);
                        break;
                    }
                    case ArcSeg a:
                    {
                        var c = map(a.Center); var p0 = map(a.Start); var p1 = map(a.End);
                        sm.CreateArc(c.X, c.Y, 0, p0.X, p0.Y, 0, p1.X, p1.Y, 0, (short)((a.Ccw != mirror) ? 1 : -1));
                        break;
                    }
                    default:
                    {
                        var p0 = map(seg.Start); var p1 = map(seg.End);
                        sm.CreateLine(p0.X, p0.Y, 0, p1.X, p1.Y, 0);
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// The cut, into the material. "This wall" goes up to the next face (or, if SOLIDWORKS won't, exactly the
        /// measured thickness); it never quietly turns into "through all". The direction comes from the face's outward
        /// normal; the part must get lighter, otherwise the other direction is tried.
        /// </summary>
        Feature Cut(ModelDoc2 doc, Feature sketch, LightenOptions o, FacePlan fp, Frame skFrame, double massBefore, out string note)
        {
            note = null;
            var attempts = new List<(int End, double Depth)>();
            switch (o.Depth)
            {
                case DepthMode.ThroughAll: attempts.Add(((int)swEndConditions_e.swEndCondThroughAll, 0)); break;
                case DepthMode.Blind:
                case DepthMode.LeaveFloor: attempts.Add(((int)swEndConditions_e.swEndCondBlind, fp.Depth)); break;
                default:
                    attempts.Add(((int)swEndConditions_e.swEndCondThroughNext, 0));
                    if (fp.Thickness.HasValue) attempts.Add(((int)swEndConditions_e.swEndCondBlind, fp.Thickness.Value.Max + 1e-6));
                    break;
            }
            // a cut goes against the sketch normal unless flipped; the material is behind the face's outward normal
            var intoMaterial = skFrame.N.Dot(fp.Frame.N) > 0 ? false : true;
            foreach (var (end, depth) in attempts)
                foreach (var flip in new[] { intoMaterial, !intoMaterial })
                {
                    doc.ClearSelection2(true);
                    sketch.Select2(false, 0);
                    var f = doc.FeatureManager.FeatureCut4(true, false, flip, end, 0, depth, 0, false, false, false, false, 0, 0,
                        false, false, false, false, false, true, true, true, true, false,
                        (int)swStartConditions_e.swStartSketchPlane, 0, false, false);
                    if (f == null) continue;
                    doc.EditRebuild3();
                    var after = Mass(doc);
                    if (massBefore <= 0 || after < massBefore - 1e-9)
                    {
                        if (flip != intoMaterial) Log.Write($"cut went the other way than expected (sketch normal {skFrame.N.Dot(fp.Frame.N):0.#})");
                        if (end == (int)swEndConditions_e.swEndCondBlind && o.Depth != DepthMode.Blind && o.Depth != DepthMode.LeaveFloor)
                            note = "cut to the measured thickness (SOLIDWORKS couldn't cut 'up to next' here).";
                        return f;
                    }
                    Log.Write($"cut ({end}, flip {flip}) removed nothing: trying again");
                    Delete(doc, f, children: false);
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

        static Feature Folder(ModelDoc2 doc, List<Feature> feats, string name)
        {
            doc.ClearSelection2(true);
            foreach (var f in feats) f.Select2(true, 0);
            var folder = doc.FeatureManager.InsertFeatureTreeFolder2((int)swFeatureTreeFolderType_e.swFeatureTreeFolder_Containing);
            if (folder != null) folder.Name = Unique(doc, name);
            doc.ClearSelection2(true);
            return folder;
        }

        public static void Delete(ModelDoc2 doc, Feature f, bool children = true)
        {
            if (f == null) return;
            doc.ClearSelection2(true);
            f.Select2(false, 0);
            doc.Extension.DeleteSelection2((int)(children ? swDeleteSelectionOptions_e.swDelete_Absorbed | swDeleteSelectionOptions_e.swDelete_Children : swDeleteSelectionOptions_e.swDelete_Absorbed));
            doc.ClearSelection2(true);
        }

        /// <summary>"Lighten 1", "Lighten 2", … whichever isn't taken yet in this part.</summary>
        public static string NextName(ModelDoc2 doc)
        {
            for (var i = 1; ; i++)
                if (((PartDoc)doc).FeatureByName($"Lighten {i}") == null && ((PartDoc)doc).FeatureByName($"Lighten {i} cut") == null &&
                    ((PartDoc)doc).FeatureByName($"Lighten {i} (lighten)") == null)
                    return $"Lighten {i}";
        }

        static string Unique(ModelDoc2 doc, string name)
        {
            var n = name;
            for (var i = 2; ((PartDoc)doc).FeatureByName(n) != null; i++) n = $"{name} ({i})";
            return n;
        }
    }

    /// <summary>Lengths in the document's own units, for messages.</summary>
    public sealed class Units
    {
        public bool Inches;
        public static Units Of(ModelDoc2 doc)
        {
            try
            {
                var u = doc.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swUnitsLinear);
                return new Units { Inches = u == (int)swLengthUnit_e.swINCHES || u == (int)swLengthUnit_e.swFEET || u == (int)swLengthUnit_e.swFEETINCHES };
            }
            catch (COMException) { return new Units(); }
        }
        public string Len(double m) => Inches ? $"{m / 0.0254:0.###} in" : $"{m * 1000:0.##} mm";
        public string Mass(double kg) => Inches ? $"{kg / 0.45359237:0.00} lb ({kg * 1000:0} g)" : (kg >= 1 ? $"{kg:0.00} kg ({kg / 0.45359237:0.00} lb)" : $"{kg * 1000:0} g ({kg / 0.45359237:0.00} lb)");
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
