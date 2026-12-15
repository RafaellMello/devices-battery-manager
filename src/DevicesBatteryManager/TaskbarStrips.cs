using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace DevicesBatteryManager;

/// <summary>
/// Shows the devices (ring icon + percentage) on the taskbars of the other monitors, just left of the
/// clock. Windows 11 never shows notification-area icons there, so the strip is a small transparent
/// child window placed inside each secondary taskbar (Shell_SecondaryTrayWnd). Useful when a game in
/// fullscreen covers the main monitor's taskbar.
///
/// The clock's position comes from UI Automation (the clock is a "SystemTray.OmniButton"), looked up
/// when the layout may have changed and at most once a minute otherwise.
/// </summary>
public sealed class TaskbarStrips : IDisposable
{
    static readonly TimeSpan LayoutEvery = TimeSpan.FromMinutes(1);
    const int UIA_ClassNamePropertyId = 30012;

    readonly Dictionary<IntPtr, Strip> _strips = new();
    readonly SynchronizationContext _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
    CUIAutomation? _uia;
    IReadOnlyList<DeviceView> _views = Array.Empty<DeviceView>();
    DateTime _lastLayout = DateTime.MinValue;
    bool _layingOut;

    public bool Enabled { get; set; } = true;
    public event Action? LeftClicked;
    public event Action? RightClicked;

    /// <summary>Redraws the strips; <paramref name="relayout"/> also finds taskbars and clocks again.</summary>
    public void Update(IReadOnlyList<DeviceView> views, bool relayout = false)
    {
        _views = views;
        if (!Enabled || views.Count == 0)
        {
            RemoveAll();
            return;
        }

        try
        {
            var bars = FindSecondaryTaskbars();
            foreach (var gone in _strips.Keys.Where(k => !bars.Contains(k) || !_strips[k].Alive).ToList())
            {
                _strips[gone].Dispose();
                _strips.Remove(gone);
                relayout = true;
            }
            foreach (var bar in bars.Where(b => !_strips.ContainsKey(b)))
            {
                var strip = new Strip(bar);
                strip.LeftClicked += () => LeftClicked?.Invoke();
                strip.RightClicked += () => RightClicked?.Invoke();
                _strips[bar] = strip;
                relayout = true;
            }

            if (DateTime.Now - _lastLayout > LayoutEvery) relayout = true;
            bool light = IconRenderer.LightTaskbar();
            foreach (var strip in _strips.Values)
            {
                bool resized = strip.Render(views, light);
                if (resized && strip.ClockLeft is int known) strip.Place(known);
            }
            if (relayout) StartLayout();
        }
        catch (Exception e)
        {
            Log.Write($"Taskbar strip: {e.Message}{(e is System.ComponentModel.Win32Exception w ? $" (Win32 {w.NativeErrorCode})" : "")}");
        }
    }

    /// <summary>
    /// Finds the clocks on a worker thread, then places the strips on this one. The lookup must not run
    /// on the UI thread: answering it, explorer talks to the windows in its taskbar, ours included, whose
    /// thread would be the one waiting for the answer.
    /// </summary>
    void StartLayout()
    {
        if (_layingOut) return;
        _layingOut = true;
        _lastLayout = DateTime.Now;
        var bars = _strips.Select(kv => (Bar: kv.Key, kv.Value.Scale)).ToList();
        Task.Run(() => bars.Select(b => (b.Bar, Left: ClockLeft(b.Bar, b.Scale))).ToList())
            .WaitAsync(TimeSpan.FromSeconds(5))
            .ContinueWith(t => _ui.Post(_ =>
            {
                _layingOut = false;
                if (!t.IsCompletedSuccessfully)
                {
                    Log.Write("Taskbar strip: clock lookup timed out");
                    return;
                }
                foreach (var (bar, left) in t.Result)
                    if (_strips.TryGetValue(bar, out var strip) && strip.Alive) strip.Place(left);
            }, null));
    }

    /// <summary>After a display change or an explorer restart: find everything again.</summary>
    public void Relayout() => Update(_views, relayout: true);

    public void RemoveAll()
    {
        foreach (var s in _strips.Values) s.Dispose();
        _strips.Clear();
    }

    static List<IntPtr> FindSecondaryTaskbars()
    {
        var list = new List<IntPtr>();
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            if (IsWindowVisible(h)) list.Add(h);
        return list;
    }

    /// <summary>Screen X of the clock's left edge on this taskbar (estimated if UI Automation fails).</summary>
    int ClockLeft(IntPtr bar, float scale)
    {
        GetWindowRect(bar, out var barRect);
        try
        {
            _uia ??= new CUIAutomation();
            var root = _uia.ElementFromHandle(bar);
            var cond = _uia.CreatePropertyCondition(UIA_ClassNamePropertyId, "SystemTray.OmniButton");
            var found = root.FindAll(TreeScope.TreeScope_Descendants, cond);
            int left = int.MaxValue;
            for (int i = 0; i < found.Length; i++)
            {
                var r = found.GetElement(i).CurrentBoundingRectangle;
                if (r.right > r.left && r.left >= barRect.Left && r.left < left) left = r.left;
            }
            if (left != int.MaxValue) return left;
        }
        catch (Exception e)
        {
            Log.Write("Taskbar clock lookup: " + e.Message);
        }
        return barRect.Right - (int)(80 * scale);
    }

    public void Dispose() => RemoveAll();

    /// <summary>One transparent child window inside one secondary taskbar.</summary>
    sealed class Strip : NativeWindow, IDisposable
    {
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000;
        const int WS_EX_LAYERED = 0x00080000, WS_EX_NOACTIVATE = 0x08000000;
        const int WM_NCHITTEST = 0x0084, WM_MOUSEACTIVATE = 0x0021, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;

