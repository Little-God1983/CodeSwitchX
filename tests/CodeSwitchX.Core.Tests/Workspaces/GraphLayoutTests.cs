using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.Tests.Workspaces;

/// <summary>The lanes of the commit graph (#441), from the parents alone.</summary>
public class GraphLayoutTests
{
    /// <summary>"c:b a" is commit c with the parents b and a.</summary>
    private static IReadOnlyList<GraphRow> Layout(params string[] commits) =>
        GraphLayout.Of([.. commits.Select(c => c.Split(':')).Select(c => new GraphCommit(c[0], c[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), "Test", DateTimeOffset.UnixEpoch, c[0], []))]);

    [Fact]
    public void A_straight_history_is_one_lane_from_the_newest_commit_to_the_first()
    {
        var rows = Layout("c:b", "b:a", "a:");

        rows.Select(r => r.Lane).ShouldBe([0, 0, 0]);
        rows.Select(r => r.Color).ShouldBe([0, 0, 0]);
        rows[0].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Bottom, 0)]);
        rows[1].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Top, 0), new GraphLine(0, 0, GraphSpan.Bottom, 0)]);
        rows[2].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Top, 0)]);
        GraphLayout.LaneCount(rows).ShouldBe(1);
    }

    [Fact]
    public void A_merged_branch_leaves_the_merge_for_a_lane_of_its_own_and_comes_back_where_it_began()
    {
        // m merges f2 into main; the branch f1, f2 began at a.
        var rows = Layout("m:b f2", "f2:f1", "b:a", "f1:a", "a:");

        rows.Select(r => r.Lane).ShouldBe([0, 1, 0, 1, 0]);
        rows[0].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Bottom, 0), new GraphLine(0, 1, GraphSpan.Bottom, 1)]);
        rows[1].Lines.ShouldContain(new GraphLine(0, 0, GraphSpan.Whole, 0));
        rows[4].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Top, 0), new GraphLine(1, 0, GraphSpan.Top, 1)]);
        GraphLayout.LaneCount(rows).ShouldBe(2);
    }

    [Fact]
    public void Branches_not_merged_run_side_by_side_to_the_commit_they_left_from()
    {
        var rows = Layout("x:a", "y:a", "z:a", "a:");

        rows.Select(r => r.Lane).ShouldBe([0, 1, 2, 0]);
        rows.Select(r => r.Color).ShouldBe([0, 1, 2, 0]);
        rows[3].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Top, 0), new GraphLine(1, 0, GraphSpan.Top, 1), new GraphLine(2, 0, GraphSpan.Top, 2)]);
    }

    [Fact]
    public void A_merge_of_three_draws_a_line_to_each_parent()
    {
        var rows = Layout("m:a b c", "a:r", "b:r", "c:r", "r:");

        rows[0].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Bottom, 0), new GraphLine(0, 1, GraphSpan.Bottom, 1), new GraphLine(0, 2, GraphSpan.Bottom, 2)]);
        rows.Select(r => r.Lane).ShouldBe([0, 0, 1, 2, 0]);
    }

    [Fact]
    public void A_merge_of_a_commit_another_branch_is_on_its_way_to_joins_that_branchs_lane()
    {
        // x stands on f; m, further down, merged that same f.
        var rows = Layout("x:f", "m:a f", "f:a", "a:");

        rows[1].Lane.ShouldBe(1);
        rows[1].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Whole, 0), new GraphLine(1, 1, GraphSpan.Bottom, 1), new GraphLine(1, 0, GraphSpan.Bottom, 0)]);
        rows[2].Lane.ShouldBe(0);
    }

    [Fact]
    public void A_parent_outside_the_commits_keeps_its_lane_to_the_last_row()
    {
        var rows = Layout("m:b old", "b:a");

        rows[1].Lines.ShouldBe([new GraphLine(0, 0, GraphSpan.Top, 0), new GraphLine(1, 1, GraphSpan.Whole, 1), new GraphLine(0, 0, GraphSpan.Bottom, 0)], ignoreOrder: true);
    }

    [Fact]
    public void A_first_commit_ends_its_lane_and_the_next_branch_takes_it_in_a_colour_of_its_own()
    {
        var rows = Layout("b:", "y:x", "x:");

        rows.Select(r => r.Lane).ShouldBe([0, 0, 0]);
        rows.Select(r => r.Color).ShouldBe([0, 1, 1]);
        rows[0].Lines.ShouldBeEmpty();
    }

    [Fact]
    public void A_new_branch_never_takes_the_colour_of_one_still_on_its_way()
    {
        // The main line goes on to the end; ten branches come and go beside it.
        var commits = Enumerable.Range(0, 10).SelectMany(i => new[] { $"m{i}:b{i} f{i}", $"f{i}:b{i}", $"b{i}:m{i + 1}" }).ToArray();

        var rows = Layout(commits);

        rows.Where(r => r.Lane == 1).Count().ShouldBe(10);
        rows.Where(r => r.Lane == 0).ShouldAllBe(r => r.Color == 0);
        rows.Where(r => r.Lane == 1).ShouldAllBe(r => r.Color != 0 && r.Color < GraphLayout.ColorCount);
    }

    [Fact]
    public void More_branches_than_colours_share_some()
    {
        var rows = Layout([.. Enumerable.Range(0, 12).Select(i => $"x{i}:a"), "a:"]);

        rows.Select(r => r.Color).ShouldAllBe(c => c >= 0 && c < GraphLayout.ColorCount);
        GraphLayout.LaneCount(rows).ShouldBe(12);
    }

    [Fact]
    public void No_commits_have_no_rows_and_no_lanes()
    {
        Layout().ShouldBeEmpty();
        GraphLayout.LaneCount([]).ShouldBe(0);
    }

    /// <summary>What joins at a row's edge must join across it: every line leaving a row below is one entering the next from above.</summary>
    [Fact]
    public void The_lines_of_one_row_go_on_in_the_next()
    {
        var rows = Layout("t:m", "m:d f2", "k:c", "f2:f1", "d:c", "o:b f1 c", "f1:b", "c:b", "b:a", "a:");

        for (var i = 0; i + 1 < rows.Count; i++)
        {
            var below = rows[i].Lines.Where(l => l.Span is not GraphSpan.Top).Select(l => (l.To, l.Color)).Distinct().Order();
            var above = rows[i + 1].Lines.Where(l => l.Span is not GraphSpan.Bottom).Select(l => (l.From, l.Color)).Distinct().Order();
            above.ShouldBe(below, $"between row {i} and {i + 1}");
        }
    }
}
