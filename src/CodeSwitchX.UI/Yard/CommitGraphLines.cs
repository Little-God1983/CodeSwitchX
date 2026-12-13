using System.Windows;
using System.Windows.Media;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// One row's part of the commit graph (#441): the lines of the lanes and the commit's dot. A merge's dot is hollow, and the commit that is
/// checked out has a ring round its own. Every row is the same height, so the lines of one meet those of the next.
/// </summary>
public sealed class CommitGraphLines : FrameworkElement
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(nameof(Row), typeof(GraphRow), typeof(CommitGraphLines),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LaneCountProperty = DependencyProperty.Register(nameof(LaneCount), typeof(int), typeof(CommitGraphLines),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>What fills a hollow dot: the colour of the surface the graph is on.</summary>
    public static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register(nameof(Surface), typeof(Brush), typeof(CommitGraphLines),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>What the whole graph takes at most; more lanes than fit at their full width draw closer together.</summary>
    internal const double MostWidth = 168;
    private const double WidestLane = 14;
    private const double Dot = 4;
    private const double LineThickness = 2;

    /// <summary>One per colour of <see cref="GraphLayout"/>: told apart on the dark panel, and each from its neighbours in the order the branches take them.</summary>
    internal static readonly Brush[] Colors = [.. new[] { "#4C9AFF", "#F59E0B", "#22C55E", "#EC4899", "#22D3EE", "#A78BFA", "#F87171", "#A3E635" }.Select(BrushOf)];
    private static readonly Pen[] Lines = [.. Colors.Select(brush => PenOf(brush, LineThickness))];
    private static readonly Pen HeadRing = PenOf(Brushes.White, 1.5);

    public GraphRow? Row
    {
        get => (GraphRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public int LaneCount
    {
        get => (int)GetValue(LaneCountProperty);
        set => SetValue(LaneCountProperty, value);
    }

    public Brush Surface
    {
        get => (Brush)GetValue(SurfaceProperty);
        set => SetValue(SurfaceProperty, value);
    }

    internal static double LaneWidth(int lanes) => Math.Min(WidestLane, MostWidth / Math.Max(1, lanes));

    protected override Size MeasureOverride(Size availableSize) => new(LaneWidth(LaneCount) * Math.Max(1, LaneCount), 0);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Row is not { } row)
        {
            return;
        }

        var height = ActualHeight;
        var middle = height / 2;
        // The lines first, so none crosses the dot.
        foreach (var line in row.Lines)
        {
            var (top, bottom) = line.Span switch
            {
                GraphSpan.Top => (0.0, middle),
                GraphSpan.Bottom => (middle, height),
                _ => (0.0, height),
            };
            Draw(drawingContext, Lines[line.Color], new Point(Center(line.From), top), new Point(Center(line.To), bottom));
        }

        var center = new Point(Center(row.Lane), middle);
        if (row.Commit.Parents.Count > 1)
        {
            drawingContext.DrawEllipse(Surface, Lines[row.Color], center, Dot - 1, Dot - 1);
        }
        else
        {
            drawingContext.DrawEllipse(Colors[row.Color], null, center, Dot, Dot);
        }

        if (row.Commit.Refs.Any(r => r.Kind is GraphRefKind.CurrentBranch or GraphRefKind.DetachedHead))
        {
            drawingContext.DrawEllipse(null, HeadRing, center, Dot + 2, Dot + 2);
        }
    }

    private static void Draw(DrawingContext drawingContext, Pen pen, Point from, Point to)
    {
        if (from.X == to.X)
        {
            drawingContext.DrawLine(pen, from, to);
            return;
        }

        // Upright at both ends: it leaves the one lane and joins the other without a kink.
        var bend = (from.Y + to.Y) / 2;
        var curve = new StreamGeometry();
        using (var figure = curve.Open())
        {
            figure.BeginFigure(from, isFilled: false, isClosed: false);
            figure.BezierTo(new Point(from.X, bend), new Point(to.X, bend), to, isStroked: true, isSmoothJoin: false);
        }

        curve.Freeze();
        drawingContext.DrawGeometry(null, pen, curve);
    }

    private double Center(int lane) => (lane + 0.5) * LaneWidth(LaneCount);

    private static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static Pen PenOf(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
