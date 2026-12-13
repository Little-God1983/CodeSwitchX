using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>The panel's side of the Graph tab (#441): when it is in front, and when its commits are read.</summary>
public partial class GitHubListViewModelTests
{
    private int _historyReads;

    private static GraphCommit GraphCommit(string hash, params string[] parents) =>
        new(hash, parents, "Test", DateTimeOffset.UnixEpoch, $"Commit {hash}", hash == "c2" ? [new GraphRef("main", GraphRefKind.CurrentBranch)] : []);

    private async Task<GitHubPanelViewModel> OpenWithGraph(PanelTab front = PanelTab.Graph, YardGitJobs? jobs = null, bool withHistory = true)
    {
        var (activity, pill) = await PillAsync();
        Task<IReadOnlyList<GraphCommit>?> History(CancellationToken ct)
        {
            Interlocked.Increment(ref _historyReads);
            return Task.FromResult<IReadOnlyList<GraphCommit>?>([GraphCommit("c2", "c1"), GraphCommit("c1")]);
        }

        return new GitHubPanelViewModel(pill.Activity with { DefaultBranch = "main" }, GitHubItemKind.Issue, new GitHubReader(_gh), activity, Browsers(), _clipboard,
            new ImmediateDispatcher(), _time, NullLogger.Instance, _closedLists.Add,
            new PanelCheckout(Checkout, "main", () => false, jobs ?? NewJobs(), Files: Files(), Head: "c2", History: withHistory ? History : null), front);
    }

