using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevicesBatteryManager;

public enum IconMode { Device, Number, Alternate }

public sealed class DeviceSettings
{
    /// <summary>Name chosen by the user; null keeps the device's own name.</summary>
    public string? Alias { get; set; }

    /// <summary>Icon chosen by the user; null detects it automatically.</summary>
    public DeviceKind? Kind { get; set; }

    public bool Hidden { get; set; }

    /// <summary>Last name the device reported, to list hidden devices by name.</summary>
    public string? LastName { get; set; }
}

/// <summary>
/// User settings in %APPDATA%\DevicesBatteryManager\settings.json. Kept outside the install folder and
/// outside %LOCALAPPDATA%\DevicesBatteryManager (which the uninstaller clears), so reinstalling keeps them.
/// </summary>
public sealed class AppSettings
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DevicesBatteryManager");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public IconMode IconMode { get; set; } = IconMode.Device;

    /// <summary>Also show the devices on the taskbars of the other monitors, next to the clock.</summary>
    public bool ShowOnOtherTaskbars { get; set; } = true;
    public Dictionary<string, DeviceSettings> Devices { get; set; } = new();

    public DeviceSettings For(string key)
    {
        if (!Devices.TryGetValue(key, out var s)) Devices[key] = s = new DeviceSettings();
        return s;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception e)
        {
            Log.Write("Settings load: " + e.Message);
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e)
        {
            Log.Write("Settings save: " + e.Message);
        }
    }
}
