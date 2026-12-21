using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WidgetMaster.Components.Bins;

/// <summary>A collection to remind about: calm the day before, loud on the day.</summary>
public record BinNotice(DateOnly Date, bool IsToday, IReadOnlyList<string> Bins)
{
    public string Key => $"{Date:yyyy-MM-dd}|{IsToday}|{string.Join(",", Bins)}";
    public string When => IsToday ? "today" : "tomorrow";
    public string Heading => $"{BinVisual.Describe(Bins)} {When}{(IsToday ? "!" : "")}";
    public string Detail =>
        $"Due to be collected {When}, {Date.ToString("dddd d MMMM", CultureInfo.GetCultureInfo("en-GB"))}." +
        (IsToday ? $" Make sure {(Bins.Count == 1 ? "it's" : "they're")} out." : "");
}

public partial class BinReminderCard : UserControl
{
    readonly Action _hide;

    public BinReminderCard(BinNotice n, Action hide)
    {
        _hide = hide;
        InitializeComponent();
        foreach (var b in n.Bins)
        {
            var bin = BinVisual.Draw(b, n.IsToday ? 76 : 62);
            bin.ToolTip = $"{BinVisual.Name(b)} bin: {BinVisual.Contents(b)}";
            if (Bins.Children.Count > 0) bin.Margin = new Thickness(6, 0, 0, 0);
            Bins.Children.Add(bin);
        }
        Heading.Text = n.Heading;
        Detail.Text = n.Detail;
        Kicker.Text = n.IsToday ? "BIN DAY" : "BIN REMINDER";
        Heading.FontSize = n.IsToday ? 21 : 17;
        if (!n.IsToday) return;

        var amber = Color.FromRgb(0xFB, 0xBF, 0x24);
        var amberBrush = new SolidColorBrush(amber);
        Kicker.Foreground = amberBrush;
        Detail.Foreground = (Brush)FindResource("TextPrimary");
        CardBorder.BorderBrush = amberBrush;
        CardBorder.BorderThickness = new Thickness(2);
        CardBorder.Background = new LinearGradientBrush(Color.FromArgb(0xF5, 0x5A, 0x3A, 0x08), Color.FromArgb(0xF5, 0x24, 0x19, 0x0A), 45);
        CardBorder.Effect = new DropShadowEffect { Color = amber, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.55 };
        HideBtn.Style = (Style)FindResource("PillButton");
        HideBtn.Background = amberBrush;
    }

    void Hide_Click(object sender, RoutedEventArgs e) => _hide();
}
