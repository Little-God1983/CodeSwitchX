using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Xml.Linq;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>The tooltip of a chat row's title, taken out of ChatRowView.xaml.</summary>
public class ChatRowXamlTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static ChatRowViewModel Row(string? lastTurnTip)
    {
        var now = DateTimeOffset.UnixEpoch;
        var row = new ChatRowViewModel("s1") { LastTurnTip = lastTurnTip };
        row.Update(new SessionSnapshot
        {
            SessionId = "s1", Title = "Fix build", State = SessionState.Idle, StartedAt = now, LastEventAt = now, StateSince = now, Model = "claude-opus-5-5", LastToolName = "Bash",
        }, PricingTable.Default);
        return row;
    }

    /// <summary>The two texts of the title's tooltip as they are laid out for the row.</summary>
    private static (TextBlock State, TextBlock LastTurn) Tooltip(ChatRowViewModel row)
    {
        var title = (TextBlock)ComfyRegistryXamlTests.FromView("ChatRowView.xaml", e => e.Name == Wpf + "TextBlock" && (string?)e.Attribute("Text") == "{Binding Title}"
            && e.Element(Wpf + "TextBlock.ToolTip") is not null);
        var tip = title.ToolTip.ShouldBeOfType<StackPanel>();
        tip.DataContext = row; // as the tooltip that opens takes the title's
        tip.Measure(new Size(2000, 1000));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        var texts = tip.Children.OfType<TextBlock>().ToList();
        texts.Count.ShouldBe(2);
        return (texts[0], texts[1]);
    }

    private static string TextOf(TextBlock text) => new TextRange(text.ContentStart, text.ContentEnd).Text.Trim();

    /// <summary>#486</summary>
    [Fact]
    public Task The_title_s_tooltip_says_below_the_state_what_the_last_turn_came_to() => StaThread.RunAsync(() =>
    {
        var words = "Asked: add a retry" + Environment.NewLine + "Finished 14:05: " + string.Join(' ', Enumerable.Repeat("the retry backs off and", 12));

        var (state, lastTurn) = Tooltip(Row(words));

        TextOf(state).ShouldBe("Idle · claude-opus-5-5 · last tool: Bash");
        lastTurn.Visibility.ShouldBe(Visibility.Visible);
        lastTurn.Text.ShouldBe(words);
        lastTurn.ActualWidth.ShouldBeInRange(300, 420, "a long outcome wraps");
        lastTurn.ActualHeight.ShouldBeGreaterThan(state.ActualHeight * 3, "its lines are all there");
    });

    [Fact]
    public Task Without_an_entry_the_tooltip_is_the_state_alone() => StaThread.RunAsync(() =>
    {
        var (state, lastTurn) = Tooltip(Row(null));

        TextOf(state).ShouldBe("Idle · claude-opus-5-5 · last tool: Bash");
        lastTurn.Visibility.ShouldBe(Visibility.Collapsed);
    });
}
