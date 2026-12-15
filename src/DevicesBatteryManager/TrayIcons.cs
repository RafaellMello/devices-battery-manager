using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DevicesBatteryManager;

/// <summary>
/// Several notification-area icons owned by one hidden window, through Shell_NotifyIcon.
/// The window also receives device-change broadcasts and the global hotkey.
///
/// Order: Windows 11 sorts visible tray icons by the first time each icon GUID ever appeared, newest on
/// the left; removing and re-adding an icon does not move it (checked with screenshots). So each device's
/// GUID carries a "generation", and when the icons on screen would be out of order, they are given new
/// GUIDs and added from the last wanted to the first, making the first one the newest. When each GUID
/// first appeared is kept in tray.json; icons are always added oldest first, so the result is the same
/// whether Windows sorts by age or by arrival.
/// </summary>
public sealed class TrayIcons : NativeWindow, IDisposable
{
    const int WM_TRAY = 0x8000 + 0x51;
    const int WM_DEVICECHANGE = 0x0219;
    const int WM_HOTKEY = 0x0312;
    const int WM_CONTEXTMENU = 0x007B;
    const int NIN_SELECT = 0x0400;
    const int NIN_KEYSELECT = 0x0401;

    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10, NIF_GUID = 0x20, NIF_SHOWTIP = 0x80;
    const uint NIIF_USER = 0x04, NIIF_LARGE_ICON = 0x20;
    const uint NOTIFYICON_VERSION_4 = 4;
    const string SettingsKey = @"Control Panel\NotifyIconSettings";

    sealed class Entry
    {
        public required uint Id;
        public Guid Guid;
        public bool UseGuid = true;
        public IntPtr Icon;
        public string Tip = "";
        public bool Added;
    }

    /// <summary>Per device: current GUID generation and when that GUID first appeared (our own counter).</summary>
    sealed class IconAge
    {
        public int Generation { get; set; }
        public long FirstShown { get; set; }
        /// <summary>IsPromoted of the previous GUID, carried over to the new one.</summary>
        public int? CarryPromoted { get; set; }
    }

    readonly Dictionary<string, Entry> _entries = new();
    readonly Dictionary<string, IconAge> _ages;
    readonly string _agesPath = Path.Combine(AppSettings.Folder, "tray.json");
    readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    readonly string _exePath = Environment.ProcessPath ?? Application.ExecutablePath;
    uint _nextId = 1;
    IntPtr _balloonIcon;

    public event Action? LeftClicked;
    public event Action? RightClicked;
    public event Action<int>? HotkeyPressed;

    /// <summary>Raised when a USB/HID/Bluetooth device node appears or disappears.</summary>
    public event Action? DevicesChanged;

    /// <summary>Raised after explorer restarted (taskbars recreated) and the icons were added again.</summary>
    public event Action? TaskbarRecreated;

    public TrayIcons()
    {
        _ages = LoadAges();
        CreateHandle(new CreateParams { Caption = "DevicesBatteryManagerTray" });
    }

    public IEnumerable<string> Keys => _entries.Keys;

    /// <summary>Sort key to add new icons oldest first (unknown = oldest).</summary>
    public long FirstShown(string key) => Age(key).FirstShown;

    public void Set(string key, Bitmap image, string tip)
    {
        if (tip.Length > 127) tip = tip[..127];
        var hIcon = image.GetHicon();

        if (!_entries.TryGetValue(key, out var e))
        {
            e = new Entry { Id = _nextId++ };
            e.Guid = GuidFor(key, Age(key).Generation);
            _entries[key] = e;
        }
        var old = e.Icon;
        e.Icon = hIcon;
        e.Tip = tip;

        if (e.Added)
        {
            var data = Data(e, NIF_ICON | NIF_TIP | NIF_SHOWTIP);
            if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) Add(key, e);
        }
        else Add(key, e);

        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    public void Remove(string key)
    {
        if (!_entries.Remove(key, out var e)) return;
        Delete(e);
        if (e.Icon != IntPtr.Zero) DestroyIcon(e.Icon);
    }

