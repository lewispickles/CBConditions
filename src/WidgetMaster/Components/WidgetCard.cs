using System.Windows;
using System.Windows.Controls;
using WidgetMaster.Components.CbConditions;
using WidgetMaster.Components.PcStats;
using WidgetMaster.Components.Weather;

namespace WidgetMaster.Components;

/// <summary>
/// Base for every component shown on the widget. Each component is one self-contained card.
/// To add a component: create a WidgetCard subclass and register it in <see cref="ComponentRegistry"/>.
/// </summary>
public class WidgetCard : UserControl
{
    protected WidgetCard() : this(new Settings()) { }
    protected WidgetCard(Settings settings) { Settings = settings; }

    protected Settings Settings { get; }

    /// <summary>Called when the card becomes visible (enabled), and again after settings change.</summary>
    public virtual void Start() { }

    /// <summary>Called when the card is hidden (disabled) or the app exits: stop timers here.</summary>
    public virtual void Stop() { }

    /// <summary>Settings changed (options, units…). Re-render as needed.</summary>
    public virtual void ApplySettings() { }

    /// <summary>Manual "refresh everything".</summary>
    public virtual Task RefreshAsync() => Task.CompletedTask;

    /// <summary>Dev aid: wait until the first data has arrived (used by --snapshot).</summary>
    public virtual Task WhenReadyAsync() => Task.CompletedTask;

    public event Action<UIElement>? MenuRequested;
    public event Action<string>? SettingsRequested;

    protected void RequestMenu(UIElement target) => MenuRequested?.Invoke(target);
    protected void RequestSettings(string section) => SettingsRequested?.Invoke(section);
}

public record ComponentInfo(string Id, string Name, string Description, string Glyph, Func<Settings, WidgetCard> Create);

public static class ComponentRegistry
{
    public static readonly IReadOnlyList<ComponentInfo> All = new[]
    {
        new ComponentInfo("cb", "CB Conditions", "11m skip, MUF and solar data, with advice by mode",
            "", s => new CbConditionsCard(s)),
        new ComponentInfo("pcstats", "PC Stats", "CPU & GPU usage and temperature, RAM",
            "", s => new PcStatsCard(s)),
        new ComponentInfo("weather", "Weather", "Today's forecast: wind, gusts, rain, humidity",
            "\uE753", s => new WeatherCard(s)),
    };

    public static ComponentInfo? Get(string id) => All.FirstOrDefault(c => c.Id == id);
}
