using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CodeSwitchX.Core.Paths;

namespace CodeSwitchX.Core.Workspaces;

/// <param name="DirtyCount">Changed and untracked files; null when git could not report them (not a repository, git missing, refused or timed out).</param>
/// <param name="GitDir">The repository's git directory, full path; two folders with the same one are in the same checkout.</param>
/// <param name="Head">The commit the checkout is at, the full hash (#426); null when git could not tell, or there is no commit yet.</param>
/// <param name="Top">The checkout's top folder, full path: where its <c>.git</c> is (#425). Null outside a repository.</param>
/// <param name="TrackedChanges">The changed files git tracks, untracked ones left out: what a pull stops at (#429). Null when git could not report them.</param>
/// <param name="ChangedFiles">The files <paramref name="DirtyCount"/> counts, for the Changes tab (#444). Null when git could not report them.</param>
public sealed record GitInfo(bool IsRepository, string? Branch, int? DirtyCount, string? GitDir = null, string? Head = null, string? Top = null, int? TrackedChanges = null,
    ChangedFileList? ChangedFiles = null);

/// <summary>A checkout's branch lacks commits its branch on GitHub has (#426).</summary>
/// <param name="Commits">How many; null when only "behind" can be told (a shallow clone, commits of its own, no count from GitHub).</param>
/// <param name="WentApart">
/// The checkout has commits of its own beside the ones it lacks (#435), on a branch other than the default one: a pull with a merge or a
/// rebase brings them, a fast-forward cannot.
/// </param>
public sealed record GitBehind(int? Commits, bool WentApart = false);

/// <summary>What <see cref="GitInspector.BehindAsync"/> found (#426).</summary>
/// <param name="Known">Git answered. Without an answer nothing is known: neither "behind" nor "not behind" may be made of it.</param>
/// <param name="Behind">How far behind; null when it is not, and when nothing is known.</param>
public readonly record struct BehindAnswer(bool Known, GitBehind? Behind)
{
    /// <summary>Git did not answer (it ran out of time, it is not there), or a commit was not given in full.</summary>
    public static readonly BehindAnswer Unknown = new(false, null);

    /// <summary>The checkout is at GitHub's commit or holds it already.</summary>
    public static readonly BehindAnswer NotBehind = new(true, null);

    public static BehindAnswer Of(GitBehind behind) => new(true, behind);
}

/// <summary>What <see cref="GitInspector.SinceBuildAsync"/> found (#452).</summary>
/// <param name="Known">Git answered. Without an answer neither "up to date" nor "outdated" may be made of it.</param>
/// <param name="NewerCommits">How many commits GitHub's default branch has since the build, its bump commits left out; null when only "newer" can be told.</param>
/// <param name="Newer">The default branch has commits the build was not made from.</param>
public readonly record struct SinceBuildAnswer(bool Known, int? NewerCommits, bool Newer)
{
    /// <summary>Git did not answer, a commit was not a hash, or the build's commit is not in this clone.</summary>
    public static readonly SinceBuildAnswer Unknown = new(false, null, false);

    /// <summary>Nothing on the default branch since the build but the build script's bump commits.</summary>
    public static readonly SinceBuildAnswer UpToDate = new(true, 0, false);

    public static SinceBuildAnswer Outdated(int? commits) => new(true, commits, true);
}

/// <param name="Output">Stdout when the process exited with code 0; otherwise null.</param>
/// <param name="TimedOut">The process was killed because it outlived the timeout.</param>
/// <param name="Pid">The started process id, when it started.</param>
/// <param name="ExitCode">The code it exited with; null when it never got that far (did not start, timed out, cancelled, a pipe broke).</param>
/// <param name="FailureOutput">Stdout when it exited with another code than 0; otherwise null.</param>
/// <param name="ErrorOutput">Stderr when it ran to its end; otherwise null.</param>
/// <param name="NotFound">The process did not start because there is no such program (Windows error 2 or 3). Another reason not to start, a program that is blocked say, is not this.</param>
public sealed record ProcessRunResult(string? Output, bool TimedOut, int? Pid, int? ExitCode = null, string? FailureOutput = null, string? ErrorOutput = null, bool NotFound = false)
{
    /// <summary>The process never started: no pid, no exit code, and not killed at a timeout.</summary>
    public bool DidNotStart => Pid is null && ExitCode is null && !TimedOut;
}