    /// <summary>
    /// Makes the icons read left to right in <paramref name="order"/>. Returns true when the icons were
    /// recreated with new GUIDs (they then need <see cref="PromoteNewIcons"/> to show on the taskbar).
    /// </summary>
    public bool EnsureOrder(IReadOnlyList<string> order)
    {
        var visible = order.Where(k => _entries.TryGetValue(k, out var e) && e.Added && e.UseGuid).ToList();
        var predicted = visible.OrderByDescending(k => Age(k).FirstShown).ToList();
        bool unknown = visible.Any(k => Age(k).FirstShown == 0);
        if (!unknown && predicted.SequenceEqual(visible)) return false;

        Log.Write("Tray order: recreating icons as " + string.Join(", ", visible));
        var promoted = ReadPromoted();
        foreach (var key in visible)
        {
            var e = _entries[key];
            Delete(e);
            var age = Age(key);
            age.CarryPromoted = promoted.TryGetValue(e.Guid, out var p) ? p : null;
            age.Generation++;
            age.FirstShown = 0;
            e.Guid = GuidFor(key, age.Generation);
        }
        // Last wanted first: the first wanted ends up the newest, i.e. leftmost.
        for (int i = visible.Count - 1; i >= 0; i--) Add(visible[i], _entries[visible[i]]);
        SaveAges();
        return true;
    }

    /// <summary>Removes and re-adds every icon (oldest first), so explorer re-reads per-icon settings.</summary>
    public void Readd()
    {
        var added = _entries.Where(kv => kv.Value.Added).OrderBy(kv => FirstShown(kv.Key)).ToList();
        foreach (var (_, e) in added) Delete(e);
        foreach (var (key, e) in added) Add(key, e);
    }

    /// <summary>Shows a Windows notification (a toast on Windows 10/11) from the icon of <paramref name="key"/>.</summary>
    public void Notify(string key, string title, string text, Bitmap? image)
    {
        var e = _entries.TryGetValue(key, out var own) && own.Added ? own : _entries.Values.FirstOrDefault(x => x.Added);
        if (e is null) return;

        if (_balloonIcon != IntPtr.Zero) DestroyIcon(_balloonIcon);
        _balloonIcon = image?.GetHicon() ?? IntPtr.Zero;

        var data = Data(e, NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = _balloonIcon != IntPtr.Zero ? NIIF_USER | NIIF_LARGE_ICON : 0;
        data.hBalloonIcon = _balloonIcon;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) Log.Write("Notification failed");
    }

    public bool RegisterHotkey(int id, uint modifiers, Keys key) => RegisterHotKey(Handle, id, modifiers, (uint)key);

    IconAge Age(string key)
    {
        if (!_ages.TryGetValue(key, out var a)) _ages[key] = a = new IconAge();
        return a;
    }

    void Add(string key, Entry e)
    {
        var data = Data(e, NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        bool ok = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!ok && e.UseGuid)
        {
            // A previous instance may have left the GUID registered: delete and retry, then fall back to no GUID.
            var del = Data(e, 0);
            Shell_NotifyIcon(NIM_DELETE, ref del);
            ok = Shell_NotifyIcon(NIM_ADD, ref data);
            if (!ok)
            {
                e.UseGuid = false;
                data = Data(e, NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
                ok = Shell_NotifyIcon(NIM_ADD, ref data);
            }
        }
        if (!ok) { Log.Write($"Shell_NotifyIcon add failed for icon {e.Id}"); return; }

        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
        e.Added = true;

        var age = Age(key);
        if (age.FirstShown == 0 && e.UseGuid)
        {
            age.FirstShown = Math.Max(DateTime.UtcNow.Ticks, _ages.Values.Max(a => a.FirstShown) + 1);
            SaveAges();
        }
    }

    void Delete(Entry e)
    {
        if (!e.Added) return;
        var data = Data(e, 0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        e.Added = false;
    }

    NOTIFYICONDATAW Data(Entry e, uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = Handle,
        uID = e.Id,
        uFlags = flags | (e.UseGuid ? NIF_GUID : 0),
        uCallbackMessage = WM_TRAY,
        hIcon = e.Icon,
        szTip = e.Tip,
        szInfo = "",
        szInfoTitle = "",
        guidItem = e.UseGuid ? e.Guid : Guid.Empty,
    };

    Guid GuidFor(string key, int generation)
    {
        // "v2": GUIDs of version 1 have an age in Windows that tray.json does not know, so none is reused.
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(
            $"DevicesBatteryManager|v2|{_exePath.ToLowerInvariant()}|{key}|{generation}"));
        return new Guid(hash);
    }

    /// <summary>
    /// Windows 11 puts new tray icons in the overflow menu. Ask it to show ours on the taskbar, but only for
    /// icons the user never configured (no IsPromoted value yet), so a later choice to hide one sticks;
    /// an icon recreated for ordering keeps the choice of its previous GUID. Also deletes this exe's entries
    /// for GUIDs no longer used. Returns true when something changed.
    /// </summary>
    public bool PromoteNewIcons()
    {
        bool changed = false;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(SettingsKey, writable: true);
            if (root is null) return false;

            var byGuid = _entries.ToDictionary(kv => kv.Value.Guid, kv => kv.Key);
            var current = new HashSet<Guid>(_ages.Select(kv => GuidFor(kv.Key, kv.Value.Generation)));
            foreach (var name in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(name, writable: true);
                if (sub?.GetValue("ExecutablePath") is not string path) continue;
                if (!SameExe(path)) continue;
                if (sub.GetValue("IconGuid") is not string g || !Guid.TryParse(g, out var guid)) continue;

                if (!current.Contains(guid))
                {
                    sub.Dispose();
                    root.DeleteSubKeyTree(name, throwOnMissingSubKey: false); // GUID of an older generation
                    continue;
                }
                if (sub.GetValue("IsPromoted") is not null) continue;
                int value = byGuid.TryGetValue(guid, out var key) && _ages.TryGetValue(key, out var age) && age.CarryPromoted is int carried
                    ? carried
                    : 1;
                sub.SetValue("IsPromoted", value, RegistryValueKind.DWord);
                changed = true;
            }
        }
        catch (Exception ex)
        {
            Log.Write("PromoteNewIcons: " + ex.Message);
        }
        return changed;
    }