        readonly IntPtr _bar;
        Size _size;
        int _placedX = int.MinValue;
        string _drawn = "";

        public event Action? LeftClicked;
        public event Action? RightClicked;

        public Strip(IntPtr bar)
        {
            _bar = bar;
            GetClientRect(bar, out var rc);
            // Windows refuses to create a window directly as a child of another process's window here,
            // so create a hidden popup and then move it into the taskbar, as other taskbar tools do.
            CreateHandle(new CreateParams
            {
                Style = unchecked((int)0x80000000) /* WS_POPUP */,
                ExStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE | 0x80 /* WS_EX_TOOLWINDOW */,
                Width = 1,
                Height = Math.Max(1, rc.Bottom - rc.Top),
            });
            SetWindowLong(Handle, -16 /* GWL_STYLE */, WS_CHILD | WS_CLIPSIBLINGS);
            if (SetParent(Handle, bar) == IntPtr.Zero)
                Log.Write("Taskbar strip: SetParent failed " + Marshal.GetLastWin32Error());
            // Stays hidden until Place() puts it next to the clock (SWP_SHOWWINDOW).
        }

        public bool Alive => Handle != IntPtr.Zero && IsWindow(Handle) && IsWindow(_bar);

        /// <summary>Last known screen X of the clock; null until the first layout.</summary>
        public int? ClockLeft { get; private set; }

        public float Scale => GetDpiForWindow(_bar) / 96f;

        /// <summary>Draws the devices; returns true when the strip changed size.</summary>
        public bool Render(IReadOnlyList<DeviceView> views, bool light)
        {
            var key = light + "|" + string.Join(";", views.Select(v => $"{v.Kind}{v.Percent}{v.Charging}"));
            GetClientRect(_bar, out var rc);
            int height = Math.Max(1, rc.Bottom - rc.Top);
            if (key == _drawn && _size.Height == height) return false;
            _drawn = key;

            float s = Scale;
            int icon = (int)Math.Round(24 * s);
            int gapIcon = (int)Math.Round(4 * s);
            int gapItem = (int)Math.Round(10 * s);
            using var font = new Font("Segoe UI", 12f * s, FontStyle.Bold, GraphicsUnit.Pixel);

            using var measure = Graphics.FromHwnd(IntPtr.Zero);
            var texts = views.Select(v => $"{v.Percent}%").ToList();
            var widths = texts.Select(t => (int)Math.Ceiling(measure.MeasureString(t, font, PointF.Empty, StringFormat.GenericTypographic).Width)).ToList();
            int width = views.Count * (icon + gapIcon) + widths.Sum() + gapItem * (views.Count - 1) + (int)(4 * s);
            var newSize = new Size(Math.Max(1, width), height);
            bool resized = newSize != _size;
            _size = newSize;

            using var bmp = new Bitmap(_size.Width, _size.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                // Alpha 1, invisible: a layered window lets clicks through its fully transparent pixels,
                // which would make the gaps between the icons click the taskbar instead.
                g.Clear(Color.FromArgb(1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using var textBrush = new SolidBrush(light ? Color.FromArgb(27, 27, 27) : Color.White);
                float x = 2 * s;
                for (int i = 0; i < views.Count; i++)
                {
                    var v = views[i];
                    using (var img = IconRenderer.Render(v.Kind, v.Percent, v.Charging, icon, light))
                        g.DrawImage(img, x, (height - icon) / 2f, icon, icon);
                    x += icon + gapIcon;
                    float textH = font.GetHeight(g);
                    g.DrawString(texts[i], font, textBrush, x, (height - textH) / 2f, StringFormat.GenericTypographic);
                    x += widths[i] + gapItem;
                }
            }
            Present(bmp);
            return resized;
        }

        /// <summary>Puts the strip just left of the clock (screen X <paramref name="clockLeft"/>).</summary>
        public void Place(int clockLeft)
        {
            ClockLeft = clockLeft;
            GetWindowRect(_bar, out var barRect);
            int margin = (int)Math.Round(6 * Scale);
            int x = clockLeft - barRect.Left - _size.Width - margin;
            SetWindowPos(Handle, IntPtr.Zero /* HWND_TOP */, Math.Max(0, x), 0, _size.Width, _size.Height,
                0x0010 /* SWP_NOACTIVATE */ | 0x0040 /* SWP_SHOWWINDOW */);
            if (x != _placedX) Log.Write($"Taskbar strip: clock at {clockLeft}, taskbar {barRect.Left}..{barRect.Right}, strip at {x} ({_size.Width} px)");
            _placedX = x;
        }

        void Present(Bitmap bmp)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(mem, hBitmap);
            try
            {
                var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                var src = new POINT();
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
                if (!UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, 2 /* ULW_ALPHA */))
                    Log.Write("Taskbar strip: UpdateLayeredWindow failed " + Marshal.GetLastWin32Error());
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hBitmap);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_NCHITTEST:
                    m.Result = (IntPtr)1; // HTCLIENT
                    return;
                case WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)3; // MA_NOACTIVATE
                    return;
                case WM_LBUTTONUP:
                    LeftClicked?.Invoke();
                    return;
                case WM_RBUTTONUP:
                    RightClicked?.Invoke();
                    return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero && IsWindow(Handle)) DestroyHandle();
            else ReleaseHandle();
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", SetLastError = true)] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pptDst, ref SIZE size, IntPtr src, ref POINT pptSrc, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
}
