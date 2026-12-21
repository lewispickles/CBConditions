using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WidgetMaster.Components.Weather;

/// <summary>Weather symbols, drawn on a 48×48 grid.</summary>
public static class WeatherIcon
{
    static readonly Color Sun = Color.FromRgb(0xFB, 0xBF, 0x24), Moon = Color.FromRgb(0xC7, 0xD2, 0xFE), Bolt = Color.FromRgb(0xFD, 0xE0, 0x47),
        Drop = Color.FromRgb(0x60, 0xA5, 0xFA), Flake = Color.FromRgb(0xE0, 0xF2, 0xFE), Light = Color.FromRgb(0xCB, 0xD5, 0xE1), Dark = Color.FromRgb(0x8A, 0x99, 0xAD);

    public static FrameworkElement Draw(Sky sky, bool day, double size)
    {
        var c = new Canvas { Width = 48, Height = 48 };
        void Path(string data, Color color, double stroke = 0) => c.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Fill = stroke > 0 ? null : new SolidColorBrush(color),
            Stroke = stroke > 0 ? new SolidColorBrush(color) : null,
            StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        void Dot(double x, double y, double r, Color color)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = new SolidColorBrush(color) };
            Canvas.SetLeft(e, x - r); Canvas.SetTop(e, y - r);
            c.Children.Add(e);
        }
        void SunOrMoon(double x, double y, double r)
        {
            if (!day)
            {
                FormattableString m = $"M {x + r * 0.35},{y - r} A {r},{r} 0 1 0 {x + r},{y + r * 0.4} A {r * 0.85},{r * 0.85} 0 0 1 {x + r * 0.35},{y - r} Z";
                Path(FormattableString.Invariant(m), Moon);
                return;
            }
            Dot(x, y, r, Sun);
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4, i1 = r + 3.5, i2 = r + 7;
                Path(FormattableString.Invariant($"M {x + Math.Cos(a) * i1},{y + Math.Sin(a) * i1} L {x + Math.Cos(a) * i2},{y + Math.Sin(a) * i2}"), Sun, 2.6);
            }
        }
        void Cloud(double dy, Color color) =>
            Path(FormattableString.Invariant($"M 13,{34 + dy} A 7.5,7.5 0 0 1 12.5,{19 + dy} A 11,11 0 0 1 33.5,{16.5 + dy} A 8.8,8.8 0 0 1 35.5,{34 + dy} Z"), color);

        switch (sky)
        {
            case Sky.Clear:
                SunOrMoon(24, 24, day ? 10 : 14);
                break;
            case Sky.PartCloud:
                SunOrMoon(32, 16, day ? 7.5 : 9);
                Cloud(6, Light);
                break;
            case Sky.Cloud:
                Cloud(4, Light);
                break;
            case Sky.Fog:
                Cloud(-6, Light);
                Path("M 10,34 L 38,34 M 14,40 L 34,40", Dark, 3);
                break;
            case Sky.Drizzle:
                Cloud(-5, Light);
                Path("M 18,35 L 17,38 M 26,35 L 25,38 M 34,35 L 33,38", Drop, 2.8);
                break;
            case Sky.Rain:
                Cloud(-5, Dark);
                Path("M 17,34 L 14,42 M 25,34 L 22,42 M 33,34 L 30,42", Drop, 2.8);
                break;
            case Sky.Icy:
                Cloud(-5, Dark);
                Path("M 17,34 L 14,42 M 33,34 L 30,42", Drop, 2.8);
                Dot(23.5, 38, 2.6, Flake);
                break;
            case Sky.Snow:
                Cloud(-5, Light);
                foreach (var (x, y) in new[] { (15.0, 35.0), (24.0, 38.0), (33.0, 35.0), (19.0, 43.0), (29.0, 43.5) }) Dot(x, y, 2.3, Flake);
                break;
            case Sky.Storm:
                Cloud(-5, Dark);
                Path("M 26,27 L 17,38 L 23,38 L 20,47 L 31,34.5 L 24.5,34.5 L 28,27 Z", Bolt);
                break;
        }
        return new Viewbox { Width = size, Height = size, Child = c };
    }
}
