using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace WidgetMaster;

/// <summary>User settings, stored in %APPDATA%\WidgetMaster\settings.json.</summary>
public class Settings
{
    // ---- Window ----
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Locked { get; set; }
    /// <summary>Widget size multiplier (drag a bottom corner, Ctrl+scroll, or the slider in Settings).</summary>
    public double Scale { get; set; } = 1.0;
    public bool CheckForUpdates { get; set; } = true;

    // ---- Components & layout ----
    /// <summary>Columns left→right, each a list of component ids top→bottom. Every known component appears once.</summary>
    public List<List<string>> Columns { get; set; } = new();
    public List<string> DisabledComponents { get; set; } = new();

    // ---- CB Conditions ----
    /// <summary>Your location. Used to pick the nearest ionosondes and for daylight times. Default: central UK.</summary>
    public double Latitude { get; set; } = 52.48;
    public double Longitude { get; set; } = -1.90;
    public int RefreshSeconds { get; set; } = 30;

    // ---- PC Stats ----
    public bool ShowCpuUsage { get; set; } = true;
    public bool ShowCpuTemp { get; set; } = true;
    public bool ShowGpuUsage { get; set; } = true;
    public bool ShowGpuTemp { get; set; } = true;
    public bool ShowRam { get; set; } = true;
    public bool Fahrenheit { get; set; }

    // ---- Weather ----
    public string? WeatherPostcode { get; set; }
    public string? WeatherPlace { get; set; }
    /// <summary>Where the postcode is; null = not set up.</summary>
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }

    // ---- Bin reminders (Leeds) ----
    public string? BinPostcode { get; set; }
    /// <summary>The council's id for the chosen address; null = reminders are off.</summary>
    public string? BinAddressId { get; set; }
    public string? BinAddress { get; set; }
    /// <summary>Collection dates (yyyy-MM-dd) whose reminder was hidden.</summary>
    public List<string> BinHidden { get; set; } = new();
    /// <summary>Notifications already sent (yyyy-MM-dd:before / yyyy-MM-dd:day).</summary>
    public List<string> BinNotified { get; set; } = new();

    // ------------------------------------------------------------------

    public bool IsEnabled(string id) => !DisabledComponents.Contains(id);

    public void SetEnabled(string id, bool enabled)
    {
        DisabledComponents.Remove(id);
        if (!enabled) DisabledComponents.Add(id);
    }

    /// <summary>Makes sure every known component is in exactly one column and there are no empty columns.</summary>
    public void NormalizeLayout(IEnumerable<string> knownIds)
    {
        var known = knownIds.ToList();
        var seen = new HashSet<string>();
        foreach (var col in Columns)
            col.RemoveAll(id => !known.Contains(id) || !seen.Add(id));
        Columns.RemoveAll(c => c.Count == 0);
        if (Columns.Count == 0)   // first run
            Columns = new[] { new[] { "cb" }, new[] { "pcstats", "weather" } }
                .Select(c => c.Where(id => known.Contains(id) && seen.Add(id)).ToList()).Where(c => c.Count > 0).ToList();
        if (Columns.Count == 0) Columns.Add(new List<string>());
        // A component that's new in this version joins the column with the fewest cards.
        foreach (var id in known)
            if (seen.Add(id)) Columns.MinBy(c => c.Count)!.Add(id);
    }

    /// <summary>Dev aid: WIDGETMASTER_DATA uses another folder (and lets a test copy run beside the real one).</summary>
    public static readonly string? TestFolder = Environment.GetEnvironmentVariable("WIDGETMASTER_DATA");

    public static string Folder => TestFolder ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WidgetMaster");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Settings from v1 (CB Conditions), migrated on first run.</summary>
    static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CBConditions", "settings.json");

    public static Settings Load()
    {
        foreach (var path in new[] { FilePath, LegacyFilePath })
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings();
            }
            catch { /* corrupt file: try the next / defaults */ }
        }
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
    const string ValueName = "WidgetMaster";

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
        key.DeleteValue("CBConditions", false);   // v1 name
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, false);
    }
}
