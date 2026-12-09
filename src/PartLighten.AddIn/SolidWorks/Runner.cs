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
    /// <summary>Builds the cuts for every picked face, part by part, and reports the weight saved.</summary>
    public static class Runner
    {
        public static BuildResult Run(ISldWorks sw, ModelDoc2 active, LightenBuilder builder, List<PickedTarget> targets, LightenInputs inputs)
        {
            var result = new BuildResult { Inches = Units.Of(active).Inches };
            var isAsm = active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            var activeTitle = active.GetTitle();
            // parts only loaded inside the assembly get a window while they're cut: close those again afterwards
            var hadWindow = new HashSet<string>(Documents(sw).Where(d => d.Visible).Select(d => d.GetTitle()), StringComparer.OrdinalIgnoreCase);
            var opened = new List<string>();
            foreach (var group in targets.GroupBy(t => t.Target.Part))
            {
                var part = group.Key;
                var partName = group.First().Target.Name;
                try
                {
                    if (part.IsOpenedReadOnly())
                    {
                        result.Messages.Add($"{partName} is open read-only (a library part, open somewhere else, or no permission to change it): it wasn't cut. Save a copy of it first.");
                        continue;
                    }
                    if (isAsm)
                    {
                        if (!Activate(sw, part)) { result.Messages.Add($"{partName}: couldn't open it to cut (is it saved?)."); continue; }
                        if (!hadWindow.Contains(part.GetTitle())) opened.Add(part.GetTitle());
                    }
                    var before = LightenBuilder.PartMass(part);
                    LightenBuilder.Density(part, out var mat);
                    result.MaterialSet &= mat;
                    // everything done to this part is one Undo step
                    part.Extension.StartRecordingUndoObject();
                    var made = new List<string>();
                    try
                    {
                        foreach (var pt in group) made.AddRange(builder.Build(pt.Target, inputs, result));
                        part.EditRebuild3();
                    }
                    finally { part.Extension.FinishRecordingUndoObject2("Part Lighten", false); }
                    var after = LightenBuilder.PartMass(part);
                    result.MassBefore += before; result.MassAfter += after;
                    result.Features.AddRange(made);
                    if (made.Count > 0) result.Parts++;
                }
                catch (Exception e) when (e is LightenException || e is COMException || e is InvalidOperationException)
                {
                    result.Messages.Add($"{partName}: {e.Message}");
                    Log.Write($"build {partName}: {e}");
                }
            }
            if (isAsm)
            {
                var errors = 0;
                foreach (var title in opened)
                    try { sw.CloseDoc(title); } catch (COMException e) { Log.Write($"close {title}: {e.Message}"); }
                sw.ActivateDoc3(activeTitle, false, (int)swRebuildOnActivation_e.swRebuildActiveDoc, ref errors);
                active.EditRebuild3();
            }
            active.GraphicsRedraw2();
            return result;
        }

        static IEnumerable<ModelDoc2> Documents(ISldWorks sw) => ((object[])sw.GetDocuments() ?? new object[0]).Cast<ModelDoc2>();

        static bool Activate(ISldWorks sw, ModelDoc2 part)
        {
            var errors = 0;
            var title = part.GetTitle();
            var doc = sw.ActivateDoc3(title, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
            if (doc == null && !string.IsNullOrEmpty(part.GetPathName()))
                doc = sw.ActivateDoc3(Path.GetFileName(part.GetPathName()), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
            return doc != null;
        }

        public static string Describe(BuildResult r)
        {
            var u = new Units { Inches = r.Inches };
            var lines = new List<string>();
            if (r.Pockets > 0)
            {
                var saved = r.MassBefore - r.MassAfter;
                var line = $"Cut {r.Pockets} pocket{(r.Pockets == 1 ? "" : "s")}" + (r.Parts > 1 ? $" in {r.Parts} parts" : "");
                if (saved > 0.00005) line += $", saving {u.Mass(saved)}, {saved / r.MassBefore:P0} of the weight";
                lines.Add(line + ".");
                if (r.Replaced > 0) lines.Add($"Replaced the earlier Lighten on {r.Replaced} face{(r.Replaced == 1 ? "" : "s")}.");
                if (!r.MaterialSet) lines.Add("No material set on some parts, so the weights assume 1000 kg/m³ (set one, e.g. 6061 Alloy).");
                lines.Add("To change it, run Part Lighten on the same face again: it starts from these settings and replaces it. To remove it, delete its 'Lighten' folder (or Undo in the part).");
            }
            else lines.Add("Nothing was cut. Try a thinner wall, smaller bosses, a smaller end mill or a smaller 'Smallest pocket'.");
            lines.AddRange(r.Messages.Distinct());
            return string.Join("\n", lines);
        }
    }

    /// <summary>Shows the pockets as temporary red solids while the panel is open (nothing is added to the part).</summary>
    public sealed class Preview
    {
        readonly ISldWorks _sw;
        readonly List<(Body2 Body, object Where)> _bodies = new List<(Body2, object)>();
        public Preview(ISldWorks sw) { _sw = sw; }

        public void Clear()
        {
            foreach (var (b, where) in _bodies)
                try { b.Hide(where); } catch (COMException) { try { b.Hide(null); } catch (COMException) { } }
            _bodies.Clear();
        }

        public void Show(PickedTarget pt, FacePlan plan)
        {
            if (plan.Plan == null || plan.Plan.Pockets.Count == 0) return;
            var modeler = (Modeler)_sw.GetModeler();
            var math = (MathUtility)_sw.GetMathUtility();
            var f = plan.Frame;
            var depth = plan.Depth > 0 ? plan.Depth : 0.002;   // unknown thickness: show a thin slab
            if (_bodies.Count > 3000) return;                   // enough to see it; keeps a huge pattern responsive
            var dir = (MathVector)math.CreateVector((f.N * -1).ToArray());
            object where = (object)pt.Component ?? pt.Target.Part;
            const int red = 0x2020E0;   // COLORREF is 0x00BBGGRR
            Log.Write($"preview: {plan.Plan.Pockets.Count} pocket(s)");
            foreach (var pocket in plan.Plan.Pockets)
            {
                try
                {
                    var sheet = Sheet(modeler, f, pocket);
                    if (sheet == null) continue;
                    var solid = modeler.CreateExtrudedBody(sheet, dir, depth);
                    var body = solid ?? sheet;
                    body.Display3(where, red, (int)swTempBodySelectOptions_e.swTempBodySelectOptionNone);
                    _bodies.Add((body, where));
                }
                catch (COMException e) { Log.Write("preview body: " + e.Message); }
            }
        }

        /// <summary>A flat sheet in the shape of the pocket outline (islands left out: it's only a preview).</summary>
        static Body2 Sheet(Modeler modeler, Frame f, Pocket pocket)
        {
            var curves = new List<Curve>();
            foreach (var seg in pocket.Outer.Segs)
            {
                var a = f.ToModel(seg.Start); var b = f.ToModel(seg.End);
                if (seg is ArcSeg arc)
                {
                    var c = f.ToModel(arc.Center);
                    var axis = arc.Ccw ? f.N : f.N * -1;
                    if (arc.IsCircle)
                    {
                        // two halves: a closed arc on its own isn't accepted as a trim loop
                        var opp = f.ToModel(arc.Center + (arc.Center - arc.Start));
                        curves.Add((Curve)modeler.CreateArc(c.ToArray(), axis.ToArray(), arc.Radius, a.ToArray(), opp.ToArray()));
                        curves.Add((Curve)modeler.CreateArc(c.ToArray(), axis.ToArray(), arc.Radius, opp.ToArray(), a.ToArray()));
                    }
                    else curves.Add((Curve)modeler.CreateArc(c.ToArray(), axis.ToArray(), arc.Radius, a.ToArray(), b.ToArray()));
                }
                else
                {
                    if ((b - a).Length < 1e-7) continue;   // a zero-length line would give SOLIDWORKS a NaN direction
                    var line = (Curve)modeler.CreateLine(a.ToArray(), (b - a).Unit.ToArray());
                    curves.Add(line.CreateTrimmedCurve2(a.X, a.Y, a.Z, b.X, b.Y, b.Z));
                }
            }
            if (curves.Any(c => c == null)) return null;
            var surf = (Surface)modeler.CreatePlanarSurface2(f.Origin.ToArray(), f.N.ToArray(), f.U.ToArray());
            return (Body2)surf.CreateTrimmedSheet4(curves.ToArray(), true);
        }
    }

    public static class Help
    {
        public const string Text =
@"Part Lighten cuts lightening pockets into flat faces. It leaves an outer wall, a boss around each hole,
and ribs.

1. Faces: pick the flat faces to lighten. You can also pick a whole body, or several parts in an
   assembly. Each part gets pockets that fit its own outline and holes, even if they differ a little.
   In a part with nothing picked, the biggest flat face is used.
2. Rib sketch (optional): every line, arc and spline in the sketch becomes a rib. Draw it parallel
   to the face (on the face or on a parallel plane); it is projected onto each face.
3. Rib pattern (optional): triangles, squares, diamonds or hexagons, or Truss, which joins the holes
   to each other and to the corners (the classic FRC look).
4. Keep solid (optional): closed shapes in a sketch stay solid, with no pocket and no wall around
   them. Use them for motor mounts, bearing seats and sensor pads.
5. Sizes: outer wall, boss around holes, rib, and the end mill (pockets too narrow for it stay solid).
6. Depth: through this wall, both walls of a tube (each planned from its own holes), through
   everything, a set depth, or leave a floor.

The pockets show in red while you change settings, with the weight saved. A hole that no rib reaches
is tied to the frame with a short rib, so a through cut never leaves a loose ring.
OK makes a sketch and a cut in each part, in a folder called 'Lighten N'.
To change it, run Part Lighten on the same face again: it starts from the saved settings, ribs and
keep regions, and replaces the old cut. To remove it, delete the folder or use Undo in that part.";

        public static void Show(ISldWorks sw = null)
        {
            var asm = typeof(Help).Assembly;
            var text = Text + $"\n\nVersion {asm.GetName().Version}  ({asm.Location})";
            System.Windows.Forms.IWin32Window owner = null;
            try { if (sw != null) owner = new Owner((IntPtr)((global::SolidWorks.Interop.sldworks.Frame)sw.Frame()).GetHWndx64()); } catch (COMException) { }
            System.Windows.Forms.MessageBox.Show(owner, text, "Part Lighten", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
        }

        sealed class Owner : System.Windows.Forms.IWin32Window { public Owner(IntPtr h) { Handle = h; } public IntPtr Handle { get; } }
    }
}
