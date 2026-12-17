using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WidgetMaster.Components;

namespace WidgetMaster;

public partial class MainWindow : Window
{
    public Settings Settings { get; } = Settings.Load();
    readonly Dictionary<string, WidgetCard> _cards = new();
    Updater.Release? _pendingUpdate;
    SettingsWindow? _settingsWindow;

    const double Gap = 14;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopPin.Apply(this);
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        ApplySettings();
    }

    bool _placed;

    /// <summary>
    /// When the widget grows or shrinks (new column, component toggled, scaled), a widget sitting on the right
    /// half of its screen keeps its right edge where it is; then it's nudged so it never goes off-screen.
    /// </summary>
    void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_placed || _resizing || _resizingFromLeftActive) return;
        var wa = WorkAreaFor(new Rect(Left, Top, Math.Max(1, e.PreviousSize.Width), Math.Max(1, e.PreviousSize.Height)));
        double oldRight = Left + e.PreviousSize.Width;
        double oldCenter = Left + e.PreviousSize.Width / 2;
        if (e.WidthChanged && oldCenter > wa.Left + wa.Width / 2)
            Left = oldRight - e.NewSize.Width;
        KeepOnScreen();
    }

    void KeepOnScreen()
    {
        var wa = WorkAreaFor(new Rect(Left, Top, ActualWidth, ActualHeight));
        // The 14px transparent shadow margin may hang over the edge.
        if (Left + ActualWidth - 14 > wa.Right) Left = wa.Right - ActualWidth + 14;
        if (Left + 14 < wa.Left) Left = wa.Left - 14;
        if (Top + 14 < wa.Top) Top = wa.Top - 14;
    }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    struct RECT { public int L, T, R, B; }
    struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    /// <summary>Work area (DIPs) of the monitor containing most of <paramref name="dip"/>.</summary>
    Rect WorkAreaFor(Rect dip)
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null) return SystemParameters.WorkArea;
        var toDev = src.CompositionTarget.TransformToDevice;
        var a = toDev.Transform(dip.TopLeft);
        var b = toDev.Transform(dip.BottomRight);
        var r = new RECT { L = (int)a.X, T = (int)a.Y, R = (int)b.X, B = (int)b.Y };
        var mon = MonitorFromRect(ref r, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return SystemParameters.WorkArea;
        var fromDev = src.CompositionTarget.TransformFromDevice;
        return new Rect(fromDev.Transform(new Point(mi.rcWork.L, mi.rcWork.T)), fromDev.Transform(new Point(mi.rcWork.R, mi.rcWork.B)));
    }

    async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        PlaceWindow();
        if (SnapshotPath is not null)
        {
            await Task.WhenAny(Task.WhenAll(_cards.Values.Where(c => c.Parent != null).Select(c => c.WhenReadyAsync())), Task.Delay(30000));
            await SaveSnapshotAsync(this, SnapshotPath);
            Application.Current.Shutdown();
            return;
        }
        if (SnapshotSettingsPath is not null)
        {
            var sw = new SettingsWindow(this);
            sw.Show();
            await Task.Delay(3500);
            await SaveSnapshotAsync(sw, SnapshotSettingsPath);
            Application.Current.Shutdown();
            return;
        }
        if (Settings.CheckForUpdates) await CheckForUpdateAsync(silent: true);
    }

    // ------------------------------------------------------------------ components & layout

    /// <summary>(Re)builds the columns from settings and starts/stops components. Safe to call any time.</summary>
    public void ApplySettings()
    {
        Settings.NormalizeLayout(ComponentRegistry.All.Select(c => c.Id));
        ApplyScale(Settings.Scale);

        foreach (var col in ColumnsHost.Children.OfType<StackPanel>()) col.Children.Clear();
        ColumnsHost.Children.Clear();

        int shownColumns = 0;
        foreach (var column in Settings.Columns)
        {
            var enabled = column.Where(Settings.IsEnabled).ToList();
            if (enabled.Count == 0) continue;

            var panel = new StackPanel { Margin = new Thickness(shownColumns > 0 ? Gap : 0, 0, 0, 0) };
            for (int i = 0; i < enabled.Count; i++)
            {
                var card = GetCard(enabled[i]);
                if (card == null) continue;
                card.Margin = new Thickness(0, i > 0 ? Gap : 0, 0, 0);
                panel.Children.Add(card);
            }
            ColumnsHost.Children.Add(panel);
            shownColumns++;
        }

        foreach (var (id, card) in _cards)
        {
            if (Settings.IsEnabled(id)) { card.ApplySettings(); card.Start(); }
            else card.Stop();
        }

        EmptyCard.Visibility = shownColumns == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshComponent(string id)
    {
        if (_cards.TryGetValue(id, out var card) && Settings.IsEnabled(id)) _ = card.RefreshAsync();
    }

    WidgetCard? GetCard(string id)
    {
        if (_cards.TryGetValue(id, out var card)) return card;
        var info = ComponentRegistry.Get(id);
        if (info == null) return null;
        card = info.Create(Settings);
        card.MenuRequested += target => ShowMenu(target);
        card.SettingsRequested += section => OpenSettings(section);
        _cards[id] = card;
        return card;
    }

    // ------------------------------------------------------------------ position & drag

    void PlaceWindow()
    {
        var wa = SystemParameters.WorkArea;
        double left = Settings.Left ?? wa.Right - ActualWidth - 10;
        double top = Settings.Top ?? wa.Top + 10;

        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        if (left < vl - ActualWidth + 80 || left > vr - 80 || top < vt - 10 || top > vb - 80)
        {
            left = wa.Right - ActualWidth - 10;
            top = wa.Top + 10;
        }
        Left = left;
        Top = top;
        KeepOnScreen();
        _placed = true;
    }

    void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Settings.Locked || e.ButtonState != MouseButtonState.Pressed || e.Handled) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        SaveSizeAndPosition();
    }

    // ------------------------------------------------------------------ resize

    const double MinScale = 0.6, MaxScale = 2.2;
    bool _resizing, _resizeFromLeft, _resizingFromLeftActive;
    Point _resizeStartCursor;
    double _resizeStartScale, _resizeStartRightEdge, _resizeStartW, _resizeStartH;

    public void ApplyScale(double scale)
    {
        scale = Math.Clamp(double.IsFinite(scale) ? scale : 1, MinScale, MaxScale);
        RootScale.ScaleX = RootScale.ScaleY = scale;
        Settings.Scale = scale;
    }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    struct POINT { public int X, Y; }

    Point CursorDip()
    {
        GetCursorPos(out var p);
        var src = PresentationSource.FromVisual(this);
        return src?.CompositionTarget?.TransformFromDevice.Transform(new Point(p.X, p.Y)) ?? new Point(p.X, p.Y);
    }

    void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Settings.Locked) return;
        _resizing = true;
        _resizeFromLeft = (sender as FrameworkElement)?.Tag as string == "L";
        _resizeStartCursor = CursorDip();
        _resizeStartScale = RootScale.ScaleX;
        _resizeStartRightEdge = Left + ActualWidth;
        _resizeStartW = Root.ActualWidth * _resizeStartScale;
        _resizeStartH = Root.ActualHeight * _resizeStartScale;
        ((UIElement)sender).CaptureMouse();
    }

    void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing) return;
        var p = CursorDip();
        double dx = p.X - _resizeStartCursor.X;
        if (_resizeFromLeft) dx = -dx;
        double dy = p.Y - _resizeStartCursor.Y;
        double factor = 1 + (dx / _resizeStartW + dy / _resizeStartH) / 2;
        ApplyScale(_resizeStartScale * factor);
        if (_resizeFromLeft)
        {
            _resizingFromLeftActive = true;
            UpdateLayout();
            Left = _resizeStartRightEdge - ActualWidth;
            _resizingFromLeftActive = false;
        }
        _settingsWindow?.SyncScale();
    }

    void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        ((UIElement)sender).ReleaseMouseCapture();
        SaveSizeAndPosition();
    }

    void Root_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Settings.Locked || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ApplyScale(RootScale.ScaleX * Math.Pow(1.06, e.Delta / 120.0));
        SaveSizeAndPosition();
        _settingsWindow?.SyncScale();
        e.Handled = true;
    }

    public void SaveSizeAndPosition()
    {
        Settings.Scale = RootScale.ScaleX;
        Settings.Left = Left;
        Settings.Top = Top;
        Settings.Save();
    }

    // ------------------------------------------------------------------ menu

    void ShowMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Settings…", () => OpenSettings(null)));
        menu.Items.Add(Item("Refresh all", () => { foreach (var c in _cards.Values) _ = c.RefreshAsync(); }));
        var lockItem = Item("Lock position & size", () => { Settings.Locked = !Settings.Locked; Settings.Save(); _settingsWindow?.SyncFromSettings(); });
        lockItem.IsChecked = Settings.Locked;
        menu.Items.Add(lockItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Check for updates", () => _ = CheckForUpdateAsync(silent: false)));
        menu.Items.Add(Item("About / GitHub", () => Open(Updater.RepoUrl)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Exit", () => Application.Current.Shutdown()));
        menu.IsOpen = true;
    }

    static MenuItem Item(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    public void OpenSettings(string? section)
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
        if (section != null) _settingsWindow.ScrollToSection(section);
    }

    // ------------------------------------------------------------------ updates

    public async Task CheckForUpdateAsync(bool silent)
    {
        try { _pendingUpdate = await Updater.CheckAsync(); }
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
            UpdateSub.Text = $"Widget Master v{Updater.Current}";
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
            UpdateSub.Text = "Installing… Widget Master will restart.";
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

    protected override void OnClosed(EventArgs e)
    {
        foreach (var c in _cards.Values) c.Stop();
        base.OnClosed(e);
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    // ------------------------------------------------------------------ dev aid: --snapshot / --snapshot-settings

    public string? SnapshotPath { get; set; }
    public string? SnapshotSettingsPath { get; set; }

    static async Task SaveSnapshotAsync(Window w, string path)
    {
        await Task.Delay(400);
        w.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(w);
        double width = w.ActualWidth, height = w.ActualHeight;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x55, 0x70)), null, new Rect(0, 0, width, height));
            var content = (FrameworkElement)w.Content;
            var offset = content.TranslatePoint(new Point(0, 0), w);
            var bounds = VisualTreeHelper.GetDescendantBounds(content);
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds },
                null, new Rect(offset.X + bounds.X, offset.Y + bounds.Y, bounds.Width, bounds.Height));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        await using var fs = File.Create(path);
        enc.Save(fs);
    }
}
