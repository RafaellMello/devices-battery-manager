using System.Runtime.InteropServices;

namespace DevicesBatteryManager;

/// <summary>
/// Gives the pages the app is not using back to Windows after each round of readings. The app is idle
/// almost all the time, so its working set (the "Memory" column in Task Manager) stays small; pages it
/// needs again come back on their own.
/// </summary>
public static class Memory
{
    public static void Trim()
    {
        try
        {
            SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
