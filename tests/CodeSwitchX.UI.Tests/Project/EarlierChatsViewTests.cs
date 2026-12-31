using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The list of a project's earlier chats, as wide as the project view's column (#548).</summary>
public sealed class EarlierChatsViewTests
{
    [Fact]
    public Task Hundreds_of_chats_make_only_the_rows_in_sight_and_none_is_wider_than_the_column() => StaThread.RunAsync(() =>
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        var tile = new WorkspaceTileViewModel(new Workspace { Name = "Shop", RootPath = @"c:\repo\shop" }, null!);
        var store = Substitute.For<ISessionStore>();
        store.GetConversationsOfAsync(tile.Id, Arg.Any<CancellationToken>()).Returns(
            [.. Enumerable.Range(0, 500).Select(i => new EarlierChat("c" + i, $"Chat {i} about the lamp in the hall that flickers at night", tile.Id, time.GetUtcNow().AddHours(-i), "x"))]);
        var chats = new EarlierChatsViewModel(new EarlierChats(store, new FakeHostedChats(), _ => true), _ => { }, new ImmediateDispatcher(), time, NullLogger<EarlierChatsViewModel>.Instance);
        chats.Of(tile);
        chats.IsOpen = true;
        SpinWait.SpinUntil(() => chats.Rows.Count == 500, TimeSpan.FromSeconds(20)).ShouldBeTrue();

        var view = new EarlierChatsView { DataContext = chats };
        view.Measure(new Size(268, 700));
        view.Arrange(new Rect(0, 0, 268, 700));
        view.UpdateLayout();

        var rows = Under<Button>(view.List).Where(b => b.DataContext is EarlierChatRow).ToList();
        rows.Count.ShouldBeInRange(10, 60);
        rows.ShouldAllBe(r => r.TransformToAncestor(view).TransformBounds(new Rect(r.RenderSize)).Right <= 268);
        Under<TextBlock>(rows[0]).Select(t => t.Text).ShouldBe(["0s", "Chat 0 about the lamp in the hall that flickers at night"]);
    });

    private static IEnumerable<T> Under<T>(DependencyObject at) where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => VisualTreeHelper.GetChild(at, i)).SelectMany(c => (c is T t ? new[] { t } : []).Concat(Under<T>(c)));
}
