using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CBConditions;

public partial class MainWindow : Window
{
    readonly Settings _settings = Settings.Load();
    readonly DispatcherTimer _refreshTimer = new();
    readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    Snapshot? _snapshot;
    DateTime? _lastSuccessLocal;
    bool _lastFetchFailed;
    bool _busy;
    Assessment? _assessment;
    Updater.Release? _pendingUpdate;

    public MainWindow()
    {
        InitializeComponent();
        DrawArc(GaugeTrack, 1.0);
        SourceInitialized += (_, _) => DesktopPin.Apply(this);
        Loaded += OnLoaded;

        _refreshTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(_settings.RefreshMinutes, 5, 120));
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _tickTimer.Tick += (_, _) => Render();   // time-of-day dependent bits + "x min ago"
    }

    async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        PlaceWindow();
        _refreshTimer.Start();
        _tickTimer.Start();
        await RefreshAsync();
        if (SnapshotPath is not null) { await SaveSnapshotAsync(SnapshotPath); return; }
        if (_settings.CheckForUpdates) await CheckForUpdateAsync(silent: true);
    }

    /// <summary>Dev aid: "CBConditions.exe --snapshot out.png" renders the widget to a PNG and exits.</summary>
    public string? SnapshotPath { get; set; }

    async Task SaveSnapshotAsync(string path)
    {
        await Task.Delay(500);
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var root = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX) + 28, (int)(root.ActualHeight * dpi.DpiScaleY) + 28,
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x55, 0x70)), null,
                new Rect(0, 0, root.ActualWidth + 28, root.ActualHeight + 28));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(14, 14, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        await using (var fs = File.Create(path)) enc.Save(fs);
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ position

    void PlaceWindow()
    {
        var wa = SystemParameters.WorkArea;
        double left = _settings.Left ?? wa.Right - ActualWidth - 10;
        double top = _settings.Top ?? wa.Top + 10;

        // Keep it on screen if monitors changed.
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        if (left < vl - ActualWidth + 80 || left > vr - 80 || top < vt - 10 || top > vb - 80)
        {
            left = wa.Right - ActualWidth - 10;
            top = wa.Top + 10;
        }
        Left = left;
        Top = top;
    }

    void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.Locked || e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Save();
    }

    // ------------------------------------------------------------------ data

    async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
        RefreshSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
        try
        {
            var snap = await DataService.FetchAsync(_settings);
            if (snap.AnyData)
            {
                _snapshot = snap;
                _lastSuccessLocal = DateTime.Now;
                _lastFetchFailed = false;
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
            ? (_lastFetchFailed ? $"Offline · {t:HH:mm}" : $"Updated {t:HH:mm}")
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

        var a = Propagation.Assess(_snapshot, _settings, DateTime.UtcNow);
        _assessment = a;
        var color = LevelColors[a.Level];

        // Hero
        ScoreText.Text = a.Score.ToString();
        LevelText.Text = a.Level.ToString();
        LevelText.Foreground = Brush(color);
        HeadlineText.Text = a.Headline;
        DetailText.Text = a.Detail;
        GaugeValue.Stroke = Brush(color);
        GaugeGlow.Color = color;
        DrawArc(GaugeValue, Math.Max(0.015, a.Score / 100.0));

        // MUF meter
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

        // Chips
        SfiText.Text = _snapshot.Sfi?.ToString("0") ?? "–";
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
        NoiseText.Text = string.IsNullOrWhiteSpace(_snapshot.Noise) ? "–" : _snapshot.Noise.Replace(" ", "");

        // Modes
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
        Canvas.SetLeft(CbMarker.Children[0], 0);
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

    // ------------------------------------------------------------------ updates

    async Task CheckForUpdateAsync(bool silent)
    {
        try
        {
            _pendingUpdate = await Updater.CheckAsync();
        }
        catch
        {
            _pendingUpdate = null;
            if (silent) return;
        }

        if (_pendingUpdate is { } r)
        {
            UpdateTitle.Text = $"Update available: v{r.Version}";
            UpdateSub.Text = $"You have v{Updater.Current}. Installs in a few seconds.";
            InstallBtn.Visibility = Visibility.Visible;
            InstallBtn.IsEnabled = true;
            InstallBtn.Content = "Update";
            UpdateBanner.Visibility = Visibility.Visible;
        }
        else if (!silent)
        {
            UpdateTitle.Text = "You're up to date";
            UpdateSub.Text = $"CB Conditions v{Updater.Current}";
            InstallBtn.Visibility = Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Visible;
        }
    }

    async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        InstallBtn.IsEnabled = false;
        InstallBtn.Content = "Downloading…";
        try
        {
            var progress = new Progress<double>(p => UpdateSub.Text = $"Downloading… {p:P0}");
            await Updater.DownloadAndRunAsync(_pendingUpdate, progress);
            UpdateSub.Text = "Installing… the widget will restart.";
            await Task.Delay(400);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateSub.Text = "Update failed: " + ex.Message;
            InstallBtn.Content = "Retry";
            InstallBtn.IsEnabled = true;
        }
    }

    void DismissUpdate_Click(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

    // ------------------------------------------------------------------ menu

    void MenuBtn_Click(object sender, RoutedEventArgs e)
    {
        Menu.PlacementTarget = (UIElement)sender;
        Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        Menu.IsOpen = true;
    }

    void Menu_Opened(object sender, RoutedEventArgs e)
    {
        MiLock.IsChecked = _settings.Locked;
        MiAutoStart.IsChecked = AutoStart.IsEnabled;
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    void Lock_Click(object sender, RoutedEventArgs e)
    {
        _settings.Locked = !_settings.Locked;
        _settings.Save();
    }

    void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        try { AutoStart.Set(!AutoStart.IsEnabled); } catch { }
    }

    async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckForUpdateAsync(silent: false);

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        _settings.Save();   // make sure the file exists
        Open(Path.Combine(Settings.Folder, "settings.json"));
    }

    void About_Click(object sender, RoutedEventArgs e) => Open(Updater.RepoUrl);

    void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }
}
