using System.Diagnostics;
using DevicesBatteryManager.Providers;
using DevicesBatteryManager.Ui;
using Microsoft.Win32;

namespace DevicesBatteryManager;

/// <summary>
/// Polls every battery source on its own schedule and keeps one tray icon per connected device, in the
/// order controllers > mouse > headphones > others. Left click opens the panel, right click the menu,
/// Ctrl+Alt+B the overlay. Refreshes at once when a device connects or disconnects, records history
/// for the battery-life estimate and notifies when a charging device reaches 100 %.
/// </summary>
public sealed class TrayApp : ApplicationContext
{
    const string IdleKey = "app:idle";
    const int OverlayHotkeyId = 1;
    const string OverlayHotkeyText = "Ctrl+Alt+B";
    const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;

    sealed class Source
    {
        public required IBatteryProvider Provider;
        public DateTime Due = DateTime.MinValue;
        public IReadOnlyList<BatteryReading> Last = Array.Empty<BatteryReading>();
    }

    /// <summary>DBM_PROFILE=1 logs the CPU time of each provider's poll.</summary>
    static readonly bool Profile = Environment.GetEnvironmentVariable("DBM_PROFILE") == "1";

    readonly List<Source> _sources;
    readonly TrayIcons _tray = new();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _alternateTimer = new() { Interval = 3000 };
    readonly ContextMenuStrip _menu = new();
    readonly SynchronizationContext _ui;
    readonly CancellationTokenSource _cts = new();
    readonly AppSettings _settings = AppSettings.Load();
    readonly History _history = new();
    readonly PanelForm _panel = new();
    readonly OverlayForm _overlay = new();
    readonly TaskbarStrips _strips = new();
    readonly Dictionary<string, bool> _fullState = new();
    readonly bool _hotkeyOk;
    bool _busy;
    bool _promotePending;
    bool _showNumber; // phase of the "alternate" icon mode
    List<DeviceView> _shown = new();
    Dictionary<string, (DeviceView View, bool Number)> _iconState = new();

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var bluetooth = new BluetoothProvider();
        bluetooth.ConnectionsChanged += () => _ui.Post(_ => RefreshSoon(TimeSpan.FromSeconds(2)), null);
        var providers = new List<IBatteryProvider>
        {
            bluetooth, // first: XInput uses its count of Bluetooth Xbox controllers
            new XInputProvider(),
            new DualSenseProvider(),
            new CompxProvider(),
        };
#if DEBUG
        if (Environment.GetEnvironmentVariable("DBM_FAKE") == "1") providers.Add(new FakeProvider());
#endif
        _sources = providers.Select(p => new Source { Provider = p }).ToList();