/// <summary>
/// Cheap git facts for tiles: branch from HEAD (no process), dirty count and commit from one <c>git status --porcelain=v2</c>, and how
/// far the checkout is behind a commit GitHub named (#426), without a fetch.
/// </summary>
public sealed partial class GitInspector
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The status line that carries the commit; "(initial)" stands there before the first one.</summary>
    private const string HeadLinePrefix = "# branch.oid ";

    /// <summary>Repositories using the reftable ref storage keep this placeholder in HEAD; only git can read the real ref.</summary>
    private const string ReftablePlaceholderBranch = ".invalid";

    private readonly Func<string, string, CancellationToken, Task<string?>> _runGit;
    private readonly string _profileDirectory;

    /// <param name="profileDirectory">
    /// The user profile (the default). A repository found at or above it while walking up from a workspace, such as a
    /// dotfiles repository, is not that workspace's repository.
    /// </param>
    public GitInspector(Func<string, string, CancellationToken, Task<string?>>? runGit = null, string? profileDirectory = null)
    {
        _runGit = runGit ?? RunGitAsync;
        _profileDirectory = profileDirectory ?? DefaultProfileDirectory;
    }

    private static string DefaultProfileDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// <see cref="GitDirOf"/> for the default user profile, for a caller with no inspector. <paramref name="dangling"/> is true when the
    /// folder has a <c>.git</c> file whose pointer leads nowhere: that is a repository that cannot be reached, not a folder without one.
    /// </summary>
    internal static string? GitDirOfFolder(string folder, out bool dangling) =>
        ResolveGitDir(folder, DefaultProfileDirectory, out dangling, out _) is { } gitDir ? Path.GetFullPath(gitDir) : null;

    public static string? ReadBranch(string root) => ReadHead(ResolveGitDir(root, DefaultProfileDirectory));

    private static string? ReadHead(string? gitDir)
    {
        if (gitDir is null)
        {
            return null;
        }

        var headFile = Path.Combine(gitDir, "HEAD");
        if (!File.Exists(headFile))
        {
            return null;
        }

        var head = File.ReadAllText(headFile).Trim();
        const string refPrefix = "ref: refs/heads/";
        if (head.StartsWith(refPrefix, StringComparison.Ordinal))
        {
            return head[refPrefix.Length..];
        }

        return head.Length >= 7 ? head[..7] : head;
    }

    public async Task<GitInfo> InspectAsync(string root, CancellationToken ct)
    {
        // Off the caller's thread before touching the disk: callers start on the UI thread, and a folder on an offline
        // network share blocks Directory.Exists for about 20 s. Task.Yield would come back to the UI thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var gitDir = ResolveGitDir(root, _profileDirectory, out _, out var top);
        if (gitDir is null)
        {
            return new GitInfo(false, null, null);
        }

        var branch = ReadHead(gitDir);
        if (branch == ReftablePlaceholderBranch)
        {
            branch = await ReadBranchFromGitAsync(root, ct).ConfigureAwait(false);
        }

        // Format 2 with the branch header: the commit comes with the files, at no process of its own (#426). Its "# ..." lines are no
        // files. Without the count against the upstream, which costs a walk nobody reads.
        // At the checkout's top, not in the folder asked about: porcelain v2 writes paths relative to where git runs, and the changed files
        // (#444) are told from the top. The status lists the whole checkout either way, so the counts are the same.
        var status = await _runGit(top!, "status " + string.Join(' ', StatusArguments), ct).ConfigureAwait(false);
        var lines = status?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim('\r')).Where(l => l.Length > 0).ToList();
        int? dirty = lines?.Count(l => !l.StartsWith('#'));
        int? tracked = lines is null ? null : TrackedChangesIn(lines);
        var head = lines?.FirstOrDefault(l => l.StartsWith(HeadLinePrefix, StringComparison.Ordinal))?[HeadLinePrefix.Length..].Trim();
        // The files come from the same lines, at no process of their own (#444). Where the git directory was found, so was its top.
        var files = lines is null ? null : ChangedFilesIn(lines, top!);
        return new GitInfo(true, branch, dirty, Path.GetFullPath(gitDir), IsFullHash(head) ? head : null, top, tracked, files);
    }

    /// <summary>
    /// How far the checkout at <paramref name="head"/> is behind <paramref name="onGitHub"/>, the commit GitHub has for its branch (#426).
    /// Not behind: it is at that commit, or holds it already (ahead, or GitHub was read before a pull). Nothing is fetched. A commit that
    /// is here is counted by git. One that is not is the usual case right after a merge on GitHub: then the branch is behind, and by the
    /// difference of the two totals when it has nothing of its own (its upstream, as last fetched, holds it whole) and the clone is not
    /// shallow. A git that gives no answer (out of time under load) is <see cref="BehindAnswer.Unknown"/>, never "not behind" and never
    /// "the commit is not here": either would be made up (review of #426).
    /// </summary>
    /// <param name="head">The checkout's commit, as <see cref="GitInfo.Head"/> has it.</param>
    /// <param name="commitsOnGitHub">How many commits GitHub's branch holds in all; null when it did not say.</param>
    public Task<BehindAnswer> BehindAsync(string root, string? head, string onGitHub, int? commitsOnGitHub, CancellationToken ct) =>
        BehindAsync(root, head, onGitHub, commitsOnGitHub, ownBranch: null, ct);

    /// <inheritdoc cref="BehindAsync(string, string?, string, int?, CancellationToken)"/>
    /// <param name="ownBranch">
    /// The checkout's branch where it is not the default one (#428), and is rewritten as a matter of course: a rebase or an amend leaves
    /// GitHub's old commits here. Where the checkout went apart from GitHub, only GitHub's commits this branch never held (by its reflog)
    /// are behind (#435), and none when that cannot be told. Null on the default branch.
    /// </param>
    public async Task<BehindAnswer> BehindAsync(string root, string? head, string onGitHub, int? commitsOnGitHub, string? ownBranch, CancellationToken ct)
    {
        // What GitHub sent goes on git's command line only as a full hash.
        if (!IsFullHash(head) || !IsFullHash(onGitHub))
        {
            return BehindAnswer.Unknown;
        }

        if (string.Equals(head, onGitHub, StringComparison.OrdinalIgnoreCase))
        {
            return BehindAnswer.NotBehind;
        }

        // Answers either way: the hash back for a commit that is here, nothing for one that is not. "cat-file -e" fails for a missing
        // commit as it does when it runs out of time, and the two must not be mixed up.
        var here = (await _runGit(root, $"rev-list --no-walk --ignore-missing {onGitHub}", ct).ConfigureAwait(false))?.Trim();
        if (here is null)
        {
            return BehindAnswer.Unknown;
        }

        if (here.Length > 0)
        {
            if (ownBranch is not null)
            {
                return await BehindOnItsOwnBranchAsync(root, onGitHub, ownBranch, ct).ConfigureAwait(false);
            }

            switch (Count(await _runGit(root, $"rev-list --count HEAD..{onGitHub}", ct).ConfigureAwait(false)))
            {
                case null:
                    return BehindAnswer.Unknown;
                case 0:
                    return BehindAnswer.NotBehind;
                case var missing:
                    // A shallow clone's history is cut off, and git counts only up to the cut: behind, by a count nobody knows.
                    return BehindAnswer.Of(new GitBehind(await IsCompleteAsync(root, ct).ConfigureAwait(false) ? missing : null));
            }
        }

        // GitHub has a commit this checkout lacks: behind. The count is an extra, and whatever fails from here on only costs the count.
        if (!await IsCompleteAsync(root, ct).ConfigureAwait(false)
            || commitsOnGitHub is not { } total
            || Count(await _runGit(root, "rev-list --count @{upstream}..HEAD", ct).ConfigureAwait(false)) != 0
            || Count(await _runGit(root, "rev-list --count HEAD", ct).ConfigureAwait(false)) is not { } local
            || total <= local)
        {
            return BehindAnswer.Of(new GitBehind(null));
        }

        return BehindAnswer.Of(new GitBehind(total - local));
    }

    /// <summary>
    /// How many commits GitHub's default branch, at <paramref name="onGitHub"/>, has after <paramref name="builtFrom"/>, the commit a stable
    /// build was made from (#452). The build script's own bump commits do not count: one follows every build. Nothing is fetched. A head on
    /// GitHub this clone lacks is the usual case right after a merge there: outdated, by a count nobody knows (bump commits are made in
    /// this clone, so a commit it lacks is real news). A git that gives no answer is <see cref="SinceBuildAnswer.Unknown"/>.
    /// </summary>
    /// <param name="builtFrom">The build's commit as its install marker has it, a short hash.</param>
    /// <param name="onGitHub">GitHub's default branch's newest commit, the full hash.</param>
    public async Task<SinceBuildAnswer> SinceBuildAsync(string root, string builtFrom, string onGitHub, CancellationToken ct)
    {
        // Both go onto git's command line: only as hashes.
        if (!AnyHash().IsMatch(builtFrom) || !IsFullHash(onGitHub))
        {
            return SinceBuildAnswer.Unknown;
        }

        // Answers either way, as in BehindAsync: the full hash for a commit that is here, nothing for one that is not.
        var full = (await _runGit(root, $"rev-list --no-walk --ignore-missing {builtFrom}", ct).ConfigureAwait(false))?.Trim();
        if (!IsFullHash(full))
        {
            // No answer, or the build was made from a commit this clone has not got: nothing to count from.
            return SinceBuildAnswer.Unknown;
        }

        if (string.Equals(full, onGitHub, StringComparison.OrdinalIgnoreCase))
        {
            return SinceBuildAnswer.UpToDate;
        }

        var here = (await _runGit(root, $"rev-list --no-walk --ignore-missing {onGitHub}", ct).ConfigureAwait(false))?.Trim();
        if (here is null)
        {
            return SinceBuildAnswer.Unknown;
        }

        if (here.Length == 0)
        {
            return SinceBuildAnswer.Outdated(null);
        }

        var log = await _runGit(root, $"log --format=%x1e%H%x1f%s --name-only {full}..{onGitHub}", ct).ConfigureAwait(false);
        if (log is null)
        {
            return SinceBuildAnswer.Unknown;
        }

        var newer = log.Split('\x1e', StringSplitOptions.RemoveEmptyEntries).Count(record => !IsBumpCommit(record));
        return newer == 0 ? SinceBuildAnswer.UpToDate : SinceBuildAnswer.Outdated(newer);
    }

    /// <summary>
    /// One commit of <c>git log --format=%x1e%H%x1f%s --name-only</c> is the build script's bump commit (#452): its subject says so, and
    /// it changed the version file and nothing else, as <c>Get-UnpushedBump</c> in the scripts tells one.
    /// </summary>
    private static bool IsBumpCommit(string record)
    {
        var lines = record.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            // A blank between two records, not a commit.
            return true;
        }

        var subject = lines[0].Split('\x1f', 2) is [_, var s] ? s : string.Empty;
        return BumpSubject().IsMatch(subject) && lines.Skip(1).SequenceEqual(["Directory.Build.props"]);
    }

    [GeneratedRegex(@"^chore: bump version to \d")]
    private static partial Regex BumpSubject();

    /// <summary>A commit's hash, short or full: what goes onto git's command line from a file the app did not write.</summary>
    [GeneratedRegex("^[0-9a-fA-F]{4,40}$")]
    private static partial Regex AnyHash();

    /// <summary>The most of a branch's former tips its own commits are worked out from (#435): its newest ones, a short command line all the same.</summary>
    private const int MostTips = 200;

    /// <summary>The most entries of a branch's reflog read for them (#435): a long-lived branch's whole reflog could outlast git's time.</summary>
    private const int ReflogDepth = 1000;

    /// <summary>
    /// How far a checkout on a branch other than the default one lacks GitHub's <paramref name="onGitHub"/> (#428, #435), GitHub's commit
    /// being here. One walk counts both sides. Where the two went apart, GitHub's commits the branch once held, as a tip or under one, were
    /// rewritten here (a rebase, an amend) and no pull brings them: only the others, pushed from elsewhere, are behind. Where that cannot be
    /// told (no reflog, a name git's command line cannot carry), nothing is: not behind, as before #435.
    /// </summary>
    private async Task<BehindAnswer> BehindOnItsOwnBranchAsync(string root, string onGitHub, string branch, CancellationToken ct)
    {
        var sides = (await _runGit(root, $"rev-list --left-right --count HEAD...{onGitHub}", ct).ConfigureAwait(false))
            ?.Split(['\t', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (sides is not [var left, var right] || Count(left) is not { } ahead || Count(right) is not { } behind)
        {
            return BehindAnswer.Unknown;
        }

        if (behind == 0)
        {
            return BehindAnswer.NotBehind;
        }

        var lacking = behind;
        if (ahead > 0)
        {
            if (await FormerTipsAsync(root, branch, ct).ConfigureAwait(false) is not { } tips)
            {
                return BehindAnswer.Unknown;
            }

            if (tips.Count == 0)
            {
                return BehindAnswer.NotBehind;
            }

            // A tip whose commit is gone (a partial clone, a prune) is passed over rather than failing the count.
            if (Count(await _runGit(root, $"rev-list --count --ignore-missing {onGitHub} --not HEAD {string.Join(' ', tips)}", ct).ConfigureAwait(false)) is not { } news)
            {
                return BehindAnswer.Unknown;
            }

            if (news == 0)
            {
                return BehindAnswer.NotBehind;
            }

            lacking = news;
        }

        // A shallow clone's history is cut off, and git counts only up to the cut: behind, by a count nobody knows.
        return BehindAnswer.Of(new GitBehind(await IsCompleteAsync(root, ct).ConfigureAwait(false) ? lacking : null, WentApart: ahead > 0));
    }

    /// <summary>
    /// The commits <paramref name="branch"/> pointed at here, newest first, as its own reflog keeps them (#435): made, amended, rebased,
    /// pulled or created on it. A commit only looked at on another branch, or fetched, is not among them, nor under them. Empty where the
    /// reflog is (logging off, expired) or the name has a quote, which git allows and the command line cannot carry; null when git gave no
    /// answer. A tip rewritten away is kept as long as git keeps its entry: 30 days by default (gc.reflogExpireUnreachable), after which its
    /// commits, should GitHub still have them, count as behind.
    /// </summary>
    private async Task<List<string>?> FormerTipsAsync(string root, string branch, CancellationToken ct)
    {
        if (branch.Contains('"', StringComparison.Ordinal))
        {
            return [];
        }

        // Newest first, a bounded read; "--" so a file of the same name is no question. The move a pull of CodeSwitchX made and took back when
        // git refused the switch (GitPuller) is no commit the branch held.
        var reflog = await _runGit(root, $"log -g --format=%H%x09%gs -n {ReflogDepth} \"refs/heads/{branch}\" --", ct).ConfigureAwait(false);
        if (reflog is null)
        {
            return null;
        }

        var entries = reflog.Split('\n').Select(l => l.TrimEnd('\r').Split('\t', 2)).Where(e => IsFullHash(e[0].Trim())).ToList();
        return [.. entries.Where((e, i) => !(i > 0 && e.Length > 1 && e[1] == GitPuller.ForwardMessage && entries[i - 1] is [_, var newer] && newer == GitPuller.TakenBackMessage))
            .Select(e => e[0].Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostTips)];
    }

    /// <summary>Git says the clone holds its whole history: not a shallow one. No answer is not a yes.</summary>
    private async Task<bool> IsCompleteAsync(string root, CancellationToken ct) =>
        (await _runGit(root, "rev-parse --is-shallow-repository", ct).ConfigureAwait(false))?.Trim() == "false";

    /// <summary>
    /// What follows <c>git status</c> for a tile's line (#426), and for the pull's last look (#433): format 2 with the branch header, so the
    /// commit comes with the files at no process of its own, untracked files listed, and no count against the upstream, a walk nobody reads.
    /// </summary>
    internal static readonly string[] StatusArguments = ["--porcelain=v2", "--branch", "--no-ahead-behind", "--untracked-files=normal"];

    /// <summary>
    /// The changed files git tracks among the lines of a status run with <see cref="StatusArguments"/>, line ends taken off (#429, #433):
    /// what a pull stops at. The merge strip and <see cref="GitPuller"/> both count by it. "#" lines are headers, "?" an untracked file, "!"
    /// an ignored one; a submodule whose only change is untracked content inside it (<c>1 .M S..U</c>) is no change a pull or switch minds.
    /// </summary>
    internal static int TrackedChangesIn(IEnumerable<string> statusLines) =>
        statusLines.Count(l => l.Length > 0 && l[0] is not ('#' or '?' or '!') && !l.StartsWith("1 .M S..U ", StringComparison.Ordinal));

    /// <summary>
    /// The files among the lines of a status run with <see cref="StatusArguments"/>, line ends taken off (#444): what the pill counts, for
    /// the Changes tab. Porcelain v2 paths are relative to the folder git ran in, so the status must have run at <paramref name="top"/>,
    /// the checkout's top (review of #444). A line of no form known here is passed over rather than guessed at.
    /// </summary>
    internal static ChangedFileList ChangedFilesIn(IEnumerable<string> statusLines, string top)
    {
        var files = new List<ChangedFile>();
        foreach (var line in statusLines)
        {
            if (StatusEntry(line.TrimEnd('\r')) is var (path, kind, oldPath))
            {
                files.Add(new ChangedFile(path, Path.GetFullPath(Path.Combine(top, path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar))), kind, oldPath));
            }
        }

        return new ChangedFileList(files);
    }

    /// <summary>
    /// One porcelain v2 line: <c>1</c> a change, <c>2</c> a rename or copy (<c>path&lt;TAB&gt;origPath</c>), <c>u</c> a conflict, <c>?</c>
    /// an untracked file. The path is the last field and may hold spaces, so the line is split only as far as the fields before it.
    /// </summary>
    private static (string Path, ChangeKind Kind, string? OldPath)? StatusEntry(string line)
    {
        if (line.Length < 3 || line[1] != ' ')
        {
            return null;
        }

        switch (line[0])
        {
            case '?':
                return (Unquote(line[2..]), ChangeKind.New, null);
            case '1' when line.Split(' ', 9) is [_, var xy, _, _, _, _, _, _, var path]:
                return (Unquote(path), xy.Contains('D') ? ChangeKind.Deleted : xy.Contains('A') ? ChangeKind.New : ChangeKind.Edited, null);
            case '2' when line.Split(' ', 10) is [_, _, _, _, _, _, _, _, _, var paths] && paths.Split('\t', 2) is [var path, var oldPath]:
                return (Unquote(path), ChangeKind.Renamed, Unquote(oldPath));
            case 'u' when line.Split(' ', 11) is [_, _, _, _, _, _, _, _, _, _, var path]:
                return (Unquote(path), ChangeKind.Conflict, null);
            default:
                return null;
        }
    }

    /// <summary>
    /// A path as git wrote it, unquoted: one with a quote, a control character or (with <c>core.quotePath</c>, the default) a byte past
    /// ASCII is written in double quotes with C escapes, each such byte as three octal digits. Bytes gathered back are UTF-8. A path with
    /// an escape that makes no sense is left as written.
    /// </summary>
    internal static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
        {
            return path;
        }

        var bytes = new List<byte>(path.Length);
        for (var i = 1; i < path.Length - 1; i++)
        {
            if (path[i] != '\\')
            {
                var width = char.IsHighSurrogate(path[i]) && i + 1 < path.Length - 1 ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(path, i, width));
                i += width - 1;
                continue;
            }

            if (++i >= path.Length - 1)
            {
                return path;
            }

            switch (path[i])
            {
                case 'a': bytes.Add(7); break;
                case 'b': bytes.Add(8); break;
                case 't': bytes.Add(9); break;
                case 'n': bytes.Add(10); break;
                case 'v': bytes.Add(11); break;
                case 'f': bytes.Add(12); break;
                case 'r': bytes.Add(13); break;
                case '"' or '\\': bytes.Add((byte)path[i]); break;
                case >= '0' and <= '3' when i + 2 < path.Length - 1 && IsOctal(path[i + 1]) && IsOctal(path[i + 2]):
                    bytes.Add((byte)(((path[i] - '0') << 6) | ((path[i + 1] - '0') << 3) | (path[i + 2] - '0')));
                    i += 2;
                    break;
                default:
                    return path;
            }
        }

        return Encoding.UTF8.GetString([.. bytes]);

        static bool IsOctal(char c) => c is >= '0' and <= '7';
    }

    /// <summary>What <c>git rev-list --count</c> printed, as a number; null when it printed none.</summary>
    internal static int? Count(string? output) =>
        int.TryParse(output?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;

    /// <summary>A commit's full hash: 40 hex digits, or 64 in a SHA-256 repository.</summary>
    private static bool IsFullHash([NotNullWhen(true)] string? text) =>
        text is { Length: 40 or 64 } && text.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The git directory of the repository <paramref name="folder"/> is in, full path as <see cref="GitInfo.GitDir"/> has
    /// it; null outside one. A file or two read, no process: cheap enough to find out whether a folder's checkout is one
    /// already inspected before running git status on it. Reads the disk; call it off the UI thread.
    /// </summary>
    public string? GitDirOf(string folder) => ResolveGitDir(folder, _profileDirectory) is { } gitDir ? Path.GetFullPath(gitDir) : null;

    private async Task<string?> ReadBranchFromGitAsync(string root, CancellationToken ct)
    {
        var current = (await _runGit(root, "branch --show-current", ct).ConfigureAwait(false))?.Trim();
        if (!string.IsNullOrEmpty(current))
        {
            return current;
        }

        var hash = (await _runGit(root, "rev-parse --short HEAD", ct).ConfigureAwait(false))?.Trim();
        return string.IsNullOrEmpty(hash) ? null : hash;
    }

    /// <summary>
    /// Whether git records a linked worktree for the repository (a folder under <c>.git\worktrees</c>): only then is a
    /// <c>git worktree list</c> worth a process. Reads the disk; call it off the UI thread.
    /// </summary>
    public bool HasLinkedWorktrees(string root)
    {
        var gitDir = ResolveGitDir(root, _profileDirectory);
        if (gitDir is null)
        {
            return false;
        }

        var worktrees = Path.Combine(gitDir, "worktrees");
        return Directory.Exists(worktrees) && Directory.EnumerateDirectories(worktrees).Any();
    }

    /// <summary>Runs git through the configured runner (a real process by default, a fake in tests).</summary>
    public Task<string?> RunAsync(string workingDirectory, string arguments, CancellationToken ct) => _runGit(workingDirectory, arguments, ct);

    /// <summary>
    /// The newest commits of every branch and tag (#441), newest first and each above its parents. As of the last fetch: this reads the disk
    /// alone. Null when git gave no answer; empty for a repository without commits.
    /// </summary>
    public async Task<IReadOnlyList<GraphCommit>?> HistoryAsync(string root, CancellationToken ct) =>
        await _runGit(root, GitHistory.Arguments, ct).ConfigureAwait(false) is { } output ? GitHistory.Parse(output) : null;

    /// <summary>The most commits <see cref="LatestCommitsAsync"/> gives: more than anybody wants to be told.</summary>
    private const int MostLatestCommits = 30;

    /// <summary>
    /// The latest commits of the checked-out branch, newest first (#488); null when git gave no answer, empty for a branch with none.
    /// Not cut out of <see cref="HistoryAsync"/>, whose newest commit can be another branch's: "the last commit" means the one checked out.
    /// </summary>
    /// <param name="count">How many, from 1 to 30; another number is pulled into that range.</param>
    public async Task<IReadOnlyList<RecentCommit>?> LatestCommitsAsync(string root, int count, CancellationToken ct)
    {
        // HEAD is named, and may be missing: git log alone fails on a branch without a commit, and "none" would look like "no answer". "--" so
        // a folder called head is no question. The fields are apart by U+001F, which nobody types into a subject.
        var output = await _runGit(root, $"log -n {Math.Clamp(count, 1, MostLatestCommits)} --no-show-signature --encoding=UTF-8 --format=%h%x1f%an%x1f%aI%x1f%s --ignore-missing HEAD --", ct)
            .ConfigureAwait(false);
        return output?.Split('\n').Select(RecentCommitOf).OfType<RecentCommit>().ToList();
    }

    /// <summary>One line of <see cref="LatestCommitsAsync"/>'s log; null for a line that is no commit.</summary>
    private static RecentCommit? RecentCommitOf(string line) =>
        line.TrimEnd('\r').Split('\x1f', 4) is [var hash, var author, var at, var subject]
        && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var written)
            ? new RecentCommit(hash, author, written, subject)
            : null;

    public static async Task<string?> RunGitAsync(string workingDirectory, string arguments, CancellationToken ct)
    {
        var result = await RunProcessAsync(GitStartInfo(workingDirectory, arguments), DefaultTimeout, ct).ConfigureAwait(false);
        return result.Output;
    }

    /// <summary>
    /// Git without optional locks: a plain <c>git status</c> refreshes the index under <c>.git/index.lock</c>, which collides
    /// with the user's own git commands and is left behind when the timeout kills the process. And without the network.
    /// </summary>
    internal static ProcessStartInfo GitStartInfo(string workingDirectory, string arguments)
    {
        // Git writes UTF-8, whatever code page the app's process has: an author's name shows as it is (#441).
        var info = new ProcessStartInfo("git", arguments) { WorkingDirectory = workingDirectory, StandardOutputEncoding = Encoding.UTF8 };
        Unattended(info);
        // These are reads of what is on the disk. In a partial clone git would fetch an object it lacks from the remote, the commit
        // BehindAsync asks about for one (#426): never from here.
        info.Environment["GIT_NO_LAZY_FETCH"] = "1";
        return info;
    }

    /// <summary>
    /// What every git the app starts by itself runs with, the reads here and <see cref="GitPuller"/>'s: no optional locks (a plain
    /// <c>git status</c> refreshes the index under <c>.git/index.lock</c>, which collides with the user's own git), and no prompt for a
    /// password or a host key, which nobody could answer: git fails at once instead of waiting for the timeout.
    /// </summary>
    internal static void Unattended(ProcessStartInfo info)
    {
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "never";
    }

    /// <summary>
    /// Runs a process with stdout and stderr drained concurrently (a full stderr pipe would otherwise block the child),
    /// and kills the whole process tree when the timeout or the token fires so nothing leaks or keeps repo locks.
    /// </summary>
    internal static async Task<ProcessRunResult> RunProcessAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken ct)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        Process? process = null;
        try
        {
            process = Process.Start(info);
            if (process is null)
            {
                return new ProcessRunResult(null, false, null);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            var stdout = process.StandardOutput.ReadToEndAsync(linked.Token);
            var stderr = process.StandardError.ReadToEndAsync(linked.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                // The pipes close when the last process holding them exits, which can be a grandchild that outlives the child
                // (cmd's "start /b"); the timeout covers the reads too, and the kill takes the whole tree with it.
                var output = await stdout.ConfigureAwait(false);
                var error = await stderr.ConfigureAwait(false);
                var succeeded = process.ExitCode == 0;
                return new ProcessRunResult(succeeded ? output : null, false, process.Id, process.ExitCode, succeeded ? null : output, error);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                return new ProcessRunResult(null, TimedOut: !ct.IsCancellationRequested, process.Id);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessRunResult(null, false, process?.Id, NotFound: ex is System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 3 });
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // already gone
        }
    }

    private static string? ResolveGitDir(string root, string profileDirectory) => ResolveGitDir(root, profileDirectory, out _, out _);

    /// <summary>The top of the checkout <paramref name="root"/> is in, by the walk <see cref="InspectAsync"/> takes (#431); null outside a repository.</summary>
    public static string? TopOf(string root)
    {
        ResolveGitDir(root, DefaultProfileDirectory, out _, out var top);
        return top;
    }

    /// <param name="top">The folder the <c>.git</c> was found in: the checkout's top, full path; null where no git directory is returned.</param>
    private static string? ResolveGitDir(string root, string profileDirectory, out bool dangling, out string? top)
    {
        dangling = false;
        top = null;
        if (!Directory.Exists(root))
        {
            return null;
        }

        // Walk up like git does: a workspace registered on a subfolder (a solution below the repository root) is still in
        // the repository. The walk stops before the user profile or any folder above it, where only a dotfiles
        // repository would be found.
        var start = new DirectoryInfo(Path.GetFullPath(root));
        var profile = string.IsNullOrWhiteSpace(profileDirectory) ? null : PathNormalizer.Normalize(profileDirectory);
        for (var dir = start; dir is not null; dir = dir.Parent)
        {
            if (dir != start && profile is not null && PathNormalizer.IsWithin(profile, PathNormalizer.Normalize(dir.FullName)))
            {
                return null;
            }

            var dotGit = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(dotGit))
            {
                top = dir.FullName;
                return dotGit;
            }

            if (File.Exists(dotGit))
            {
                var followed = FollowGitDirPointer(dir.FullName, dotGit);
                dangling = followed is null;
                top = followed is null ? null : dir.FullName;
                return followed;
            }
        }

        return null;
    }

    private static string? FollowGitDirPointer(string root, string dotGit)
    {
        var pointer = File.ReadAllText(dotGit).Trim();
        const string prefix = "gitdir:";
        if (!pointer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var target = pointer[prefix.Length..].Trim();
        var resolved = Path.IsPathRooted(target) ? target : Path.GetFullPath(Path.Combine(root, target));
        // Without its trailing separator, so the one checkout has the one name and a quoted argument keeps its closing quote.
        return Directory.Exists(resolved) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved)) : null;
    }
}
