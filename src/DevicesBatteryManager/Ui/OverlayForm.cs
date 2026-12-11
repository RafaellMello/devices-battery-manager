using System.Drawing;
using System.Runtime.InteropServices;

namespace DevicesBatteryManager.Ui;

/// <summary>
/// Overlay shown by the global hotkey: a translucent, click-through, always-on-top card in the top-right
/// corner of the monitor of the active window. It never takes focus, so a game keeps its input.
/// It appears over windowed and borderless games and over the usual "fullscreen" of Windows 10/11
/// (fullscreen optimizations); a game in true exclusive fullscreen draws over every window, this one included.
/// </summary>
public sealed class OverlayForm : Form
{
    const float Width96 = 320f;
    const float Padding96 = 12f;
    static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(6);

    readonly System.Windows.Forms.Timer _hideTimer = new();
    readonly Theme _theme = new() { Light = false };
    IReadOnlyList<DeviceView> _items = Array.Empty<DeviceView>();

    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(24, 24, 24);
        Opacity = 0.92;
        _hideTimer.Interval = (int)VisibleFor.TotalMilliseconds;
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT (click-through) | WS_EX_NOACTIVATE
            cp.ExStyle |= 0x08 | 0x80 | 0x20 | 0x08000000;
            return cp;
        }
    }

    float UiScale => DeviceDpi / 96f;

    /// <summary>Shows the overlay, or hides it if it is already showing.</summary>
    public void Toggle(IReadOnlyList<DeviceView> items)
    {
        if (Visible) { _hideTimer.Stop(); Hide(); return; }

        var screen = Screen.FromHandle(GetForegroundWindow());
        _ = Handle;
        SetItems(items);
        int margin = (int)(24 * UiScale);
        Location = new Point(screen.Bounds.Right - Width - margin, screen.Bounds.Top + margin);
        DeviceListPainter.StyleWindow(Handle, light: false);
        Show();
        // Re-assert topmost above fullscreen apps without activating.
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void SetItems(IReadOnlyList<DeviceView> items)
    {
        _items = items;
        float s = UiScale;
        int rows = Math.Max(1, items.Count);
        Size = new Size((int)(Width96 * s), (int)((rows * DeviceListPainter.RowHeight + Padding96 * 2) * s));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DeviceListPainter.Prepare(g);
        float s = UiScale;
        float pad = Padding96 * s;
        g.Clear(BackColor);
        if (_items.Count == 0)
        {
            using var font = DeviceListPainter.NameFont(s);
            using var brush = new SolidBrush(_theme.Text);
            g.DrawString("Nenhum dispositivo conectado", font, brush, pad, pad + 18 * s);
            return;
        }
        float y = pad;
        foreach (var item in _items)
        {
            DeviceListPainter.DrawRow(g, new RectangleF(pad, y, Width - pad * 2, DeviceListPainter.RowHeight * s), item, _theme, s);
            y += DeviceListPainter.RowHeight * s;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hideTimer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
