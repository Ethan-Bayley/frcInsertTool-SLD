using System;
using System.Collections.Generic;
using System.Linq;
using FrcInsert.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FrcInsert.SolidWorks
{
    /// <summary>
    /// Onshape mate connectors ↔ SOLIDWORKS coordinate systems.
    ///  - <see cref="Build"/> recreates exported connectors as named coordinate systems in an imported part.
    ///  - <see cref="Mate"/> snaps a new component's coordinate system onto one selected in the assembly with a
    ///    Coincident mate (axes aligned), the SOLIDWORKS equivalent of an Onshape fastened mate.
    /// </summary>
    public static class Connectors
    {
        const double AxisLength = 0.01; // 10 mm construction lines; only their direction matters

        /// <summary>Adds a coordinate system per connector (with a frame). Returns how many were created.</summary>
        public static int Build(ModelDoc2 doc, IEnumerable<CatalogConnector> connectors)
        {
            var list = connectors?.Where(c => c.HasFrame).ToList() ?? new List<CatalogConnector>();
            if (list.Count == 0) return 0;
            var sm = doc.SketchManager;
            var addToDb = sm.AddToDB;
            sm.AddToDB = true; // no snapping/inference while drawing the axis lines
            var made = 0;
            try
            {
                foreach (var c in list)
                {
                    try { if (BuildOne(doc, c)) made++; }
                    catch (Exception e) { AppPaths.WriteLog($"connector '{c.Name}': {e.Message}"); }
                }
            }
            finally { sm.AddToDB = addToDb; }
            doc.ClearSelection2(true);
            return made;
        }

        static bool BuildOne(ModelDoc2 doc, CatalogConnector c)
        {
            var sm = doc.SketchManager;
            double[] o = c.Origin, x = Unit(c.X), z = Unit(c.Z);
            doc.ClearSelection2(true);
            sm.Insert3DSketch(true);
            var point = sm.CreatePoint(o[0], o[1], o[2]);
            var xLine = sm.CreateLine(o[0], o[1], o[2], o[0] + x[0] * AxisLength, o[1] + x[1] * AxisLength, o[2] + x[2] * AxisLength);
            var zLine = sm.CreateLine(o[0], o[1], o[2], o[0] + z[0] * AxisLength, o[1] + z[1] * AxisLength, o[2] + z[2] * AxisLength);
            var sketch = (Feature)sm.ActiveSketch;
            sm.Insert3DSketch(true);
            if (point == null || xLine == null || zLine == null) return false;

            var sel = (SelectionMgr)(object)doc.SelectionManager;
            // origin = mark 1, X axis = mark 2, Z axis = mark 8 (InsertCoordinateSystem's convention)
            Feature cs = null;
            foreach (var (flipX, flipZ) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                doc.ClearSelection2(true);
                var d1 = sel.CreateSelectData(); d1.Mark = 1; point.Select4(false, d1);
                var d2 = sel.CreateSelectData(); d2.Mark = 2; xLine.Select4(true, d2);
                var d8 = sel.CreateSelectData(); d8.Mark = 8; zLine.Select4(true, d8);
                cs = doc.FeatureManager.InsertCoordinateSystem(flipX, false, flipZ);
                if (cs == null) return false;
                if (Matches(doc, cs.Name, x, z)) break;
                // the axis line's direction came out reversed: delete and try the next flip combination
                doc.ClearSelection2(true);
                cs.Select2(false, 0);
                doc.EditDelete();
                cs = null;
            }
            if (cs == null) return false;
            cs.Name = UniqueName(doc, c.Name);
            if (sketch != null)
            {
                doc.ClearSelection2(true);
                sketch.Select2(false, 0);
                doc.BlankSketch();
            }
            return true;
        }

        /// <summary>Checks the created coordinate system's axes against the wanted directions.</summary>
        static bool Matches(ModelDoc2 doc, string csName, double[] x, double[] z)
        {
            var t = doc.Extension.GetCoordinateSystemTransformByName(csName);
            if (t == null) return true; // can't check: accept
            object raw = t.ArrayData;
            var a = (double[])raw;
            // rows of the 3x3 rotation are the frame's axes; also accept the transposed reading
            bool Row() => Dot(new[] { a[0], a[1], a[2] }, x) > 0.99 && Dot(new[] { a[6], a[7], a[8] }, z) > 0.99;
            bool Col() => Dot(new[] { a[0], a[3], a[6] }, x) > 0.99 && Dot(new[] { a[2], a[5], a[8] }, z) > 0.99;
            return Row() || Col();
        }

        static string UniqueName(ModelDoc2 doc, string wanted)
        {
            var name = string.IsNullOrWhiteSpace(wanted) ? "Connector" : wanted.Trim();
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var f = ((object)doc.FirstFeature()) as Feature; f != null; f = ((object)f.GetNextFeature()) as Feature)
                existing.Add(f.Name);
            if (!existing.Contains(name)) return name;
            for (var i = 2; ; i++) if (!existing.Contains($"{name} {i}")) return $"{name} {i}";
        }

        static double[] Unit(double[] v)
        {
            var len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            return len < 1e-12 ? new double[] { 0, 0, 1 } : new[] { v[0] / len, v[1] / len, v[2] / len };
        }

        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        // ------------------------------------------------------------------ mating

        /// <summary>The coordinate system currently selected in the assembly (tree or graphics), if any.</summary>
        public static Feature SelectedCoordinateSystem(ModelDoc2 asm)
        {
            var sm = (SelectionMgr)(object)asm.SelectionManager;
            if (sm == null) return null;
            for (var i = 1; i <= sm.GetSelectedObjectCount2(-1); i++)
            {
                if (sm.GetSelectedObjectType3(i, -1) != (int)swSelectType_e.swSelCOORDSYS) continue;
                object o = sm.GetSelectedObject6(i, -1);
                if (o is Feature f) return f;
            }
            return null;
        }

        /// <summary>Coincident + aligned mate between <paramref name="target"/> and the component's coordinate system.</summary>
        public static string Mate(ModelDoc2 asmDoc, Feature target, Component2 comp, string connectorName)
        {
            var mine = comp.FeatureByName(connectorName);
            if (mine == null) return $"{comp.Name2} has no coordinate system called '{connectorName}'.";
            asmDoc.ClearSelection2(true);
            if (!target.Select2(false, 1) || !mine.Select2(true, 1)) return "Couldn't select the coordinate systems to mate.";
            int err = 0;
            // "Coordinate" mate = origins coincident AND axes aligned (fully constrained), like an Onshape fasten.
            // Plain Coincident would only join the origins.
            var mate = ((AssemblyDoc)asmDoc).AddMate5((int)swMateType_e.swMateCOORDINATE, (int)swMateAlign_e.swMateAlignALIGNED,
                false, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0, out err);
            if (mate == null)
            {
                AppPaths.WriteLog($"coordinate mate failed (error {err}); falling back to coincident");
                asmDoc.ClearSelection2(true);
                target.Select2(false, 1);
                mine.Select2(true, 1);
                mate = ((AssemblyDoc)asmDoc).AddMate5((int)swMateType_e.swMateCOINCIDENT, (int)swMateAlign_e.swMateAlignALIGNED,
                    false, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0, out err);
            }
            asmDoc.ClearSelection2(true);
            if (mate == null) return $"SOLIDWORKS couldn't add the mate (error {err}).";
            asmDoc.EditRebuild3();
            return null;
        }
    }
}
