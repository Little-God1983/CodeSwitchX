using System.Globalization;

namespace CodeSwitchX.Core.Workspaces;

/// <summary>What a label at a commit names (#441), in the order the labels are shown.</summary>
public enum GraphRefKind
{
    /// <summary>HEAD itself: no branch is checked out.</summary>
    DetachedHead,

    /// <summary>The branch that is checked out.</summary>
    CurrentBranch,

    LocalBranch,
    RemoteBranch,
    Tag,
}

/// <summary>A branch or a tag at a commit (#441).</summary>
/// <param name="Name">As git shortens it: <c>main</c>, <c>origin/main</c>, <c>v1.0</c>, or <c>HEAD</c>.</param>
public sealed record GraphRef(string Name, GraphRefKind Kind);

/// <summary>One commit of a repository's history (#441).</summary>
/// <param name="Hash">The full hash.</param>
/// <param name="Parents">The full hashes of its parents, the branch it was made on first; none for a first commit, and for the last one a shallow clone holds.</param>
/// <param name="Refs">The branches and tags at it, in the order of <see cref="GraphRefKind"/>, each kind by name.</param>
public sealed record GraphCommit(string Hash, IReadOnlyList<string> Parents, string Author, DateTimeOffset At, string Subject, IReadOnlyList<GraphRef> Refs)
{
    /// <summary>The same commit with the same labels: a commit's other fields never change.</summary>
    public bool ShowsSameAs(GraphCommit other) => Hash == other.Hash && Refs.SequenceEqual(other.Refs);
}

/// <summary>The git command that reads a repository's newest commits, and what its output says (#441).</summary>
internal static class GitHistory
{
    /// <summary>How many commits the graph shows (the user's decision, 2026-11-22).</summary>
    public const int MostCommits = 50;

    private const int FieldCount = 6;

    /// <summary>
    /// The newest commits of every branch, local and remote, and every tag, a commit always above its parents. The stash, notes and the
    /// refs a background fetch keeps are no branches. <c>--all</c> takes HEAD in, and answers with nothing, not a failure, for a
    /// repository without commits. One line per commit, its fields apart by a NUL, which none of them can hold.
    /// </summary>
    public static readonly string Arguments = string.Create(CultureInfo.InvariantCulture,
        $"log -n {MostCommits} --date-order --no-color --no-show-signature --encoding=UTF-8 --decorate=full --exclude=refs/stash --exclude=refs/notes/* --exclude=refs/prefetch/* --all --format=%H%x00%P%x00%D%x00%an%x00%at%x00%s");

    /// <summary>The commits of <paramref name="output"/> in its order; a line of no known form is left out.</summary>
    public static IReadOnlyList<GraphCommit> Parse(string output)
    {
        var commits = new List<GraphCommit>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\0', FieldCount);
            if (fields.Length == FieldCount && long.TryParse(fields[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
            {
                commits.Add(new GraphCommit(fields[0], [.. fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct()], fields[3], At(seconds), fields[5].TrimEnd('\r'),
                    Refs(fields[2])));
            }
        }

        return commits;
    }

    /// <summary>A commit can claim any time at all; one outside what .NET can hold must not cost the whole graph.</summary>
    private static DateTimeOffset At(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, DateTimeOffset.MinValue.ToUnixTimeSeconds(), DateTimeOffset.MaxValue.ToUnixTimeSeconds()));

    /// <summary>
    /// The labels of a <c>%D</c> field written in full, as in <c>HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main</c>. No
    /// name holds a space, so the separators are safe. A remote's own HEAD only repeats its default branch, and a ref of another kind is none
    /// the user made: both are left out.
    /// </summary>
    internal static IReadOnlyList<GraphRef> Refs(string decoration)
    {
        const string ArrowFromHead = "HEAD -> ";
        const string Tag = "tag: ";
        var refs = new List<GraphRef>();
        foreach (var part in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var current = part.StartsWith(ArrowFromHead, StringComparison.Ordinal);
            var name = current ? part[ArrowFromHead.Length..] : part.StartsWith(Tag, StringComparison.Ordinal) ? part[Tag.Length..] : part;
            if (name == "HEAD")
            {
                refs.Add(new GraphRef(name, GraphRefKind.DetachedHead));
            }
            else if (Below(name, "refs/heads/") is { } branch)
            {
                refs.Add(new GraphRef(branch, current ? GraphRefKind.CurrentBranch : GraphRefKind.LocalBranch));
            }
            else if (Below(name, "refs/remotes/") is { } remote && !remote.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                refs.Add(new GraphRef(remote, GraphRefKind.RemoteBranch));
            }
            else if (Below(name, "refs/tags/") is { } tag)
            {
                refs.Add(new GraphRef(tag, GraphRefKind.Tag));
            }
        }

        return [.. refs.OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static string? Below(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : null;
}
