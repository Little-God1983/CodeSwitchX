using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Xml.Linq;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>Signs that move and may have to from the first drawing on (#532), taken out of their views: a tile's sheen (#287), the pulse of a chat's news (#173).</summary>
[Collection(KeyboardFocusCollection.Name)]
public sealed class MovesFromTheStartXamlTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private sealed record Chat(bool IsNewsPulsing, int Unread, string UnreadText);

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>The tile's template with nothing on the tile but the sheen: the rest needs the board around it.</summary>
    private static void SheenOnly(XElement template)
    {
        var sheen = template.Descendants(Wpf + "Rectangle").Single(r => (string?)r.Attribute(X + "Name") == "Sheen");
        template.Elements().First().ReplaceWith(sheen);
    }

    /// <summary>A chat that ends its turn while the app starts (#532): no window came up any more.</summary>
    [Fact]
    public Task A_tile_that_is_finished_before_it_is_drawn_is_drawn() => StaThread.RunAsync(() =>
    {
        var tile = new WorkspaceTileViewModel(new Workspace { Name = "Shop" }, null!) { IsFinished = true };
        var template = (DataTemplate)ComfyRegistryXamlTests.FromView("YardView.xaml", e => (string?)e.Attribute(X + "Key") == "TileTemplate", SheenOnly);
        var shown = new ContentPresenter { Content = tile, ContentTemplate = template, Width = 300, Height = 100 };

        using var window = KeyboardFocusCollection.NewWindow(shown);
        shown.UpdateLayout();
        var sheen = (Rectangle)VisualTreeHelper.GetChild(shown, 0);
        // at 0 it stands across the middle; it runs from -1 to 1 and rests there
        bool Moves() => ((TranslateTransform)sheen.Fill.RelativeTransform).X != 0;
        void Is(bool finished)
        {
            var moves = finished && SystemParameters.ClientAreaAnimation;
            for (var frame = 0; frame < 100 && Moves() != moves; frame++)
            {
                Thread.Sleep(10); // an animation begins and goes with the next frame, on the real clock
                shown.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            (sheen.IsVisible, Moves()).ShouldBe((finished, moves));
        }

        Is(finished: true);
        tile.IsFinished = false;
        Is(finished: false);
        tile.IsFinished = true;
        Is(finished: true);
    });

    /// <summary>The number of a chat is made when its row or the folded strip is first shown, also within the pulse's three beats.</summary>
    [Fact]
    public Task The_number_of_a_chat_whose_news_pulses_is_drawn_and_pulses() => StaThread.RunAsync(() =>
    {
        var template = (DataTemplate)ComfyRegistryXamlTests.FromView(System.IO.Path.Combine("..", "Raven", "RavenPanelView.xaml"), e => (string?)e.Attribute(X + "Key") == "ChatNumber", NewsOnly);
        var shown = new ContentPresenter { Content = new Chat(IsNewsPulsing: true, Unread: 1, UnreadText: "1"), ContentTemplate = template, Width = 60, Height = 60 };

        using var window = KeyboardFocusCollection.NewWindow(shown);

        var scale = (ScaleTransform)((Border)VisualTreeHelper.GetChild(shown, 0)).RenderTransform;
        for (var frame = 0; frame < 100 && !scale.HasAnimatedProperties && SystemParameters.ClientAreaAnimation; frame++)
        {
            Thread.Sleep(10);
            shown.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        // not its size, which is back at 1 after the three beats
        scale.HasAnimatedProperties.ShouldBe(SystemParameters.ClientAreaAnimation);
    });

    /// <summary>The template of a chat's number with nothing but the count of its news.</summary>
    private static void NewsOnly(XElement template)
    {
        var news = template.Descendants(Wpf + "Border").Single(b => (string?)b.Attribute(X + "Name") == "News");
        template.Elements().First().ReplaceWith(news);
        template.Attribute("DataType")!.Remove();
        template.Descendants(Wpf + "DataTrigger").Single(t => t.Elements().Any(s => (string?)s.Attribute("TargetName") == "Dot")).Remove(); // the disc under it
    }
}
