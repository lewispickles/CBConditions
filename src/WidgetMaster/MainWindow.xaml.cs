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

    bool _placed, _relayouting;

    /// <summary>
    /// When the widget grows or shrinks (new column, component toggled, scaled), a widget sitting on the right
    /// half of its screen keeps its right edge where it is; then it's nudged so it never goes off-screen.
    /// </summary>
    void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_placed || _resizing || _resizingFromLeftActive || _cardDrag != null || _relayouting) return;
        var wa = WorkAreaFor(new Rect(Left, Top, Math.Max(1, e.PreviousSize.Width), Math.Max(1, e.PreviousSize.Height)));
        double oldRight = Left + e.PreviousSize.Width;
        double oldCenter = Left + e.PreviousSize.Width / 2;
        if (e.WidthChanged && oldCenter > wa.Left + wa.Width / 2)
            Left = oldRight - e.NewSize.Width;
        if (_binNotices.Count > 0)
        {
            // A card grew (data arrived): the reminder may no longer fit where it is. Move it before nudging the widget.
            Dispatcher.BeginInvoke(() => { UpdateBins(); KeepOnScreen(); }, System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        KeepOnScreen();
    }

    void KeepOnScreen()
    {
        var wa = WorkAreaFor(new Rect(Left, Top, ActualWidth, ActualHeight));
        // The 14px transparent shadow margin may hang over the edge.
        if (Left + ActualWidth - 14 > wa.Right) Left = wa.Right - ActualWidth + 14;
        if (Left + 14 < wa.Left) Left = wa.Left - 14;
        if (Top + ActualHeight - 14 > wa.Bottom) Top = wa.Bottom - ActualHeight + 14;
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
        StartBins();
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

        var visible = VisibleLayout();
        foreach (var id in visible.SelectMany(c => c)) GetCard(id);
        RenderColumns(visible, null);

        foreach (var (id, card) in _cards)
        {
            if (Settings.IsEnabled(id)) { card.ApplySettings(); card.Start(); }
            else card.Stop();
        }
    }

    /// <summary>The columns as shown: enabled components only, empty columns dropped.</summary>
    List<List<string>> VisibleLayout() =>
        Settings.Columns.Select(c => c.Where(id => Settings.IsEnabled(id) && ComponentRegistry.Get(id) != null).ToList())
                        .Where(c => c.Count > 0).ToList();

    readonly Dictionary<string, CardHost> _hosts = new();

    /// <summary>
    /// Lays out the columns. Each column is a Grid holding its stack of cards; the outer columns also hold the
    /// resize grips, so a grip always sits on the corner of a real card (even when columns differ in height).
    /// While a card is being dragged, "new column" drop zones are added at both ends and the grips are hidden.
    /// </summary>
    void RenderColumns(List<List<string>> layout, string? dragging)
    {
        foreach (var col in ColumnsHost.Children.OfType<Grid>())
            foreach (var sp in col.Children.OfType<StackPanel>()) sp.Children.Clear();
        ColumnsHost.Children.Clear();
        if (_binStack?.Parent is Panel oldParent) oldParent.Children.Remove(_binStack);

        bool zones = dragging != null;
        // Bin reminders place themselves; they step aside while a card is being dragged.
        _binPlace = zones ? BinPlace.None : ChooseBinPlace(layout);
        if (zones) ColumnsHost.Children.Add(_leftZone ??= MakeNewColumnZone());

        var stacks = new List<StackPanel>();
        for (int c = 0; c < layout.Count; c++)
        {
            var stack = new StackPanel();
            for (int i = 0; i < layout[c].Count; i++)
            {
                var host = GetHost(layout[c][i]);
                if (host == null) continue;
                host.Margin = new Thickness(0, i > 0 ? Gap : 0, 0, 0);
                host.SetPlaceholder(layout[c][i] == dragging);
                stack.Children.Add(host);
            }
            if (c == _binPlace.Column)
            {
                BinStack().Margin = new Thickness(0, Gap, 0, 0);
                stack.Children.Add(BinStack());
            }
            stacks.Add(stack);
        }
        if (_binPlace.Left || _binPlace.Right)
        {
            BinStack().Margin = new Thickness(0);
            var stack = new StackPanel();
            stack.Children.Add(BinStack());
            stacks.Insert(_binPlace.Left ? 0 : stacks.Count, stack);
        }

        for (int c = 0; c < stacks.Count; c++)
        {
            var column = new Grid
            {
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(c > 0 || zones ? Gap : 0, 0, 0, 0),
            };
            column.Children.Add(stacks[c]);
            if (!zones)
            {
                if (c == 0) column.Children.Add(MakeGrip(left: true));
                if (c == stacks.Count - 1) column.Children.Add(MakeGrip(left: false));
            }
            ColumnsHost.Children.Add(column);
        }

        if (zones)
        {
            _rightZone ??= MakeNewColumnZone();
            _rightZone.Margin = new Thickness(Gap, 0, 0, 0);
            ColumnsHost.Children.Add(_rightZone);
        }
        EmptyCard.Visibility = stacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Border MakeGrip(bool left)
    {
        var grip = new Border
        {
            Tag = left ? "L" : "R",
            Style = (Style)FindResource("ResizeGrip"),
            HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Margin = left ? new Thickness(-12, 0, 0, -12) : new Thickness(0, 0, -12, -12),
            Cursor = left ? Cursors.SizeNESW : Cursors.SizeNWSE,
            ToolTip = "Drag to resize",
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(left ? "M 4,6 L 12,14 M 4,10 L 8,14" : "M 14,6 L 6,14 M 14,10 L 10,14"),
                Stroke = (Brush)FindResource("TextSecondary"),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            },
        };
        return grip;
    }

    CardHost? GetHost(string id)
    {
        if (_hosts.TryGetValue(id, out var host)) return host;
        var card = GetCard(id);
        if (card == null) return null;
        host = new CardHost(id, card, () => !Settings.Locked && _cardDrag == null);
        host.HandlePressed += CardHandle_Pressed;
        _hosts[id] = host;
        return host;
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
        UpdateBins();
    }

    // ------------------------------------------------------------------ rearranging cards on the widget

    /// <summary>State of a card being dragged by its handle.</summary>
    sealed class CardDrag
    {
        public required string Id;
        public required CardHost Host;
        public required UIElement Capture;
        public required Point StartScreen;        // device px
        public required Vector GrabOffset;        // DIP, cursor to the card's top-left
        public required List<List<string>> Original;
        public List<List<string>> Layout = new();
        public bool Lifted;
        public Popup? Ghost;
    }

    CardDrag? _cardDrag;
    Border? _leftZone, _rightZone;

    void CardHandle_Pressed(CardHost host, MouseButtonEventArgs e)
    {
        e.Handled = true;   // don't move the whole window
        if (Settings.Locked || _cardDrag != null) return;
        var capture = Root;   // Root never leaves the tree while cards are re-parented
        GetCursorPos(out var p);
        var topLeft = host.PointToScreen(new Point(0, 0));
        _cardDrag = new CardDrag
        {
            Id = host.Id,
            Host = host,
            Capture = capture,
            StartScreen = new Point(p.X, p.Y),
            GrabOffset = ToDip(new Point(p.X, p.Y)) - ToDip(topLeft),
            Original = VisibleLayout(),
        };
        _cardDrag.Layout = _cardDrag.Original.Select(c => c.ToList()).ToList();
        capture.CaptureMouse();
        capture.MouseMove += CardDrag_MouseMove;
        capture.MouseLeftButtonUp += CardDrag_MouseUp;
        capture.LostMouseCapture += CardDrag_LostCapture;
    }

    Point ToDip(Point device) =>
        PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(device) ?? device;

    void CardDrag_MouseMove(object sender, MouseEventArgs e)
    {
        var d = _cardDrag;
        if (d == null) return;
        GetCursorPos(out var p);
        var cursor = new Point(p.X, p.Y);

        if (!d.Lifted)
        {
            if (Math.Abs(cursor.X - d.StartScreen.X) < 5 && Math.Abs(cursor.Y - d.StartScreen.Y) < 5) return;
            Lift(d);
        }

        MoveGhost(d, cursor);
        var next = TargetLayout(d, cursor);
        if (next != null && !SameLayout(next, d.Layout))
        {
            d.Layout = next;
            RelayoutKeepingPlace(() => RenderColumns(d.Layout, d.Id));
        }
    }

    void Lift(CardDrag d)
    {
        d.Lifted = true;
        double scale = RootScale.ScaleX;
        var card = d.Host.Card;
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = card.ActualWidth * scale, h = card.ActualHeight * scale;

        // Snapshot the card for the ghost that follows the cursor.
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            Math.Max(1, (int)(w * dpi.DpiScaleX)), Math.Max(1, (int)(h * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(new VisualBrush(card) { Stretch = Stretch.Fill }, null, new Rect(0, 0, w, h));
        bmp.Render(dv);

        var ghostBody = new Border
        {
            Margin = new Thickness(24),
            Child = new Image { Source = bmp, Width = w, Height = h },
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.03, 1.03),
            Opacity = 0.92,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
        };
        d.Ghost = new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Absolute,
            IsHitTestVisible = false,
            Child = ghostBody,
            PlacementTarget = this,
        };
        d.Ghost.IsOpen = true;

        RelayoutKeepingPlace(() => RenderColumns(d.Layout, d.Id));
    }

    void MoveGhost(CardDrag d, Point cursorDevice)
    {
        if (d.Ghost == null) return;
        var c = ToDip(cursorDevice);
        d.Ghost.HorizontalOffset = c.X - d.GrabOffset.X - 24;
        d.Ghost.VerticalOffset = c.Y - d.GrabOffset.Y - 24;
    }

    /// <summary>
    /// Where the dragged card would land with the cursor here. Over a column: between the cards whose middles
    /// are above and below the cursor. Over the dashed zone at either end: a new column on that side.
    /// </summary>
    List<List<string>>? TargetLayout(CardDrag d, Point cursorDevice)
    {
        var elements = ColumnsHost.Children.OfType<FrameworkElement>().ToList();
        if (elements.Count == 0) return null;

        // Which child of the row is under (or nearest to) the cursor horizontally?
        int best = -1; double bestDist = double.MaxValue;
        for (int i = 0; i < elements.Count; i++)
        {
            var pt = elements[i].PointFromScreen(cursorDevice);
            double dist = pt.X < 0 ? -pt.X : pt.X > elements[i].ActualWidth ? pt.X - elements[i].ActualWidth : 0;
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        var target = elements[best];

        var cur = d.Layout.Select(c => c.ToList()).ToList();
        if (target == _leftZone || target == _rightZone)
        {
            foreach (var c in cur) c.Remove(d.Id);
            cur.RemoveAll(c => c.Count == 0);
            if (target == _leftZone) cur.Insert(0, new List<string> { d.Id });
            else cur.Add(new List<string> { d.Id });
            return cur;
        }

        // A real column: index into the layout (skip the left zone).
        int colIndex = best - (_leftZone != null && elements.Contains(_leftZone) ? 1 : 0);
        if (colIndex < 0 || colIndex >= cur.Count) return null;
        var column = (Grid)target;
        var stack = column.Children.OfType<StackPanel>().First();

        int insertAt = 0;
        foreach (var host in stack.Children.OfType<CardHost>())
        {
            if (host.Id == d.Id) continue;
            var pt = host.PointFromScreen(cursorDevice);
            if (pt.Y > host.ActualHeight / 2) insertAt++;
        }

        var targetList = cur[colIndex];
        bool aloneThere = targetList.Count == 1 && targetList[0] == d.Id;
        if (aloneThere) return cur;   // hovering its own single-card column: stays put

        foreach (var c in cur) c.Remove(d.Id);
        int removedEmptyBefore = 0;
        for (int i = 0; i < colIndex; i++) if (cur[i].Count == 0) removedEmptyBefore++;
        cur.RemoveAll(c => c.Count == 0);
        colIndex -= removedEmptyBefore;
        insertAt = Math.Clamp(insertAt, 0, cur[colIndex].Count);
        cur[colIndex].Insert(insertAt, d.Id);
        return cur;
    }

    static bool SameLayout(List<List<string>> a, List<List<string>> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second));

    /// <summary>
    /// Re-lays out while keeping a card that isn't moving at the same spot on screen, so the widget doesn't
    /// jump around under the cursor when columns appear or disappear.
    /// </summary>
    void RelayoutKeepingPlace(Action relayout)
    {
        var anchor = _hosts.Values.FirstOrDefault(h => h.Id != _cardDrag?.Id && h.IsVisible) as UIElement
                     ?? (UIElement?)_leftZone;
        Point? before = anchor != null && anchor.IsVisible ? ToDip(anchor.PointToScreen(new Point(0, 0))) : null;
        relayout();
        UpdateLayout();
        if (before is { } b && anchor != null && anchor.IsVisible)
        {
            var after = ToDip(anchor.PointToScreen(new Point(0, 0)));
            Left -= after.X - b.X;
        }
    }

    void CardDrag_MouseUp(object sender, MouseButtonEventArgs e) => EndCardDrag(commit: true);

    void CardDrag_LostCapture(object sender, MouseEventArgs e) => EndCardDrag(commit: true);

    void EndCardDrag(bool commit)
    {
        var d = _cardDrag;
        if (d == null) return;
        d.Capture.MouseMove -= CardDrag_MouseMove;
        d.Capture.MouseLeftButtonUp -= CardDrag_MouseUp;
        d.Capture.LostMouseCapture -= CardDrag_LostCapture;
        if (d.Capture.IsMouseCaptured) d.Capture.ReleaseMouseCapture();
        if (d.Ghost != null) d.Ghost.IsOpen = false;

        if (!d.Lifted) { _cardDrag = null; return; }

        var final = commit ? d.Layout : d.Original;
        RelayoutKeepingPlace(() => RenderColumns(final, null));
        _cardDrag = null;
        KeepOnScreen();

        // Write back, keeping switched-off components in the column they were in.
        var hidden = Settings.Columns.SelectMany((c, ci) => c.Where(id => !Settings.IsEnabled(id)).Select(id => (id, ci))).ToList();
        var columns = final.Select(c => c.ToList()).ToList();
        foreach (var (id, ci) in hidden) columns[Math.Min(ci, columns.Count - 1)].Add(id);
        Settings.Columns = columns;
        SaveSizeAndPosition();
        _settingsWindow?.RefreshBoard();

        d.Host.Settle();
        UpdateBins();
    }

    static Border MakeNewColumnZone()
    {
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        label.Children.Add(new TextBlock
        {
            Text = "+", FontSize = 22, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)Application.Current.FindResource("Accent"),
        });
        label.Children.Add(new TextBlock
        {
            Text = "New\ncolumn", FontSize = 11, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)Application.Current.FindResource("TextSecondary"),
        });
        var grid = new Grid();
        grid.Children.Add(new System.Windows.Shapes.Rectangle
        {
            RadiusX = 20, RadiusY = 20, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 },
            Stroke = new SolidColorBrush(Color.FromArgb(0x90, 0x5E, 0xEA, 0xD4)),
            Fill = new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x14, 0x1A)),
        });
        grid.Children.Add(label);
        return new Border { Width = 96, MinHeight = 120, Child = grid };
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
        UpdateBins();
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
        // A reminder column on the left is temporary: remember where the widget itself sits.
        Settings.Left = Left + (_binPlace.Left ? (CardWidth + Gap) * RootScale.ScaleX : 0);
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
