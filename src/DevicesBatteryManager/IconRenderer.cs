using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Microsoft.Win32;

namespace DevicesBatteryManager;

/// <summary>
/// Draws tray icons: the device glyph in the middle, a ring around it filled clockwise from the top
/// in proportion to the battery (green above 50 %, yellow from 20 % to 50 %, red below 20 %),
/// and a lightning bolt at the bottom right while charging.
/// </summary>
public static class IconRenderer
{
    static readonly Color Green = Color.FromArgb(34, 197, 94);
    static readonly Color Yellow = Color.FromArgb(234, 179, 8);
    static readonly Color Red = Color.FromArgb(239, 68, 68);
    static readonly Color Bolt = Color.FromArgb(250, 204, 21);

    public static Color RingColor(int percent) => percent > 50 ? Green : percent >= 20 ? Yellow : Red;

    /// <summary>True when the taskbar uses the light theme, so the glyph must be dark.</summary>
    public static bool LightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    /// <summary>
    /// Renders a device icon. <paramref name="percent"/> null draws an empty grey ring.
    /// With <paramref name="number"/> the percentage is drawn inside the ring instead of the device.
    /// </summary>
    public static Bitmap Render(DeviceKind kind, int? percent, bool charging, int size, bool lightTaskbar, bool number = false)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Color.Transparent);

        Color foreground = lightTaskbar ? Color.FromArgb(32, 32, 32) : Color.White;

        // Ring.
        float thickness = Math.Max(2f, size / 8f);
        var ring = new RectangleF(thickness / 2f, thickness / 2f, size - thickness, size - thickness);
        using (var track = new Pen(Color.FromArgb(lightTaskbar ? 60 : 80, foreground), thickness))
            g.DrawEllipse(track, ring);
        if (percent is int p && p > 0)
        {
            using var pen = new Pen(RingColor(p), thickness);
            if (p >= 100) g.DrawEllipse(pen, ring);
            else g.DrawArc(pen, ring, -90f, 360f * Math.Max(p, 8) / 100f); // keep a tiny level visible
        }

        // Device silhouette (or the percentage), filling the space inside the ring.
        if (number && percent is int n)
        {
            if (size <= 17) DrawPixelNumber(g, n, foreground, size);
            else DrawNumber(g, n, foreground, size, thickness);
        }
        else if (size <= 17)
        {
            DrawPixelArt(g, kind, foreground, size);
        }
        else
        {
            float pad = size / 16f;
            float inner = size - thickness * 2f - pad * 2f;
            DrawShape(g, kind, foreground, new RectangleF(thickness + pad, thickness + pad, inner, inner));
        }

        // Charging bolt.
        if (charging)
        {
            float b = size * 0.5f;
            var box = new RectangleF(size - b, size - b, b, b);
            DrawBolt(g, box, lightTaskbar);
        }
        return bmp;
    }

    /// <summary>
    /// Solid silhouettes drawn for tiny sizes: at 16 px the shape gets about 11 px, where outline icons
    /// turn to mush. Details (d-pad, buttons, mouse split) are cut out with at least one pixel.
    /// </summary>
    static void DrawShape(Graphics g, DeviceKind kind, Color color, RectangleF box)
    {
        RectangleF U(float x, float y, float w, float h) =>
            new(box.X + x * box.Width, box.Y + y * box.Height, w * box.Width, h * box.Height);
        PointF P(float x, float y) => new(box.X + x * box.Width, box.Y + y * box.Height);
        float cut = Math.Max(1f, box.Width * 0.11f);

        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath { FillMode = FillMode.Winding };
        var cuts = new List<(PointF A, PointF B)>();
        var dots = new List<PointF>();

        switch (kind)
        {
            case DeviceKind.Gamepad:
                AddRound(path, U(0.02f, 0.20f, 0.96f, 0.44f), box.Width * 0.20f);
                path.AddEllipse(U(0.00f, 0.34f, 0.40f, 0.50f));
                path.AddEllipse(U(0.60f, 0.34f, 0.40f, 0.50f));
                cuts.Add((P(0.13f, 0.43f), P(0.37f, 0.43f)));  // d-pad
                cuts.Add((P(0.25f, 0.31f), P(0.25f, 0.55f)));
                dots.Add(P(0.62f, 0.33f));                     // buttons
                dots.Add(P(0.83f, 0.54f));
                break;

            case DeviceKind.Mouse:
                AddRound(path, U(0.18f, 0.00f, 0.64f, 1.00f), box.Width * 0.32f);
                cuts.Add((P(0.50f, 0.00f), P(0.50f, 0.40f))); // left/right button split
                cuts.Add((P(0.10f, 0.42f), P(0.90f, 0.42f)));
                break;

            case DeviceKind.Headphones:
            {
                float band = Math.Max(1.3f, box.Width * 0.14f);
                using var pen = new Pen(color, band) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
                var arc = U(0.10f, 0.04f, 0.80f, 0.86f);
                g.DrawArc(pen, arc, 180f, 180f);
                g.DrawLine(pen, P(0.10f, 0.47f), P(0.10f, 0.62f));
                g.DrawLine(pen, P(0.90f, 0.47f), P(0.90f, 0.62f));
                AddRound(path, U(0.00f, 0.52f, 0.32f, 0.48f), box.Width * 0.10f);
                AddRound(path, U(0.68f, 0.52f, 0.32f, 0.48f), box.Width * 0.10f);
                break;
            }

            case DeviceKind.Keyboard:
                AddRound(path, U(0.00f, 0.20f, 1.00f, 0.60f), box.Width * 0.10f);
                cuts.Add((P(0.22f, 0.66f), P(0.78f, 0.66f)));  // space bar
                dots.Add(P(0.22f, 0.38f)); dots.Add(P(0.50f, 0.38f)); dots.Add(P(0.78f, 0.38f));
                break;

            default: // battery
                AddRound(path, U(0.02f, 0.26f, 0.84f, 0.48f), box.Width * 0.08f);
                path.AddRectangle(U(0.86f, 0.38f, 0.12f, 0.24f));
                break;
        }

        g.FillPath(brush, path);

        // Cut details out of the silhouette (back to transparent).
        var oldMode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var eraser = new Pen(Color.Transparent, cut) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
            foreach (var (a, b) in cuts) g.DrawLine(eraser, a, b);
        using (var hole = new SolidBrush(Color.Transparent))
            foreach (var d in dots)
            {
                float r = cut * 0.65f;
                g.FillEllipse(hole, d.X - r, d.Y - r, r * 2, r * 2);
            }
        g.CompositingMode = oldMode;
    }

    // Hand-made pixel art for the 16 px tray icon (100 % display scale), placed inside the ring.
    // Each entry: column, row of the top-left pixel in the 16x16 icon, then the rows ('#' = pixel).
    static readonly Dictionary<DeviceKind, (int X, int Y, string[] Rows)> Pixels = new()
    {
        [DeviceKind.Gamepad] = (3, 5, new[]
        {
            ".########.",
            "##.####.##",
            "#...##.#.#",
            "##.####.##",
            "##########",
            "###....###",
            ".##....##.",
        }),
        [DeviceKind.Mouse] = (5, 3, new[]
        {
            ".##.##.",
            "###.###",
            "###.###",
            ".......",
            "#######",
            "#######",
            "#######",
            "#######",
            ".#####.",
            "..###..",
        }),
        [DeviceKind.Headphones] = (3, 3, new[]
        {
            "...####...",
            ".##....##.",
            "#........#",
            "#........#",
            "#........#",
            "###....###",
            "###....###",
            "###....###",
            "###....###",
            ".##....##.",
        }),
        [DeviceKind.Keyboard] = (3, 5, new[]
        {
            "##########",
            "#.#.##.#.#",
            "##########",
            "##......##",
            "##########",
        }),
        [DeviceKind.Other] = (3, 5, new[]
        {
            "#########.",
            "#.......##",
            "#.......##",
            "#.......##",
            "#########.",
        }),
    };

    static void DrawPixelArt(Graphics g, DeviceKind kind, Color color, int size)
    {
        var (x0, y0, rows) = Pixels[kind];
        int shift = (size - 16) / 2; // 17 px icons: keep it centred
        var oldSmoothing = g.SmoothingMode;
        var oldOffset = g.PixelOffsetMode;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var brush = new SolidBrush(color);
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (rows[y][x] == '#')
                    g.FillRectangle(brush, x0 + x + shift, y0 + y + shift, 1, 1);
        g.SmoothingMode = oldSmoothing;
        g.PixelOffsetMode = oldOffset;
    }

    // Pixel digits for 16 px icons: 4x7 for one or two digits, a compact 3x5 for "100".
    static readonly string[][] Digits7 =
    {
        new[] { ".##.", "#..#", "#..#", "#..#", "#..#", "#..#", ".##." },
        new[] { ".#", "##", ".#", ".#", ".#", ".#", ".#" },
        new[] { ".##.", "#..#", "...#", "..#.", ".#..", "#...", "####" },
        new[] { "###.", "...#", "...#", ".##.", "...#", "...#", "###." },
        new[] { "#..#", "#..#", "#..#", "####", "...#", "...#", "...#" },
        new[] { "####", "#...", "###.", "...#", "...#", "#..#", ".##." },
        new[] { ".##.", "#...", "#...", "###.", "#..#", "#..#", ".##." },
        new[] { "####", "...#", "..#.", "..#.", ".#..", ".#..", ".#.." },
        new[] { ".##.", "#..#", "#..#", ".##.", "#..#", "#..#", ".##." },
        new[] { ".##.", "#..#", "#..#", ".###", "...#", "...#", ".##." },
    };

    static readonly string[][] Digits5 =
    {
        new[] { "###", "#.#", "#.#", "#.#", "###" },
        new[] { ".#", "##", ".#", ".#", ".#" },
    };

    static void DrawPixelNumber(Graphics g, int value, Color color, int size)
    {
        value = Math.Clamp(value, 0, 100);
        var glyphs = value.ToString().Select(c => value == 100 ? Digits5[c - '0'] : Digits7[c - '0']).ToArray();
        int width = glyphs.Sum(d => d[0].Length) + glyphs.Length - 1;
        int height = glyphs[0].Length;
        int x = (size - width + 1) / 2;
        int y = (size - height) / 2;

        var oldSmoothing = g.SmoothingMode;
        var oldOffset = g.PixelOffsetMode;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var brush = new SolidBrush(color);
        foreach (var digit in glyphs)
        {
            for (int row = 0; row < digit.Length; row++)
                for (int col = 0; col < digit[row].Length; col++)
                    if (digit[row][col] == '#') g.FillRectangle(brush, x + col, y + row, 1, 1);
            x += digit[0].Length + 1;
        }
        g.SmoothingMode = oldSmoothing;
        g.PixelOffsetMode = oldOffset;
    }

    static void DrawNumber(Graphics g, int value, Color color, int size, float thickness)
    {
        string text = Math.Clamp(value, 0, 100).ToString();
        using var family = new FontFamily("Segoe UI");
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        float inner = size - thickness * 2f;
        float scale = Math.Min(inner * 0.78f / b.Width, inner * 0.52f / b.Height);
        using var m = new Matrix();
        m.Translate(size / 2f, size / 2f);
        m.Scale(scale, scale);
        m.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
        path.Transform(m);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    static void AddRound(GraphicsPath path, RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return; }
        path.StartFigure();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
    }

    static void DrawBolt(Graphics g, RectangleF r, bool lightTaskbar)
    {
        // A simple bolt polygon in a unit box, scaled to r.
        PointF[] unit =
        {
            new(0.62f, 0.02f), new(0.18f, 0.56f), new(0.47f, 0.56f),
            new(0.36f, 0.98f), new(0.84f, 0.40f), new(0.54f, 0.40f),
        };
        var pts = unit.Select(u => new PointF(r.X + u.X * r.Width, r.Y + u.Y * r.Height)).ToArray();
        using var outline = new Pen(lightTaskbar ? Color.White : Color.FromArgb(24, 24, 24), Math.Max(1f, r.Width / 6f)) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Bolt);
        g.DrawPolygon(outline, pts);
        g.FillPolygon(fill, pts);
    }

    /// <summary>Writes a multi-size .ico (PNG entries). Used to generate the app/installer icon.</summary>
    public static void WriteIco(string path, DeviceKind kind, int percent)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var pngs = sizes.Select(s =>
        {
            using var bmp = Render(kind, percent, false, s, lightTaskbar: false);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var png in pngs) w.Write(png);
    }
}
