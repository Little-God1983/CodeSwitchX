using System.Globalization;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.UI.Yard;

/// <summary>A label of a commit as the Graph tab shows it (#441).</summary>
/// <param name="Text">The branch's or tag's name, or only the remote's where the local branch of that name stands beside it.</param>
public sealed record GraphLabel(string Text, GraphRefKind Kind)
{
    /// <summary>What a screen reader reads out for an item of a plain list: not the record's fields.</summary>
    public override string ToString() => Text;
}

/// <summary>One commit of the Graph tab (#441): its part of the graph, its labels and its subject, with everything in full in the tooltip.</summary>
public sealed class GraphCommitRow
{
    /// <summary>The panel is 560 px wide: more labels than these leave no room for the subject.</summary>
    internal const int MostLabels = 3;

    private const int ShortHash = 7;

    /// <param name="laneCount">How many lanes the whole graph takes, so the text of every row starts at the same place.</param>
    /// <param name="zone">The time zone the commit's time is shown in.</param>
    public GraphCommitRow(GraphRow graph, int laneCount, TimeZoneInfo zone)
    {
        Graph = graph;
        LaneCount = laneCount;
        var commit = graph.Commit;
        var labels = LabelsOf(commit.Refs);
        Labels = [.. labels.Take(MostLabels)];
        MoreLabelsText = labels.Count > MostLabels ? string.Create(CultureInfo.InvariantCulture, $"+{labels.Count - MostLabels}") : null;
        LabelsText = commit.Refs.Count == 0 ? null : string.Join(", ", commit.Refs.Select(r => r.Kind == GraphRefKind.CurrentBranch ? $"{r.Name} (checked out)" : r.Name));
        var at = TimeZoneInfo.ConvertTime(commit.At, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        DetailsText = $"{(commit.Hash.Length > ShortHash ? commit.Hash[..ShortHash] : commit.Hash)} · {commit.Author} · {at}";
    }

    public GraphRow Graph { get; }

    public int LaneCount { get; }

    public IReadOnlyList<GraphLabel> Labels { get; }

    /// <summary>"+2" for the labels there is no room for; null when all are shown.</summary>
    public string? MoreLabelsText { get; }

    public string Subject => Graph.Commit.Subject;

    /// <summary>Short hash, author, date and time.</summary>
    public string DetailsText { get; }

    /// <summary>Every label by its whole name; null for a commit without any.</summary>
    public string? LabelsText { get; }

    /// <summary>The whole row in words: what a screen reader reads out for an item of a plain list.</summary>
    public override string ToString() => LabelsText is null ? $"{Subject}, {DetailsText}" : $"{Subject}, {DetailsText}, {LabelsText}";

    /// <summary>
    /// The labels in the order of the refs, but for a remote branch at the same commit as the local one of its name: it comes right after that
    /// one, as the remote's name alone. The names of feature branches are long, and the row has no room for one twice.
    /// </summary>
    private static List<GraphLabel> LabelsOf(IReadOnlyList<GraphRef> refs)
    {
        var remotes = refs.Where(r => r.Kind == GraphRefKind.RemoteBranch).ToList();
        var labels = new List<GraphLabel>();
        foreach (var label in refs)
        {
            if (label.Kind is GraphRefKind.CurrentBranch or GraphRefKind.LocalBranch)
            {
                labels.Add(new GraphLabel(label.Name, label.Kind));
                foreach (var same in remotes.Where(r => Split(r).Branch == label.Name).ToList())
                {
                    labels.Add(new GraphLabel(Split(same).Remote, same.Kind));
                    remotes.Remove(same);
                }
            }
            else if (label.Kind != GraphRefKind.RemoteBranch || remotes.Contains(label))
            {
                // A remote branch no longer in the list stands beside its local one already: the local ones come first.
                labels.Add(new GraphLabel(label.Name, label.Kind));
            }
        }

        return labels;
    }

    /// <summary><c>origin/feature/x</c> is <c>feature/x</c> on <c>origin</c>.</summary>
    private static (string Remote, string Branch) Split(GraphRef remote)
    {
        var slash = remote.Name.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (remote.Name, string.Empty) : (remote.Name[..slash], remote.Name[(slash + 1)..]);
    }
}
