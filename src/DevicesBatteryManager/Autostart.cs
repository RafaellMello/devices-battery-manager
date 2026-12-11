using Microsoft.Win32;

namespace DevicesBatteryManager;

/// <summary>Starts the app with Windows through HKCU\...\Run (the installer writes the same value).</summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "DevicesBatteryManager";

    static string Command => $"\"{Environment.ProcessPath ?? Application.ExecutablePath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps an existing Run entry pointing at this exe (e.g. after the install folder moved).</summary>
    public static void Repair()
    {
        try { if (IsEnabled) Set(true); } catch { }
    }
}