        _tray.LeftClicked += TogglePanel;
        _tray.RightClicked += ShowMenu;
        _tray.HotkeyPressed += id => { if (id == OverlayHotkeyId) ToggleOverlay(); };
        _strips.Enabled = _settings.ShowOnOtherTaskbars;
        _strips.LeftClicked += TogglePanel;
        _strips.RightClicked += ShowMenu;
        // Explorer recreates the secondary taskbars a moment after the main one.
        _tray.TaskbarRecreated += () =>
            Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => _ui.Post(_ => _strips.Relayout(), null));
        _tray.DevicesChanged += () => RefreshSoon(TimeSpan.FromSeconds(2));
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        _hotkeyOk = _tray.RegisterHotkey(OverlayHotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, Keys.B);
        if (!_hotkeyOk) Log.Write($"Hotkey {OverlayHotkeyText} is taken by another app");

        Autostart.Repair();

        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        _alternateTimer.Tick += (_, _) => { _showNumber = !_showNumber; UpdateTray(); };
        _alternateTimer.Enabled = _settings.IconMode == IconMode.Alternate;
        ShowIdleIcon();
    }

    void RefreshSoon(TimeSpan delay)
    {
        var due = DateTime.Now + delay;
        foreach (var s in _sources) if (s.Due > due) s.Due = due;
        Reschedule();
    }

    /// <summary>Sleeps until the next source is due, instead of waking up every second to check.</summary>
    void Reschedule()
    {
        if (_busy) return; // TickAsync reschedules when it ends
        var wait = _sources.Min(s => s.Due) - DateTime.Now;
        _timer.Stop();
        _timer.Interval = (int)Math.Clamp(wait.TotalMilliseconds, 50, 60_000);
        _timer.Start();
    }

    async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        _timer.Stop();
        try
        {
            bool changed = false;
            // Read every source due within the next 2 s together, so the app wakes up once per round.
            var batchUntil = DateTime.Now + TimeSpan.FromSeconds(2);
            foreach (var s in _sources)
            {
                if (s.Due > batchUntil) continue;
                var cpuBefore = Profile ? Process.GetCurrentProcess().TotalProcessorTime : TimeSpan.Zero;
                try
                {
                    s.Last = await Task.Run(() => s.Provider.ReadAsync(_cts.Token));
                    if (Profile)
                        Log.Write($"profile {s.Provider.Name}: {(Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds:0} ms CPU");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Write($"{s.Provider.Name}: {e}");
                    s.Last = Array.Empty<BatteryReading>();
                }
                s.Due = DateTime.Now + s.Provider.Interval;
                changed = true;
            }
            if (changed) OnNewReadings();
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (!_cts.IsCancellationRequested)
            {
                Memory.Trim();
                Reschedule();
            }
        }
    }

    List<BatteryReading> CurrentReadings() => _sources.SelectMany(s => s.Last)
        .GroupBy(r => r.Key).Select(g => g.First()).ToList();

    void OnNewReadings()
    {
        bool settingsChanged = false;
        foreach (var r in CurrentReadings())
        {
            _history.Record(r);
            CheckFullCharge(r);
            var ds = _settings.For(r.Key);
            if (ds.LastName != r.Name) { ds.LastName = r.Name; settingsChanged = true; }
        }
        if (settingsChanged) _settings.Save();
        UpdateTray();
    }

    List<DeviceView> BuildViews() => CurrentReadings()
        .Where(r => !_settings.For(r.Key).Hidden)
        .Select(r =>
        {
            var ds = _settings.For(r.Key);
            var remaining = _history.Remaining(r.Key, r.Percent, r.Charging);
            return new DeviceView(r.Key,
                string.IsNullOrWhiteSpace(ds.Alias) ? r.Name : ds.Alias!,
                ds.Kind ?? r.Kind,
                r.Percent, r.Charging, r.Detail,
                remaining is { } t ? History.Format(t) : null,
                r.Stale);
        })
        .OrderBy(v => Kinds.Rank(v.Kind))
        .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    void UpdateTray(bool force = false)
    {
        var views = BuildViews();
        bool light = IconRenderer.LightTaskbar();
        int size = SystemInformation.SmallIconSize.Width;
        bool number = _settings.IconMode == IconMode.Number || (_settings.IconMode == IconMode.Alternate && _showNumber);

        foreach (var key in _tray.Keys.Where(k => k != IdleKey && views.All(v => v.Key != k)).ToList())
        {
            Log.Write($"{key} disconnected or hidden");
            _tray.Remove(key);
            _iconState.Remove(key);
        }

        bool added = false;
        // Icons already shown first, then new ones oldest first; never-seen ones from the last wanted to the
        // first, so the first ends up newest = leftmost (see TrayIcons on how Windows orders them).
        var position = views.Select((v, i) => (v.Key, i)).ToDictionary(x => x.Key, x => x.i);
        foreach (var v in views.OrderBy(v => _iconState.ContainsKey(v.Key) ? 0 : 1)
                     .ThenBy(v => _tray.FirstShown(v.Key))
                     .ThenByDescending(v => position[v.Key]))
        {
            bool had = _iconState.TryGetValue(v.Key, out var old);
            if (!force && had && old.View == v && old.Number == number) continue;
            if (!had || old.View.Percent != v.Percent || old.View.Charging != v.Charging)
                Log.Write($"{v.Key} \"{v.Name}\" {v.Kind} {v.Percent}%{(v.Charging ? " charging" : "")} {v.Detail}");
            using var bmp = IconRenderer.Render(v.Kind, v.Percent, v.Charging, size, light, number);
            _tray.Set(v.Key, bmp, Tooltip(v));
            _iconState[v.Key] = (v, number);
            added |= !had;
        }

        if (views.Count == 0) ShowIdleIcon(force);
        else _tray.Remove(IdleKey);

        added |= _tray.EnsureOrder(views.Select(v => v.Key).ToList());
        _shown = views;

        if (_panel.Visible) _panel.SetItems(views);
        if (_overlay.Visible) _overlay.SetItems(views);
        _strips.Update(views, relayout: force);

        if (added && !_promotePending)
        {
            _promotePending = true;
            // Explorer writes the per-icon settings shortly after an icon first appears; until the app
            // promotes it, a new icon sits in the overflow menu. Check early, and again in case it was late.
            PromoteAfter(TimeSpan.FromSeconds(1.2), last: false);
            PromoteAfter(TimeSpan.FromSeconds(5), last: true);
        }
    }

    void PromoteAfter(TimeSpan delay, bool last) =>
        Task.Delay(delay).ContinueWith(_ => _ui.Post(_ =>
        {
            if (last) _promotePending = false;
            if (_tray.PromoteNewIcons()) _tray.Readd();
        }, null));

    void ShowIdleIcon(bool force = false)
    {
        if (!force && _tray.Keys.Contains(IdleKey)) return;
        using var bmp = IconRenderer.Render(DeviceKind.Other, null, false, SystemInformation.SmallIconSize.Width, IconRenderer.LightTaskbar());
        _tray.Set(IdleKey, bmp, "Bateria dos dispositivos\nNenhum dispositivo conectado");
    }

    static string Tooltip(DeviceView v)
    {
        var text = $"{v.Name}: {v.Percent}%";
        if (v.Charging) text += " ⚡ carregando";
        else if (v.Estimate is not null) text += $" · {v.Estimate} restantes";
        if (!string.IsNullOrEmpty(v.Detail)) text += "\n" + v.Detail;
        return text;
    }

    /// <summary>Notifies once when a charging device reaches 100 %. The first sighting never notifies.</summary>
    void CheckFullCharge(BatteryReading r)
    {
        // XInput reports "wired" as charging at 100 %, which says nothing about the battery.
        if (r.Key.StartsWith("xinput:", StringComparison.Ordinal) || r.Stale) return;
        bool full = r.Charging && r.Percent >= 100;
        bool known = _fullState.TryGetValue(r.Key, out var was);
        _fullState[r.Key] = full || (was && r.Charging && r.Percent >= 95);
        if (!known || !full || was) return;
        if (_settings.For(r.Key).Hidden) return;

        var ds = _settings.For(r.Key);
        var name = string.IsNullOrWhiteSpace(ds.Alias) ? r.Name : ds.Alias!;
        using var image = IconRenderer.Render(ds.Kind ?? r.Kind, 100, true, 48, lightTaskbar: false);
        _tray.Notify(r.Key, "Carga completa", $"{name} está com 100%. Já pode tirar do carregador.", image);
        Log.Write($"{r.Key} fully charged: notified");
    }

    void TogglePanel()
    {
        if (_panel.Visible) return; // it closes itself when it loses focus
        if (DateTime.Now - _panel.HiddenAt < TimeSpan.FromMilliseconds(400)) return; // this click just closed it
        _panel.ShowPanel(_shown, $"Clique direito: opções · {OverlayHotkeyText}: overlay");
    }

    void ToggleOverlay()
    {
        _overlay.Toggle(_shown);
        if (_overlay.Visible) RefreshSoon(TimeSpan.Zero);
    }

    static string Emoji(DeviceKind kind) => kind switch
    {
        DeviceKind.Gamepad => "🎮",
        DeviceKind.Headphones => "🎧",
        DeviceKind.Mouse => "🖱",
        DeviceKind.Keyboard => "⌨",
        _ => "🔋",
    };

    void ShowMenu()
    {
        _menu.Items.Clear();
        if (_shown.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("Nenhum dispositivo conectado") { Enabled = false });

        foreach (var v in _shown)
        {
            var label = $"{Emoji(v.Kind)}  {v.Name} — {v.Percent}%{(v.Charging ? " ⚡" : "")}";
            var item = new ToolStripMenuItem(label) { ForeColor = IconRenderer.RingColor(v.Percent) };
            AddDeviceOptions(item, v);
            _menu.Items.Add(item);
        }

        var hidden = _settings.Devices.Where(kv => kv.Value.Hidden).ToList();
        if (hidden.Count > 0)
        {
            var hiddenMenu = new ToolStripMenuItem("Dispositivos ocultos");
            foreach (var (key, ds) in hidden)
            {
                var name = ds.Alias ?? ds.LastName ?? key;
                hiddenMenu.DropDownItems.Add($"Mostrar \"{name}\"", null, (_, _) =>
                {
                    ds.Hidden = false;
                    _settings.Save();
                    UpdateTray();
                });
            }
            _menu.Items.Add(hiddenMenu);
        }

        _menu.Items.Add(new ToolStripSeparator());

        var modeMenu = new ToolStripMenuItem("Ícone na bandeja");
        foreach (var (mode, text) in new[]
                 {
                     (IconMode.Device, "Desenho do aparelho"),
                     (IconMode.Number, "Porcentagem"),
                     (IconMode.Alternate, "Alternar a cada 3 segundos"),
                 })
        {
            var m = new ToolStripMenuItem(text) { Checked = _settings.IconMode == mode };
            m.Click += (_, _) => SetIconMode(mode);
            modeMenu.DropDownItems.Add(m);
        }
        _menu.Items.Add(modeMenu);

        var strips = new ToolStripMenuItem("Mostrar na barra dos outros monitores") { Checked = _settings.ShowOnOtherTaskbars, CheckOnClick = true };
        strips.CheckedChanged += (_, _) =>
        {
            _settings.ShowOnOtherTaskbars = strips.Checked;
            _settings.Save();
            _strips.Enabled = strips.Checked;
            _strips.Update(_shown, relayout: true);
        };
        _menu.Items.Add(strips);

        _menu.Items.Add("Atualizar agora", null, (_, _) => RefreshSoon(TimeSpan.Zero));
        var autostart = new ToolStripMenuItem("Iniciar com o Windows") { Checked = Autostart.IsEnabled, CheckOnClick = true };
        autostart.CheckedChanged += (_, _) =>
        {
            try { Autostart.Set(autostart.Checked); }
            catch (Exception e) { Log.Write("Autostart: " + e.Message); }
        };
        _menu.Items.Add(autostart);
        _menu.Items.Add(new ToolStripMenuItem(_hotkeyOk
            ? $"Overlay: {OverlayHotkeyText}"
            : $"Overlay: {OverlayHotkeyText} (atalho em uso por outro programa)") { Enabled = false });
        _menu.Items.Add("Mostrar ícones na barra (configurações)…", null, (_, _) => OpenUri("ms-settings:taskbar"));
        _menu.Items.Add("Abrir pasta de log", null, (_, _) => OpenUri(Log.Folder));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Sair", null, (_, _) => ExitThread());

        _menu.Show(Cursor.Position);
    }

    void AddDeviceOptions(ToolStripMenuItem item, DeviceView v)
    {
        var ds = _settings.For(v.Key);

        item.DropDownItems.Add("Renomear…", null, (_, _) =>
        {
            var result = RenameForm.Ask(ds.Alias ?? v.Name, ds.LastName ?? v.Name);
            if (result is null) return;
            ds.Alias = result.Length == 0 ? null : result;
            _settings.Save();
            UpdateTray();
        });

        var kindMenu = new ToolStripMenuItem("Ícone");
        var auto = new ToolStripMenuItem("Automático") { Checked = ds.Kind is null };
        auto.Click += (_, _) => { ds.Kind = null; _settings.Save(); UpdateTray(); };
        kindMenu.DropDownItems.Add(auto);
        foreach (var kind in new[] { DeviceKind.Gamepad, DeviceKind.Mouse, DeviceKind.Headphones, DeviceKind.Keyboard, DeviceKind.Other })
        {
            var k = new ToolStripMenuItem(Kinds.Label(kind)) { Checked = ds.Kind == kind };
            k.Click += (_, _) => { ds.Kind = kind; _settings.Save(); UpdateTray(); };
            kindMenu.DropDownItems.Add(k);
        }
        item.DropDownItems.Add(kindMenu);

        item.DropDownItems.Add("Ocultar este dispositivo", null, (_, _) =>
        {
            ds.Hidden = true;
            _settings.Save();
            UpdateTray();
        });

        if (v.Detail is not null || v.Estimate is not null)
        {
            item.DropDownItems.Add(new ToolStripSeparator());
            if (v.Estimate is not null)
                item.DropDownItems.Add(new ToolStripMenuItem($"Duração estimada: {v.Estimate}") { Enabled = false });
            if (v.Detail is not null)
                item.DropDownItems.Add(new ToolStripMenuItem(v.Detail) { Enabled = false });
        }
    }

    void SetIconMode(IconMode mode)
    {
        _settings.IconMode = mode;
        _settings.Save();
        _showNumber = false;
        _alternateTimer.Enabled = mode == IconMode.Alternate;
        UpdateTray(force: true);
    }

    static void OpenUri(string uri)
    {
        try
        {
            Directory.CreateDirectory(Log.Folder);
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write("Open " + uri + ": " + e.Message); }
    }

    void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            _ui.Post(_ => UpdateTray(force: true), null);
    }

    void OnDisplayChanged(object? sender, EventArgs e) => _ui.Post(_ => UpdateTray(force: true), null);

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        _timer.Stop();
        _alternateTimer.Stop();
        foreach (var s in _sources) (s.Provider as IDisposable)?.Dispose();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _tray.Dispose();
        _menu.Dispose();
        _panel.Dispose();
        _overlay.Dispose();
        _strips.Dispose();
        base.ExitThreadCore();
    }
}