    Dictionary<Guid, int> ReadPromoted()
    {
        var result = new Dictionary<Guid, int>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (root is null) return result;
            foreach (var name in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(name);
                if (sub?.GetValue("ExecutablePath") is not string path || !SameExe(path)) continue;
                if (sub.GetValue("IconGuid") is string g && Guid.TryParse(g, out var guid) && sub.GetValue("IsPromoted") is int p)
                    result[guid] = p;
            }
        }
        catch (Exception ex)
        {
            Log.Write("ReadPromoted: " + ex.Message);
        }
        return result;
    }

    /// <summary>Explorer may store the path with a known-folder GUID prefix; compare from the file name up.</summary>
    bool SameExe(string registryPath)
    {
        if (string.Equals(registryPath, _exePath, StringComparison.OrdinalIgnoreCase)) return true;
        var tail = Path.Combine(Path.GetFileName(Path.GetDirectoryName(_exePath) ?? ""), Path.GetFileName(_exePath));
        return registryPath.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && registryPath.StartsWith("{", StringComparison.Ordinal);
    }

    Dictionary<string, IconAge> LoadAges()
    {
        try
        {
            if (File.Exists(_agesPath))
            {
                var all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, IconAge>>>(File.ReadAllText(_agesPath));
                if (all is not null && all.TryGetValue(_exePath.ToLowerInvariant(), out var mine)) return mine;
            }
        }
        catch (Exception e)
        {
            Log.Write("tray.json load: " + e.Message);
        }
        return new Dictionary<string, IconAge>();
    }

    void SaveAges()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            var all = File.Exists(_agesPath)
                ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, IconAge>>>(File.ReadAllText(_agesPath)) ?? new()
                : new Dictionary<string, Dictionary<string, IconAge>>();
            all[_exePath.ToLowerInvariant()] = _ages;
            File.WriteAllText(_agesPath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Log.Write("tray.json save: " + e.Message);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_TRAY)
        {
            int evt = (int)((long)m.LParam & 0xFFFF);
            if (evt is NIN_SELECT or NIN_KEYSELECT)
            {
                SetForegroundWindow(Handle);
                LeftClicked?.Invoke();
            }
            else if (evt == WM_CONTEXTMENU)
            {
                SetForegroundWindow(Handle);
                RightClicked?.Invoke();
            }
            return;
        }
        if (m.Msg == WM_HOTKEY)
        {
            HotkeyPressed?.Invoke((int)m.WParam);
            return;
        }
        if (m.Msg == WM_DEVICECHANGE)
        {
            DevicesChanged?.Invoke();
        }
        else if (_taskbarCreated != 0 && m.Msg == (int)_taskbarCreated)
        {
            // Explorer restarted: every icon must be added again, oldest first.
            foreach (var (key, e) in _entries.Where(kv => kv.Value.Added).OrderBy(kv => FirstShown(kv.Key)).ToList())
            {
                e.Added = false;
                Add(key, e);
            }
            TaskbarRecreated?.Invoke();
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var key in _entries.Keys.ToList()) Remove(key);
        if (_balloonIcon != IntPtr.Zero) DestroyIcon(_balloonIcon);
        DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
}
