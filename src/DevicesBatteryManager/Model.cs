namespace DevicesBatteryManager;

public enum DeviceKind { Gamepad, Headphones, Mouse, Keyboard, Other }

/// <summary>One connected device and its battery state, as a provider read it.</summary>
/// <param name="Key">Stable identity; also decides the tray icon's GUID, so Windows remembers its pin state.</param>
/// <param name="Detail">Extra tooltip line, e.g. "nível: média (aproximado)".</param>
/// <param name="Stale">True when the value is the last known one, not a fresh reading (e.g. a sleeping mouse).</param>
public sealed record BatteryReading(
    string Key,
    string Name,
    DeviceKind Kind,
    int Percent,
    bool Charging,
    string? Detail = null,
    bool Stale = false);

/// <summary>A reading combined with the user's settings (name, icon) and the battery-life estimate.</summary>
public sealed record DeviceView(
    string Key,
    string Name,
    DeviceKind Kind,
    int Percent,
    bool Charging,
    string? Detail,
    string? Estimate,
    bool Stale);

public static class Polling
{
    /// <summary>
    /// How often every source is checked, for new devices and battery levels. Device-change events
    /// also trigger a check at once, but not every connection raises one (a DualSense over Bluetooth
    /// can show up later than its pairing), so this is the longest a device can wait to appear.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
}

public interface IBatteryProvider
{
    string Name { get; }

    /// <summary>How long to wait before the next poll. May change between polls.</summary>
    TimeSpan Interval { get; }

    /// <summary>Returns every device of this source that is connected right now.</summary>
    Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct);
}

public static class Kinds
{
    /// <summary>Display order chosen by the user: controllers, mouse, headphones, then the rest.</summary>
    public static int Rank(DeviceKind kind) => kind switch
    {
        DeviceKind.Gamepad => 0,
        DeviceKind.Mouse => 1,
        DeviceKind.Headphones => 2,
        DeviceKind.Keyboard => 3,
        _ => 4,
    };

    public static string Label(DeviceKind kind) => kind switch
    {
        DeviceKind.Gamepad => "Controle",
        DeviceKind.Mouse => "Mouse",
        DeviceKind.Headphones => "Fone",
        DeviceKind.Keyboard => "Teclado",
        _ => "Outro",
    };

    public static DeviceKind FromName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("xbox") || n.Contains("controller") || n.Contains("dualsense") || n.Contains("gamepad") ||
            n.Contains("dualshock") || n.Contains("joy-con") || n.Contains("controle"))
            return DeviceKind.Gamepad;
        if (n.Contains("mouse") || n.Contains("mice")) return DeviceKind.Mouse;
        if (n.Contains("keyboard") || n.Contains("teclado")) return DeviceKind.Keyboard;
        if (n.Contains("qcy") || n.Contains("buds") || n.Contains("headphone") || n.Contains("headset") ||
            n.Contains("earphone") || n.Contains("fone") || n.Contains("airpods") || n.Contains("wh-") || n.Contains("wf-"))
            return DeviceKind.Headphones;
        return DeviceKind.Other;
    }
}
