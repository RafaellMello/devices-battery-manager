#if DEBUG
namespace DevicesBatteryManager.Providers;

/// <summary>Debug builds only, with DBM_FAKE=1: fake devices to test icons and their order.</summary>
public sealed class FakeProvider : IBatteryProvider
{
    public string Name => "Fake";

    // DBM_FAKE_SALT gives the fake devices new keys, hence new tray GUIDs Windows has never seen.
    static readonly string Salt = Environment.GetEnvironmentVariable("DBM_FAKE_SALT") ?? "";

    readonly DateTime _start = DateTime.Now;

    // Polled every 5 s so the late device below shows up on time.
    public TimeSpan Interval => TimeSpan.FromSeconds(5);

    public Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct)
    {
        var list = new List<BatteryReading>
        {
            new("fake:headset" + Salt, "Fone teste", DeviceKind.Headphones, 40, false),
            new("fake:other" + Salt, "Outro teste", DeviceKind.Other, 90, false),
            new("fake:pad" + Salt, "Controle teste", DeviceKind.Gamepad, 15, false),
        };
        // A device that connects later and belongs in the middle of the row.
        // It charges and reaches 100 % later, to test the "fully charged" notification.
        var age = DateTime.Now - _start;
        if (age > TimeSpan.FromSeconds(20))
            list.Add(new("fake:mouse" + Salt, "Mouse teste", DeviceKind.Mouse, age > TimeSpan.FromSeconds(30) ? 100 : 70, true));
        return Task.FromResult<IReadOnlyList<BatteryReading>>(list);
    }
}
#endif
