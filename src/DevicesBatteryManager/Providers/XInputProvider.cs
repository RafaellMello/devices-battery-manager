using System.Runtime.InteropServices;

namespace DevicesBatteryManager.Providers;

/// <summary>
/// Xbox controllers through XInput: the Xbox 360 wireless receiver, the Xbox Wireless Adapter and cables.
/// XInput gives only four battery levels, mapped to fixed percentages chosen by the user.
/// </summary>
public sealed class XInputProvider : IBatteryProvider
{
    const byte BatteryTypeDisconnected = 0x00;
    const byte BatteryTypeWired = 0x01;
    const byte BatteryTypeUnknown = 0xFF;

    // "Low" maps below 20 % so the ring turns red as soon as the controller reports low battery.
    static readonly int[] LevelPercent = { 5, 15, 75, 100 };
    static readonly string[] LevelName = { "vazia", "baixa", "média", "cheia" };

    public string Name => "XInput";
    public TimeSpan Interval => TimeSpan.FromSeconds(60);

    public Task<IReadOnlyList<BatteryReading>> ReadAsync(CancellationToken ct) => Task.Run(Read, ct);

    IReadOnlyList<BatteryReading> Read()
    {
        var slots = new List<(int Slot, byte Type, byte Level)>();
        for (int slot = 0; slot < 4; slot++)
        {
            if (XInputGetCapabilities((uint)slot, 0, out _) != 0) continue;
            if (XInputGetBatteryInformation((uint)slot, 0, out var battery) != 0) continue;
            if (battery.Type == BatteryTypeDisconnected) continue;
            slots.Add((slot, battery.Type, battery.Level));
        }

        // An Xbox controller connected over Bluetooth also takes an XInput slot, but it is already listed
        // with its exact percentage by BluetoothProvider. Drop as many slots, starting with those that
        // cannot tell their battery type.
        int duplicates = BluetoothProvider.ConnectedXboxControllers;
        while (duplicates-- > 0 && slots.Count > 0)
        {
            int index = slots.FindIndex(s => s.Type == BatteryTypeUnknown);
            slots.RemoveAt(index >= 0 ? index : slots.Count - 1);
        }

        var result = new List<BatteryReading>();
        foreach (var (slot, type, level) in slots)
        {
            var name = slots.Count > 1 ? $"Controle Xbox {slot + 1}" : "Controle Xbox";
            var key = $"xinput:{slot}";
            if (type == BatteryTypeWired)
            {
                result.Add(new BatteryReading(key, name, DeviceKind.Gamepad, 100, Charging: true, "no cabo"));
                continue;
            }
            int lv = Math.Clamp((int)level, 0, 3);
            result.Add(new BatteryReading(key, name, DeviceKind.Gamepad, LevelPercent[lv], Charging: false,
                $"nível: {LevelName[lv]} (aproximado)"));
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BatteryInformation { public byte Type; public byte Level; }

    [StructLayout(LayoutKind.Sequential)]
    struct Capabilities
    {
        public byte Type, SubType;
        public ushort Flags;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
        public ushort LeftMotor, RightMotor;
    }

    [DllImport("xinput1_4.dll")]
    static extern uint XInputGetCapabilities(uint userIndex, uint flags, out Capabilities capabilities);

    [DllImport("xinput1_4.dll")]
    static extern uint XInputGetBatteryInformation(uint userIndex, byte devType, out BatteryInformation information);
}
