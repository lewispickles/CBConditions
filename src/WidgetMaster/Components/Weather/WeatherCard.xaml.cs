using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WidgetMaster.Components.Weather;

/// <summary>Weather now and for the rest of today at the chosen postcode. Refreshes every 5 minutes.</summary>
public partial class WeatherCard : WidgetCard
{
    static readonly TimeSpan Every = TimeSpan.FromMinutes(5), RetryAfter = TimeSpan.FromMinutes(1), StaleAfter = TimeSpan.FromHours(2);

    readonly DispatcherTimer _timer = new() { Interval = Every };
    readonly TaskCompletionSource _ready = new();
    WeatherReport? _report;
    DateTime _updated;
    bool _started, _failed;
    string _location = "";   // what _report is for
    int _request;

    public WeatherCard(Settings settings) : base(settings)
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await RefreshAsync();
        Render();
    }

    string LocationKey => FormattableString.Invariant($"{Settings.WeatherLatitude},{Settings.WeatherLongitude}");

    public override void Start()
    {
        _timer.Start();
        if (_started) return;
        _started = true;
        _ = RefreshAsync();
    }

    public override void Stop()
    {
        _timer.Stop();
        _started = false;
    }

    public override void ApplySettings()
    {
        if (LocationKey != _location)
        {
            _report = null;
            _failed = false;
            if (_started) _ = RefreshAsync();
        }
        Render();
    }

    public override Task WhenReadyAsync() => _ready.Task;

    public override async Task RefreshAsync()
    {
        int request = ++_request;   // a newer request (e.g. the postcode changed) wins
        var location = _location = LocationKey;
        try
        {
            if (Settings.WeatherLatitude is not { } lat || Settings.WeatherLongitude is not { } lon) return;
            var report = await WeatherService.FetchAsync(lat, lon);
            if (request != _request || location != LocationKey) return;
            _report = report;
            _updated = DateTime.Now;
            _failed = false;
        }
        catch
        {
            if (request != _request) return;
            _failed = true;
        }
        finally
        {
            if (request == _request)
            {
                _timer.Interval = _failed ? RetryAfter : Every;
                Render();
                _ready.TrySetResult();
            }
        }
    }

    void Render()
    {
        bool hasPlace = Settings.WeatherLatitude != null;
        PlaceText.Text = hasPlace ? $"  ·  {Settings.WeatherPlace}" : "";
        PlaceText.ToolTip = Settings.WeatherPostcode;

        // An old forecast is worse than none.
        var r = _report != null && DateTime.Now - _updated < StaleAfter ? _report : null;
        SetupPanel.Visibility = r == null ? Visibility.Visible : Visibility.Collapsed;
        Body.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
        SetupBtn.Visibility = hasPlace ? Visibility.Collapsed : Visibility.Visible;
        if (r == null)
        {
            UpdatedText.Text = "";
            SetupText.Text = !hasPlace ? "Add your postcode to see today's weather."
                : _failed ? "Can't reach the weather service. Trying again every minute." : "Loading the forecast…";
            return;
        }

        UpdatedText.Text = (_failed ? "Offline · " : "Updated ") + _updated.ToString("HH:mm");
        NowIcon.Content = WeatherIcon.Draw(r.Sky, r.Day, 62);
        TempText.Text = Degrees(r.Temp);
        ConditionText.Text = WeatherReport.Describe(r.Code, r.Day);
        FeelsText.Text = $"Feels like {Degrees(r.FeelsLike)}";
        RangeText.Text = $"High {Degrees(r.High)} · Low {Degrees(r.Low)}";

        var warnings = WeatherService.Warnings(r);
        WarningStrip.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = string.Join("\n", warnings.Take(3));

        WindRun.Text = $"{r.Wind:0}";
        WindSub.Text = $"now, {WeatherService.Compass(r.WindFrom)}";
        WindSub.ToolTip = $"Wind from the {WeatherService.Compass(r.WindFrom)}";

        var gust = r.Ahead.MaxBy(h => h.Gust)!;
        bool gustNow = r.Gust >= gust.Gust || gust.Time <= r.Now;
        double top = Math.Max(r.Gust, gust.Gust);
        GustRun.Text = $"{top:0}";
        GustSub.Text = gustNow ? "peak now" : $"peak {WeatherService.Clock12(gust.Time)}";
        GustText.Foreground = Level(top >= 60 ? 2 : top >= 40 ? 1 : 0);

        var (kind, chance, when) = WeatherService.Wet(r);
        WetLabel.Text = kind;
        WetValue.Text = $"{chance}%";
        WetSub.Text = chance < 10 ? "unlikely" : when <= r.Now ? "now" : $"peak {WeatherService.Clock12(when)}";
        WetValue.Foreground = kind != "RAIN" && chance >= 20 ? Level(1) : chance >= 50 ? new SolidColorBrush(Color.FromRgb(0x7D, 0xB8, 0xFC)) : Level(0);

        HumidityValue.Text = $"{r.Humidity}%";

        HoursLabel.Text = r.RestOfToday ? "REST OF TODAY" : "NEXT 6 HOURS";
        Hours.Children.Clear();
        // Six evenly spread hours, always including the first and last.
        int n = Math.Min(6, r.Ahead.Count);
        for (int i = 0; i < n; i++)
        {
            var hour = r.Ahead[n == 1 ? 0 : (int)Math.Round(i * (r.Ahead.Count - 1) / (n - 1.0))];
            if (i == 0) hour = hour with { Temp = r.Temp, Code = r.Code, Day = r.Day, Wind = r.Wind, Gust = r.Gust, Humidity = r.Humidity };
            Hours.Children.Add(HourCell(hour, i == 0));
        }
    }

    UIElement HourCell(WeatherHour h, bool first)
    {
        TextBlock Text(string s, double size, string brush, FontWeight? weight = null) => new()
        {
            Text = s, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)FindResource(brush), FontWeight = weight ?? FontWeights.Normal,
        };
        var cell = new StackPanel
        {
            ToolTip = $"{WeatherReport.Describe(h.Code, h.Day)}, {h.WetChance}% chance of rain or snow\nWind {h.Wind:0} mph, gusts {h.Gust:0} mph, humidity {h.Humidity}%",
            Background = Brushes.Transparent,
        };
        cell.Children.Add(Text(first ? "Now" : WeatherService.Clock12(h.Time), 10.5, "TextSecondary"));
        var icon = WeatherIcon.Draw(h.Sky, h.Day, 28);
        icon.Margin = new Thickness(0, 3, 0, 2);
        cell.Children.Add(icon);
        cell.Children.Add(Text(Degrees(h.Temp), 12.5, "TextPrimary", FontWeights.SemiBold));
        var wet = Text($"{h.WetChance}%", 10, "TextTertiary");
        if (h.WetChance >= 20) wet.Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xB8, 0xFC));
        cell.Children.Add(wet);
        return cell;
    }

    static string Degrees(double c) => $"{Math.Round(c, MidpointRounding.AwayFromZero) + 0.0:0}°";

    Brush Level(int level) => level switch
    {
        2 => new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)),
        1 => new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
        _ => (Brush)FindResource("TextPrimary"),
    };

    void MenuBtn_Click(object sender, RoutedEventArgs e) => RequestMenu((UIElement)sender);
    void Setup_Click(object sender, RoutedEventArgs e) => RequestSettings("weather");
}
