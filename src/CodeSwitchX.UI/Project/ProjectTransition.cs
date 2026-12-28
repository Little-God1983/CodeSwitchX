using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Project;

internal enum TransitionKind
{
    /// <summary>A tile becomes its project.</summary>
    Grow,

    /// <summary>The project goes back into its tile.</summary>
    Shrink,

    /// <summary>To a project of a higher number.</summary>
    SlideUp,

    /// <summary>To a project of a lower number.</summary>
    SlideDown,
}

/// <summary>Where the project view stands at the start and at the end, seen from its own place.</summary>
internal sealed record TransitionPlan(Matrix From, Matrix To, TimeSpan Duration);

/// <summary>
/// Moves the project view between the Yard and a project, and from project to project (#516). What comes is shown and takes clicks from the
/// first frame, and what goes only stands behind or before it for a moment: nothing waits for a movement. UI thread.
/// </summary>
internal sealed class ProjectTransition
{
    private static readonly TimeSpan GrowTime = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(200);

    /// <summary>How far a slide goes, of the view's height: the project before is gone at once, so there is nothing to push out.</summary>
    private const double SlideShare = 1.0 / 8;

    private readonly FrameworkElement _project;
    private readonly FrameworkElement _body;
    private readonly FrameworkElement _yard;
    private readonly Func<Guid, Rect?> _boundsOf;
    private readonly Func<bool> _animates;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();
    private (ShellMode Mode, WorkspaceTileViewModel? Tile) _shown = (ShellMode.Yard, null);

    /// <summary>What went and is still drawn; null for a slide.</summary>
    private FrameworkElement? _going;

    /// <summary>Counts the movements: the end of one that was cut short is not the end of the next.</summary>
    private int _run;

    /// <param name="project">The project view.</param>
    /// <param name="body">Its content, which fades in within the frame that moves.</param>
    /// <param name="boundsOf">A tile's place, seen from the project view's; null when it is out of sight.</param>
    /// <param name="animates">Whether Windows shows animations.</param>
    public ProjectTransition(FrameworkElement project, FrameworkElement body, FrameworkElement yard, Func<Guid, Rect?> boundsOf, Func<bool> animates)
    {
        (_project, _body, _yard, _boundsOf, _animates) = (project, body, yard, boundsOf, animates);
        project.RenderTransform = new TransformGroup { Children = { _scale, _move } };
    }

    public bool IsRunning { get; private set; }

    /// <summary>The movement from what was shown to this; null means at once: Windows' animations are off, or there is nowhere to move from.</summary>
    /// <param name="tile">The tile's place, in the same measure as <paramref name="view"/>'s.</param>
    internal static TransitionPlan? PlanOf(TransitionKind kind, Rect? tile, Rect view, bool animate)
    {
        if (!animate || view.Width <= 0 || view.Height <= 0)
        {
            return null;
        }

        if (kind is TransitionKind.SlideUp or TransitionKind.SlideDown)
        {
            var from = view.Height * SlideShare * (kind == TransitionKind.SlideUp ? 1 : -1);
            return new TransitionPlan(new Matrix(1, 0, 0, 1, 0, from), Matrix.Identity, SlideTime);
        }

        if (tile is not { Width: > 0, Height: > 0 } place || !place.IntersectsWith(view))
        {
            return null;
        }

        var small = new Matrix(place.Width / view.Width, 0, 0, place.Height / view.Height, place.X - view.X, place.Y - view.Y);
        return kind == TransitionKind.Grow ? new TransitionPlan(small, Matrix.Identity, GrowTime) : new TransitionPlan(Matrix.Identity, small, GrowTime);
    }

    /// <summary>The shell shows this now, and the views have been told: moves there from what was shown before, if there is a way.</summary>
    public void Show(ShellMode mode, WorkspaceTileViewModel? tile)
    {
        var (before, last) = _shown;
        if (before == mode && (mode != ShellMode.Project || ReferenceEquals(last, tile)))
        {
            return;
        }

        _shown = (mode, tile);
        Finish();
        TransitionKind? kind = (before, mode) switch
        {
            (ShellMode.Yard, ShellMode.Project) => TransitionKind.Grow,
            (ShellMode.Project, ShellMode.Yard) => TransitionKind.Shrink,
            (ShellMode.Project, ShellMode.Project) => tile?.Number < last?.Number ? TransitionKind.SlideDown : TransitionKind.SlideUp,
            _ => null,
        };
        if (kind is not { } way)
        {
            return;
        }

        // What goes stands on for the movement, and is measured with it: a hidden view has no size.
        _going = way switch { TransitionKind.Grow => _yard, TransitionKind.Shrink => _project, _ => null };
        if (_going is not null)
        {
            _going.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Visible);
            _going.IsHitTestVisible = false;
        }

        (_project.Parent as UIElement)?.UpdateLayout();
        var id = way == TransitionKind.Shrink ? last?.Id : tile?.Id;
        var place = way is TransitionKind.Grow or TransitionKind.Shrink && id is { } known ? _boundsOf(known) : null;
        if (PlanOf(way, place, new Rect(_project.RenderSize), _animates()) is { } plan)
        {
            Run(plan, way);
        }
        else
        {
            LetGo();
        }
    }

    private void Run(TransitionPlan plan, TransitionKind kind)
    {
        IsRunning = true;
        var run = ++_run;
        // The first frame may be drawn before an animation's first step: it stands at the start already.
        (_scale.ScaleX, _scale.ScaleY, _move.X, _move.Y) = (plan.From.M11, plan.From.M22, plan.From.OffsetX, plan.From.OffsetY);
        _body.Opacity = kind == TransitionKind.Shrink ? 1 : 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation Way(double from, double to) => new(from, to, plan.Duration) { EasingFunction = ease };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Way(plan.From.M11, plan.To.M11));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Way(plan.From.M22, plan.To.M22));
        _move.BeginAnimation(TranslateTransform.XProperty, Way(plan.From.OffsetX, plan.To.OffsetX));
        var last = Way(plan.From.OffsetY, plan.To.OffsetY);
        last.Completed += (_, _) =>
        {
            if (run == _run)
            {
                Finish();
            }
        };
        _move.BeginAnimation(TranslateTransform.YProperty, last);
        _body.BeginAnimation(UIElement.OpacityProperty, kind == TransitionKind.Shrink
            ? new DoubleAnimation(1, 0, plan.Duration / 2)
            : new DoubleAnimation(0, 1, plan.Duration / 2) { BeginTime = kind == TransitionKind.Grow ? plan.Duration / 2 : TimeSpan.Zero });
    }

    /// <summary>Everything stands where it belongs now, whether the movement came to its end or not.</summary>
    private void Finish()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        _run++;
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _move.BeginAnimation(TranslateTransform.XProperty, null);
        _move.BeginAnimation(TranslateTransform.YProperty, null);
        _body.BeginAnimation(UIElement.OpacityProperty, null);
        (_scale.ScaleX, _scale.ScaleY, _move.X, _move.Y, _body.Opacity) = (1, 1, 0, 0, 1);
        LetGo();
    }

    /// <summary>What went is hidden again, as the shell's mode has it.</summary>
    private void LetGo()
    {
        if (_going is { } going)
        {
            going.IsHitTestVisible = true;
            going.GetBindingExpression(UIElement.VisibilityProperty)?.UpdateTarget();
            _going = null;
        }
    }
}
