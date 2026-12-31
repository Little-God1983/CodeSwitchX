using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.GitHub;

/// <summary>What GitHub has of the pull requests of a branch (#539).</summary>
/// <param name="Known">There is, or was, one.</param>
/// <param name="Merged">The newest one is merged, and none is open.</param>
/// <param name="HeadSha">The branch's commit as the newest one has it.</param>
/// <param name="Into">The branch the newest one goes into.</param>
public sealed record BranchMerge(bool Known, bool Merged, string? HeadSha, string? Into, DateTimeOffset? MergedAt);

/// <summary>A repository of a project, as it is on this PC and on GitHub.</summary>
public sealed record RepositoryHere(string Path, GitHubRepo Repo, string Account, string? DefaultBranch);

/// <summary>
/// Whether everything that was done on some branches is merged (#539). What it cannot tell is a no: by a wrong yes the user is asked to close work that is not done.
/// </summary>
/// <param name="repoOf">The repository of a folder; null for none, or when it cannot be told.</param>
/// <param name="exists">Whether a folder is there: a worktree is taken away once its work is merged.</param>
/// <param name="allHere">The folders of all repositories known on this PC, those of other projects too.</param>
public sealed class MergedBranches(GitHubReader github, GitInspector git, Func<string, CancellationToken, Task<GitHubRepo?>> repoOf, Func<string, bool> exists,
    Func<CancellationToken, Task<IReadOnlyList<string>>> allHere)
{
    /// <summary>What Claude Code writes for a folder that is on no branch.</summary>
    private const string NoBranch = "HEAD";

    /// <param name="branches">Each with the folder it was checked out in; null where that is not known.</param>
    /// <param name="pullRequests">Those that were made, by their repository ("owner/name") and number.</param>
    /// <param name="repositories">Those of the project.</param>
    /// <returns>False also when there is none beside the default branch: nothing says then that the work is done.</returns>
    public async Task<bool> AreAllMergedAsync(IReadOnlyList<(string? Folder, string Branch)> branches, IReadOnlyList<(string Repository, int Number)> pullRequests,
        IReadOnlyList<RepositoryHere> repositories, CancellationToken ct)
    {
        List<(string? Folder, string Branch, IReadOnlyList<RepositoryHere> In)> all = [.. branches.Distinct().Select(b => (b.Folder, b.Branch, repositories))];
        foreach (var (slug, number) in pullRequests.Distinct())
        {
            if (repositories.FirstOrDefault(r => string.Equals(r.Repo.Slug, slug, StringComparison.OrdinalIgnoreCase)) is not { } repository
                || await github.BranchOfAsync(repository.Repo, repository.Account, number, ct).ConfigureAwait(false) is not { } branch)
            {
                return false;
            }

            if (!all.Exists(b => b.Branch == branch))
            {
                all.Add((null, branch, [repository]));
            }
        }

        Dictionary<(GitHubRepo, string), Task<BranchMerge?>> asked = []; // a chat was often on one branch in many folders, and GitHub takes a second each time
        Task<BranchMerge?> MergeOf(RepositoryHere of, string branch) =>
            asked.TryGetValue((of.Repo, branch), out var known) ? known : asked[(of.Repo, branch)] = github.BranchMergeAsync(of.Repo, of.Account, branch, ct);

        var any = false;
        foreach (var (folder, branch, among) in all)
        {
            if (branch == NoBranch && folder is not null && exists(folder) && !(await git.InspectAsync(folder, ct).ConfigureAwait(false)).IsRepository)
            {
                continue; // a project may be a folder that only holds repositories
            }

            if (!IsName(branch))
            {
                return false;
            }

            var here = folder is not null && exists(folder) ? await repoOf(folder, ct).ConfigureAwait(false) : null;
            List<RepositoryHere> of = [.. among.Where(r => here is null || r.Repo == here).DistinctBy(r => r.Repo)];
            if (of.Count == 0 || of.Exists(r => r.DefaultBranch is null))
            {
                return false;
            }

            if (of.FindAll(r => r.DefaultBranch == branch) is { Count: > 0 } onDefault)
            {
                foreach (var repository in onDefault)
                {
                    if (!await IsNothingLeftAsync(here is null ? repository.Path : folder!, branch, merged: null, ct).ConfigureAwait(false))
                    {
                        return false;
                    }
                }

                continue;
            }

            if (await IsMergedAsync(here is null ? null : folder, branch, of, MergeOf, ct).ConfigureAwait(false))
            {
                any = true;
            }
            else if (folder is not null || !await IsNowhereAsync(branch, of, MergeOf, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return any;
    }

    /// <summary>No name git takes, or none at all, is one whose work nobody can tell of; and a command line would take it otherwise.</summary>
    private static bool IsName(string branch) => branch != NoBranch && !branch.StartsWith('-') && branch.AsSpan().IndexOfAny("\" \\\t\r\n$`") < 0;

    /// <summary>
    /// GitHub has no pull request of the branch, which a command alone named, and no repository known here has it, that of another project neither: it was made in a repository of its own for a
    /// try, or in words that only look like a command. Nothing is left behind on it.
    /// </summary>
    private async Task<bool> IsNowhereAsync(string branch, List<RepositoryHere> of, Func<RepositoryHere, string, Task<BranchMerge?>> mergeOf, CancellationToken ct)
    {
        foreach (var repository in of)
        {
            if (await mergeOf(repository, branch).ConfigureAwait(false) is not { Known: false })
            {
                return false;
            }
        }

        foreach (var folder in of.Select(r => r.Path).Union(await allHere(ct).ConfigureAwait(false), StringComparer.OrdinalIgnoreCase))
        {
            if (await git.RunAsync(folder, $"for-each-ref --format=%(objectname) \"refs/heads/{branch}\" \"refs/remotes/origin/{branch}\"", ct).ConfigureAwait(false) is not { } refs || refs.Trim().Length > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Just one of the repositories knows the branch, and it is merged there with nothing left; into another than the default branch, that one must have been merged in turn, after it: one that was done
    /// with by then took it nowhere, as happens with pull requests on top of each other.</summary>
    private async Task<bool> IsMergedAsync(string? folder, string branch, List<RepositoryHere> of, Func<RepositoryHere, string, Task<BranchMerge?>> mergeOf, CancellationToken ct)
    {
        DateTimeOffset? before = null;
        HashSet<string> passed = [];
        while (IsName(branch) && passed.Add(branch)) // two that were merged into each other never come to an end
        {
            List<(RepositoryHere In, BranchMerge Merge)> known = [];
            foreach (var repository in of)
            {
                if (await mergeOf(repository, branch).ConfigureAwait(false) is not { } merge)
                {
                    return false;
                }

                if (merge.Known)
                {
                    known.Add((repository, merge));
                }
            }

            if (known is not [var (at, one)] || !one.Merged || one.Into is not { } into || one.MergedAt is not { } mergedAt || mergedAt < before
                || !await IsNothingLeftAsync(folder ?? at.Path, branch, one.HeadSha, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (into == at.DefaultBranch)
            {
                return true;
            }

            (branch, of, before) = (into, [at], mergedAt);
        }

        return false;
    }

    /// <summary>The branch has no commit here that GitHub has not, and no folder that is on it a change that was not committed.</summary>
    /// <param name="merged">The commit that was merged; null for the default branch, which has only to be pushed.</param>
    private async Task<bool> IsNothingLeftAsync(string folder, string branch, string? merged, CancellationToken ct)
    {
        // What GitHub sent goes on git's command line only as a full hash.
        if ((merged is not null && !GitInspector.IsFullHash(merged)) || await git.RunAsync(folder, $"for-each-ref --format=%(objectname) \"refs/heads/{branch}\"", ct).ConfigureAwait(false) is not { } answer)
        {
            return false;
        }

        // Taken away here, there is nothing left of it. A commit GitHub merged that is not here makes git fail: then nobody can tell. The same for a default branch GitHub's side of is not here.
        var tip = answer.Trim();
        if (tip.Length > 0 && tip != merged && !(merged is null
            ? (await git.RunAsync(folder, $"rev-list --count \"refs/remotes/origin/{branch}..{tip}\"", ct).ConfigureAwait(false))?.Trim() == "0"
            : (await git.RunAsync(folder, $"merge-base {tip} {merged}", ct).ConfigureAwait(false))?.Trim() == tip))
        {
            return false;
        }

        // The folder it was worked on in may be another than this one: a chat that works in a worktree beside its own folder does not say which.
        if (await git.RunAsync(folder, "worktree list --porcelain", ct).ConfigureAwait(false) is not { } worktrees)
        {
            return false;
        }

        foreach (var path in FoldersOn(branch, worktrees).Where(exists))
        {
            if (await git.InspectAsync(path, ct).ConfigureAwait(false) is not { Branch: not null, DirtyCount: 0 })
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A block for each worktree: "worktree path", then "HEAD hash" and "branch refs/heads/name".</summary>
    private static IEnumerable<string> FoldersOn(string branch, string worktrees)
    {
        var path = "";
        foreach (var line in worktrees.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                path = line["worktree ".Length..];
            }
            else if (line == $"branch refs/heads/{branch}")
            {
                yield return path;
            }
        }
    }
}
