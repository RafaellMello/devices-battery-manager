using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace DevicesBatteryManager.Providers;

/// <summary>
/// Bluetooth devices whose battery Windows already knows: Bluetooth LE devices with the Battery Service
/// (Xbox controller over BT, BT mice) and classic headsets that report it over Hands-Free (QCY H3).
///
/// Windows stores the level in DEVPKEY_Bluetooth_Battery on the device's nodes and keeps the last value
/// after the device disconnects, so only connected devices count. Which devices are connected comes from
/// two DeviceWatchers (classic and LE) that Windows keeps up to date for free, instead of asking each
/// device on every poll; with nothing connected a poll does no work at all.
/// </summary>
public sealed class BluetoothProvider : IBatteryProvider, IDisposable
{
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    const string AddressKey = "System.Devices.Aep.DeviceAddress";
    const string ConnectedKey = "System.Devices.Aep.IsConnected";
    static readonly Regex Address = new("[0-9A-F]{12}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Connected Xbox controllers seen over Bluetooth, read by <see cref="XInputProvider"/> to avoid listing them twice.</summary>
    public static volatile int ConnectedXboxControllers;

    readonly List<DeviceWatcher> _watchers = new();
    readonly ConcurrentDictionary<string, (ulong Address, string Name)> _connected = new(); // by watcher id
    readonly ConcurrentDictionary<ulong, DeviceKind> _kinds = new();
    int _watchersReady;

    /// <summary>Raised (on a worker thread) when a Bluetooth device connects or disconnects.</summary>
    public event Action? ConnectionsChanged;

    public string Name => "Bluetooth";
    public TimeSpan Interval => Polling.Interval;

    public BluetoothProvider()
    {
        Watch(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
        Watch(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
    }

    bool Ready => Volatile.Read(ref _watchersReady) == _watchers.Count && _watchers.Count > 0;

    public async Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct)
    {
        var connected = Ready ? _connected.Values.GroupBy(c => c.Address).ToDictionary(g => g.Key, g => g.First().Name) : null;
        if (connected is { Count: 0 })
        {
            ConnectedXboxControllers = 0;
            return Array.Empty<BatteryReading>();
        }

        // Only Bluetooth nodes (BTHENUM\..., BTHLE\..., BTHLEDEVICE\...): ~50 instead of every device on the PC.
        var nodes = await DeviceInformation.FindAllAsync("System.Devices.DeviceInstanceId:~<\"BTH\"", new[] { BatteryKey },
            DeviceInformationKind.Device);

        // A headset has several nodes (one per profile) that all carry the same address.
        var byAddress = new Dictionary<ulong, (bool LowEnergy, int Percent)>();
        foreach (var node in nodes)
        {
            if (!node.Properties.TryGetValue(BatteryKey, out var raw) || raw is null) continue;
            var id = node.Id.ToUpperInvariant();
            bool le = id.StartsWith(@"BTHLE");
            if (!le && !id.StartsWith(@"BTHENUM")) continue;

            var matches = Address.Matches(id);
            if (matches.Count == 0) continue;
            ulong address = Convert.ToUInt64(matches[^1].Value, 16);
            int percent = Math.Clamp(Convert.ToInt32(raw), 0, 100);

            byAddress[address] = byAddress.TryGetValue(address, out var prev)
                ? (prev.LowEnergy || le, percent)
                : (le, percent);
        }

        var result = new List<BatteryReading>();
        int xbox = 0;
        foreach (var (address, info) in byAddress)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                BatteryReading? reading;
                if (connected is null)
                {
                    // Watchers not ready yet (first seconds after start): ask the device itself.
                    reading = info.LowEnergy
                        ? await ReadLowEnergy(address, info.Percent)
                        : await ReadClassic(address, info.Percent);
                }
                else
                {
                    if (!connected.TryGetValue(address, out var name)) continue;
                    var kind = await KindOf(address, info.LowEnergy, name);
                    reading = new BatteryReading($"bt:{address:X12}",
                        string.IsNullOrWhiteSpace(name) ? "Dispositivo Bluetooth" : name, kind, info.Percent, Charging: false);
                }
                if (reading is null) continue;
                if (reading.Kind == DeviceKind.Gamepad && reading.Name.Contains("xbox", StringComparison.OrdinalIgnoreCase)) xbox++;
                result.Add(reading);
            }
            catch (Exception e)
            {
                Log.Write($"Bluetooth {address:X12}: {e.Message}");
            }
        }

        ConnectedXboxControllers = xbox;
        return result;
    }

