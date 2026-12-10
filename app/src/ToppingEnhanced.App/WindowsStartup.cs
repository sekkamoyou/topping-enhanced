using System;
using Microsoft.Win32;

namespace ToppingEnhanced.App;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "ToppingEnhanced";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string { Length: > 0 };
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --minimized", RegistryValueKind.String);
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
