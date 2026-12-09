using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FrcInsert.Core;

namespace FrcInsert.UI
{
    /// <summary>
    /// Live, to-scale side views of the built-in screw, shaft and nut / washer builders for the part page, redrawn
    /// as the options change, so you can see what you're about to insert (they have no catalog picture).
    /// </summary>
    public static class BuiltinPreview
    {
        static readonly Color Metal = Color.FromArgb(172, 178, 188);
        static readonly Color MetalLight = Color.FromArgb(205, 211, 221);
        static readonly Color MetalDark = Color.FromArgb(138, 144, 154);
        static readonly Color Edge = Color.FromArgb(96, 102, 112);

        public static bool Handles(CatalogPart part) =>
            part?.Builtin != null && (part.Builtin.StartsWith("screw") || part.Builtin == "shaft" || part.Builtin.StartsWith("nut"));

        /// <summary>The picture for the current options, or null if they can't be drawn (e.g. a length still being typed).</summary>
        public static Bitmap Render(CatalogPart part, IDictionary<string, string> sel, int width, int height, Theme t)
        {
            try
            {
                var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    Theme.Prepare(g);
                    g.Clear(Color.Transparent);
                    var area = new RectangleF(16, 14, width - 32, height - 62);
                    string label;
                    if (part.Builtin.StartsWith("screw")) label = Screw(g, area, sel, part.Builtin.EndsWith("metric"));
                    else if (part.Builtin == "shaft") label = Shaft(g, area, sel, t);
                    else label = Nut(g, area, sel, part.Builtin.EndsWith("metric"));
                    if (label == null) { bmp.Dispose(); return null; }
                    // the picture is shrunk to fit the task pane, so the caption is drawn large enough to survive that
                    using (var font = new Font(Theme.UiSmall.FontFamily, Theme.UiSmall.Size * 1.9f, FontStyle.Bold))
                        TextRenderer.DrawText(g, label, font, new Rectangle(8, height - 40, width - 16, 34), t.Text,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                return bmp;
            }
            catch (Exception e)
            {
                AppPaths.WriteLog("builtin preview: " + e.Message);
                return null;
            }
        }

        static string G(IDictionary<string, string> sel, string key) => sel != null && sel.TryGetValue(key, out var v) ? v?.Trim() ?? "" : "";

        static bool Length(IDictionary<string, string> sel, string native, out double value)
        {
            value = 0;
            if (!Units.TryParse(G(sel, "Length"), native, out var v, out var u) || v <= 0) return false;
            value = Units.Convert(v, u, native);
            return true;
        }

        // ------------------------------------------------------------------ screw: head on the left, shank to the right
        static string Screw(Graphics g, RectangleF area, IDictionary<string, string> sel, bool metric)
        {
            var native = metric ? "mm" : "in";
            var s = (metric ? Screws.Metric : Screws.Inch).FirstOrDefault(x => VariantResolver.Same(x.Name, G(sel, "Size")));
            if (s == null || !Length(sel, native, out var len)) return null;
            var type = Math.Max(0, Array.FindIndex(Screws.Types, x => VariantResolver.Same(x, G(sel, "Type"))));
            double headD, headH;
            switch (type)
            {
                case 1: headD = s.BtnD; headH = s.BtnH; break;
                case 2: headD = s.FlatD; headH = Screws.FlatHeadHeight(s, metric); break;
                default: headD = s.CapD; headH = s.CapH; break;
            }
            // countersunk lengths include the head; the others are measured under the head
            var total = type == 2 ? len : len + headH;
            var scale = (float)Math.Min(area.Width / total, area.Height / Math.Max(headD, s.D * 1.2));
            scale = Math.Min(scale, area.Height / (float)headD);
            var drawn = (float)(total * scale);
            var x0 = area.X + (area.Width - drawn) / 2;
            var cy = area.Y + area.Height / 2;
            float Px(double v) => (float)(v * scale);

            using (var fill = new LinearGradientBrush(new PointF(0, cy - Px(headD / 2)), new PointF(0, cy + Px(headD / 2) + 1), MetalLight, MetalDark))
            using (var edge = new Pen(Edge, 1.3f))
            using (var thread = new Pen(Color.FromArgb(120, Edge), 1f))
            {
                var shankStart = x0 + Px(headH);
                // shank (threads as light diagonal lines)
                var shank = new RectangleF(shankStart, cy - Px(s.D / 2), x0 + drawn - shankStart, Px(s.D));
                g.FillRectangle(fill, shank);
                var pitch = Math.Max(3f, Px(s.D) * 0.28f);
                g.SetClip(shank);
                for (var x = shank.X + pitch; x < shank.Right + shank.Height; x += pitch)
                    g.DrawLine(thread, x, shank.Y, x - shank.Height * 0.35f, shank.Bottom);
                g.ResetClip();
                g.DrawRectangle(edge, shank.X, shank.Y, shank.Width, shank.Height);

                // head
                using (var path = new GraphicsPath())
                {
                    float hw = Px(headH), hr = Px(headD / 2);
                    switch (type)
                    {
                        case 1:   // button: a dome
                            path.AddArc(x0, cy - hr, hw * 2, hr * 2, 90, 180);
                            path.AddLine(x0 + hw, cy - hr, x0 + hw, cy + hr);
                            path.CloseFigure();
                            break;
                        case 2:   // countersunk: a cone from the head diameter down to the shank
                            path.AddPolygon(new[] { new PointF(x0, cy - hr), new PointF(x0 + hw, cy - Px(s.D / 2)),
                                                    new PointF(x0 + hw, cy + Px(s.D / 2)), new PointF(x0, cy + hr) });
                            break;
                        default:  // socket head: a cylinder with a small chamfer
                            var c = Math.Min(hw, hr) * 0.12f;
                            path.AddPolygon(new[] { new PointF(x0 + c, cy - hr), new PointF(x0 + hw, cy - hr), new PointF(x0 + hw, cy + hr),
                                                    new PointF(x0 + c, cy + hr), new PointF(x0, cy + hr - c), new PointF(x0, cy - hr + c) });
                            break;
                    }
                    g.FillPath(fill, path);
                    g.DrawPath(edge, path);
                }
                // hex socket (hidden lines)
                var hex = type == 1 ? s.BtnHex : type == 2 ? s.FlatHex : s.CapHex;
                using (var hidden = new Pen(Edge, 1f) { DashStyle = DashStyle.Dash })
                    g.DrawRectangle(hidden, x0, cy - Px(hex / 2), Px(Math.Min(headH * 0.7, hex * 0.9)), Px(hex));
            }
            return Screws.ConfigurationName(sel, metric);
        }

        // ------------------------------------------------------------------ shaft: side view, long shafts shown with a break
        static string Shaft(Graphics g, RectangleF area, IDictionary<string, string> sel, Theme t)
        {
            var p = Shafts.Profiles.FirstOrDefault(x => VariantResolver.Same(x.Name, G(sel, "Profile")));
            if (p == null || !Units.TryParse(p.Size, "mm", out var sv, out var su)) return null;
            var size = Units.Convert(sv, su, "mm");
            if (!Length(sel, "mm", out var len)) return null;
            int End(string k) => Math.Max(0, Array.FindIndex(Shafts.Ends, e => VariantResolver.Same(e, G(sel, k))));
            int e1 = End("End1"), e2 = End("End2");
            var metric = p.Thread.StartsWith("M");
            var screw = (metric ? Screws.Metric : Screws.Inch).First(x => x.Name == p.Thread);
            var washer = (metric ? Nuts.Metric : Nuts.Inch).First(x => x.Name == p.Thread);
            double Out(int e) => e == 2 ? washer.WasherT + screw.BtnH : 0;     // bolt + washer stick out past the end

            // a shaft many times longer than it is wide is drawn with a break in the middle so the ends stay readable
            var height = Math.Max(size, e1 == 2 || e2 == 2 ? washer.WasherOD : 0);
            var maxShown = height * 9;
            var broken = len > maxShown;
            var shown = broken ? maxShown : len;
            var total = shown + Out(e1) + Out(e2);
            var scale = (float)Math.Min(area.Width / total, area.Height / height);
            float Px(double v) => (float)(v * scale);
            var x0 = area.X + (area.Width - Px(total)) / 2 + Px(Out(e1));
            var x1 = x0 + Px(shown);
            var cy = area.Y + area.Height / 2;
            var half = Px(size / 2);

            using (var fill = new LinearGradientBrush(new PointF(0, cy - half - 1), new PointF(0, cy + half + 1), MetalLight, MetalDark))
            using (var edge = new Pen(Edge, 1.3f))
            using (var faint = new Pen(Color.FromArgb(150, Edge), 1f))
            using (var hidden = new Pen(Edge, 1f) { DashStyle = DashStyle.Dash })
            using (var bg = new SolidBrush(t.Header))
            {
                var body = new RectangleF(x0, cy - half, x1 - x0, half * 2);
                g.FillRectangle(fill, body);
                if (p.Hex)   // hex seen across a corner: the two side edges of the top and bottom faces
                {
                    g.DrawLine(faint, x0, cy - half * 0.5f, x1, cy - half * 0.5f);
                    g.DrawLine(faint, x0, cy + half * 0.5f, x1, cy + half * 0.5f);
                }
                g.DrawRectangle(edge, body.X, body.Y, body.Width, body.Height);

                if (broken)   // a zig-zag gap in the middle
                {
                    var mid = (x0 + x1) / 2;
                    var gap = Math.Max(6f, half * 0.6f);
                    var zig = new List<PointF>();
                    for (var i = 0; i <= 6; i++) zig.Add(new PointF(mid - gap / 2 + (i % 2 == 0 ? 0 : gap * 0.35f), cy - half - 2 + i * (half * 2 + 4) / 6));
                    var zag = zig.Select(z => new PointF(z.X + gap, z.Y)).ToList();
                    var poly = zig.Concat(Enumerable.Reverse(zag)).ToArray();
                    g.FillPolygon(bg, poly);
                    g.DrawLines(edge, zig.ToArray());
                    g.DrawLines(edge, zag.ToArray());
                }

                void EndAt(float x, int dir, int e)
                {
                    if (e == 0) return;
                    // tapped hole: hidden lines into the shaft
                    var depth = Px(Math.Min(p.TapDepth, shown / 2));
                    var hr = Px(p.TapDrill / 2);
                    g.DrawRectangle(hidden, dir > 0 ? x : x - depth, cy - hr, depth, hr * 2);
                    if (e != 2) return;
                    // washer, then the button head, outside the end
                    var wt = Px(washer.WasherT); var wr = Px(washer.WasherOD / 2);
                    var wx = dir > 0 ? x - wt : x;
                    var wasRect = new RectangleF(wx, cy - wr, wt, wr * 2);
                    using (var wf = new SolidBrush(MetalDark)) g.FillRectangle(wf, wasRect);
                    g.DrawRectangle(edge, wasRect.X, wasRect.Y, Math.Max(1, wasRect.Width), wasRect.Height);
                    var bh = Px(screw.BtnH); var br = Px(screw.BtnD / 2);
                    using (var dome = new GraphicsPath())
                    {
                        var hx = dir > 0 ? wx - bh : wx + wt + bh;
                        if (dir > 0) { dome.AddArc(hx, cy - br, bh * 2, br * 2, 90, 180); dome.AddLine(hx + bh, cy - br, hx + bh, cy + br); }
                        else { dome.AddArc(hx - bh * 2, cy - br, bh * 2, br * 2, 270, 180); dome.AddLine(hx - bh, cy + br, hx - bh, cy - br); }
                        dome.CloseFigure();
                        using (var hf = new SolidBrush(Metal)) g.FillPath(hf, dome);
                        g.DrawPath(edge, dome);
                    }
                }
                EndAt(x0, 1, e1);
                EndAt(x1, -1, e2);
            }
            return Shafts.ConfigurationName(sel) + (broken ? "  (shortened to fit)" : "");
        }

        // ------------------------------------------------------------------ nut / washer: face view and side view
        static string Nut(Graphics g, RectangleF area, IDictionary<string, string> sel, bool metric)
        {
            var s = (metric ? Nuts.Metric : Nuts.Inch).FirstOrDefault(x => VariantResolver.Same(x.Name, G(sel, "Size")));
            if (s == null) return null;
            var washer = VariantResolver.Same(G(sel, "Type"), Nuts.Types[1]);
            var outer = washer ? s.WasherOD : s.NutAF / Math.Cos(Math.PI / 6);    // across corners
            var thick = washer ? s.WasherT : s.NutH;
            var hole = washer ? s.WasherID : s.D;
            var scale = (float)Math.Min(area.Height / outer, area.Width / (outer + Math.Max(thick, outer * 0.15) + outer * 0.5));
            float Px(double v) => (float)(v * scale);
            var gap = Px(outer * 0.5);
            var faceW = Px(outer); var sideW = Px(thick);
            var left = area.X + (area.Width - (faceW + gap + sideW)) / 2;
            var c = new PointF(left + faceW / 2, area.Y + area.Height / 2);

            using (var fill = new LinearGradientBrush(new PointF(0, c.Y - faceW / 2 - 1), new PointF(0, c.Y + faceW / 2 + 1), MetalLight, MetalDark))
            using (var edge = new Pen(Edge, 1.3f))
            using (var path = new GraphicsPath())
            {
                if (washer) path.AddEllipse(c.X - faceW / 2, c.Y - faceW / 2, faceW, faceW);
                else path.AddPolygon(Enumerable.Range(0, 6).Select(k => new PointF(c.X + faceW / 2 * (float)Math.Cos(Math.PI / 3 * k),
                                                                                     c.Y + faceW / 2 * (float)Math.Sin(Math.PI / 3 * k))).ToArray());
                var hr = Px(hole / 2);
                path.AddEllipse(c.X - hr, c.Y - hr, hr * 2, hr * 2);   // even-odd: the hole stays open
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
                if (!washer)
                    using (var chamfer = new Pen(Color.FromArgb(140, Edge), 1f))
                        g.DrawEllipse(chamfer, c.X - Px(s.NutAF / 2), c.Y - Px(s.NutAF / 2), Px(s.NutAF), Px(s.NutAF));

                // side view
                var sx = left + faceW + gap;
                // seen from the right a hex nut (corners left and right in the face view) shows its across-flats height
                var sideH = washer ? faceW : Px(s.NutAF);
                var side = new RectangleF(sx, c.Y - sideH / 2, Math.Max(2, sideW), sideH);
                g.FillRectangle(fill, side);
                g.DrawRectangle(edge, side.X, side.Y, side.Width, side.Height);
                if (!washer)   // the corner pointing at you: one edge down the middle
                    using (var faint = new Pen(Color.FromArgb(150, Edge), 1f))
                        g.DrawLine(faint, side.X, c.Y, side.Right, c.Y);
                using (var hidden = new Pen(Edge, 1f) { DashStyle = DashStyle.Dash })
                {
                    g.DrawLine(hidden, side.X, c.Y - hr, side.Right, c.Y - hr);
                    g.DrawLine(hidden, side.X, c.Y + hr, side.Right, c.Y + hr);
                }
            }
            return Nuts.ConfigurationName(sel);
        }
    }
}
