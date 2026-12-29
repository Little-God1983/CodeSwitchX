using System.Globalization;
using System.Text.Json;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.GitHub;

/// <summary>What a merge came to.</summary>
/// <param name="Text">Why it was not merged, in short ("it has conflicts with main."); empty when it was.</param>
/// <param name="AlreadyMerged">GitHub says it was merged before: merged all the same, so the row leaves and a pull may follow (review of #408).</param>
/// <param name="Unknown">gh ran out of time, or GitHub's server failed on it (#469): it may have merged or not.</param>
/// <param name="Queued">GitHub put it in the merge queue, or had it there already (#414): not merged yet, so nothing is pulled and the row stays. <paramref name="Text"/> says which.</param>
/// <param name="Moved">The branch moved since the row was read (#414): GitHub refused, or a draft was not marked ready for it (#528), and the list is read again before another try.</param>
/// <param name="MadeReady">It was a draft, and was marked ready for review on the way (#528): it stays ready when the merge is then refused.</param>
/// <param name="Draft">
/// GitHub refused it as a draft (#528): one its row did not show, one just marked ready that GitHub had not caught up with, or one closed
/// since. In each case the list is read again before another try.
/// </param>
public sealed record MergeOutcome(bool Merged, string Text = "", bool AlreadyMerged = false, bool Unknown = false, bool Queued = false, bool Moved = false,
    bool MadeReady = false, bool Draft = false);

/// <summary>
/// Merges a pull request on GitHub with a merge commit, as the account that reads the repository, without switching gh's active one
/// (#408). A draft, which GitHub does not merge, is marked ready for review first (#528). The branch stays. Nothing local is
/// touched: gh runs with <c>-R</c>, outside any checkout.
/// </summary>
public sealed class GitHubMerger
{
    private static readonly MergeOutcome MovedSinceRead = new(false, "it changed since the panel read it. Look at it, then merge again.", Moved: true);

    /// <summary>How GitHub words a failure of its own server, before a time and a request id that are of no use in the panel (#469).</summary>
    private const string GitHubFailed = "Something went wrong while executing your query";

    /// <summary>What gh says of a pull request that was merged before, whether it then ends well or not.</summary>
    private const string AlreadyMergedText = "was already merged";

    private readonly IGhCli _gh;

    public GitHubMerger(IGhCli gh)
    {
        _gh = gh;
    }

