using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace CBConditions;

/// <summary>User settings, stored in %APPDATA%\CBConditions\settings.json.</summary>
public class Settings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Locked { get; set; }

    /// <summary>Widget size multiplier (drag a bottom corner or Ctrl+scroll). 1 = default.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Your location. Used to pick the nearest ionosondes and for daylight times. Default: central UK.</summary>
    public double Latitude { get; set; } = 52.48;
    public double Longitude { get; set; } = -1.90;

    /// <summary>How often the widget refreshes. Slow-changing feeds are throttled separately.</summary>
    public int RefreshSeconds { get; set; } = 30;
    public bool CheckForUpdates { get; set; } = true;

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CBConditions");

    static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>"Start with Windows" via the per-user Run key (same value the installer writes).</summary>
public static class AutoStart
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "CBConditions";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) != null;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, false);
    }
}
