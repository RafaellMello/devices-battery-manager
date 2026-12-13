using HidSharp;

namespace DevicesBatteryManager.Providers;

/// <summary>
/// 2.4 GHz mice built on Compx chips (USB vendor 0x3554), such as the Digital Alliance Carbon Z1.
/// The receiver has a vendor collection (usage page 0xFF02) with 17-byte reports, report ID 0x08:
///   08 03 .. -> link status, reply byte 6 = 1 when the mouse is awake and linked;
///   08 04 .. -> power, reply byte 6 = percent, byte 7 = charging, bytes 8..9 = millivolts (big-endian).
/// The last byte of every frame makes all 17 bytes sum to 0x55.
/// The mouse only answers while awake, so the last reading is kept while it sleeps, and the
/// receiver is polled every few seconds until the first reading arrives.
/// </summary>
public sealed class CompxProvider : IBatteryProvider
{
    const int Vendor = 0x3554;
    const byte ReportId = 0x08;
    const byte CmdStatus = 0x03;
    const byte CmdPower = 0x04;

    readonly Dictionary<string, (BatteryReading Reading, DateTime At)> _last = new();
    volatile bool _waitingFirstReading;

    public string Name => "Compx";
    public TimeSpan Interval => _waitingFirstReading ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60);

    public Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct) => Task.Run(Read, ct);

    IReadOnlyList<BatteryReading> Read()
    {
        var present = new HashSet<string>();
        bool waiting = false;

        foreach (var device in DeviceList.Local.GetHidDevices(Vendor))
        {
            if (device.GetMaxInputReportLength() != 17 || device.GetMaxOutputReportLength() != 17) continue;

            string key = "compx:" + StableId(device);
            present.Add(key);

            BatteryReading? reading = null;
            try { reading = Query(device, key); }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
            {
                Log.Write($"Compx {key}: {e.Message}");
            }

            if (reading is not null) _last[key] = (reading, DateTime.Now);
            else if (_last.TryGetValue(key, out var old))
                _last[key] = (old.Reading with { Detail = $"dormindo · última leitura às {old.At:HH:mm}", Stale = true }, old.At);
            else waiting = true;
        }

        foreach (var gone in _last.Keys.Where(k => !present.Contains(k)).ToList()) _last.Remove(gone);
        _waitingFirstReading = waiting;
        return _last.Values.Select(v => v.Reading).ToList();
    }

    static BatteryReading? Query(HidDevice device, string key)
    {
        if (!device.TryOpen(out var stream)) return null;
        using (stream)
        {
            stream.ReadTimeout = 100;
            var status = Exchange(stream, CmdStatus);
            if (status is null || status[6] != 1) return null; // asleep or switched off

            for (int attempt = 0; attempt < 2; attempt++)
            {
                var power = Exchange(stream, CmdPower);
                if (power is null || power[6] > 100 || power[7] > 1) continue;

                int reported = power[6];
                bool charging = power[7] == 1;
                int millivolts = power[8] << 8 | power[9];
                string name = SafeName(device);
                bool validVoltage = millivolts is > 2500 and < 4600;

                // The firmware rounds up and stays at 100 % for days while the voltage drops, so the
                // percentage comes from the voltage. While charging the voltage reads high: use the firmware's.
                int percent = validVoltage && !charging ? LithiumPercent(millivolts) : reported;
                string detail = validVoltage
                    ? $"{millivolts / 1000.0:0.00} V · mouse informa {reported}% · 2.4 GHz"
                    : "2.4 GHz";
                return new BatteryReading(key, name, DeviceKind.Mouse, percent, charging, detail);
            }
        }
        return null;
    }

    // Resting voltage (mV) -> charge of a single-cell lithium battery (Li-ion/LiPo), typical discharge curve.
    static readonly (int Mv, int Percent)[] Curve =
    {
        (4200, 100), (4150, 95), (4110, 90), (4080, 85), (4020, 80), (3980, 75), (3950, 70),
        (3910, 65), (3870, 60), (3850, 55), (3840, 50), (3820, 45), (3800, 40), (3790, 35),
        (3770, 30), (3750, 25), (3730, 20), (3710, 15), (3690, 10), (3610, 5), (3270, 0),
    };

    /// <summary>Battery percentage from the voltage, interpolated on <see cref="Curve"/>.</summary>
    public static int LithiumPercent(int millivolts)
    {
        if (millivolts >= Curve[0].Mv) return 100;
        for (int i = 1; i < Curve.Length; i++)
        {
            var (hiMv, hiPct) = Curve[i - 1];
            var (loMv, loPct) = Curve[i];
            if (millivolts >= loMv)
                return (int)Math.Round(loPct + (hiPct - loPct) * (millivolts - loMv) / (double)(hiMv - loMv));
        }
        return 0;
    }

    static byte[]? Exchange(HidStream stream, byte command)
    {
        stream.Write(Frame(command));
        var deadline = DateTime.UtcNow.AddMilliseconds(600);
        while (DateTime.UtcNow < deadline)
        {
            byte[] reply;
            try { reply = stream.Read(); }
            catch (TimeoutException) { continue; }
            if (reply.Length >= 17 && reply[0] == ReportId && reply[1] == command && Checksum(reply) == reply[16])
                return reply;
        }
        return null;
    }

    static byte[] Frame(byte command)
    {
        var frame = new byte[17];
        frame[0] = ReportId;
        frame[1] = command;
        frame[16] = Checksum(frame);
        return frame;
    }

    static byte Checksum(byte[] frame)
    {
        int sum = 0;
        for (int i = 0; i < 16; i++) sum += frame[i];
        return (byte)((0x55 - sum) & 0xFF);
    }

    static string SafeName(HidDevice device)
    {
        try
        {
            var name = device.GetProductName()?.Trim();
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }
        return "Mouse 2.4 GHz";
    }

    static string StableId(HidDevice device) => $"{device.ProductID:X4}";
}
