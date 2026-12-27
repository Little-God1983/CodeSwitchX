using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The way from a tile into its project and back (#516).</summary>
[Collection(KeyboardFocusCollection.Name)]
public sealed class ProjectTransitionTests
{
    private static readonly Rect View = new(60, 0, 1000, 800);
    private static readonly Rect Tile = new(160, 80, 250, 200);

    [Fact]
    public void A_tile_grows_from_its_own_place()
    {
        var plan = ProjectTransition.PlanOf(TransitionKind.Grow, Tile, View, animate: true).ShouldNotBeNull();

        plan.Duration.ShouldBe(TimeSpan.FromMilliseconds(300));
        plan.To.ShouldBe(Matrix.Identity);
        Rect.Transform(new Rect(View.Size), plan.From).ShouldBe(new Rect(100, 80, 250, 200), "the tile, seen from the view");
    }

    [Fact]
    public void It_shrinks_back_into_its_tile()
    {
        var plan = ProjectTransition.PlanOf(TransitionKind.Shrink, Tile, View, animate: true).ShouldNotBeNull();

        plan.From.ShouldBe(Matrix.Identity);
        Rect.Transform(new Rect(View.Size), plan.To).ShouldBe(new Rect(100, 80, 250, 200));
    }

    [Fact]
    public void Without_animations_it_changes_at_once()
    {
        ProjectTransition.PlanOf(TransitionKind.Grow, Tile, View, animate: false).ShouldBeNull();
        ProjectTransition.PlanOf(TransitionKind.SlideUp, null, View, animate: false).ShouldBeNull();
    }

    [Theory]
    [InlineData(160, 900)] // below what is scrolled into view
    [InlineData(160, -300)]
    public void A_tile_out_of_sight_changes_at_once(double x, double y)
    {
        ProjectTransition.PlanOf(TransitionKind.Grow, new Rect(x, y, 250, 200), View, animate: true).ShouldBeNull();
        ProjectTransition.PlanOf(TransitionKind.Shrink, null, View, animate: true).ShouldBeNull();
        ProjectTransition.PlanOf(TransitionKind.Grow, Tile, new Rect(60, 0, 0, 0), animate: true).ShouldBeNull("nothing is laid out yet");
    }

    [Fact]
    public void A_higher_number_slides_up_and_a_lower_one_down()
    {
        var up = ProjectTransition.PlanOf(TransitionKind.SlideUp, null, View, animate: true).ShouldNotBeNull();
        up.From.OffsetY.ShouldBeGreaterThan(0, "it comes from below");
        up.To.ShouldBe(Matrix.Identity);
        up.Duration.ShouldBe(TimeSpan.FromMilliseconds(200));

        ProjectTransition.PlanOf(TransitionKind.SlideDown, null, View, animate: true)!.From.OffsetY.ShouldBeLessThan(0);
    }

    /// <summary>A Yard and a project view as the window has them, in one place, with only one of them shown.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly HwndSource _window;
        private readonly Mode _mode = new();

        public Rig()
        {
            Project = new Grid { Children = { Body } };
            foreach (var (view, shown) in new[] { ((FrameworkElement)Yard, nameof(Mode.OnYard)), (Project, nameof(Mode.OnProject)) })
            {
                view.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(shown) { Source = _mode });
            }

            _window = KeyboardFocusCollection.NewWindow(new Grid { Width = 1000, Height = 800, Children = { Yard, Project } });
            Transition = new ProjectTransition(Project, Body, Yard, _ => new Rect(100, 80, 250, 200), () => Animates);
        }

        public Border Yard { get; } = new();
        public Grid Project { get; }
        public Border Body { get; } = new();
        public ProjectTransition Transition { get; }
        public bool Animates { get; set; } = true;

        public void Go(ShellMode mode, WorkspaceTileViewModel? tile)
        {
            _mode.Set(mode);
            Transition.Show(mode, tile);
        }

        public Rect Shown => Project.TransformToAncestor((Visual)Project.Parent).TransformBounds(new Rect(Project.RenderSize));

        public void ShouldRestOn(FrameworkElement shown)
        {
            Transition.IsRunning.ShouldBeFalse();
            Yard.Visibility.ShouldBe(shown == Yard ? Visibility.Visible : Visibility.Collapsed);
            Project.Visibility.ShouldBe(shown == Project ? Visibility.Visible : Visibility.Collapsed);
            Yard.IsHitTestVisible.ShouldBeTrue();
            Project.IsHitTestVisible.ShouldBeTrue();
            Body.Opacity.ShouldBe(1);
            Project.RenderTransform.Value.ShouldBe(Matrix.Identity);
        }

        public void Dispose() => _window.Dispose();

        private sealed class Mode : System.ComponentModel.INotifyPropertyChanged
        {
            private ShellMode _mode = ShellMode.Yard;

            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

            public Visibility OnYard => _mode == ShellMode.Yard ? Visibility.Visible : Visibility.Collapsed;
            public Visibility OnProject => _mode == ShellMode.Project ? Visibility.Visible : Visibility.Collapsed;

            public void Set(ShellMode mode)
            {
                _mode = mode;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
            }
        }
    }

    private static WorkspaceTileViewModel NewTile(int number) => new(new Workspace { Name = "P" + number, RootPath = @"c:\p" + number, Number = number }, null!);

    [Fact]
    public Task A_project_can_be_used_from_the_first_frame_over_the_Yard_it_grows_out_of() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();

        rig.Go(ShellMode.Project, NewTile(1));

        rig.Transition.IsRunning.ShouldBeTrue();
        rig.Project.Visibility.ShouldBe(Visibility.Visible);
        rig.Project.IsHitTestVisible.ShouldBeTrue();
        rig.Yard.Visibility.ShouldBe(Visibility.Visible, "it stands behind until the project covers it");
        rig.Yard.IsHitTestVisible.ShouldBeFalse();
        rig.Shown.Width.ShouldBeLessThan(1000);

        StaThread.PumpUntil(() => !rig.Transition.IsRunning);
        rig.ShouldRestOn(rig.Project);
    });

    [Fact]
    public Task Back_before_it_has_grown_ends_on_the_Yard() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        var tile = NewTile(1);
        rig.Go(ShellMode.Project, tile);

        rig.Go(ShellMode.Yard, tile);
        rig.Yard.IsHitTestVisible.ShouldBeTrue("the Yard takes clicks at once");
        rig.Project.IsHitTestVisible.ShouldBeFalse();

        StaThread.PumpUntil(() => !rig.Transition.IsRunning);
        rig.ShouldRestOn(rig.Yard);
    });

    [Fact]
    public Task Another_project_slides_and_the_same_one_told_again_does_not() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        var (one, two) = (NewTile(1), NewTile(2));
        rig.Go(ShellMode.Project, one);
        StaThread.PumpUntil(() => !rig.Transition.IsRunning);

        rig.Go(ShellMode.Project, one);
        rig.Transition.IsRunning.ShouldBeFalse();

        rig.Go(ShellMode.Project, two);
        rig.Transition.IsRunning.ShouldBeTrue();
        rig.Yard.Visibility.ShouldBe(Visibility.Collapsed, "not through the Yard");
        StaThread.PumpUntil(() => !rig.Transition.IsRunning);
        rig.ShouldRestOn(rig.Project);
    });

    [Fact]
    public Task With_animations_off_each_change_is_done_at_once() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig { Animates = false };

        rig.Go(ShellMode.Project, NewTile(1));
        rig.ShouldRestOn(rig.Project);

        rig.Go(ShellMode.Yard, null);
        rig.ShouldRestOn(rig.Yard);
    });

    [Fact]
    public Task To_VS_Code_or_Settings_it_changes_at_once_even_while_it_grows() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        var tile = NewTile(1);
        rig.Go(ShellMode.Project, tile);

        rig.Go(ShellMode.Cab, tile);

        rig.Transition.IsRunning.ShouldBeFalse();
        rig.Yard.Visibility.ShouldBe(Visibility.Collapsed);
        rig.Project.Visibility.ShouldBe(Visibility.Collapsed);
    });
}
