using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace DevicesBatteryManager.Providers;

/// <summary>
/// Bluetooth devices whose battery Windows already knows: Bluetooth LE devices with the Battery Service
/// (Xbox controller over BT, BT mice) and classic headsets that report it over Hands-Free (QCY H3).
/// Windows stores the level in DEVPKEY_Bluetooth_Battery on the device's nodes and keeps the last value
/// after the device disconnects, so each device's live connection state is checked before it is shown.
/// </summary>
public sealed class BluetoothProvider : IBatteryProvider
{
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    static readonly Regex Address = new("[0-9A-F]{12}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Connected Xbox controllers seen over Bluetooth, read by <see cref="XInputProvider"/> to avoid listing them twice.</summary>
    public static volatile int ConnectedXboxControllers;

    public string Name => "Bluetooth";
    public TimeSpan Interval => TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct)
    {
        var nodes = await DeviceInformation.FindAllAsync("", new[] { BatteryKey }, DeviceInformationKind.Device);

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
                var reading = info.LowEnergy
                    ? await ReadLowEnergy(address, info.Percent)
                    : await ReadClassic(address, info.Percent);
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

    static async Task<BatteryReading?> ReadLowEnergy(ulong address, int percent)
    {
        using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
        if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected) return null;

        var name = string.IsNullOrWhiteSpace(device.Name) ? "Dispositivo Bluetooth" : device.Name;
        var kind = Kinds.FromName(name);
        if (kind == DeviceKind.Other)
        {
            var sub = device.Appearance.SubCategory;
            if (device.Appearance.Category == BluetoothLEAppearanceCategories.HumanInterfaceDevice)
            {
                if (sub == BluetoothLEAppearanceSubcategories.Mouse) kind = DeviceKind.Mouse;
                else if (sub == BluetoothLEAppearanceSubcategories.Keyboard) kind = DeviceKind.Keyboard;
                else if (sub == BluetoothLEAppearanceSubcategories.Gamepad || sub == BluetoothLEAppearanceSubcategories.Joystick) kind = DeviceKind.Gamepad;
            }
        }
        return new BatteryReading($"bt:{address:X12}", name, kind, percent, Charging: false);
    }

    static async Task<BatteryReading?> ReadClassic(ulong address, int percent)
    {
        using var device = await BluetoothDevice.FromBluetoothAddressAsync(address);
        if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected) return null;

        var name = string.IsNullOrWhiteSpace(device.Name) ? "Dispositivo Bluetooth" : device.Name;
        var kind = Kinds.FromName(name);
        if (kind == DeviceKind.Other)
        {
            var cod = device.ClassOfDevice;
            if (cod.MajorClass == BluetoothMajorClass.AudioVideo) kind = DeviceKind.Headphones;
            else if (cod.MajorClass == BluetoothMajorClass.Peripheral)
            {
                // Peripheral minor class: bit 7 = pointing device, bit 6 = keyboard, low bits = joystick/gamepad.
                int minor = (int)cod.RawValue >> 2 & 0x3F;
                if ((minor & 0x20) != 0) kind = DeviceKind.Mouse;
                else if ((minor & 0x10) != 0) kind = DeviceKind.Keyboard;
                else if ((minor & 0x0F) is 1 or 2) kind = DeviceKind.Gamepad;
            }
        }
        return new BatteryReading($"bt:{address:X12}", name, kind, percent, Charging: false);
    }
}
