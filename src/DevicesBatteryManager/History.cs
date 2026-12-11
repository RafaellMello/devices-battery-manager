using System.Globalization;

namespace DevicesBatteryManager;

/// <summary>
/// Battery history per device (%APPDATA%\DevicesBatteryManager\history.csv, last 14 days) and the
/// "how long it lasts" estimate built from it.
///
/// The estimate only counts time the device was on and discharging: consecutive samples less than
/// 12 minutes apart (it is polled every minute and a sample is kept at least every 5 minutes), neither
/// charging. Drain rate = percent lost / hours of use; remaining = current percent / rate.
/// </summary>
public sealed class History
{
    readonly record struct Sample(DateTime At, int Percent, bool Charging);

    static readonly TimeSpan Keep = TimeSpan.FromDays(14);
    static readonly TimeSpan KeepEvery = TimeSpan.FromMinutes(5);
    const double MaxGapHours = 0.2;

    readonly string _path = Path.Combine(AppSettings.Folder, "history.csv");
    readonly Dictionary<string, List<Sample>> _data = new();

    public History() => Load();

    public void Record(BatteryReading r)
    {
        if (r.Stale) return;
        var now = DateTime.Now;
        if (!_data.TryGetValue(r.Key, out var list)) _data[r.Key] = list = new List<Sample>();
        if (list.Count > 0)
        {
            var last = list[^1];
            if (last.Percent == r.Percent && last.Charging == r.Charging && now - last.At < KeepEvery) return;
        }
        var sample = new Sample(now, r.Percent, r.Charging);
        list.Add(sample);
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.AppendAllText(_path, Line(r.Key, sample) + Environment.NewLine);
        }
        catch (Exception e)
        {
            Log.Write("History write: " + e.Message);
        }
    }

    /// <summary>Estimated time left, or null when charging or there is not enough history yet.</summary>
    public TimeSpan? Remaining(string key, int percent, bool charging)
    {
        // XInput only has four levels (100/75/15/5): a drain rate from those jumps would be nonsense.
        if (charging || key.StartsWith("xinput:", StringComparison.Ordinal)) return null;
        if (!_data.TryGetValue(key, out var list) || list.Count < 2) return null;

        double hours = 0, drop = 0;
        for (int i = 1; i < list.Count; i++)
        {
            var a = list[i - 1];
            var b = list[i];
            if (a.Charging || b.Charging) continue;
            double dt = (b.At - a.At).TotalHours;
            if (dt <= 0 || dt > MaxGapHours) continue; // device was off or asleep in between
            int d = a.Percent - b.Percent;
            if (d < 0) continue; // charged in between
            hours += dt;
            drop += d;
        }
        if (hours < 1 || drop < 5) return null;
        return TimeSpan.FromHours(percent / (drop / hours));
    }

    public static string Format(TimeSpan t)
    {
        if (t.TotalMinutes < 60) return $"~{Math.Max(5, (int)Math.Round(t.TotalMinutes / 5) * 5)} min";
        if (t.TotalHours < 10)
        {
            int h = (int)t.TotalHours;
            int m = (int)Math.Round((t.TotalMinutes - h * 60) / 10) * 10;
            if (m == 60) { h++; m = 0; }
            return m == 0 ? $"~{h}h" : $"~{h}h{m:00}";
        }
        if (t.TotalHours < 48) return $"~{(int)Math.Round(t.TotalHours)}h";
        return $"~{(int)Math.Round(t.TotalDays)} dias";
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var cutoff = DateTime.Now - Keep;
            bool pruned = false;
            foreach (var line in File.ReadLines(_path))
            {
                var p = line.Split(',');
                if (p.Length != 4) continue;
                if (!DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
                if (at < cutoff) { pruned = true; continue; }
                if (!int.TryParse(p[2], out var pct)) continue;
                if (!_data.TryGetValue(p[1], out var list)) _data[p[1]] = list = new List<Sample>();
                list.Add(new Sample(at, pct, p[3] == "1"));
            }
            if (pruned)
            {
                var lines = _data.SelectMany(kv => kv.Value.Select(s => (kv.Key, s)))
                    .OrderBy(x => x.s.At).Select(x => Line(x.Key, x.s));
                File.WriteAllLines(_path, lines);
            }
        }
        catch (Exception e)
        {
            Log.Write("History load: " + e.Message);
        }
    }

    static string Line(string key, Sample s) =>
        $"{s.At.ToString("s", CultureInfo.InvariantCulture)},{key.Replace(',', ';')},{s.Percent},{(s.Charging ? 1 : 0)}";
}
