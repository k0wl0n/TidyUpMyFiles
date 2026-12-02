using Microsoft.Win32;

namespace TidyUpMyFiles.App.Platform;

/// <summary>Starts the app at sign-in through the current user's Run key. The key path is injectable so tests never touch the real one.</summary>
public sealed class LaunchAtLogin(string runKeyPath = LaunchAtLogin.DefaultRunKeyPath)
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private const string ValueName = "TidyUpMyFiles";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKeyPath);
            return key?.GetValue(ValueName) is string { Length: > 0 };
        }
    }

    public void Enable(string executablePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(runKeyPath);
        key.SetValue(ValueName, $"\"{executablePath}\"");
    }

    /// <summary>Removes the entry only when it starts this copy, so uninstalling one copy leaves another's alone.</summary>
    public void DisableIfPointsTo(string executablePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(runKeyPath);
        if (key?.GetValue(ValueName) is string value
            && string.Equals(value.Trim('"'), executablePath, StringComparison.OrdinalIgnoreCase))
        {
            Disable();
        }
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
