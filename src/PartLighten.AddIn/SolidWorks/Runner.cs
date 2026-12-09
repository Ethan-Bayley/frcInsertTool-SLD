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
            var result = new BuildResult();
            var isAsm = active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            var activeTitle = active.GetTitle();
            // one name per run in each part ("Lighten 2" in a part that already has one)
            foreach (var group in targets.GroupBy(t => t.Target.Part))
            {
                var part = group.Key;
                var partName = group.First().Target.Name;
                try
                {
                    if (isAsm && !Activate(sw, part)) { result.Messages.Add($"{partName}: couldn't open it to cut (is it saved?)."); continue; }
                    var before = LightenBuilder.PartMass(part);
                    LightenBuilder.Density(part, out var mat);
                    result.MaterialSet &= mat;
                    var name = LightenBuilder.NextName(part);
                    var made = new List<string>();
                    var i = 0;
                    foreach (var pt in group)
                        made.AddRange(builder.Build(pt.Target, inputs, result, group.Count() > 1 && i++ > 0 ? $"{name}.{i}" : name));
                    part.EditRebuild3();
                    var after = LightenBuilder.PartMass(part);
                    result.MassBefore += before; result.MassAfter += after;
                    result.Features.AddRange(made);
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
                sw.ActivateDoc3(activeTitle, false, (int)swRebuildOnActivation_e.swRebuildActiveDoc, ref errors);
                active.EditRebuild3();
            }
            active.GraphicsRedraw2();
            return result;
        }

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
            var lines = new List<string>();
            if (r.Pockets > 0)
            {
                var saved = (r.MassBefore - r.MassAfter) * 1000;
                var line = $"Cut {r.Pockets} pocket{(r.Pockets == 1 ? "" : "s")}";
                if (saved > 0.05) line += $", saving {saved:0} g ({saved / 453.592:0.00} lb, {saved / (r.MassBefore * 1000):P0})";
                lines.Add(line + ".");
                if (!r.MaterialSet) lines.Add("No material set on some parts, so the weights assume 1000 kg/m³.");
                lines.Add("Change it later: right-click the Lighten folder's sketch to edit, or delete the folder to undo. Ctrl+Z works too.");
            }
            else lines.Add("Nothing was cut.");
            lines.AddRange(r.Messages);
            return string.Join("\n", lines);
        }
    }

    /// <summary>Shows the pockets as temporary red solids while the panel is open (nothing is added to the part).</summary>
    public sealed class Preview
    {
        readonly ISldWorks _sw;
        readonly List<Body2> _bodies = new List<Body2>();
        public Preview(ISldWorks sw) { _sw = sw; }

        public void Clear()
        {
            foreach (var b in _bodies)
                try { b.Hide(null); } catch (COMException) { }
            _bodies.Clear();
        }

        public void Show(PickedTarget pt, FacePlan plan)
        {
            if (plan.Plan == null || plan.Plan.Pockets.Count == 0) return;
            var modeler = (Modeler)_sw.GetModeler();
            var math = (MathUtility)_sw.GetMathUtility();
            var f = plan.Frame;
            var depth = plan.Depth > 0 ? plan.Depth : 0.002;   // unknown thickness: show a thin slab
            var dir = (MathVector)math.CreateVector((f.N * -1).ToArray());
            object where = (object)pt.Component ?? pt.Target.Part;
            const int red = 0x2020E0;   // COLORREF is 0x00BBGGRR
            foreach (var pocket in plan.Plan.Pockets)
            {
                try
                {
                    var sheet = Sheet(modeler, f, pocket);
                    if (sheet == null) continue;
                    var solid = modeler.CreateExtrudedBody(sheet, dir, depth);
                    var body = solid ?? sheet;
                    body.Display3(where, red, (int)swTempBodySelectOptions_e.swTempBodySelectOptionNone);
                    _bodies.Add(body);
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
@"Part Lighten cuts lightening pockets into flat faces, leaving walls, bosses round holes, and ribs.

1. Pick the faces to lighten. In an assembly you can pick faces of several parts (or whole parts):
   each part gets pockets that fit its own outline and holes, even if they differ a little.
2. Optional: pick a sketch whose lines, arcs and splines become ribs. Draw it on any plane: it's
   projected onto each face. Or pick a rib pattern (triangles, squares, diamonds, hexagons).
3. Optional: pick closed shapes in a sketch to keep solid (no pocket, and no wall needed round them).
4. Set the outer wall, boss and rib thickness, and the corner radius = the radius of the end mill.
5. Choose the depth: through this wall, through all (both sides of a tube), a set depth, or a floor.
The pockets show in red with the weight saved. OK makes a sketch and a cut in each part, in a folder
called 'Lighten N': edit the sketch or the cut like any other feature, or delete the folder to undo.

Holes up to the 'boss' size get a boss; bigger cut-outs get the outer wall.
Pockets too narrow for the end mill, or smaller than 'Smallest pocket', are left solid.";

        public static void Show() =>
            System.Windows.Forms.MessageBox.Show(Text, "Part Lighten", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
    }
}
