using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using PartLighten.Geometry;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace PartLighten.SolidWorks
{
    /// <summary>
    /// One Lighten run, remembered in the part as a custom property ("Lighten 1 settings (Part Lighten)"): its
    /// settings, the face's plane, and the rib and keep-solid curves it used (in part space). Running Part Lighten on
    /// the same face again finds it, starts from its settings and curves, and replaces it.
    /// </summary>
    public sealed class StoredLighten
    {
        public const string Suffix = " settings (Part Lighten)";

        // stored fields (JSON)
        public int Version { get; set; } = 1;
        public string Folder { get; set; }
        public List<string> Features { get; set; } = new List<string>();
        public double[] Point { get; set; }
        public double[] Normal { get; set; }
        public LightenOptions Options { get; set; }
        public List<Curve> Ribs { get; set; } = new List<Curve>();
        public List<Curve> Keep { get; set; } = new List<Curve>();

        public sealed class Curve
        {
            public bool Closed { get; set; }
            /// <summary>x, y, z, x, y, z, … in part space, metres.</summary>
            public double[] Xyz { get; set; }
        }

        [ScriptIgnore] public string PropertyName => Folder + Suffix;

        // ------------------------------------------------------------------ reading

        /// <summary>The Lighten runs stored in the part on this face's plane (facing the same way), oldest first.</summary>
        public static List<StoredLighten> OnFace(ModelDoc2 part, Face2 face)
        {
            var plane = Frame.PlaneOf(face);
            if (plane == null) return new List<StoredLighten>();
            return All(part).Where(s => s.Normal != null && s.Point != null &&
                new V3(s.Normal).Dot(plane.Normal) > 0.999999 && Math.Abs((new V3(s.Point) - plane.Point).Dot(plane.Normal)) < 1e-8).ToList();
        }

        public static List<StoredLighten> All(ModelDoc2 part)
        {
            var list = new List<StoredLighten>();
            try
            {
                var props = part.Extension.CustomPropertyManager[""];
                var names = (object[])props.GetNames() ?? new object[0];
                foreach (var n in names.Cast<string>().Where(n => n.EndsWith(Suffix)))
                {
                    props.Get6(n, false, out var value, out _, out _, out _);
                    var s = Parse(value);
                    if (s == null) continue;
                    // the folder was deleted by hand: forget it
                    if (((PartDoc)part).FeatureByName(s.Folder) == null && s.Features.All(f => ((PartDoc)part).FeatureByName(f) == null)) { props.Delete2(n); continue; }
                    list.Add(s);
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("read stored lightens: " + e.Message); }
            return list.OrderBy(s => s.Folder, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static StoredLighten Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<StoredLighten>(json); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>The faces this run's cut (and fillet) made: their loops are pockets, not holes.</summary>
        public List<Face2> CutFaces(ModelDoc2 part)
        {
            var faces = new List<Face2>();
            foreach (var name in Features)
            {
                var f = ((PartDoc)part).FeatureByName(name) as Feature;
                if (f == null || f.GetTypeName2() == "ProfileFeature") continue;
                faces.AddRange(((object[])f.GetFaces() ?? new object[0]).Cast<Face2>());
            }
            return faces;
        }

        public List<Polyline> RibsIn(Frame f) => Ribs.Select(c => ToPlane(c, f)).ToList();
        public List<Polyline> KeepIn(Frame f) => Keep.Select(c => ToPlane(c, f)).ToList();

        static Polyline ToPlane(Curve c, Frame f)
        {
            var pts = new List<P2>();
            for (var i = 0; i + 2 < c.Xyz.Length; i += 3) pts.Add(f.ToPlane(new V3(c.Xyz[i], c.Xyz[i + 1], c.Xyz[i + 2])));
            return new Polyline(pts, c.Closed);
        }

        // ------------------------------------------------------------------ writing

        public static void Save(ModelDoc2 part, string folder, List<string> features, Frame.PlaneInfo plane, FacePlan fp, LightenOptions o)
        {
            var s = new StoredLighten
            {
                Folder = folder, Features = features, Options = o,
                Point = Round(plane.Point.ToArray()), Normal = plane.Normal.ToArray(),
                Ribs = (fp.Ribs ?? new List<Polyline>()).Select(r => ToCurve(r, fp.Frame)).Where(c => c != null).ToList(),
                Keep = (fp.Keep ?? new List<Polyline>()).Select(r => ToCurve(r, fp.Frame)).Where(c => c != null).ToList(),
            };
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(s);
                var props = part.Extension.CustomPropertyManager[""];
                props.Add3(s.PropertyName, (int)swCustomInfoType_e.swCustomInfoText, json, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                props.Get6(s.PropertyName, false, out var back, out _, out _, out _);
                if (back != json) Log.Write($"stored settings for {folder} came back different ({json.Length} -> {back?.Length} chars)");
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("store settings: " + e.Message); }
        }

        /// <summary>Deletes this run's features and its stored settings.</summary>
        public void Remove(ModelDoc2 part)
        {
            // fillet first, then the cut (it absorbs its sketch), then the folder and anything left
            var order = Features.OrderBy(n => n.EndsWith(" fillet") ? 0 : n.EndsWith(" cut") ? 1 : 2).ToList();
            foreach (var name in order.Concat(new[] { Folder }))
            {
                var f = ((PartDoc)part).FeatureByName(name) as Feature;
                if (f != null) LightenBuilder.Delete(part, f, children: false);
            }
            try { part.Extension.CustomPropertyManager[""].Delete2(PropertyName); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Write("forget settings: " + e.Message); }
        }

        /// <summary>A planned curve, simplified, back in part space.</summary>
        static Curve ToCurve(Polyline p, Frame f)
        {
            if (p.Points.Count < 2) return null;
            var pts = Simplify(p.Points, 5e-6);
            var xyz = new List<double>();
            foreach (var q in pts) xyz.AddRange(Round(f.ToModel(q).ToArray()));
            return new Curve { Closed = p.Closed, Xyz = xyz.ToArray() };
        }

        static double[] Round(double[] a) => a.Select(v => Math.Round(v, 7)).ToArray();

        /// <summary>Douglas-Peucker: drops points closer than tol to the simplified line.</summary>
        static List<P2> Simplify(List<P2> pts, double tol)
        {
            if (pts.Count <= 2) return pts.ToList();
            var keep = new bool[pts.Count];
            keep[0] = keep[pts.Count - 1] = true;
            var stack = new Stack<(int, int)>();
            stack.Push((0, pts.Count - 1));
            while (stack.Count > 0)
            {
                var (a, b) = stack.Pop();
                double worst = 0; var wi = -1;
                var d = pts[b] - pts[a]; var len = d.Length;
                for (var i = a + 1; i < b; i++)
                {
                    var dist = len < 1e-12 ? pts[i].Dist(pts[a]) : Math.Abs(d.Cross(pts[i] - pts[a])) / len;
                    if (dist > worst) { worst = dist; wi = i; }
                }
                if (wi >= 0 && worst > tol) { keep[wi] = true; stack.Push((a, wi)); stack.Push((wi, b)); }
            }
            return pts.Where((q, i) => keep[i]).ToList();
        }
    }
}
