using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Tests.Infrastructure;

/// <summary>#441: the ring's clock runs only while the ring is there to see, or a Yard full of hidden rings would redraw all day.</summary>
public sealed class BusyRingTests
{
    [Fact]
    public Task The_ring_turns_only_while_it_shows() => StaThread.RunAsync(() =>
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            Assert.Skip("animations are turned off in Windows");
        }

        var ring = new BusyRing { Width = 12, Height = 12, Visibility = Visibility.Collapsed };
        // A window of its own that is never shown: an element is visible only under a presentation source.
        using var source = new HwndSource(new HwndSourceParameters("busy-ring-test") { WindowStyle = 0, Width = 50, Height = 50 }) { RootVisual = new Grid { Children = { ring } } };
        ring.IsTurning.ShouldBeFalse();

        ring.Visibility = Visibility.Visible;
        ring.IsTurning.ShouldBeTrue();

        ring.Visibility = Visibility.Hidden;
        ring.IsTurning.ShouldBeFalse();
    });
}
