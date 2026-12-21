using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WidgetMaster.Components;
using WidgetMaster.Components.Bins;
using WidgetMaster.Components.PcStats;
using WidgetMaster.Components.Weather;

namespace WidgetMaster;

public partial class SettingsWindow : Window
{
    readonly MainWindow _main;
    Settings S => _main.Settings;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _syncing;

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        SyncFromSettings();
        BuildBoard();
        _statusTimer.Tick += (_, _) => UpdateSensorStatus();
        _statusTimer.Start();
        Closed += (_, _) => { _statusTimer.Stop(); _binLookup?.Cancel(); };
    }

    /// <summary>Copies current settings into the controls.</summary>
    public void SyncFromSettings()
    {
        _syncing = true;
        ChkCpuUsage.IsChecked = S.ShowCpuUsage;
        ChkCpuTemp.IsChecked = S.ShowCpuTemp;
        ChkGpuUsage.IsChecked = S.ShowGpuUsage;
        ChkGpuTemp.IsChecked = S.ShowGpuTemp;
        ChkRam.IsChecked = S.ShowRam;
        RadC.IsChecked = !S.Fahrenheit;
        RadF.IsChecked = S.Fahrenheit;
        LatBox.Text = S.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
        LonBox.Text = S.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
        ChkAutoStart.IsChecked = AutoStart.IsEnabled;
        ChkLock.IsChecked = S.Locked;
        ChkUpdates.IsChecked = S.CheckForUpdates;
        VersionText.Text = $"Widget Master v{Updater.Current}";
        _syncing = false;
        SyncScale();
        UpdateSensorStatus();
        SyncBins();
        SyncWeather();
    }

    public void SyncScale()
    {
        _syncing = true;
        ScaleSlider.Value = S.Scale;
        ScaleText.Text = $"{S.Scale:P0}";
        _syncing = false;
    }

    public void ScrollToSection(string section)
    {
        FrameworkElement target = section switch
        {
            "pcstats" => SecPcStats,
            "cb" => SecCb,
            "weather" => SecWeather,
            "bins" => SecBins,
            "general" => SecGeneral,
            _ => SecLayout,
        };
        Dispatcher.InvokeAsync(() =>
        {
            var y = target.TransformToAncestor((Visual)Scroller.Content).Transform(new Point(0, 0)).Y;
            Scroller.ScrollToVerticalOffset(Math.Max(0, y - 8));
        }, DispatcherPriority.Loaded);
    }

    void Save()
    {
        S.Save();
        _main.ApplySettings();
    }

    // ================================================================== layout board

    const string DragFormat = "WidgetMaster.Component";
    Border? _indicator;
    Point _dragStart;
    string? _pressedId;

    /// <summary>Layout changed elsewhere (dragged on the widget).</summary>
    public void RefreshBoard() => BuildBoard();

    void BuildBoard()
    {
        S.NormalizeLayout(ComponentRegistry.All.Select(c => c.Id));
        Board.Children.Clear();

        for (int ci = 0; ci < S.Columns.Count; ci++)
        {
            var tiles = new StackPanel { Tag = "tiles" };
            foreach (var id in S.Columns[ci])
            {
                var info = ComponentRegistry.Get(id);
                if (info != null) tiles.Children.Add(MakeTile(info));
            }
            Board.Children.Add(MakeDropZone(ci, $"COLUMN {ci + 1}", tiles, isNewColumn: false));
        }

        // "+ New column" target
        var plus = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        plus.Children.Add(new TextBlock
        {
            Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18,
            Foreground = (Brush)FindResource("TextSecondary"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        plus.Children.Add(new TextBlock
        {
            Text = "New column", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2),
            Foreground = (Brush)FindResource("TextSecondary"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        plus.Children.Add(new TextBlock
        {
            Text = "Drop a tile here to\nput it side by side", FontSize = 10.5, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)FindResource("TextTertiary"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        Board.Children.Add(MakeDropZone(S.Columns.Count, null, plus, isNewColumn: true));
    }

    Grid MakeDropZone(int columnIndex, string? header, UIElement content, bool isNewColumn)
    {
        var outline = new Rectangle
        {
            RadiusX = 12, RadiusY = 12, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 },
            Stroke = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF)),
        };
        var inner = new StackPanel { Margin = new Thickness(10) };
        if (header != null)
        {
            inner.Children.Add(new TextBlock
            {
                Text = header, FontSize = 10, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextTertiary"), Margin = new Thickness(2, 0, 0, 8),
            });
        }
        else
        {
            inner.VerticalAlignment = VerticalAlignment.Center;
        }
        inner.Children.Add(content);

        var zone = new Grid
        {
            Width = isNewColumn ? 130 : 232,
            MinHeight = 168,
            Margin = new Thickness(0, 0, 12, 12),
            AllowDrop = true,
            Background = Brushes.Transparent,
            Tag = (columnIndex, isNewColumn),
        };
        zone.Children.Add(outline);
        zone.Children.Add(inner);
        zone.DragOver += Zone_DragOver;
        zone.DragLeave += Zone_DragLeave;
        zone.Drop += Zone_Drop;
        return zone;
    }

    Border MakeTile(ComponentInfo info)
    {
        bool enabled = S.IsEnabled(info.Id);

        // ⠿ drag handle: 2×3 dots
        var dots = new UniformGrid { Columns = 2, Rows = 3, Width = 9, Height = 14, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 6; i++)
            dots.Children.Add(new Ellipse { Width = 3, Height = 3, Fill = (Brush)FindResource("TextSecondary") });

        var icon = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0x5E, 0xEA, 0xD4)), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = info.Glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14,
                Foreground = (Brush)FindResource("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = info.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = enabled ? "Shown" : "Hidden", FontSize = 10.5,
            Foreground = enabled ? (Brush)FindResource("Accent") : (Brush)FindResource("TextTertiary"),
        });

        var tick = new CheckBox
        {
            Style = (Style)FindResource("Tick"), IsChecked = enabled, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = enabled ? "Untick to hide this component" : "Tick to show this component", Tag = info.Id,
        };
        tick.Click += Tile_Tick_Click;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 1); Grid.SetColumn(text, 2); Grid.SetColumn(tick, 3);
        grid.Children.Add(dots); grid.Children.Add(icon); grid.Children.Add(text); grid.Children.Add(tick);

        var tile = new Border
        {
            Child = grid, Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(10), Cursor = Cursors.SizeAll, Tag = info.Id,
            Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Opacity = enabled ? 1 : 0.6,
            ToolTip = "Drag to move · " + info.Description,
        };
        tile.MouseEnter += (_, _) => tile.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
        tile.MouseLeave += (_, _) => tile.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        tile.PreviewMouseLeftButtonDown += Tile_PreviewMouseLeftButtonDown;
        tile.PreviewMouseMove += Tile_PreviewMouseMove;
        return tile;
    }

    void Tile_Tick_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        S.SetEnabled((string)cb.Tag, cb.IsChecked == true);
        Save();
        BuildBoard();
    }

    void Tile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Clicking the tick box toggles; anywhere else on the tile starts a drag.
        if (e.OriginalSource is DependencyObject d && FindAncestor<CheckBox>(d) != null) { _pressedId = null; return; }
        _pressedId = (string)((Border)sender).Tag;
        _dragStart = e.GetPosition(this);
    }

    void Tile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedId == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragStart.X) < 4 && Math.Abs(p.Y - _dragStart.Y) < 4) return;

        var tile = (Border)sender;
        var id = _pressedId;
        _pressedId = null;
        tile.Opacity = 0.3;
        try
        {
            DragDrop.DoDragDrop(tile, new DataObject(DragFormat, id), DragDropEffects.Move);
        }
        finally
        {
            RemoveIndicator();
            BuildBoard();
        }
    }

    void Zone_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DragFormat)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = DragDropEffects.Move;

        var zone = (Grid)sender;
        Highlight(zone, true);
        var (_, isNew) = ((int, bool))zone.Tag;
        if (isNew) { RemoveIndicator(); return; }

        var tiles = TilesOf(zone);
        int index = InsertIndex(tiles, e.GetPosition(tiles));
        _indicator ??= new Border
        {
            Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 0, 4, 8),
            Background = (Brush)FindResource("Accent"), IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = (Color)FindResource("AccentColor"), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.8 },
        };
        if (_indicator.Parent is Panel old && (old != tiles || old.Children.IndexOf(_indicator) != index))
            old.Children.Remove(_indicator);
        if (_indicator.Parent == null)
            tiles.Children.Insert(Math.Min(index, tiles.Children.Count), _indicator);
    }

    void Zone_DragLeave(object sender, DragEventArgs e)
    {
        var zone = (Grid)sender;
        // DragLeave also fires when moving onto a child element: only clear when really outside.
        var p = e.GetPosition(zone);
        if (p.X >= 0 && p.Y >= 0 && p.X < zone.ActualWidth && p.Y < zone.ActualHeight) return;
        Highlight(zone, false);
        if (_indicator?.Parent is Panel parent && FindAncestor<Grid>(parent) == zone) parent.Children.Remove(_indicator);
    }

    void Zone_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DragFormat) is not string id) return;
        var zone = (Grid)sender;
        var (columnIndex, isNew) = ((int, bool))zone.Tag;

        // Where is it now?
        int fromCol = S.Columns.FindIndex(c => c.Contains(id));
        int fromIdx = fromCol >= 0 ? S.Columns[fromCol].IndexOf(id) : -1;

        if (isNew)
        {
            if (fromCol >= 0) S.Columns[fromCol].Remove(id);
            S.Columns.Add(new List<string> { id });
        }
        else
        {
            var tiles = TilesOf(zone);
            int index = InsertIndex(tiles, e.GetPosition(tiles));
            if (fromCol == columnIndex && fromIdx >= 0 && fromIdx < index) index--;
            if (fromCol >= 0) S.Columns[fromCol].Remove(id);
            var target = S.Columns[columnIndex];
            target.Insert(Math.Clamp(index, 0, target.Count), id);
        }

        S.NormalizeLayout(ComponentRegistry.All.Select(c => c.Id));
        Save();
    }

    static StackPanel TilesOf(Grid zone) =>
        ((StackPanel)zone.Children[1]).Children.OfType<StackPanel>().First(p => (p.Tag as string) == "tiles");

    /// <summary>Index among the real tiles (ignoring the indicator) that the pointer is above.</summary>
    int InsertIndex(StackPanel tiles, Point pos)
    {
        int index = 0;
        foreach (var child in tiles.Children.OfType<Border>())
        {
            if (child == _indicator) continue;
            var mid = child.TranslatePoint(new Point(0, child.ActualHeight / 2), tiles).Y;
            if (pos.Y > mid) index++;
        }
        return index;
    }

    void Highlight(Grid zone, bool on)
    {
        foreach (Grid z in Board.Children)
        {
            var r = (Rectangle)z.Children[0];
            bool active = on && z == zone;
            r.Stroke = active
                ? (Brush)FindResource("Accent")
                : new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            r.Fill = new SolidColorBrush(active ? Color.FromArgb(0x14, 0x5E, 0xEA, 0xD4) : Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF));
        }
    }

    void RemoveIndicator()
    {
        if (_indicator?.Parent is Panel p) p.Children.Remove(_indicator);
        foreach (Grid z in Board.Children) Highlight(z, false);
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ================================================================== PC stats

    void PcOption_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        S.ShowCpuUsage = ChkCpuUsage.IsChecked == true;
        S.ShowCpuTemp = ChkCpuTemp.IsChecked == true;
        S.ShowGpuUsage = ChkGpuUsage.IsChecked == true;
        S.ShowGpuTemp = ChkGpuTemp.IsChecked == true;
        S.ShowRam = ChkRam.IsChecked == true;
        Save();
    }

    void Unit_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        S.Fahrenheit = RadF.IsChecked == true;
        Save();
    }

    bool _sensorBusy;

    void UpdateSensorStatus()
    {
        if (_sensorBusy) return;
        bool installed = SensorHelper.IsInstalled;
        CpuTempStatusText.Text = PcStatsCard.CpuTempStatus;
        SensorBtn.Content = installed ? "Remove helper" : "Enable";
        SensorBtn.Style = (Style)FindResource(installed ? "GhostButton" : "PillButton");
        SensorBtn.Visibility = !installed && PcStatsCard.CpuTempAvailable ? Visibility.Collapsed : Visibility.Visible;
    }

    async void SensorBtn_Click(object sender, RoutedEventArgs e)
    {
        _sensorBusy = true;
        SensorBtn.IsEnabled = false;
        try
        {
            if (SensorHelper.IsInstalled)
            {
                CpuTempStatusText.Text = "Removing… approve the Windows prompt.";
                bool ok = await SensorHelper.DisableAsync();
                CpuTempStatusText.Text = ok ? "Sensor helper removed." : "Couldn't remove the helper.";
            }
            else
            {
                CpuTempStatusText.Text = "Click Yes on the Windows prompt. Setting up takes a few seconds…";
                var r = await SensorHelper.EnableAsync();
                CpuTempStatusText.Text = r switch
                {
                    SensorHelper.SetupResult.Ok => "Done! CPU temperature will appear in a few seconds.",
                    SensorHelper.SetupResult.Cancelled => "Cancelled. Nothing was changed.",
                    SensorHelper.SetupResult.NoDriver => "The PawnIO driver couldn't be installed, so the CPU sensor can't be read.",
                    _ => "Something went wrong setting up the helper.",
                };
            }
            await Task.Delay(4000);
        }
        finally
        {
            _sensorBusy = false;
            SensorBtn.IsEnabled = true;
            UpdateSensorStatus();
        }
    }

    // ================================================================== CB

    void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Location_Changed(sender, e);
    }

    void Location_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        static double? Parse(string s) =>
            double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        var lat = Parse(LatBox.Text);
        var lon = Parse(LonBox.Text);
        if (lat is null or < -90 or > 90 || lon is null or < -180 or > 180)
        {
            SyncFromSettings();   // revert invalid input
            return;
        }
        if (Math.Abs(lat.Value - S.Latitude) < 1e-6 && Math.Abs(lon.Value - S.Longitude) < 1e-6) return;
        S.Latitude = lat.Value;
        S.Longitude = lon.Value;
        Save();
        _main.RefreshComponent("cb");
    }

    // ================================================================== weather

    void SyncWeather()
    {
        // Suggest the bin postcode, but don't use it until the button is clicked.
        if (!WeatherBox.IsKeyboardFocused) WeatherBox.Text = S.WeatherPostcode ?? S.BinPostcode ?? "";
        SetWeatherStatus(S.WeatherLatitude == null ? null : $"Showing the weather for {S.WeatherPostcode}, {S.WeatherPlace}.");
    }

    void SetWeatherStatus(string? text)
    {
        WeatherStatus.Text = text ?? "";
        WeatherStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Weather_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && WeatherBtn.IsEnabled) Weather_Click(sender, e);
    }

    async void Weather_Click(object sender, RoutedEventArgs e)
    {
        WeatherBtn.IsEnabled = false;
        SetWeatherStatus("Looking up the postcode…");
        try
        {
            var place = await WeatherService.FindPlaceAsync(WeatherBox.Text);
            if (place == null) { SetWeatherStatus("That postcode wasn't found. Check it and try again."); return; }
            S.WeatherPostcode = WeatherBox.Text = place.Label;
            S.WeatherPlace = place.Place;
            S.WeatherLatitude = place.Latitude;
            S.WeatherLongitude = place.Longitude;
            S.SetEnabled("weather", true);
            Save();
            BuildBoard();
            SetWeatherStatus($"Showing the weather for {place.Label}, {place.Place}.");
        }
        catch { SetWeatherStatus("Couldn't look up the postcode. Check your connection and try again."); }
        finally { WeatherBtn.IsEnabled = true; }
    }

    // ================================================================== bins

    CancellationTokenSource? _binLookup;

    void SyncBins()
    {
        bool ready = !string.IsNullOrEmpty(S.BinAddressId);
        BinSetup.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        BinReady.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;

        BinAddressText.Text = $"{S.BinAddress}, {S.BinPostcode}";
        BinUpcoming.Children.Clear();
        foreach (var (date, bins) in _main.Bins.Upcoming(S.BinAddressId!, 4))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = date.ToString("ddd d MMM", CultureInfo.GetCultureInfo("en-GB")), Width = 90, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            foreach (var b in bins)
            {
                row.Children.Add(BinVisual.Draw(b, 22));
                row.Children.Add(new TextBlock
                {
                    Text = BinVisual.Name(b), FontSize = 12.5, Margin = new Thickness(6, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("TextSecondary"),
                });
            }
            BinUpcoming.Children.Add(row);
        }
        if (BinUpcoming.Children.Count == 0) SetBinStatus("No upcoming dates yet. Widget Master will keep trying.");
    }

    void SetBinStatus(string? text)
    {
        BinStatus.Text = text ?? "";
        BinStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Postcode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FindBtn.IsEnabled) FindAddress_Click(sender, e);
    }

    async void FindAddress_Click(object sender, RoutedEventArgs e)
    {
        AddressList.Visibility = Visibility.Collapsed;
        if (BinService.NormalizePostcode(PostcodeBox.Text).Length is < 5 or > 7) { SetBinStatus("Enter a full postcode, like LS1 1UR."); return; }
        await BinWork("Looking up addresses…", async ct =>
        {
            var found = await BinService.FindAddressesAsync(PostcodeBox.Text, ct);
            if (found.Count == 0) { SetBinStatus("No addresses found. Check the postcode; only Leeds City Council addresses are covered."); return; }
            AddressList.ItemsSource = found;
            AddressList.Visibility = Visibility.Visible;
            SetBinStatus("Pick your address (neighbours can have different bin days).");
        });
    }

    async void Address_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (AddressList.SelectedItem is not BinAddress a) return;
        var postcode = BinService.NormalizePostcode(PostcodeBox.Text).Insert(BinService.NormalizePostcode(PostcodeBox.Text).Length - 3, " ");
        await BinWork("Getting your bin days. This can take a minute on a slow connection…", async ct =>
        {
            int count = await _main.Bins.DownloadAsync(a.Id, ct);
            if (count == 0) { SetBinStatus("The council doesn't list any collections for that address."); return; }
            S.BinPostcode = postcode;
            S.BinAddress = a.Label;
            S.BinAddressId = a.Id;
            S.BinHidden.Clear();
            S.BinNotified.Clear();
            S.Save();
            SetBinStatus(null);
            AddressList.Visibility = Visibility.Collapsed;
            SyncBins();
            _main.UpdateBins();
        });
        AddressList.SelectedItem = null;
    }

    async Task BinWork(string status, Func<CancellationToken, Task> work)
    {
        _binLookup = new CancellationTokenSource();
        BinSetup.IsEnabled = false;
        SetBinStatus(status);
        try { await work(_binLookup.Token); }
        catch (OperationCanceledException) when (_binLookup.IsCancellationRequested) { }
        catch { SetBinStatus("Couldn't reach the council's data. Check your connection and try again."); }
        finally { BinSetup.IsEnabled = true; }
    }

    void RemoveBins_Click(object sender, RoutedEventArgs e)
    {
        S.BinPostcode = S.BinAddress = S.BinAddressId = null;
        S.BinHidden.Clear();
        S.BinNotified.Clear();
        S.Save();
        _main.Bins.Clear();
        SetBinStatus(null);
        SyncBins();
        _main.UpdateBins();
    }

    // ================================================================== general

    void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        try { AutoStart.Set(ChkAutoStart.IsChecked == true); } catch { }
        ChkAutoStart.IsChecked = AutoStart.IsEnabled;
    }

    void Lock_Click(object sender, RoutedEventArgs e)
    {
        S.Locked = ChkLock.IsChecked == true;
        S.Save();
    }

    void Updates_Click(object sender, RoutedEventArgs e)
    {
        S.CheckForUpdates = ChkUpdates.IsChecked == true;
        S.Save();
    }

    void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !IsLoaded) return;
        _main.ApplyScale(e.NewValue);
        ScaleText.Text = $"{S.Scale:P0}";
        _main.SaveSizeAndPosition();
    }

    void ResetScale_Click(object sender, RoutedEventArgs e)
    {
        _main.ApplyScale(1);
        _main.SaveSizeAndPosition();
        SyncScale();
    }

    void GitHub_Click(object sender, RoutedEventArgs e) => MainWindow.Open(Updater.RepoUrl);

    async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        VersionText.Text = "Checking…";
        await _main.CheckForUpdateAsync(silent: false);
        VersionText.Text = $"Widget Master v{Updater.Current}";
    }

    // ================================================================== chrome

    void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
