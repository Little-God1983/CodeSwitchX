namespace CodeSwitchX.Core.Workspaces;

/// <summary>Which part of its row a line of the graph crosses (#441); a commit's dot sits in the middle of its row.</summary>
public enum GraphSpan
{
    /// <summary>From the row's top edge to its bottom edge, past the dot.</summary>
    Whole,

    /// <summary>From the row's top edge to the dot: from a commit above that has this one as its parent.</summary>
    Top,

    /// <summary>From the dot to the row's bottom edge: to a parent further down, or past the last row.</summary>
    Bottom,
}

/// <summary>A line of the graph within one row (#441).</summary>
/// <param name="From">The lane it starts in, at its upper end.</param>
/// <param name="To">The lane it ends in, at its lower end; the same one for <see cref="GraphSpan.Whole"/>.</param>
/// <param name="Color">Which of the <see cref="GraphLayout.ColorCount"/> colours the branch it belongs to has, counted from 0.</param>
public readonly record struct GraphLine(int From, int To, GraphSpan Span, int Color);

/// <summary>A commit with its place in the graph (#441).</summary>
/// <param name="Lane">The lane its dot is in, 0 the leftmost.</param>
/// <param name="Color">Its dot's colour, as in <see cref="GraphLine.Color"/>.</param>
public sealed record GraphRow(GraphCommit Commit, int Lane, int Color, IReadOnlyList<GraphLine> Lines);

/// <summary>
/// The lanes of a commit graph (#441), worked out from the parents alone. A lane is a line on its way down to one commit. A commit takes the
/// leftmost lane on its way to it, or the first free one where none is (a branch's newest commit), and every other lane to it ends there: that
/// is where those branches left. Its first parent goes on in its lane, so a branch is one straight line; each other parent, what a merge brought
/// in, goes to the lane already on its way to it or to a free one. No lane ever moves sideways. A parent that is not among the
/// commits keeps its lane to the last row: the branch goes on below.
/// </summary>
public static class GraphLayout
{
    /// <summary>How many colours there are to tell branches apart.</summary>
    public const int ColorCount = 8;

    /// <param name="commits">Newest first, each above its parents, as <see cref="GitInspector.HistoryAsync"/> gives them.</param>
    public static IReadOnlyList<GraphRow> Of(IReadOnlyList<GraphCommit> commits)
    {
        var rows = new List<GraphRow>(commits.Count);
        // By lane: the commit it is on its way to, and its colour; null where the lane is free.
        var lanes = new List<(string To, int Color)?>();
        var lastColor = -1;
        foreach (var commit in commits)
        {
            var lines = new List<GraphLine>();
            var lane = lanes.FindIndex(l => l?.To == commit.Hash);
            var color = lane < 0 ? lastColor = NextColor(lanes, lastColor) : lanes[lane]!.Value.Color;
            if (lane < 0)
            {
                lane = FreeLane(lanes);
            }

            for (var i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] is not { } passing)
                {
                    continue;
                }

                if (passing.To == commit.Hash)
                {
                    lines.Add(new GraphLine(i, lane, GraphSpan.Top, passing.Color));
                    lanes[i] = null;
                }
                else
                {
                    lines.Add(new GraphLine(i, i, GraphSpan.Whole, passing.Color));
                }
            }

            for (var p = 0; p < commit.Parents.Count; p++)
            {
                var parent = commit.Parents[p];
                if (p == 0)
                {
                    // Also where another lane is on its way to it: the two run side by side and meet at the parent, where this branch left.
                    lanes[lane] = (parent, color);
                    lines.Add(new GraphLine(lane, lane, GraphSpan.Bottom, color));
                    continue;
                }

                var to = lanes.FindIndex(l => l?.To == parent);
                if (to < 0)
                {
                    to = FreeLane(lanes);
                    lanes[to] = (parent, lastColor = NextColor(lanes, lastColor));
                }

                lines.Add(new GraphLine(lane, to, GraphSpan.Bottom, lanes[to]!.Value.Color));
            }

            rows.Add(new GraphRow(commit, lane, color, lines));
        }

        return rows;
    }

    /// <summary>How many lanes the rows take side by side.</summary>
    public static int LaneCount(IEnumerable<GraphRow> rows) =>
        rows.Select(r => r.Lines.Select(l => Math.Max(l.From, l.To)).Append(r.Lane).Max() + 1).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The colours in turn, so branches near each other differ, but for those of lanes still on their way: the main line keeps its own to
    /// itself. With more lanes than colours the next one in turn it is.
    /// </summary>
    private static int NextColor(List<(string To, int Color)?> lanes, int last)
    {
        for (var i = 1; i <= ColorCount; i++)
        {
            var next = (last + i) % ColorCount;
            if (lanes.All(l => l?.Color != next))
            {
                return next;
            }
        }

        return (last + 1) % ColorCount;
    }

    private static int FreeLane(List<(string To, int Color)?> lanes)
    {
        var free = lanes.FindIndex(l => l is null);
        if (free >= 0)
        {
            return free;
        }

        lanes.Add(null);
        return lanes.Count - 1;
    }
}
