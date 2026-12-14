using System.Windows;
using System.Windows.Controls.Primitives;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#478: the question before a stable build.</summary>
public class StableBuildWindowTests
{
    private static StableBuildWindow Window() => new(new StableBuildQuestion("Build App?", "Detail", "Also raise the version", "Not ticked"));

    [WpfFact]
    public void The_version_is_kept_unless_the_box_is_ticked()
    {
        var window = Window();

        window.Raise.IsChecked.ShouldBe(false);
        window.BuildButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        window.Answer.ShouldBe(StableBuildAnswer.BuildSameVersion);
    }

    [WpfFact]
    public void A_tick_raises_the_version()
    {
        var window = Window();

        window.Raise.IsChecked = true;
        window.BuildButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        window.Answer.ShouldBe(StableBuildAnswer.BuildNewVersion);
    }

    [WpfFact]
    public void Enter_builds_nothing()
    {
        // The window can come seconds after the click, and a build may close the running app.
        var window = Window();

        window.BuildButton.IsDefault.ShouldBeFalse();
        window.CancelButton.IsDefault.ShouldBeTrue();
        window.CancelButton.IsCancel.ShouldBeTrue();
    }

    [WpfFact]
    public void A_tick_alone_builds_nothing()
    {
        var window = Window();

        window.Raise.IsChecked = true;
        window.Close();

        window.Answer.ShouldBe(StableBuildAnswer.Cancel);
    }
}
