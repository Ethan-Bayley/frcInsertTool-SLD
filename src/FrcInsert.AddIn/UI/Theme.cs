using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace FrcInsert.UI
{
    /// <summary>Colours for the task pane. Dark is the default; Light is offered via the header toggle.</summary>
    public sealed class Theme
    {
        public string Name;
        public Color Bg, Header, Hover, Border, Text, Muted, InputBg, InputBorder, Accent, AccentHover, AccentText, Heart, Error, Success;

        // Barker Redbacks: near-black with redback red (the spider's hourglass). Change the brand colours here.
        public static readonly Color RedbackRed = Color.FromArgb(220, 38, 38);       // #DC2626
        public static readonly Color RedbackRedHover = Color.FromArgb(239, 68, 68);  // #EF4444
        public static readonly Color RedbackBlack = Color.FromArgb(14, 14, 14);      // logo tile

        public static readonly Theme Dark = new Theme
        {
            Name = "dark",
            Bg = Color.FromArgb(24, 24, 24),
            Header = Color.FromArgb(12, 12, 12),
            Hover = Color.FromArgb(40, 40, 40),
            Border = Color.FromArgb(52, 52, 52),
            Text = Color.FromArgb(238, 238, 238),
            Muted = Color.FromArgb(158, 158, 158),
            InputBg = Color.FromArgb(34, 34, 34),
            InputBorder = Color.FromArgb(64, 64, 64),
            Accent = RedbackRed,
            AccentHover = RedbackRedHover,
            AccentText = Color.White,
            Heart = Color.FromArgb(251, 113, 133),
            Error = Color.FromArgb(252, 165, 165),
            Success = Color.FromArgb(74, 222, 128),      // #4ADE80: ✓ messages (the accent is red, which reads as an error)
        };

        public static readonly Theme Light = new Theme
        {
            Name = "light",
            Bg = Color.FromArgb(250, 250, 250),
            Header = Color.White,
            Hover = Color.FromArgb(240, 238, 238),
            Border = Color.FromArgb(226, 222, 222),
            Text = Color.FromArgb(20, 20, 20),
            Muted = Color.FromArgb(105, 105, 105),
            InputBg = Color.White,
            InputBorder = Color.FromArgb(205, 200, 200),
            Accent = Color.FromArgb(200, 28, 28),
            AccentHover = Color.FromArgb(160, 20, 20),
            AccentText = Color.White,
            Heart = Color.FromArgb(225, 29, 72),
            Error = Color.FromArgb(185, 28, 28),
            Success = Color.FromArgb(21, 128, 61),       // #15803D: 5:1 on the light background
        };

        public static Theme Current { get; private set; } = Dark;
        public static event Action Changed;

        public static void Set(string name)
        {
            Current = string.Equals(name, "light", StringComparison.OrdinalIgnoreCase) ? Light : Dark;
            Changed?.Invoke();
        }

        // ------------------------------------------------------------------ fonts
        public static readonly Font Ui = new Font("Segoe UI", 9f);
        public static readonly Font UiSmall = new Font("Segoe UI", 8.25f);
        public static readonly Font UiBold = new Font("Segoe UI Semibold", 9.75f);
        public static readonly Font UiTitle = new Font("Segoe UI Semibold", 10.5f);

        static readonly string GlyphFamily =
            new InstalledFontCollection().Families.Select(f => f.Name)
                .FirstOrDefault(n => n == "Segoe Fluent Icons" || n == "Segoe MDL2 Assets") ?? "Segoe UI Symbol";

        static readonly System.Collections.Generic.Dictionary<float, Font> GlyphFonts = new System.Collections.Generic.Dictionary<float, Font>();

        /// <summary>Cached icon font of the given size (called from paint code, so never allocate per call).</summary>
        public static Font GlyphFont(float size)
        {
            lock (GlyphFonts)
            {
                if (!GlyphFonts.TryGetValue(size, out var f)) GlyphFonts[size] = f = new Font(GlyphFamily, size);
                return f;
            }
        }
        public static readonly Font Glyph = GlyphFont(10f);
        public static readonly Font GlyphLarge = GlyphFont(20f);

        // ------------------------------------------------------------- helpers
        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static void DrawGlyph(Graphics g, string glyph, Font font, Color color, Rectangle bounds) =>
            TextRenderer.DrawText(g, glyph, font, bounds, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        /// <summary>Draws an image scaled to fit inside <paramref name="box"/>, centred.</summary>
        public static void DrawFit(Graphics g, Image img, Rectangle box)
        {
            if (img == null) return;
            var s = Math.Min((float)box.Width / img.Width, (float)box.Height / img.Height);
            float w = img.Width * s, h = img.Height * s;
            g.DrawImage(img, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        }
    }

    /// <summary>Segoe Fluent Icons / MDL2 code points.</summary>
    public static class Glyphs
    {
        public const string Home = "", Bolt = "";   // Segoe MDL2: Home, Lightning (Quick Access)
        public const string Search = "", Filter = "", Settings = "", Sun = "", Moon = "",
            Heart = "", HeartFill = "", History = "", ChevronUp = "", ChevronDown = "",
            Forward = "", Back = "", Add = "", More = "", Close = "", Library = "",
            Sliders = "", Reset = "", Refresh = "", Edit = "", Box = "", Folder = "";
    }
}
