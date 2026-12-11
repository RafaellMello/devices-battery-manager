using HidSharp;

namespace DevicesBatteryManager.Providers;

/// <summary>
/// Sony DualSense and DualSense Edge, over USB or Bluetooth, read from the controller's own HID input report.
/// The battery byte holds the level in tenths (low nibble) and the power state (high nibble).
/// </summary>
public sealed class DualSenseProvider : IBatteryProvider
{
    const int SonyVendor = 0x054C;
    static readonly int[] Products = { 0x0CE6, 0x0DF2 }; // DualSense, DualSense Edge

    public string Name => "DualSense";
    public TimeSpan Interval => TimeSpan.FromSeconds(60);

    public Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct) => Task.Run(Read, ct);

    IReadOnlyList<BatteryReading> Read()
    {
        var result = new List<BatteryReading>();
        int index = 0;
        foreach (var device in DeviceList.Local.GetHidDevices(SonyVendor))
        {
            if (!Products.Contains(device.ProductID)) continue;
            BatteryReading? reading = null;
            try { reading = ReadOne(device); }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // Windows keeps the HID node of a paired controller that is switched off; reading it fails.
            }
            if (reading is null) continue;
            index++;
            result.Add(reading with { Name = index > 1 ? $"{reading.Name} {index}" : reading.Name });
        }
        return result;
    }

    static BatteryReading? ReadOne(HidDevice device)
    {
        if (!device.TryOpen(out var stream)) return null;
        using (stream)
        {
            stream.ReadTimeout = 400;
            bool bluetooth = device.GetMaxInputReportLength() > 64;
            bool askedFullMode = false;

            for (int attempt = 0; attempt < 12; attempt++)
            {
                byte[] report;
                try { report = stream.Read(); }
                catch (TimeoutException) { continue; }

                int offset;
                if (bluetooth && report[0] == 0x31) offset = 54;
                else if (!bluetooth && report[0] == 0x01) offset = 53;
                else
                {
                    // Over Bluetooth the controller starts with a short report that has no battery.
                    // Reading feature report 0x05 (calibration) switches it to the full 0x31 report.
                    if (bluetooth && !askedFullMode)
                    {
                        askedFullMode = true;
                        var feature = new byte[Math.Max(41, device.GetMaxFeatureReportLength())];
                        feature[0] = 0x05;
                        try { stream.GetFeature(feature); } catch (IOException) { }
                    }
                    continue;
                }

                if (report.Length <= offset) return null;
                byte b = report[offset];
                int level = b & 0x0F;
                int state = b >> 4; // 0 discharging, 1 charging, 2 full
                int percent = Math.Min(100, level * 10 + 5);
                if (state == 2) percent = 100;
                string name = device.ProductID == 0x0DF2 ? "DualSense Edge" : "DualSense";
                string key = $"dualsense:{(bluetooth ? "bt" : "usb")}:{SafeSerial(device)}";
                return new BatteryReading(key, name, DeviceKind.Gamepad, percent, Charging: state is 1 or 2,
                    state == 2 ? "carga completa" : bluetooth ? "Bluetooth" : "cabo USB");
            }
        }
        return null;
    }

    static string SafeSerial(HidDevice device)
    {
        try
        {
            var serial = device.GetSerialNumber();
            if (!string.IsNullOrWhiteSpace(serial)) return serial;
        }
        catch { }
        return device.DevicePath.GetHashCode().ToString("X8");
    }
}