    private Task Reads(int count) => WaitFor(() => Volatile.Read(ref _historyReads) == count);

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, "the condition never came true");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void The_line_opens_the_graph_only_when_nothing_is_open()
    {
        var repo = new RepoActivity(new GitHubRepo("acme", "app"), "me", 0, 0, [], []);

        GitHubPanelViewModel.DefaultTab(repo).ShouldBe(PanelTab.Graph);
        GitHubPanelViewModel.DefaultTab(repo with { OpenIssues = 1 }).ShouldBe(PanelTab.List);
        GitHubPanelViewModel.DefaultTab(repo with { OpenPullRequests = 1 }).ShouldBe(PanelTab.List);
    }

    [Fact]
    public async Task Opened_on_the_graph_reads_the_commits_and_no_list()
    {
        var model = await OpenWithGraph();

        await model.LoadAsync(TestContext.Current.CancellationToken);

        model.IsGraphShown.ShouldBeTrue();
        model.IsListShown.ShouldBeFalse();
        model.Graph.ShouldNotBeNull().IsShown.ShouldBeTrue();
        model.Graph.Rows.Count.ShouldBe(2);
        model.Issues.IsShown.ShouldBeFalse();
        _gh.ListAsked.IsSet.ShouldBeFalse("a tab that is not looked at costs no read (#406)");
    }

    [Fact]
    public async Task Without_a_reader_of_commits_there_is_no_tab_and_the_panel_opens_on_its_list()
    {
        var model = await OpenWithGraph(withHistory: false);

        model.Graph.ShouldBeNull();
        model.IsListShown.ShouldBeTrue();
        model.Issues.IsShown.ShouldBeTrue();
        model.ShowGraphCommand.Execute(null);
        model.IsListShown.ShouldBeTrue();
    }

    [Fact]
    public async Task The_graph_is_read_each_time_its_tab_is_picked_and_not_before()
    {
        var model = await OpenWithGraph(PanelTab.Changes);
        await model.LoadAsync(TestContext.Current.CancellationToken);
        _historyReads.ShouldBe(0);

        model.ShowGraphCommand.Execute(null);
        await Reads(1);
        model.Changes!.IsShown.ShouldBeFalse();
        model.Graph!.IsShown.ShouldBeTrue();

        model.ShowCommand.Execute(GitHubItemKind.Issue);
        model.Graph.IsShown.ShouldBeFalse();
        model.Issues.IsShown.ShouldBeTrue();

        model.ShowChangesCommand.Execute(null);
        model.IsChangesShown.ShouldBeTrue();

        model.ShowGraphCommand.Execute(null);
        await Reads(2);
    }

    [Fact]
    public async Task A_commit_made_outside_the_panel_reads_the_graph_again_only_while_it_is_in_front()
    {
        var model = await OpenWithGraph();
        await model.LoadAsync(TestContext.Current.CancellationToken);

        model.FollowGraph("main", "c2");
        model.FollowGraph(null, null);
        _historyReads.ShouldBe(1, "the checkout has not moved, or git could not tell");

        model.FollowGraph("main", "c3");
        await Reads(2);

        model.FollowGraph("feature/x", "c3");
        await Reads(3); // a new branch at the same commit: the labels move (review of #441)

        model.ShowCommand.Execute(GitHubItemKind.Issue);
        model.FollowGraph("main", "c4");
        _historyReads.ShouldBe(3);
    }

    [Fact]
    public async Task A_pull_that_ended_reads_the_graph_again()
    {
        var model = await OpenWithGraph();
        await model.LoadAsync(TestContext.Current.CancellationToken);

        model.PullCommand.Execute(null);

        await WaitFor(() => model.ActionMessage is not null && !model.IsBusy);
        await Reads(2);
    }

    [Fact]
    public async Task A_narrow_panel_wraps_its_tabs_rather_than_cutting_the_last_one_off()
    {
        var model = await OpenWithGraph();

        await StaThread.RunAsync(() =>
        {
            var view = PanelView(model);
            // The smallest window with Raven open. In the app the Yard's width caps the panel through a binding this markup has no Yard for.
            var panel = view.Children.OfType<Border>().Single();
            panel.MaxWidth = 343;
            view.UpdateLayout();
            panel.ActualWidth.ShouldBe(343);

            var tabs = Descendants(panel).OfType<Button>().Where(b => b.Style?.BasedOn is not null && AutomationProperties.GetName(b).EndsWith("shown", StringComparison.Ordinal)).ToList();
            tabs.Select(AutomationProperties.GetName).ShouldContain("Graph, shown");
            tabs.Count.ShouldBe(4);
            tabs.ShouldAllBe(t => t.TranslatePoint(new Point(0, 0), panel).X >= 0 && t.TranslatePoint(new Point(t.ActualWidth, 0), panel).X <= 343);
            tabs[^1].TranslatePoint(new Point(0, 0), panel).Y.ShouldBeGreaterThan(tabs[0].TranslatePoint(new Point(0, 0), panel).Y, "the last tab is on a second line");
        });
    }

    [Fact]
    public async Task The_graph_tab_shows_its_rows_in_place_of_the_lists()
    {
        var model = await OpenWithGraph();
        await model.LoadAsync(TestContext.Current.CancellationToken);

        await StaThread.RunAsync(() =>
        {
            var panel = PanelView(model);

            var graphs = Descendants(panel).OfType<CommitGraphLines>().ToList();
            graphs.Count.ShouldBe(2);
            graphs.ShouldAllBe(g => g.ActualHeight == 24 && g.ActualWidth > 0);
            // One row's bottom edge is the next one's top edge: the lines meet.
            graphs[1].TranslatePoint(new Point(0, 0), panel).Y.ShouldBe(graphs[0].TranslatePoint(new Point(0, 24), panel).Y, 0.01);
            Descendants(panel).OfType<TextBlock>().Where(t => t.IsHitTestVisible).Select(t => t.Text).ShouldContain("main");
            TabStops(panel).OfType<Button>().Select(AutomationProperties.GetName).ShouldContain("Graph, shown");
            TabStops(panel).OfType<Button>().Select(AutomationProperties.GetName).ShouldNotContain("Copy all links");
            TabStops(panel).OfType<ScrollViewer>().ShouldHaveSingleItem("the keyboard scrolls the commits");
            var list = Descendants(panel).OfType<ItemsControl>().Single(l => ReferenceEquals(l.ItemsSource, model.Graph!.Rows));
            UIElementAutomationPeer.CreatePeerForElement(list).GetChildren().Select(c => c.GetName())
                .ShouldContain(model.Graph!.Rows[0].ToString(), "a screen reader hears the commit, not a type's name");
        });
    }
}
