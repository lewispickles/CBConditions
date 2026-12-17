using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WidgetMaster.Components.CbConditions;

public partial class CbConditionsCard : WidgetCard
{
    readonly DispatcherTimer _refreshTimer = new();
    DispatcherTimer? _retryTimer;
    Snapshot? _snapshot;
    DateTime? _lastSuccessLocal;
    bool _lastFetchFailed, _busy, _started;
    Assessment? _assessment;
    readonly TaskCompletionSource _firstData = new();

    public CbConditionsCard(Settings settings) : base(settings)
    {
        InitializeComponent();
        DrawArc(GaugeTrack, 1.0);
        _refreshTimer.Tick += async (_, _) => await RefreshCoreAsync(manual: false);
    }

    public override async void Start()
    {
        _refreshTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.RefreshSeconds, 15, 3600));
        _refreshTimer.Start();
        if (_started) return;
        _started = true;
        await RefreshCoreAsync(manual: true);
    }

    public override void Stop()
    {
        _refreshTimer.Stop();
        _retryTimer?.Stop();
        _retryTimer = null;
        _started = false;
    }

    /// <summary>Location changed etc.: force a full re-fetch.</summary>
    public override void ApplySettings()
    {
        _refreshTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.RefreshSeconds, 15, 3600));
        Render();
    }

    public override Task RefreshAsync() => RefreshCoreAsync(manual: true);
    public override Task WhenReadyAsync() => _firstData.Task;

    void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshCoreAsync(manual: true);
    void MenuBtn_Click(object sender, RoutedEventArgs e) => RequestMenu((UIElement)sender);

    // ------------------------------------------------------------------ data

    async Task RefreshCoreAsync(bool manual)
    {
        if (_busy) return;
        _busy = true;
        if (manual)
        {
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
            RefreshSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        try
        {
            var snap = await DataService.FetchAsync(Settings, _snapshot, force: manual);
            if (snap.AnyData)
            {
                _snapshot = snap;
                _lastSuccessLocal = DateTime.Now;
                _lastFetchFailed = false;
                if (!snap.AllOk) ScheduleQuickRetry();
            }
            else
            {
                _lastFetchFailed = true;
            }
        }
        catch
        {
            _lastFetchFailed = true;
        }
        finally
        {
            RefreshSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            _busy = false;
        }
        Render();
        if (_lastFetchFailed) ScheduleQuickRetry();
        _firstData.TrySetResult();
    }

    /// <summary>A feed was down: try again in 2 minutes rather than waiting for the normal refresh.</summary>
    void ScheduleQuickRetry()
    {
        if (_retryTimer != null || !_started) return;
        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _retryTimer.Tick += async (_, _) =>
        {
            _retryTimer?.Stop();
            _retryTimer = null;
            await RefreshCoreAsync(manual: false);
        };
        _retryTimer.Start();
    }

    // ------------------------------------------------------------------ rendering

    static readonly Dictionary<Level, Color> LevelColors = new()
    {
        [Level.Excellent] = Color.FromRgb(0x2D, 0xD4, 0xBF),
        [Level.Good] = Color.FromRgb(0x4A, 0xDE, 0x80),
        [Level.Fair] = Color.FromRgb(0xFB, 0xBF, 0x24),
        [Level.Poor] = Color.FromRgb(0xF8, 0x71, 0x71),
        [Level.Closed] = Color.FromRgb(0x94, 0xA3, 0xB8),
    };
    static readonly Color LocalBlue = Color.FromRgb(0x60, 0xA5, 0xFA);

    static SolidColorBrush Brush(Color c, byte alpha = 255) => new(Color.FromArgb(alpha, c.R, c.G, c.B));

    void Render()
    {
        UpdatedText.Text = _lastSuccessLocal is DateTime t
            ? (_lastFetchFailed ? $"Offline · {t:HH:mm}" : $"Updated {t:HH:mm:ss}")
            : (_lastFetchFailed ? "Offline" : "Loading…");
        LiveDot.Fill = Brush(_lastFetchFailed ? LevelColors[Level.Poor] : LevelColors[Level.Excellent]);

        if (_snapshot is null)
        {
            if (_lastFetchFailed)
            {
                LevelText.Text = "No data";
                HeadlineText.Text = "Can't reach the propagation feeds";
                DetailText.Text = "Check your internet connection. Retrying automatically.";
            }
            return;
        }

        var a = Propagation.Assess(_snapshot, Settings, DateTime.UtcNow);
        _assessment = a;
        var color = LevelColors[a.Level];

        ScoreText.Text = a.Score.ToString();
        LevelText.Text = a.Level.ToString();
        LevelText.Foreground = Brush(color);
        HeadlineText.Text = a.Headline;
        DetailText.Text = a.Detail;
        GaugeValue.Stroke = Brush(color);
        GaugeGlow.Color = color;
        DrawArc(GaugeValue, Math.Max(0.015, a.Score / 100.0));

        if (a.F2Muf is double muf)
        {
            MufValueText.Text = $"{muf:0.0} MHz";
            MufEstRun.Text = a.F2Estimated ? "(estimate)" : "";
            var mufLevel = muf >= 27 ? Level.Good : muf >= 25 ? Level.Fair : Level.Poor;
            MeterFill.Background = Brush(LevelColors[mufLevel]);
            MufValueText.Foreground = Brush(LevelColors[mufLevel]);
        }
        else
        {
            MufValueText.Text = "– MHz";
            MufEstRun.Text = "";
        }
        MufSourceText.Text = a.F2Source;
        EsText.Text = a.EsMuf is double es
            ? $"Sporadic-E MUF ≈ {es:0} MHz ({a.EsSource})"
            : (a.EsSource.Length > 0 ? a.EsSource : "No sporadic-E reported nearby");
        LayoutMeter();

        SfiText.Text = _snapshot.SfiBest?.ToString("0") ?? "–";
        var kp = _snapshot.KpBest;
        KpText.Text = kp?.ToString("0.#") ?? "–";
        KpText.Foreground = kp switch
        {
            >= 5 => Brush(LevelColors[Level.Poor]),
            >= 4 => Brush(LevelColors[Level.Fair]),
            _ => (Brush)FindResource("TextPrimary"),
        };
        XrayText.Text = Propagation.XRayClass(_snapshot.XRayFlux);
        XrayText.Foreground = (_snapshot.XRayFlux ?? 0) >= 1e-5
            ? Brush(LevelColors[Level.Fair])
            : (Brush)FindResource("TextPrimary");
        NoiseText.Text = _snapshot.NoiseBest?.Replace(" ", "") ?? "–";

        ModesList.ItemsSource = a.Modes.Select(m =>
        {
            var c = m.Pill.Contains("LOCAL") ? LocalBlue : LevelColors[m.Level];
            return new
            {
                m.Name,
                m.Sub,
                m.Note,
                m.Pill,
                PillBackground = Brush(c, 0x2A),
                PillForeground = Brush(c),
            };
        }).ToList();

        GoodForText.Text = a.GoodFor;
        TipText.Text = a.Tip;
    }

    const double MeterMin = 15, MeterMax = 40;

    void MeterHost_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutMeter();

    void LayoutMeter()
    {
        double w = MeterHost.ActualWidth;
        if (w <= 0) return;
        double X(double mhz) => Math.Clamp((mhz - MeterMin) / (MeterMax - MeterMin), 0, 1) * w;

        MeterFill.Width = _assessment?.F2Muf is double m ? Math.Max(6, X(m)) : 0;
        CbMarker.Margin = new Thickness(X(Propagation.CbMHz) - 1, 0, 0, 0);

        if (_assessment?.EsMuf is double es && es >= MeterMin)
        {
            EsMarker.Visibility = Visibility.Visible;
            EsMarker.Margin = new Thickness(X(es) - 1.5, -2, 0, 0);
        }
        else
        {
            EsMarker.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Draws a 270° gauge arc (open at the bottom) filled to <paramref name="fraction"/>.</summary>
    static void DrawArc(System.Windows.Shapes.Path path, double fraction)
    {
        const double cx = 46, cy = 46, r = 40, start = 135, sweepTotal = 270;
        double sweep = sweepTotal * Math.Clamp(fraction, 0, 1);
        Point P(double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));

        var fig = new PathFigure { StartPoint = P(start), IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment(P(start + sweep), new Size(r, r), 0, sweep > 180,
            SweepDirection.Clockwise, true));
        path.Data = new PathGeometry(new[] { fig });
    }
}
