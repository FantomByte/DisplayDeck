using Microsoft.Win32;

namespace DisplayDeck;

/// <summary>"Start with Windows" via the per-user Run key (no admin needed). Points at wherever the exe currently lives.</summary>
public static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "DisplayDeck";
    const string OldValueName = "SmartDisplayProfileSwitcher";
    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string s && s.Equals(Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Moves a Run entry made before the rename to the new name, pointing at this exe.</summary>
    public static void MigrateOldEntry()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue(OldValueName) is null) return;
            k.DeleteValue(OldValueName, throwOnMissingValue: false);
            k.SetValue(ValueName, Command);
            Log.Info("Start with Windows: moved to the new name.");
        }
        catch (Exception ex) { Log.Warn("Start with Windows: " + ex.Message); }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, Command);
        else k.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
