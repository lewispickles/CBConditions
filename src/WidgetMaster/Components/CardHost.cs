using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WidgetMaster.Components;

/// <summary>
/// Wraps a component card on the widget: adds the grab handle (a small bar at the top centre, shown on hover)
/// used to drag the card to another slot, and the dashed "this is where it will land" look while dragging.
/// </summary>
public sealed class CardHost : Grid
{
    public string Id { get; }
    public WidgetCard Card { get; }

    /// <summary>The handle was pressed: the main window takes over the drag.</summary>
    public event Action<CardHost, MouseButtonEventArgs>? HandlePressed;

    readonly Func<bool> _canDrag;
    readonly Border _handle;
    readonly Rectangle _outline;
    bool _placeholder;

    public CardHost(string id, WidgetCard card, Func<bool> canDrag)
    {
        Id = id;
        Card = card;
        _canDrag = canDrag;
        VerticalAlignment = VerticalAlignment.Top;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new ScaleTransform(1, 1);

        if (card.Parent is Panel old) old.Children.Remove(card);
        Children.Add(card);

        _outline = new Rectangle
        {
            RadiusX = 20, RadiusY = 20,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Stroke = (Brush)Application.Current.FindResource("Accent"),
            Fill = new SolidColorBrush(Color.FromArgb(0x22, 0x5E, 0xEA, 0xD4)),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Children.Add(_outline);

        var bar = new Border
        {
            Width = 34, Height = 4, CornerRadius = new CornerRadius(2),
            Background = (Brush)Application.Current.FindResource("TextSecondary"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _handle = new Border
        {
            Width = 64, Height = 14,
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),   // catches the mouse
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move this card",
            Opacity = 0,
            Child = bar,
        };
        _handle.MouseLeftButtonDown += (_, e) => { if (_canDrag()) HandlePressed?.Invoke(this, e); e.Handled = true; };
        _handle.MouseEnter += (_, _) => FadeHandle();
        _handle.MouseLeave += (_, _) => FadeHandle();
        Children.Add(_handle);

        MouseEnter += (_, _) => FadeHandle();
        MouseLeave += (_, _) => FadeHandle();
    }

    void FadeHandle()
    {
        double to = _placeholder || !_canDrag() ? 0 : _handle.IsMouseOver ? 1 : IsMouseOver ? 0.45 : 0;
        _handle.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)));
        _handle.IsHitTestVisible = _canDrag() && !_placeholder;
    }

    /// <summary>While dragging, the card's slot shows as a dashed outline with the card faded inside it.</summary>
    public void SetPlaceholder(bool on)
    {
        _placeholder = on;
        Card.BeginAnimation(OpacityProperty, null);
        Card.Opacity = on ? 0.16 : 1;
        _outline.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        FadeHandle();
    }

    /// <summary>Little "click into place" when the card is dropped.</summary>
    public void Settle()
    {
        SetPlaceholder(false);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
        var st = (ScaleTransform)RenderTransform;
        var pop = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }
}
