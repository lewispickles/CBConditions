using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LibreHardwareMonitor.Hardware;

namespace WidgetMaster.Components.PcStats;

public record PcSample(
    double? CpuUsage, TempReading? CpuTemp,
    double? GpuUsage, TempReading? GpuTemp,
    ulong RamUsed, ulong RamTotal);

public partial class PcStatsCard : WidgetCard
{
    const int History = 60;
    readonly List<double> _cpuHist = new(), _gpuHist = new();
    CancellationTokenSource? _cts;
    SystemMonitor? _mon;
    PcSample? _last;
    int _samples;
    readonly TaskCompletionSource _ready = new();

    /// <summary>Where CPU temperature currently comes from (shown in Settings).</summary>
    public static string CpuTempStatus { get; private set; } = "Checking…";
    public static bool CpuTempAvailable { get; private set; }

    public PcStatsCard(Settings settings) : base(settings)
    {
        InitializeComponent();
    }

    public override void Start()
    {
        ApplySettings();
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => SampleLoop(ct));
    }

    public override void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    public override Task WhenReadyAsync() => _ready.Task;

    void MenuBtn_Click(object sender, RoutedEventArgs e) => RequestMenu((UIElement)sender);
    void CpuTempHint_Click(object sender, MouseButtonEventArgs e) { RequestSettings("pcstats"); e.Handled = true; }

    // ------------------------------------------------------------------ sampling (background thread)

    async Task SampleLoop(CancellationToken ct)
    {
        try { _mon ??= new SystemMonitor(); }
        catch { return; }

        Dispatcher.Invoke(() =>
        {
            CpuNameRun.Text = "  " + _mon.CpuName;
            GpuNameRun.Text = _mon.Gpu != null ? "  " + _mon.Gpu.Name : "  not detected";
        });

        TempReading? cpuT = null, gpuT = null;
        int tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _mon.Collect();
                if (tick++ % 2 == 0) (cpuT, gpuT) = ReadTemps();
                var mem = _mon.Memory();
                var s = new PcSample(_mon.CpuUsage(), cpuT, _mon.GpuUsage(), gpuT, mem?.used ?? 0, mem?.total ?? 0);
                _ = Dispatcher.InvokeAsync(() => Render(s));
            }
            catch { }
            try { await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { break; }
        }
    }

    int _gpuDirectMisses;
    LhmGpuFallback? _lhmGpu;

    (TempReading? cpu, TempReading? gpu) ReadTemps()
    {
        TempReading? cpu = null, gpu = null;

        // GPU: Windows graphics kernel first (no extra software needed).
        if (Settings.ShowGpuTemp && _mon!.GpuTemp() is double g) { gpu = new(g, "Windows"); _gpuDirectMisses = 0; }
        else _gpuDirectMisses++;

        bool wantCpu = Settings.ShowCpuTemp;
        bool wantGpu = Settings.ShowGpuTemp && gpu == null;

        if (wantCpu || wantGpu)
        {
            var h = TempSources.ReadHelper();
            if (h?.CpuTemp is double hc) cpu = new(hc, "Widget Master sensor helper");
            if (wantGpu && h?.GpuTemp is double hg) gpu = new(hg, "Widget Master sensor helper");
        }
        if ((wantCpu && cpu == null) || (wantGpu && gpu == null))
        {
            var (c, gg) = TempSources.ReadMonitorApps();
            cpu ??= wantCpu ? c : null;
            gpu ??= wantGpu ? gg : null;
        }
        if ((wantCpu && cpu == null) || (wantGpu && gpu == null))
        {
            var (c, gg) = TempSources.ReadHwinfo();
            cpu ??= wantCpu ? c : null;
            gpu ??= wantGpu ? gg : null;
        }
        if (wantCpu && cpu == null && _mon!.AcpiTemp() is double a) cpu = new(a, "ACPI thermal zone (approximate)");

        // Last resort for GPUs whose driver doesn't report to Windows: vendor APIs via LibreHardwareMonitor.
        if (Settings.ShowGpuTemp && gpu == null && _gpuDirectMisses >= 3)
        {
            _lhmGpu ??= new LhmGpuFallback();
            if (_lhmGpu.Read() is double lg) gpu = new(lg, "GPU driver");
        }

        if (wantCpu)
        {
            CpuTempAvailable = cpu != null;
            CpuTempStatus = cpu != null ? $"Reading from {cpu.Source}" : "Not available on this PC without a sensor driver";
        }
        return (cpu, gpu);
    }

    // ------------------------------------------------------------------ rendering (UI thread)

    public override void ApplySettings()
    {
        bool cpu = Settings.ShowCpuUsage || Settings.ShowCpuTemp;
        bool gpu = Settings.ShowGpuUsage || Settings.ShowGpuTemp;
        CpuBlock.Visibility = cpu ? Visibility.Visible : Visibility.Collapsed;
        GpuBlock.Visibility = gpu ? Visibility.Visible : Visibility.Collapsed;
        RamBlock.Visibility = Settings.ShowRam ? Visibility.Visible : Visibility.Collapsed;
        AllOffText.Visibility = !cpu && !gpu && !Settings.ShowRam ? Visibility.Visible : Visibility.Collapsed;

        SetUsageVisible(CpuUsagePanel, CpuSparkHost, Settings.ShowCpuUsage);
        SetUsageVisible(GpuUsagePanel, GpuSparkHost, Settings.ShowGpuUsage);
        CpuTempPanel.Visibility = Settings.ShowCpuTemp ? Visibility.Visible : Visibility.Collapsed;
        GpuTempPanel.Visibility = Settings.ShowGpuTemp ? Visibility.Visible : Visibility.Collapsed;

        // Blocks are spaced with a top margin; the first visible one sits under the header.
        bool first = true;
        foreach (var b in new[] { CpuBlock, GpuBlock, RamBlock })
        {
            if (b.Visibility != Visibility.Visible) continue;
            b.Margin = new Thickness(0, first ? 14 : 10, 0, 0);
            first = false;
        }
        if (_last != null) Render(_last);
    }

    static void SetUsageVisible(FrameworkElement number, FrameworkElement spark, bool on)
    {
        number.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        spark.Visibility = on ? Visibility.Visible : Visibility.Hidden;
    }

    static readonly Color Green = Color.FromRgb(0x4A, 0xDE, 0x80), Amber = Color.FromRgb(0xFB, 0xBF, 0x24),
        Red = Color.FromRgb(0xF8, 0x71, 0x71), Blue = Color.FromRgb(0x60, 0xA5, 0xFA);

    void Render(PcSample s)
    {
        _last = s;
        if (s.CpuUsage is double cu) Push(_cpuHist, cu);
        if (s.GpuUsage is double gu) Push(_gpuHist, gu);

        CpuUsageText.Text = s.CpuUsage is double c ? $"{c:0}%" : "–";
        GpuUsageText.Text = s.GpuUsage is double g ? $"{g:0}%" : "–";
        SetTemp(CpuTempText, s.CpuTemp, warn: 70, hot: 85);
        SetTemp(GpuTempText, s.GpuTemp, warn: 75, hot: 88);

        bool hint = Settings.ShowCpuTemp && s.CpuTemp == null && ++_samples > 3;
        CpuTempHint.Visibility = hint ? Visibility.Visible : Visibility.Collapsed;

        if (s.RamTotal > 0)
        {
            double used = s.RamUsed / 1073741824.0, total = s.RamTotal / 1073741824.0, pct = used / total * 100;
            RamUsedRun.Text = $"{used:0.0} GB";
            RamTotalRun.Text = $" / {total:0} GB";
            RamPctText.Text = $"{pct:0}%";
            var col = pct >= 90 ? Red : pct >= 80 ? Amber : Blue;
            RamFill.Background = new SolidColorBrush(col);
            RamFill.Width = Math.Max(0, RamBarHost.ActualWidth * pct / 100);
        }

        DrawSpark(CpuSparkHost, CpuSpark, CpuSparkFill, _cpuHist);
        DrawSpark(GpuSparkHost, GpuSpark, GpuSparkFill, _gpuHist);

        if (_cpuHist.Count >= 2) _ready.TrySetResult();
    }

    void SetTemp(TextBlock tb, TempReading? t, double warn, double hot)
    {
        if (t == null)
        {
            tb.Text = "–";
            tb.Foreground = (Brush)FindResource("TextTertiary");
            tb.ToolTip = null;
            return;
        }
        double v = Settings.Fahrenheit ? t.Celsius * 9 / 5 + 32 : t.Celsius;
        tb.Text = $"{v:0}°{(Settings.Fahrenheit ? "F" : "C")}";
        tb.Foreground = new SolidColorBrush(t.Celsius >= hot ? Red : t.Celsius >= warn ? Amber : Green);
        tb.ToolTip = $"Source: {t.Source}";
    }

    static void Push(List<double> h, double v)
    {
        h.Add(v);
        if (h.Count > History) h.RemoveAt(0);
    }

    void Spark_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawSpark(CpuSparkHost, CpuSpark, CpuSparkFill, _cpuHist);
        DrawSpark(GpuSparkHost, GpuSpark, GpuSparkFill, _gpuHist);
    }

    static void DrawSpark(FrameworkElement host, Polyline line, Polygon fill, List<double> h)
    {
        double w = host.ActualWidth, ht = host.ActualHeight;
        var pts = new PointCollection();
        if (w > 0 && h.Count > 1)
        {
            double step = w / (History - 1);
            double x0 = w - (h.Count - 1) * step;
            for (int i = 0; i < h.Count; i++)
                pts.Add(new Point(x0 + i * step, ht - 1 - Math.Clamp(h[i], 0, 100) / 100 * (ht - 2)));
        }
        line.Points = pts;
        var poly = new PointCollection(pts);
        if (pts.Count > 1)
        {
            poly.Add(new Point(pts[^1].X, ht));
            poly.Add(new Point(pts[0].X, ht));
        }
        fill.Points = poly;
    }
}

/// <summary>GPU temperature through vendor APIs (NVAPI / ADL / IGCL) when the driver doesn't report to Windows.</summary>
sealed class LhmGpuFallback
{
    Computer? _computer;
    bool _failed;

    public double? Read()
    {
        if (_failed) return null;
        try
        {
            if (_computer == null)
            {
                _computer = new Computer { IsGpuEnabled = true };
                _computer.Open();
            }
            var temps = new List<(string, double)>();
            foreach (var hw in _computer.Hardware)
            {
                hw.Update();
                foreach (var s in hw.Sensors)
                    if (s.SensorType == SensorType.Temperature && s.Value is float v && v > 0) temps.Add((s.Name, v));
            }
            var t = TempSources.Pick(temps, TempSources.GpuPreferred);
            if (t == null) _failed = true;
            return t;
        }
        catch
        {
            _failed = true;
            return null;
        }
    }
}
