using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CodeSwitchX.UI.Infrastructure;

/// <summary>
/// A small open ring that turns while it is visible (#441): something runs. It animates the angle of its drawing, not the drawing, so WPF
/// turns it without a redraw or a layout pass each frame. With animations turned off in Windows it stands still. Collapsed, hidden or
/// unloaded, it stops its clock.
/// </summary>
public sealed class BusyRing : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(BusyRing),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(BusyRing),
        new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>How long the ring takes to turn once.</summary>
    public static readonly TimeSpan TurnTime = TimeSpan.FromSeconds(1);

    /// <summary>How much of the circle is drawn, in degrees.</summary>
    private const double Sweep = 270;

    private readonly RotateTransform _turn = new();

    public BusyRing()
    {
        IsVisibleChanged += (_, _) => Follow();
        Loaded += (_, _) =>
        {
            // Loaded can come twice without an Unloaded between: one handler, or the static event keeps the line alive.
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
            Follow();
        };
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            Turn(false);
        };
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>Its clock runs.</summary>
    internal bool IsTurning { get; private set; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        // The whole square, so its tooltip shows in the middle of the ring too.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var radius = (Math.Min(ActualWidth, ActualHeight) - StrokeThickness) / 2;
        if (radius <= 0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        _turn.CenterX = center.X;
        _turn.CenterY = center.Y;
        var arc = new StreamGeometry();
        using (var figure = arc.Open())
        {
            figure.BeginFigure(At(center, radius, 0), isFilled: false, isClosed: false);
            figure.ArcTo(At(center, radius, Sweep), new Size(radius, radius), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }

        arc.Freeze();
        drawingContext.PushTransform(_turn);
        drawingContext.DrawGeometry(null, new Pen(Stroke, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        drawingContext.Pop();
    }

    private static Point At(Point center, double radius, double degrees)
    {
        var angle = degrees * Math.PI / 180;
        return new Point(center.X + (radius * Math.Cos(angle)), center.Y + (radius * Math.Sin(angle)));
    }

    private void OnSystemParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
        {
            Dispatcher.BeginInvoke(Follow);
        }
    }

    private void Follow() => Turn(IsVisible && SystemParameters.ClientAreaAnimation);

    /// <summary>A clock that runs already is left to run on, not started over.</summary>
    private void Turn(bool turns)
    {
        if (turns == IsTurning)
        {
            return;
        }

        IsTurning = turns;
        _turn.BeginAnimation(RotateTransform.AngleProperty, turns ? new DoubleAnimation(0, 360, TurnTime) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }
}
