using Microsoft.Win32;

namespace DeskFences.Services;

// Starts Desk Fences with Windows. Per-user (HKCU), so no admin rights are needed.
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskFences";

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key == null)
            return;

        if (enabled)
            key.SetValue(ValueName, CurrentCommand);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    // The entry remembers the exe path from when it was ticked; after the exe moves (or a new
    // build runs from another folder) Windows would start the old one. Point it at this exe.
    public static void KeepUpToDate()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is string command && command != CurrentCommand)
            key.SetValue(ValueName, CurrentCommand);
    }

    private static string CurrentCommand => $"\"{Environment.ProcessPath}\"";
}
