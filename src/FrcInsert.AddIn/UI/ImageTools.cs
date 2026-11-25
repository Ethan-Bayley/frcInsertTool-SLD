using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FrcInsert.UI
{
    static class ImageTools
    {
        /// <summary>
        /// Makes a thumbnail's flat/gradient background transparent by flood-filling from the edges,
        /// so CAD screenshots (grey SOLIDWORKS viewport, white Onshape render) sit nicely on any theme.
        /// Only pixels connected to the border and close to their neighbour are cleared, so part faces
        /// surrounded by edge lines are kept.
        /// </summary>
        public static void RemoveBackground(Bitmap bmp, int tolerance = 10)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int w = bmp.Width, h = bmp.Height;
                var px = new int[w * h];
                Marshal.Copy(data.Scan0, px, 0, px.Length);
                var cleared = new bool[w * h];
                var queue = new Queue<int>();

                void Seed(int i)
                {
                    if (cleared[i]) return;
                    if (((px[i] >> 24) & 0xFF) < 16) { cleared[i] = true; queue.Enqueue(i); return; }
                    cleared[i] = true;
                    queue.Enqueue(i);
                }
                // seed only from border pixels that look like background (light, low saturation)
                for (var x = 0; x < w; x++) { if (IsBackgroundish(px[x])) Seed(x); if (IsBackgroundish(px[(h - 1) * w + x])) Seed((h - 1) * w + x); }
                for (var y = 0; y < h; y++) { if (IsBackgroundish(px[y * w])) Seed(y * w); if (IsBackgroundish(px[y * w + w - 1])) Seed(y * w + w - 1); }

                while (queue.Count > 0)
                {
                    var i = queue.Dequeue();
                    int cx = i % w, cy = i / w;
                    TryVisit(i, cx - 1, cy); TryVisit(i, cx + 1, cy); TryVisit(i, cx, cy - 1); TryVisit(i, cx, cy + 1);
                }

                void TryVisit(int from, int x, int y)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) return;
                    var j = y * w + x;
                    if (cleared[j] || !Close(px[from], px[j], tolerance)) return;
                    cleared[j] = true;
                    queue.Enqueue(j);
                }

                var any = 0;
                for (var i = 0; i < px.Length; i++) if (cleared[i]) { px[i] = 0; any++; }
                // if almost everything was removed the image probably wasn't a CAD render: leave it alone
                if (any > px.Length * 0.97) return;
                Marshal.Copy(px, 0, data.Scan0, px.Length);
            }
            finally { bmp.UnlockBits(data); }
        }

        static bool IsBackgroundish(int argb)
        {
            int a = (argb >> 24) & 0xFF, r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            if (a < 16) return true;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            return max > 150 && max - min < 40;
        }

        static bool Close(int a, int b, int tol)
        {
            int dr = Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF));
            int dg = Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF));
            int db = Math.Abs((a & 0xFF) - (b & 0xFF));
            return dr <= tol && dg <= tol && db <= tol;
        }
    }
}