    void Watch(string selector)
    {
        try
        {
            var watcher = DeviceInformation.CreateWatcher(selector, new[] { AddressKey, ConnectedKey });
            watcher.Added += (sender, d) =>
            {
                if (TryAddress(d.Properties, out var a)) _connected[d.Id] = (a, d.Name);
                Changed();
            };
            watcher.Updated += (sender, u) =>
            {
                // Leaving the "connected" filter normally raises Removed; handle an explicit false too.
                if (u.Properties.TryGetValue(ConnectedKey, out var c) && c is false && _connected.TryRemove(u.Id, out _))
                    Changed();
            };
            watcher.Removed += (sender, u) =>
            {
                if (_connected.TryRemove(u.Id, out _)) Changed();
            };
            watcher.EnumerationCompleted += (_, _) => Interlocked.Increment(ref _watchersReady);
            _watchers.Add(watcher);
            watcher.Start();
        }
        catch (Exception e)
        {
            Log.Write("Bluetooth watcher: " + e.Message);
        }
    }

    void Changed()
    {
        if (Ready) ConnectionsChanged?.Invoke();
    }

    static bool TryAddress(IReadOnlyDictionary<string, object> props, out ulong address)
    {
        address = 0;
        return props.TryGetValue(AddressKey, out var v) && v is string s &&
               ulong.TryParse(s.Replace(":", "").Replace("-", ""), System.Globalization.NumberStyles.HexNumber, null, out address);
    }

    /// <summary>Device type, looked up once per device (name first, then Bluetooth class/appearance).</summary>
    async Task<DeviceKind> KindOf(ulong address, bool lowEnergy, string name)
    {
        if (_kinds.TryGetValue(address, out var cached)) return cached;
        var kind = Kinds.FromName(name);
        if (kind == DeviceKind.Other)
        {
            if (lowEnergy)
            {
                using var d = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (d is not null) kind = KindFromAppearance(d.Appearance);
            }
            else
            {
                using var d = await BluetoothDevice.FromBluetoothAddressAsync(address);
                if (d is not null) kind = KindFromClass(d.ClassOfDevice);
            }
        }
        _kinds[address] = kind;
        return kind;
    }

    static async Task<BatteryReading?> ReadLowEnergy(ulong address, int percent)
    {
        using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
        if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected) return null;
        var name = string.IsNullOrWhiteSpace(device.Name) ? "Dispositivo Bluetooth" : device.Name;
        var kind = Kinds.FromName(name);
        if (kind == DeviceKind.Other) kind = KindFromAppearance(device.Appearance);
        return new BatteryReading($"bt:{address:X12}", name, kind, percent, Charging: false);
    }

    static async Task<BatteryReading?> ReadClassic(ulong address, int percent)
    {
        using var device = await BluetoothDevice.FromBluetoothAddressAsync(address);
        if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected) return null;
        var name = string.IsNullOrWhiteSpace(device.Name) ? "Dispositivo Bluetooth" : device.Name;
        var kind = Kinds.FromName(name);
        if (kind == DeviceKind.Other) kind = KindFromClass(device.ClassOfDevice);
        return new BatteryReading($"bt:{address:X12}", name, kind, percent, Charging: false);
    }

    static DeviceKind KindFromAppearance(BluetoothLEAppearance appearance)
    {
        if (appearance.Category != BluetoothLEAppearanceCategories.HumanInterfaceDevice) return DeviceKind.Other;
        var sub = appearance.SubCategory;
        if (sub == BluetoothLEAppearanceSubcategories.Mouse) return DeviceKind.Mouse;
        if (sub == BluetoothLEAppearanceSubcategories.Keyboard) return DeviceKind.Keyboard;
        if (sub == BluetoothLEAppearanceSubcategories.Gamepad || sub == BluetoothLEAppearanceSubcategories.Joystick) return DeviceKind.Gamepad;
        return DeviceKind.Other;
    }

    static DeviceKind KindFromClass(BluetoothClassOfDevice cod)
    {
        if (cod.MajorClass == BluetoothMajorClass.AudioVideo) return DeviceKind.Headphones;
        if (cod.MajorClass != BluetoothMajorClass.Peripheral) return DeviceKind.Other;
        // Peripheral minor class: bit 5 = pointing device, bit 4 = keyboard, low bits = joystick/gamepad.
        int minor = (int)cod.RawValue >> 2 & 0x3F;
        if ((minor & 0x20) != 0) return DeviceKind.Mouse;
        if ((minor & 0x10) != 0) return DeviceKind.Keyboard;
        if ((minor & 0x0F) is 1 or 2) return DeviceKind.Gamepad;
        return DeviceKind.Other;
    }

    public void Dispose()
    {
        foreach (var w in _watchers)
        {
            try { w.Stop(); } catch { }
        }
    }
}
