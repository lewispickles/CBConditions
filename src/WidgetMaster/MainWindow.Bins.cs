using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WidgetMaster.Components.Bins;

namespace WidgetMaster;

// Bin day reminders: temporary cards that appear by themselves the day before a collection and on the day.
// They aren't part of the user's layout: they go under the shortest column, or beside the widget if there's no room.
public partial class MainWindow
{
    const double CardWidth = 360;
    // Don't ping at midnight: earliest hours for the two notifications.
    const int NotifyDayBeforeFrom = 9, NotifyOnTheDayFrom = 6;

    public BinService Bins { get; } = new();
    readonly DispatcherTimer _binTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    List<BinNotice> _binNotices = new();
    StackPanel? _binStack;
    BinPlace _binPlace = BinPlace.None;

    /// <summary>Column index to sit under, or a new column on the left/right.</summary>
    readonly record struct BinPlace(int Column, bool Left, bool Right)
    {
        public static readonly BinPlace None = new(-1, false, false);
    }

    void StartBins()
    {
        _binTimer.Tick += (_, _) => UpdateBins();
        _binTimer.Start();
        UpdateBins();
    }

    /// <summary>Works out what to show now, sends any notification that's due, and refreshes the dates if needed.</summary>
    public void UpdateBins()
    {
        if (!_placed || _cardDrag != null || _resizing) return;

        var notices = new List<BinNotice>();
        if (Settings.BinAddressId is { Length: > 0 } id)
        {
            foreach (var isToday in new[] { true, false })
            {
                var date = isToday ? Clock.Today : Clock.Today.AddDays(1);
                var bins = Bins.BinsOn(id, date);
                if (bins.Count > 0 && !Settings.BinHidden.Contains(date.ToString("yyyy-MM-dd")))
                    notices.Add(new BinNotice(date, isToday, bins));
            }
            _ = RefreshBinDatesAsync(id);
        }

        if (!notices.Select(n => n.Key).SequenceEqual(_binNotices.Select(n => n.Key)))
        {
            _binNotices = notices;
            _binStack = null;
            RelayoutForBins();
        }
        else if (_binNotices.Count > 0 && ChooseBinPlace(VisibleLayout()) != _binPlace) RelayoutForBins();

        if (SnapshotPath is null && SnapshotSettingsPath is null) NotifyBins();
    }

    async Task RefreshBinDatesAsync(string id)
    {
        if (await Bins.RefreshIfDueAsync(id) && Settings.BinAddressId == id) UpdateBins();
    }

    void NotifyBins()
    {
        foreach (var n in _binNotices)
        {
            var key = $"{n.Date:yyyy-MM-dd}:{(n.IsToday ? "day" : "before")}";
            if (Settings.BinNotified.Contains(key) || Clock.Now.Hour < (n.IsToday ? NotifyOnTheDayFrom : NotifyDayBeforeFrom)) continue;
            Settings.BinNotified.Add(key);
            PruneBinHistory();
            Settings.Save();
            Notifier.Show(n.Heading, n.Detail, BinVisual.SavePng(n.Bins), n.Date.ToString("yyyyMMdd"));
        }
    }

    void HideBinReminder(BinNotice n)
    {
        Settings.BinHidden.Add(n.Date.ToString("yyyy-MM-dd"));
        PruneBinHistory();
        Settings.Save();
        Notifier.Remove(n.Date.ToString("yyyyMMdd"));
        UpdateBins();
    }

    void PruneBinHistory()
    {
        var oldest = Clock.Today.AddDays(-2).ToString("yyyy-MM-dd");
        Settings.BinHidden.RemoveAll(d => string.CompareOrdinal(d, oldest) < 0);
        Settings.BinNotified.RemoveAll(d => string.CompareOrdinal(d, oldest) < 0);
    }

    // ------------------------------------------------------------------ placement

    void RelayoutForBins()
    {
        _relayouting = true;
        RelayoutKeepingPlace(() => RenderColumns(VisibleLayout(), null));
        _relayouting = false;
        if (_binNotices.Count > 0) KeepOnScreen();
    }

    StackPanel BinStack()
    {
        if (_binStack != null) return _binStack;
        _binStack = new StackPanel();
        foreach (var n in _binNotices)
            _binStack.Children.Add(new BinReminderCard(n, () => HideBinReminder(n))
            {
                Margin = new Thickness(0, _binStack.Children.Count > 0 ? Gap : 0, 0, 0),
            });
        return _binStack;
    }

    static double MeasuredHeight(UIElement e)
    {
        e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return e.DesiredSize.Height;
    }

    /// <summary>Under the shortest column if it fits above the taskbar, otherwise a column on the side with room.</summary>
    BinPlace ChooseBinPlace(List<List<string>> layout)
    {
        if (_binNotices.Count == 0) return BinPlace.None;
        if (layout.Count == 0) return new BinPlace(-1, false, true);

        double scale = RootScale.ScaleX;
        var wa = WorkAreaFor(new Rect(Left, Top, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));

        var heights = layout.Select(c => c.Select(GetHost).Where(h => h != null).Sum(h => MeasuredHeight(h!))).ToList();
        int shortest = heights.IndexOf(heights.Min());
        double binHeight = _binStack is { ActualHeight: > 0 } s ? s.ActualHeight : MeasuredHeight(BinStack());
        double banner = UpdateBanner.Visibility == Visibility.Visible ? UpdateBanner.ActualHeight + Gap : 0;
        double available = (wa.Bottom - (Top + 14)) / scale - banner;
        if (heights[shortest] + Gap + binHeight <= available) return new BinPlace(shortest, false, false);

        double need = (CardWidth + Gap) * scale;
        double left = Left + 14 + (_binPlace.Left ? need : 0);
        double width = (layout.Count * (CardWidth + Gap) - Gap) * scale;
        double roomLeft = left - wa.Left, roomRight = wa.Right - (left + width);
        bool onLeft = roomLeft >= need && (roomRight < need || left + width / 2 > wa.Left + wa.Width / 2);
        return new BinPlace(-1, onLeft, !onLeft);
    }
}
