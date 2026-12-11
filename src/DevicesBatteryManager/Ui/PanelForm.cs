using System.Drawing;

namespace DevicesBatteryManager.Ui;

/// <summary>
/// The flyout that opens with a left click on a tray icon: every device with a large ring, its
/// percentage and estimate, placed above the notification area like the Windows 11 flyouts.
/// Closes when it loses focus or on Esc.
/// </summary>
public sealed class PanelForm : Form
{
    const float Width96 = 340f;
    const float Padding96 = 14f;
    const float Header96 = 40f;
    const float Footer96 = 34f;

    IReadOnlyList<DeviceView> _items = Array.Empty<DeviceView>();
    Theme _theme = Theme.Current();
    string _footer = "";

    /// <summary>When the panel last hid; a tray click right after it must not reopen it.</summary>
    public DateTime HiddenAt { get; private set; } = DateTime.MinValue;

    public PanelForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Bateria dos dispositivos";
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: not in Alt+Tab
            return cp;
        }
    }

    float UiScale => DeviceDpi / 96f;

    public void ShowPanel(IReadOnlyList<DeviceView> items, string footer)
    {
        _footer = footer;
        _theme = Theme.Current();
        _ = Handle; // create the handle so DeviceDpi is right
        SetItems(items);

        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int margin = (int)(12 * UiScale);
        Location = new Point(area.Right - Width - margin, area.Bottom - Height - margin);
        DeviceListPainter.StyleWindow(Handle, _theme.Light);
        BackColor = _theme.Background;
        Show();
        Activate();
    }

    public void SetItems(IReadOnlyList<DeviceView> items)
    {
        _items = items;
        float s = UiScale;
        int rows = Math.Max(1, items.Count);
        var size = new Size((int)(Width96 * s),
            (int)((Header96 + rows * DeviceListPainter.RowHeight + Footer96 + Padding96) * s));
        if (Visible && size.Height != Height)
            Top += Height - size.Height; // keep the bottom edge in place
        Size = size;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DeviceListPainter.Prepare(g);
        float s = UiScale;
        float pad = Padding96 * s;
        g.Clear(_theme.Background);

        using (var title = new Font("Segoe UI", 15f * s, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(_theme.Text))
            g.DrawString("Bateria dos dispositivos", title, brush, pad, pad);

        float y = Header96 * s;
        if (_items.Count == 0)
        {
            using var sub = DeviceListPainter.SubFont(s);
            using var brush = new SolidBrush(_theme.SubText);
            g.DrawString("Nenhum dispositivo conectado.", sub, brush, pad, y + 18 * s);
        }
        foreach (var item in _items)
        {
            var row = new RectangleF(pad, y, Width - pad * 2, DeviceListPainter.RowHeight * s);
            DeviceListPainter.DrawRow(g, row, item, _theme, s);
            y += DeviceListPainter.RowHeight * s;
        }

        using (var small = new Font("Segoe UI", 11.5f * s, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(_theme.SubText))
        using (var line = new Pen(Color.FromArgb(40, _theme.Text)))
        {
            float fy = Height - Footer96 * s;
            g.DrawLine(line, 0, fy, Width, fy);
            g.DrawString(_footer, small, brush, pad, fy + 9 * s);
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        HidePanel();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) HidePanel();
        base.OnKeyDown(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        SetItems(_items);
    }

    void HidePanel()
    {
        if (!Visible) return;
        Hide();
        HiddenAt = DateTime.Now;
    }
}
