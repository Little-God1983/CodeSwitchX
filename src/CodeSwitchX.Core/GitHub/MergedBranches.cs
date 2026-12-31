using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.GitHub;

/// <summary>What GitHub has of the pull requests of a branch (#539).</summary>
/// <param name="Known">There is, or was, one.</param>
/// <param name="Merged">The newest one is merged, and none is open.</param>
/// <param name="HeadSha">The branch's commit as the newest one has it.</param>
public sealed record BranchMerge(bool Known, bool Merged, string? HeadSha);

/// <summary>A repository of a project, as it is on this PC and on GitHub.</summary>
public sealed record RepositoryHere(string Path, GitHubRepo Repo, string Account, string? DefaultBranch);

/// <summary>
/// Whether everything that was done on some branches is merged (#539). What it cannot tell is a no: by a wrong yes the user is asked to close work that is not done.
/// </summary>
/// <param name="repoOf">The repository of a folder; null for none, or when it cannot be told.</param>
/// <param name="exists">Whether a folder is there: a worktree is taken away once its work is merged.</param>
public sealed class MergedBranches(GitHubReader github, GitInspector git, Func<string, CancellationToken, Task<GitHubRepo?>> repoOf, Func<string, bool> exists)
{
    /// <summary>What Claude Code writes for a folder that is on no branch.</summary>
    private const string NoBranch = "HEAD";

    /// <param name="branches">Each with the folder it was checked out in.</param>
    /// <param name="repositories">Those of the project.</param>
    /// <returns>False also when there is none beside the default branch: nothing says then that the work is done.</returns>
    public async Task<bool> AreAllMergedAsync(IReadOnlyList<(string? Folder, string Branch)> branches, IReadOnlyList<RepositoryHere> repositories, CancellationToken ct)
    {
        var any = false;
        foreach (var (folder, branch) in branches.Distinct())
        {
            if (branch == NoBranch || branch.StartsWith('-') || branch.AsSpan().IndexOfAny("\" \\\t") >= 0) // git takes no such name, and a command line would take it otherwise
            {
                return false;
            }

            var here = folder is not null && exists(folder) ? await repoOf(folder, ct).ConfigureAwait(false) : null;
            List<RepositoryHere> of = [.. repositories.Where(r => here is null || r.Repo == here).DistinctBy(r => r.Repo)];
            if (of.Count == 0 || of.Exists(r => r.DefaultBranch is null))
            {
                return false;
            }

            if (of.Exists(r => r.DefaultBranch == branch))
            {
                continue;
            }

            List<(RepositoryHere In, BranchMerge Merge)> known = [];
            foreach (var repository in of)
            {
                if (await github.BranchMergeAsync(repository.Repo, repository.Account, branch, ct).ConfigureAwait(false) is not { } merge)
                {
                    return false;
                }

                if (merge.Known)
                {
                    known.Add((repository, merge));
                }
            }

            if (known is not [var (at, one)] || !one.Merged || !await IsNothingLeftAsync(here is null ? at.Path : folder!, branch, one.HeadSha, ct).ConfigureAwait(false))
            {
                return false;
            }

            any = true;
        }

        return any;
    }

    /// <summary>The branch has no commit that was not merged, and the folder no change on it that was not committed.</summary>
    private async Task<bool> IsNothingLeftAsync(string folder, string branch, string? merged, CancellationToken ct)
    {
        // What GitHub sent goes on git's command line only as a full hash.
        if (!GitInspector.IsFullHash(merged) || await git.RunAsync(folder, $"for-each-ref --format=%(objectname) \"refs/heads/{branch}\"", ct).ConfigureAwait(false) is not { } answer)
        {
            return false;
        }

        // Taken away here, there is nothing left of it. A commit GitHub merged that is not here makes git fail: then nobody can tell.
        var tip = answer.Trim();
        if (tip.Length > 0 && tip != merged && (await git.RunAsync(folder, $"merge-base {tip} {merged}", ct).ConfigureAwait(false))?.Trim() != tip)
        {
            return false;
        }

        var now = await git.InspectAsync(folder, ct).ConfigureAwait(false);
        return now.Branch is { } on && (on != branch || now.DirtyCount == 0);
    }
}