    /// <param name="baseBranch">The branch it merges into, for the conflict's reason.</param>
    /// <param name="headSha">The head commit the panel read (#414): GitHub merges only that, and refuses once the branch has moved. Null merges whatever is there.</param>
    /// <param name="markReady">The row was a draft (#528): it is marked ready for review first, and not merged when that fails. Neither when its branch has moved from <paramref name="headSha"/>. One merged or closed since is only sent to the merge.</param>
    public async Task<MergeOutcome> MergeAsync(GitHubRepo repo, string account, int number, string baseBranch, string? headSha, bool markReady, CancellationToken ct)
    {
        if (!markReady)
        {
            return await MergeNowAsync(repo, account, number, baseBranch, headSha, ct).ConfigureAwait(false);
        }

        // Merged or closed elsewhere since the row was read: the merge's own answer says which, and one merged already leaves the list. Before
        // the head is looked at: one that a chat pushed to, marked ready and merged has moved too (review of #528).
        var (state, head) = await StandsAsync(repo, account, number, ct).ConfigureAwait(false);
        if ("MERGED".Equals(state, StringComparison.OrdinalIgnoreCase) || "CLOSED".Equals(state, StringComparison.OrdinalIgnoreCase))
        {
            var gone = await MergeNowAsync(repo, account, number, baseBranch, headSha, ct).ConfigureAwait(false);
            // Refused as a draft: closed, it cannot be marked ready, so "merge again, and it is marked ready first" would be untrue.
            return gone.Draft ? gone with { Text = "it was closed on GitHub." } : gone;
        }

        // A draft is what a chat is most likely still pushing to: marked ready at a commit nobody looked at, it may call reviewers and start
        // checks for nothing. The merge's own guard would come too late for that (review of #528).
        if (headSha is { Length: > 0 } && head is not null && head != headSha)
        {
            return MovedSinceRead;
        }

        // The long run's timeout, as for the merge: a write that is killed midway is the worse case.
        var ready = await _gh.ListAsAsync(account, ["pr", "ready", number.ToString(CultureInfo.InvariantCulture), "-R", repo.Slug], ct).ConfigureAwait(false);
        if (ready.Output is not null)
        {
            // Also for one that was ready by now: gh exits 0 with a warning.
            var outcome = await MergeNowAsync(repo, account, number, baseBranch, headSha, ct).ConfigureAwait(false);
            // Refused as a draft all the same: GitHub has not caught up with its own answer. The line neither promises the step that was
            // just done nor says that it is ready, which GitHub denies; the list is read again as for any draft.
            return outcome.Draft ? outcome with { Text = "GitHub still has it as a draft. Merge again in a moment." } : outcome with { MadeReady = true };
        }

        if (ready.TimedOut)
        {
            return new MergeOutcome(false, "it is a draft, and gh took too long to mark it ready. Check the pull request on GitHub.");
        }

        var why = Reason(ready.ErrorOutput, baseBranch) ?? Reason(ready.FailureOutput, baseBranch);
        var printed = $"{ready.ErrorOutput}\n{ready.FailureOutput}";
        // The read above failed, and it was merged or closed: "... is closed. Only draft pull requests can be marked as "ready for review"".
        if (printed.Contains("is closed", StringComparison.OrdinalIgnoreCase))
        {
            var outcome = await MergeNowAsync(repo, account, number, baseBranch, headSha, ct).ConfigureAwait(false);
            // Refused as a draft: "merge again, and it is marked ready first" would promise what was just refused (review of #528).
            return outcome.Draft ? outcome with { Text = why ?? outcome.Text } : outcome;
        }

        if (printed.Contains(GitHubFailed, StringComparison.OrdinalIgnoreCase))
        {
            return new MergeOutcome(false, "it is a draft, and GitHub had a problem on its side while marking it ready. Merge again.");
        }

        return new MergeOutcome(false, $"it is a draft, and marking it ready failed: {why ?? "is gh signed in?"}");
    }

