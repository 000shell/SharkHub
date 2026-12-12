using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SharkHub;

/// <summary>Draws the tray battery glyph: the % on top in a rounded font, a small battery bar below.</summary>
static class BatteryIcon
{
    static readonly PrivateFontCollection Fonts = new();
    static FontFamily? _family;

    static FontFamily Family()
    {
        if (_family != null) return _family;
        var path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "fonts", "nunito-900.ttf");
        try { if (File.Exists(path)) { Fonts.AddFontFile(path); _family = Fonts.Families[0]; } } catch { }
        return _family ??= new FontFamily("Bahnschrift");
    }

    /// <param name="pct">0..100, or -1 when unknown.</param>
    /// <param name="light">true when the taskbar is light (draw dark ink).</param>
    public static Bitmap Render(int size, int pct, bool charging, bool light)
    {
        const int ss = 4; // supersample, then shrink: smooth curves at 16 px
        int S = size * ss;
        float k = S / 16f;
        var ink = light ? Color.FromArgb(32, 32, 36) : Color.FromArgb(245, 245, 247);
        var fill = pct < 0 ? Color.FromArgb(140, 140, 146)
            : charging ? Color.FromArgb(46, 204, 113)
            : pct <= 20 ? Color.FromArgb(239, 68, 68)
            : pct <= 50 ? Color.FromArgb(245, 166, 35)
            : Color.FromArgb(46, 204, 113);

        using var big = new Bitmap(S, S);
        using (var g = Graphics.FromImage(big))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            // number: fill the top ~10 px, condensed a bit for "100"
            string text = pct < 0 ? "--" : pct.ToString();
            using (var path = new GraphicsPath())
            {
                path.AddString(text, Family(), (int)FontStyle.Regular, 100f, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                float boxW = 16f * k, boxH = 9.2f * k;
                float scale = Math.Min(boxW / b.Width, boxH / b.Height);
                using var m = new Matrix();
                m.Translate(S / 2f, (boxH - b.Height * scale) / 2f); // centres short glyphs like "--"
                m.Scale(scale, scale);
                m.Translate(-(b.Left + b.Width / 2f), -b.Top);
                path.Transform(m);
                using var br = new SolidBrush(charging || (pct >= 0 && pct <= 20) ? fill : ink);
                g.FillPath(br, path);
            }

            // battery: rounded body + nub, fill proportional to the charge
            float top = 10.4f * k, h = 5.4f * k, left = 0.6f * k, w = 13.4f * k, r = 1.8f * k, stroke = 0.95f * k;
            using (var body = Rounded(left, top, w, h, r))
            using (var pen = new Pen(ink, stroke))
                g.DrawPath(pen, body);
            using (var nub = Rounded(left + w + 0.5f * k, top + 1.3f * k, 1.3f * k, h - 2.6f * k, 0.5f * k))
            using (var nb = new SolidBrush(ink))
                g.FillPath(nb, nub);
            float inset = stroke + 0.45f * k;
            float innerW = w - inset * 2, frac = pct < 0 ? 0 : Math.Clamp(pct, 4, 100) / 100f;
            if (frac > 0)
                using (var inner = Rounded(left + inset, top + inset, innerW * frac, h - inset * 2, 0.6f * k))
                using (var fb = new SolidBrush(fill))
                    g.FillPath(fb, inner);
        }

        var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(big, new Rectangle(0, 0, size, size));
        }
        return bmp;
    }

    static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = Math.Min(r * 2, Math.Min(w, h));
        if (d <= 0.01f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Windows 10/11: SystemUsesLightTheme = 1 means a light taskbar.</summary>
    public static bool TaskbarIsLight()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }
}
