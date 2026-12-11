using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace DevicesBatteryManager.Ui;

/// <summary>Theme colours and the device row shared by the panel and the overlay.</summary>
public sealed class Theme
{
    public required bool Light;
    public Color Background => Light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32);
    public Color Card => Light ? Color.FromArgb(251, 251, 251) : Color.FromArgb(43, 43, 43);
    public Color Text => Light ? Color.FromArgb(27, 27, 27) : Color.White;
    public Color SubText => Light ? Color.FromArgb(96, 96, 96) : Color.FromArgb(170, 170, 170);

    public static Theme Current() => new() { Light = IconRenderer.LightTaskbar() };
}

public static class DeviceListPainter
{
    public const float RowHeight = 56f;

    static string FontName { get; } = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    public static Font NameFont(float scale) => new(FontName, 14f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font SubFont(float scale) => new(FontName, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
    public static Font PercentFont(float scale) => new(FontName, 18f * scale, FontStyle.Bold, GraphicsUnit.Pixel);

    public static void Prepare(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    }

    /// <summary>Icon with ring, name and detail on the left, percentage on the right.</summary>
    public static void DrawRow(Graphics g, RectangleF r, DeviceView v, Theme theme, float scale)
    {
        using var nameFont = NameFont(scale);
        using var subFont = SubFont(scale);
        using var pctFont = PercentFont(scale);

        int iconSize = (int)Math.Round(36 * scale);
        using (var icon = IconRenderer.Render(v.Kind, v.Percent, v.Charging, iconSize, theme.Light))
            g.DrawImage(icon, r.X, r.Y + (r.Height - iconSize) / 2f, iconSize, iconSize);

        float textX = r.X + iconSize + 12 * scale;
        string pct = $"{v.Percent}%";
        var pctSize = g.MeasureString(pct, pctFont);
        float pctX = r.Right - pctSize.Width;
        using (var pctBrush = new SolidBrush(IconRenderer.RingColor(v.Percent)))
            g.DrawString(pct, pctFont, pctBrush, pctX, r.Y + (r.Height - pctSize.Height) / 2f);

        var textWidth = pctX - textX - 8 * scale;
        var sub = Subtitle(v);
        using var nameBrush = new SolidBrush(theme.Text);
        using var subBrush = new SolidBrush(theme.SubText);
        using var fmt = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        float nameH = nameFont.GetHeight(g);
        float subH = subFont.GetHeight(g);
        float top = r.Y + (r.Height - nameH - (sub is null ? 0 : subH + 2 * scale)) / 2f;
        g.DrawString(v.Name, nameFont, nameBrush, new RectangleF(textX, top, textWidth, nameH + 2), fmt);
        if (sub is not null)
            g.DrawString(sub, subFont, subBrush, new RectangleF(textX, top + nameH + 2 * scale, textWidth, subH + 2), fmt);
    }

    static string? Subtitle(DeviceView v)
    {
        var parts = new List<string>();
        if (v.Charging) parts.Add("⚡ carregando");
        if (v.Estimate is not null) parts.Add(v.Estimate + " restantes");
        if (!string.IsNullOrEmpty(v.Detail)) parts.Add(v.Detail);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    static bool FontExists(string name)
    {
        try
        {
            using var f = new FontFamily(name);
            return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Windows 11 rounded corners and dark border for a borderless window.</summary>
    public static void StyleWindow(IntPtr hwnd, bool light)
    {
        try
        {
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            int dark = light ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch (DllNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