    /// <summary>
    /// Where the pull request stands on GitHub now (<c>OPEN</c>, <c>CLOSED</c>, <c>MERGED</c>), and at which head commit; null for what could
    /// not be read, which stops nothing: <c>gh pr ready</c> says when it is closed, and <c>--match-head-commit</c> still guards the merge.
    /// </summary>
    private async Task<(string? State, string? Head)> StandsAsync(GitHubRepo repo, string account, int number, CancellationToken ct)
    {
        var answer = await _gh.AnswerAsAsync(account, ["pr", "view", number.ToString(CultureInfo.InvariantCulture), "-R", repo.Slug, "--json", "headRefOid,state"], ct)
            .ConfigureAwait(false);
        if (answer.Output is not { } output)
        {
            return default;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            return (TextOf(doc.RootElement, "state"), TextOf(doc.RootElement, "headRefOid"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return default;
        }

        static string? TextOf(JsonElement json, string name) =>
            json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
    }

    private async Task<MergeOutcome> MergeNowAsync(GitHubRepo repo, string account, int number, string baseBranch, string? headSha, CancellationToken ct)
    {
        IReadOnlyList<string> arguments = ["pr", "merge", number.ToString(CultureInfo.InvariantCulture), "-R", repo.Slug, "--merge"];
        if (headSha is { Length: > 0 })
        {
            arguments = [.. arguments, "--match-head-commit", headSha];
        }

        // The long run's timeout: a merge killed midway may have merged or not, and nobody can tell from here.
        var answer = await _gh.ListAsAsync(account, arguments, ct).ConfigureAwait(false);
        if (answer.Output is not null)
        {
            // gh exits 0 when it only queued it. Without a terminal it prints no "will be added to the merge queue"; what reaches here is its
            // warning "The merge strategy for main is set by the merge queue", or "is already queued to merge" (#414, review).
            var said = $"{answer.Output}\n{answer.ErrorOutput}";
            // gh exits 0 for one merged before as well, and only warns: "! Pull request acme/tool#9 was already merged" (review of #528).
            if (said.Contains(AlreadyMergedText, StringComparison.OrdinalIgnoreCase))
            {
                return new MergeOutcome(true, AlreadyMerged: true);
            }

            if (said.Contains("queued to merge", StringComparison.OrdinalIgnoreCase))
            {
                return new MergeOutcome(false, "is already in the merge queue.", Queued: true);
            }

            return said.Contains("merge queue", StringComparison.OrdinalIgnoreCase)
                ? new MergeOutcome(false, "will be added to the merge queue.", Queued: true)
                : new MergeOutcome(true);
        }

        if (answer.TimedOut)
        {
            return new MergeOutcome(false, "gh took too long. Check the pull request on GitHub.", Unknown: true);
        }

        var printed = $"{answer.ErrorOutput}\n{answer.FailureOutput}";
        if (printed.Contains(AlreadyMergedText, StringComparison.OrdinalIgnoreCase))
        {
            return new MergeOutcome(true, AlreadyMerged: true);
        }

        // GitHub's answer to --match-head-commit when the branch moved: "Head branch was modified. Review and try the merge again." Not its
        // "Base branch was modified", which says nothing of the head (review of #414).
        if (headSha is { Length: > 0 } && printed.Contains("Head branch was modified", StringComparison.OrdinalIgnoreCase))
        {
            return MovedSinceRead;
        }

        // GitHub's own server failed partway through the write: "GraphQL: Something went wrong while executing your query on <time>. Please
        // include `<request id>` when reporting this issue." It is no refusal, and like the timeout it may have merged or not, so GitHub is
        // read again; the time and the id are of no use in the panel (#469).
        if (printed.Contains(GitHubFailed, StringComparison.OrdinalIgnoreCase))
        {
            return new MergeOutcome(false, "GitHub had a problem on its side. If the pull request is still listed, merge again.", Unknown: true);
        }

        // Turned into a draft since the row was read, so it was not marked ready first: "GraphQL: Pull Request is still a draft" (review of #528).
        if (printed.Contains("still a draft", StringComparison.OrdinalIgnoreCase))
        {
            return new MergeOutcome(false, "it is a draft now. Merge again, and it is marked ready first.", Draft: true);
        }

        // Each on its own: an empty stderr must not hide the reason gh printed to stdout (review of #408).
        return new MergeOutcome(false, Reason(answer.ErrorOutput, baseBranch) ?? Reason(answer.FailureOutput, baseBranch) ?? "gh couldn't merge it. Is gh signed in?");
    }

    /// <summary>
    /// GitHub's reason in short: its "is not mergeable" reason, a conflict in the words of the panel, or gh's first line without the mark it
    /// starts a failure with. Shown in the panel only, never logged: it can name the repository.
    /// </summary>
    internal static string? Reason(string? printed, string baseBranch)
    {
        if (string.IsNullOrWhiteSpace(printed))
        {
            return null;
        }

        if (printed.Contains("cannot be cleanly created", StringComparison.OrdinalIgnoreCase))
        {
            return $"it has conflicts with {baseBranch}.";
        }

        // gh's warning on a repository with a merge queue comes first and is no reason (review of #414).
        var first = printed.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.Contains("is set by the merge queue", StringComparison.OrdinalIgnoreCase));
        if (first is null)
        {
            return null;
        }

        const string NotMergeable = "is not mergeable: ";
        var at = first.IndexOf(NotMergeable, StringComparison.Ordinal);
        if (at >= 0)
        {
            var why = first[(at + NotMergeable.Length)..].Trim();
            return why.EndsWith('.') ? why : why + ".";
        }

        // gh starts a failure with a mark (X, or a cross in a terminal that shows one).
        if ((first.Length > 2 && first[1] == ' ' && !char.IsLetterOrDigit(first[0])) || first.StartsWith("X ", StringComparison.Ordinal))
        {
            first = first[2..];
        }

        return GitPuller.Reason(first);
    }
}
