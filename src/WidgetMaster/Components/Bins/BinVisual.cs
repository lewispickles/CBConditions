using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace WidgetMaster.Components.Bins;

/// <summary>Names, colours and the little wheelie bin drawing.</summary>
public static class BinVisual
{
    public static string Name(string bin) => bin.Length == 0 ? "" : char.ToUpper(bin[0]) + bin[1..].ToLowerInvariant();

    public static string Contents(string bin) => bin switch
    {
        "BLACK" => "general waste",
        "GREEN" => "recycling",
        "BROWN" => "garden waste",
        _ => "",
    };

    /// <summary>"Black bin", "Black and green bins".</summary>
    public static string Describe(IReadOnlyList<string> bins) =>
        bins.Count == 1 ? $"{Name(bins[0])} bin"
        : Name(bins[0]) + string.Concat(bins.Skip(1).Select((b, i) => (i == bins.Count - 2 ? " and " : ", ") + b.ToLowerInvariant())) + " bins";

    static (Color Body, Color Lid, Color Edge) Colors(string bin) => bin switch
    {
        "GREEN" => (Color.FromRgb(0x2F, 0x9E, 0x4F), Color.FromRgb(0x43, 0xC0, 0x68), Color.FromRgb(0x8C, 0xE8, 0xA5)),
        "BROWN" => (Color.FromRgb(0x7A, 0x4E, 0x2D), Color.FromRgb(0x9A, 0x66, 0x3F), Color.FromRgb(0xD3, 0xA2, 0x7A)),
        "BLACK" => (Color.FromRgb(0x1B, 0x1F, 0x25), Color.FromRgb(0x2C, 0x32, 0x3B), Color.FromRgb(0x94, 0xA3, 0xB8)),
        _ => (Color.FromRgb(0x47, 0x55, 0x69), Color.FromRgb(0x64, 0x74, 0x8B), Color.FromRgb(0xCB, 0xD5, 0xE1)),
    };

    public static Brush Swatch(string bin) => new SolidColorBrush(Colors(bin).Body);
    public static Brush Edge(string bin) => new SolidColorBrush(Colors(bin).Edge);

    /// <summary>A wheelie bin, drawn on a 48×60 grid.</summary>
    public static FrameworkElement Draw(string bin, double height)
    {
        var (body, lid, edge) = Colors(bin);
        var edgeBrush = new SolidColorBrush(edge);
        var canvas = new Canvas { Width = 48, Height = 60 };
        void Add(string data, Color? fill, double stroke = 1.4, double opacity = 1) => canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Fill = fill is { } f ? new SolidColorBrush(f) : null,
            Stroke = stroke > 0 ? edgeBrush : null,
            StrokeThickness = stroke,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Opacity = opacity,
        });
        Add("M 7,17 L 41,17 L 37,54 Q 36.7,56 34.5,56 L 13.5,56 Q 11.3,56 11,54 Z", body);       // body
        Add("M 18,25 L 19.2,48 M 24,25 L 24,48 M 30,25 L 28.8,48", null, 1.6, 0.55);             // ribs
        Add("M 4,16 Q 4,8 12,7 L 36,5 Q 43,5 44,12 L 44,16 Q 44,17.5 42.5,17.5 L 5.5,17.5 Q 4,17.5 4,16 Z", lid);
        Add("M 19,6.4 L 19.5,3.4 L 29,2.8 L 29.5,5.5", null, 1.6);                               // handle
        foreach (var x in new[] { 10.0, 30.0 })                                                  // wheels
        {
            var wheel = new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromRgb(0x0B, 0x0E, 0x12)), Stroke = edgeBrush, StrokeThickness = 1.4 };
            Canvas.SetLeft(wheel, x); Canvas.SetTop(wheel, 50);
            canvas.Children.Add(wheel);
        }
        return new Viewbox { Height = height, Width = height * 0.8, Child = canvas };
    }

    /// <summary>The bins as a PNG file, for the Windows notification.</summary>
    public static string? SavePng(IReadOnlyList<string> bins)
    {
        try
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var b in bins) row.Children.Add(Draw(b, bins.Count == 1 ? 150 : 105));
            var tile = new Border { Width = 192, Height = 192, CornerRadius = new CornerRadius(28), Background = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)), Child = row };
            tile.Measure(new Size(192, 192));
            tile.Arrange(new Rect(0, 0, 192, 192));
            tile.UpdateLayout();
            var bmp = new RenderTargetBitmap(192, 192, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(tile);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            Directory.CreateDirectory(Settings.Folder);
            var path = System.IO.Path.Combine(Settings.Folder, $"bin-{string.Join("-", bins).ToLowerInvariant()}.png");
            using var fs = File.Create(path);
            enc.Save(fs);
            return path;
        }
        catch { return null; }
    }
}
