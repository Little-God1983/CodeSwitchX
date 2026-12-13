using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Yard;
using CodeSwitchX.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>The panel's Graph tab (#441): its rows, their labels, and what it says when there is nothing to show.</summary>
public class GraphTabViewModelTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
    private readonly ListLogger<GraphTabViewModel> _logger = new();
    private Func<CancellationToken, Task<IReadOnlyList<GraphCommit>?>> _read = _ => Task.FromResult<IReadOnlyList<GraphCommit>?>([]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GraphTabViewModel Tab() => new(ct => _read(ct), new ImmediateDispatcher(), _time, _logger);

    private static GraphCommit Commit(string hash, string[] parents, params GraphRef[] refs) =>
        new(hash, parents, "Jürgen", new DateTimeOffset(2026, 12, 13, 9, 5, 0, TimeSpan.Zero), $"Commit {hash}", refs);

    private void Gives(params GraphCommit[] commits) => _read = _ => Task.FromResult<IReadOnlyList<GraphCommit>?>(commits);

    private static GraphRef Local(string name) => new(name, GraphRefKind.LocalBranch);

    private static GraphRef Remote(string name) => new(name, GraphRefKind.RemoteBranch);

    private static GraphCommitRow Row(params GraphRef[] refs) =>
        new(GraphLayout.Of([Commit("0123456789", [], refs)])[0], 1, TimeZoneInfo.Utc);

    [Fact]
    public async Task A_read_shows_a_row_per_commit_with_its_lane()
    {
        Gives(Commit("m", ["b", "f"]), Commit("f", ["a"]), Commit("b", ["a"]), Commit("a", []));
        var tab = Tab();
        tab.LoadingMessage.ShouldBe("Reading the commits...");

        await tab.ReadAsync(Ct);

        tab.Rows.Select(r => r.Subject).ShouldBe(["Commit m", "Commit f", "Commit b", "Commit a"]);
        tab.Rows.Select(r => r.Graph.Lane).ShouldBe([0, 1, 0, 0]);
        tab.Rows.ShouldAllBe(r => r.LaneCount == 2);
        tab.LoadingMessage.ShouldBeNull();
        tab.EmptyText.ShouldBeNull();
        tab.FailureMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_repository_without_commits_says_so()
    {
        var tab = Tab();
        tab.EmptyText.ShouldBeNull("nothing is known before the first read");

        await tab.ReadAsync(Ct);

        tab.EmptyText.ShouldBe("No commits yet.");
    }

    [Fact]
    public async Task A_git_without_an_answer_says_so_rather_than_showing_an_empty_graph()
    {
        _read = _ => Task.FromResult<IReadOnlyList<GraphCommit>?>(null);
        var tab = Tab();

        await tab.ReadAsync(Ct);

        tab.FailureMessage.ShouldBe("Couldn't read the commits: git gave no answer.");
        tab.EmptyText.ShouldBeNull();
        tab.LoadingMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_read_that_throws_is_a_failure_whose_log_names_no_path()
    {
        _read = _ => throw new InvalidOperationException(@"C:\secret");
        var tab = Tab();

        await tab.ReadAsync(Ct);

        tab.FailureMessage.ShouldNotBeNull();
        var entry = _logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldNotContain("secret");
    }

    [Fact]
    public async Task A_later_failure_keeps_the_rows_and_a_later_success_takes_the_line_away()
    {
        Gives(Commit("a", []));
        var tab = Tab();
        await tab.ReadAsync(Ct);
        _read = _ => Task.FromResult<IReadOnlyList<GraphCommit>?>(null);

        await tab.ReadAsync(Ct);

        tab.Rows.ShouldHaveSingleItem();
        tab.FailureMessage.ShouldBe("Couldn't read the latest commits. Showing what was last read.");

        Gives(Commit("a", []));
        await tab.ReadAsync(Ct);
        tab.FailureMessage.ShouldBeNull();
    }

    [Fact]
    public async Task The_same_commits_again_keep_the_rows_and_a_moved_branch_does_not()
    {
        Gives(Commit("a", [], Local("main")));
        var tab = Tab();
        await tab.ReadAsync(Ct);
        var rows = tab.Rows;

        Gives(Commit("a", [], Local("main")));
        await tab.ReadAsync(Ct);
        tab.Rows.ShouldBeSameAs(rows, "a list that is made anew starts at its top");

        Gives(Commit("a", [], Local("main"), Remote("origin/main")));
        await tab.ReadAsync(Ct);
        tab.Rows.ShouldNotBeSameAs(rows);
    }

    [Fact]
    public async Task An_older_read_that_ends_last_changes_nothing()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<GraphCommit>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _read = _ =>
        {
            started.TrySetResult();
            return slow.Task;
        };
        var tab = Tab();
        var first = tab.ReadAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Gives(Commit("new", []));
        await tab.ReadAsync(Ct);

        slow.SetResult([Commit("old", [])]);
        await first;

        tab.Rows.ShouldHaveSingleItem().Subject.ShouldBe("Commit new");
    }

    [Fact]
    public async Task A_read_the_panels_close_ended_says_nothing()
    {
        using var stop = new CancellationTokenSource();
        _read = async _ =>
        {
            await stop.CancelAsync();
            return null; // what a killed git gives
        };
        var tab = Tab();

        await tab.ReadAsync(stop.Token);

        tab.FailureMessage.ShouldBeNull();
    }

    [Fact]
    public void A_remote_branch_beside_its_local_one_shows_the_remotes_name_alone()
    {
        var row = Row(new GraphRef("main", GraphRefKind.CurrentBranch), Local("feature/x"), Remote("origin/feature/x"), Remote("origin/main"));

        row.Labels.ShouldBe([new GraphLabel("main", GraphRefKind.CurrentBranch), new GraphLabel("origin", GraphRefKind.RemoteBranch), new GraphLabel("feature/x", GraphRefKind.LocalBranch)]);
        row.MoreLabelsText.ShouldBe("+1");
        row.LabelsText.ShouldBe("main (checked out), feature/x, origin/feature/x, origin/main");
    }

    [Fact]
    public void A_remote_branch_on_its_own_shows_its_whole_name()
    {
        var row = Row(Remote("origin/main"), new GraphRef("v1.0", GraphRefKind.Tag));

        row.Labels.ShouldBe([new GraphLabel("origin/main", GraphRefKind.RemoteBranch), new GraphLabel("v1.0", GraphRefKind.Tag)]);
        row.MoreLabelsText.ShouldBeNull();
    }

    [Fact]
    public void The_tooltip_gives_the_short_hash_the_author_and_the_local_time()
    {
        var east = TimeZoneInfo.CreateCustomTimeZone("east", TimeSpan.FromHours(2), "east", "east");
        var row = new GraphCommitRow(GraphLayout.Of([Commit("0123456789", [])])[0], 1, east);

        row.DetailsText.ShouldBe("0123456 · Jürgen · 2026-12-13 11:05");
        row.LabelsText.ShouldBeNull();
        row.ToString().ShouldBe("Commit 0123456789, 0123456 · Jürgen · 2026-12-13 11:05", "what a screen reader says for the row");
    }

    [Fact]
    public void There_is_a_brush_for_each_colour_of_the_layout() => CommitGraphLines.Colors.Length.ShouldBe(GraphLayout.ColorCount);

    [Theory]
    [InlineData(1, 14)]
    [InlineData(5, 14)]
    [InlineData(24, 7)]
    public void Many_lanes_draw_closer_together_rather_than_push_the_text_out(int lanes, double width) =>
        CommitGraphLines.LaneWidth(lanes).ShouldBe(width);
}
