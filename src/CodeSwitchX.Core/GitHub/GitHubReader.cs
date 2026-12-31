using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Core.GitHub;

/// <summary>What reading a repository came to: what was read, or nothing, with <paramref name="NobodySeesIt"/> telling GitHub's own "no" from a read that failed.</summary>
public sealed record RepoRead(RepoActivity? Activity, bool NobodySeesIt = false)
{
    public static readonly RepoRead Failed = new(null, NobodySeesIt: false);

    public static readonly RepoRead NotFound = new(null, NobodySeesIt: true);
}

/// <summary>
/// Reads a repository's open issues and pull requests through <see cref="IGhCli"/>, as whichever signed-in account can see
/// it best. Nothing is remembered: which account reads is worked out again on every read, so a brief failure cannot stick.
/// </summary>
public sealed class GitHubReader(IGhCli gh, ILogger<GitHubReader>? logger = null)
{
    private const string QueryTemplate = """
        query($owner:String!,$name:String!){repository(owner:$owner,name:$name){viewerPermission defaultBranchRef{name target{oid} commits:target{... on Commit{history{totalCount}}}}
         issues(states:OPEN,first:PREVIEW,orderBy:{field:CREATED_AT,direction:DESC}){totalCount nodes{number title url updatedAt labels(first:10){nodes{name color}}}}
         pullRequests(states:OPEN,first:PREVIEW,orderBy:{field:CREATED_AT,direction:DESC}){totalCount nodes{number title url updatedAt headRefName headRefOid baseRefName isCrossRepository isDraft author{login} labels(first:10){nodes{name color}}}}}}
        """;

    private static readonly string Query = QueryTemplate.Replace("PREVIEW", RepoActivity.PreviewCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>
    /// The most branches the one request asks where they stand (#435): far more than a repository's folders are on, and a bound on the
    /// request's size; GitHubActivity also keeps the names within the command line.
    /// </summary>
    internal const int MostBranches = 100;

    /// <summary>
    /// <see cref="Query"/> with where each of <paramref name="branches"/> stands (#428), each under a name of its own (<c>branch0</c>, ...) and
    /// passed as a variable: an error on one nulls that one alone.
    /// </summary>
    internal static string QueryFor(int branches)
    {
        if (branches == 0)
        {
            return Query;
        }

        var variables = string.Concat(Enumerable.Range(0, branches).Select(i => $",$b{i}:String!"));
        var refs = string.Concat(Enumerable.Range(0, branches).Select(i => $"branch{i}:ref(qualifiedName:$b{i}){{target{{oid}}}} "));
        return Query
            .Replace("query($owner:String!,$name:String!)", $"query($owner:String!,$name:String!{variables})", StringComparison.Ordinal)
            .Replace("repository(owner:$owner,name:$name){", $"repository(owner:$owner,name:$name){{{refs}", StringComparison.Ordinal);
    }

    private const string AppPrefix = "app/";

    private const string NotFoundType = "NOT_FOUND";

    private static readonly string[] PermissionOrder = ["READ", "TRIAGE", "WRITE", "MAINTAIN", "ADMIN"];

    /// <summary>
    /// Counts and the newest items, read as the best of <paramref name="accounts"/>. Nothing read is <see cref="RepoRead.NotFound"/>
    /// only when every account said so; an account that failed might be the one that can see it, and no accounts said nothing.
    /// </summary>
    public Task<RepoRead> ReadAsync(GitHubRepo repo, IReadOnlyList<string> accounts, CancellationToken ct) => ReadAsync(repo, accounts, null, ct);

    /// <inheritdoc cref="ReadAsync(GitHubRepo, IReadOnlyList{string}, CancellationToken)"/>
    /// <param name="branches">
    /// Branches besides the default one to read where they stand (#428), each once, all in the one request (#435): a repository's folders are
    /// on a few, and each costs GitHub one ref lookup.
    /// </param>
    public async Task<RepoRead> ReadAsync(GitHubRepo repo, IReadOnlyList<string> accounts, IReadOnlyList<string>? branches, CancellationToken ct)
    {
        branches ??= [];
        var candidates = accounts.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var everyoneSaysNotFound = candidates.Count > 0;

        // The owner's own account surely sees the repository: one request and no comparing.
        var owner = candidates.FirstOrDefault(a => a.Equals(repo.Owner, StringComparison.OrdinalIgnoreCase));
        if (owner is not null)
        {
            var own = await ReadAsAsync(repo, owner, branches, ct).ConfigureAwait(false);
            if (own.Activity is not null)
            {
                return new RepoRead(own.Activity);
            }

            everyoneSaysNotFound &= own.NotFound;
            candidates.Remove(owner);
        }

        AccountRead? best = null;
        foreach (var account in candidates)
        {
            var read = await ReadAsAsync(repo, account, branches, ct).ConfigureAwait(false);
            everyoneSaysNotFound &= read.NotFound;
            // Strictly greater: on a tie the first login alphabetically stays.
            if (read.Activity is not null && (best is null || read.Rank > best.Rank))
            {
                best = read;
            }
        }

        return best is not null ? new RepoRead(best.Activity)
            : everyoneSaysNotFound ? RepoRead.NotFound
            : RepoRead.Failed;
    }

    /// <summary>
    /// The newest open items of one kind (at most <see cref="GitHubList.Limit"/>), as that account; null when it cannot read them.
    /// A row with an odd value is left out and counted in <see cref="GitHubList.Skipped"/>.
    /// </summary>
    public async Task<GitHubList?> ListAsync(GitHubRepo repo, string account, GitHubItemKind kind, CancellationToken ct)
    {
        var isPullRequest = kind == GitHubItemKind.PullRequest;
        var answer = await gh.ListAsAsync(account,
        [
            isPullRequest ? "pr" : "issue", "list", "-R", repo.Slug, "--state", "open", "--limit", GitHubList.Limit.ToString(CultureInfo.InvariantCulture),
            "--json", isPullRequest ? "number,title,url,updatedAt,labels,headRefName,headRefOid,baseRefName,isCrossRepository,isDraft,author" : "number,title,url,updatedAt,labels",
        ], ct).ConfigureAwait(false);
        if (answer.Output is not { } output)
        {
            // A read the caller cancelled is no failure.
            if (ct.IsCancellationRequested)
            {
                return null;
            }

            // No names: a repository's name is not for a log.
            logger?.LogWarning(answer.TimedOut ? "Reading a GitHub list ran out of its time" : "Reading a GitHub list failed");
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            var list = Split(doc.RootElement.EnumerateArray().Select(row => ParseItem(row, graphql: false, isPullRequest)));
            if (list is null)
            {
                logger?.LogWarning("No row of a GitHub list could be read");
            }

            return list;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            logger?.LogWarning("A GitHub list was not in the format expected");
            return null;
        }
    }

    /// <summary>
    /// One pull request as GitHub has it now, with its checks (#488), as that account; null when the read failed or there is no such pull
    /// request, which <c>gh</c> tells apart in words only.
    /// </summary>
    public async Task<PullRequestState?> PullRequestAsync(GitHubRepo repo, string account, int number, CancellationToken ct)
    {
        // Side by side: one after the other, two slow runs would take about as long as the brain waits for a tool.
        var id = number.ToString(CultureInfo.InvariantCulture);
        var reading = gh.AnswerAsAsync(account,
        [
            "pr", "view", id, "--repo", repo.Slug,
            "--json", "number,title,state,isDraft,mergeable,reviewDecision,statusCheckRollup,headRefName,baseRefName,updatedAt",
        ], ct);
        var readingChecks = gh.AnswerAsAsync(account, ["pr", "checks", id, "--repo", repo.Slug, "--json", "name,bucket"], ct);
        await Task.WhenAll(reading, readingChecks).ConfigureAwait(false);
        var (answer, checks) = (await reading.ConfigureAwait(false), await readingChecks.ConfigureAwait(false));
        if (answer.Output is not { } output)
        {
            // A read the caller cancelled is no failure.
            if (!ct.IsCancellationRequested)
            {
                // No names: a repository's name is not for a log.
                logger?.LogWarning(answer.TimedOut ? "Reading a pull request ran out of its time" : "Reading a pull request failed");
            }

            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            if (ParsePullRequest(doc.RootElement) is { } pullRequest)
            {
                if (LastRunsOf(checks) is { } lastRuns)
                {
                    return pullRequest with { Checks = lastRuns };
                }

                if (!ct.IsCancellationRequested)
                {
                    logger?.LogWarning(checks.TimedOut
                        ? "Reading a pull request's checks ran out of its time; every run GitHub lists is told"
                        : "Reading a pull request's checks failed; every run GitHub lists is told");
                }

                return pullRequest;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Said below, as an answer without what makes a pull request is.
        }

        logger?.LogWarning("A pull request was not in the format expected");
        return null;
    }

    /// <summary>
    /// Whether what was done on the branch is merged (#539), by the pull requests it had, as that account; null when the read failed. One of a fork that has a branch of that name is another
    /// one's work, and does not count.
    /// </summary>
    public async Task<BranchMerge?> BranchMergeAsync(GitHubRepo repo, string account, string branch, CancellationToken ct)
    {
        var answer = await gh.AnswerAsAsync(account,
            ["pr", "list", "--repo", repo.Slug, "--head", branch, "--state", "all", "--limit", "20", "--json", "number,state,headRefOid,createdAt,isCrossRepository,baseRefName,mergedAt"], ct).ConfigureAwait(false);
        if (answer.Output is not { } output)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            List<(string State, DateTimeOffset At, string? Head, string? Into, DateTimeOffset? MergedAt)> own = [.. doc.RootElement.EnumerateArray()
                .Where(p => !p.GetProperty("isCrossRepository").GetBoolean())
                .Select(p => (p.GetProperty("state").GetString() ?? "", p.GetProperty("createdAt").GetDateTimeOffset(), TextOf(p, "headRefOid"), TextOf(p, "baseRefName"),
                    p.TryGetProperty("mergedAt", out var merged) && merged.ValueKind == JsonValueKind.String ? merged.GetDateTimeOffset() : (DateTimeOffset?)null))
                .OrderByDescending(p => p.Item2)];
            return own is [var newest, ..]
                ? new BranchMerge(Known: true, Merged: newest.State == "MERGED" && !own.Exists(p => p.State == "OPEN"), newest.Head, newest.Into, newest.MergedAt)
                : new BranchMerge(Known: false, Merged: false, HeadSha: null, Into: null, MergedAt: null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null; // one that cannot be read whole could hide an open one
        }
    }

    /// <summary>The branch a pull request is of (#539), as that account; null when it cannot be told, and for one of a fork.</summary>
    public async Task<string?> BranchOfAsync(GitHubRepo repo, string account, int number, CancellationToken ct)
    {
        var answer = await gh.AnswerAsAsync(account, ["pr", "view", number.ToString(CultureInfo.InvariantCulture), "--repo", repo.Slug, "--json", "headRefName,isCrossRepository"], ct).ConfigureAwait(false);
        if (answer.Output is not { } output)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            return doc.RootElement.GetProperty("isCrossRepository").GetBoolean() ? null : TextOf(doc.RootElement, "headRefName");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// A pull request's checks as <c>gh pr checks --json</c> gives them; null when the answer cannot be read. It gives a check that ran again
    /// once, by its last run, where the pull request's own list keeps every run: one that failed or was cancelled would count as failing after
    /// a later one passed (review of #488). That list is not folded here instead: by the names in it, the runs of one check for two events look
    /// like one that ran again, and the failed one could be hidden.
    /// </summary>
    private static IReadOnlyList<PullRequestCheck>? LastRunsOf(GhAnswer answer)
    {
        // None at all is an error to gh, told on stderr alone.
        if (answer.Output is null && answer.ErrorOutput?.Contains("no checks reported", StringComparison.OrdinalIgnoreCase) == true)
        {
            return [];
        }

        // gh can say by its exit code how the checks stand, so what it printed is read whatever the code.
        if ((answer.Output ?? answer.FailureOutput) is not { } printed)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(printed);
            var checks = doc.RootElement.EnumerateArray().Select(ParseLastRun).OfType<PullRequestCheck>().ToList();
            return checks.Count == 0 && doc.RootElement.GetArrayLength() > 0 ? null : checks;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>One check of <see cref="LastRunsOf"/>, by the bucket gh puts its state in; one not known here is not done yet, as gh takes a state it does not know. Null without a name.</summary>
    private static PullRequestCheck? ParseLastRun(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && TextOf(item, "name") is { Length: > 0 } name
            ? new PullRequestCheck(name, TextOf(item, "bucket") switch
            {
                "pass" => CheckOutcome.Passed,
                "fail" or "cancel" => CheckOutcome.Failing,
                "skipping" => CheckOutcome.Skipped,
                _ => CheckOutcome.Running,
            })
            : null;

    /// <summary>
    /// What <c>gh pr view --json</c> says of a pull request; null without its number or a state known here. Anything else that is missing or
    /// odd is left out alone, as in a list's rows. Its checks are every run GitHub lists, for when <see cref="LastRunsOf"/> has none to give.
    /// </summary>
    private static PullRequestState? ParsePullRequest(JsonElement json)
    {
        var state = TextOf(json, "state") switch
        {
            "OPEN" => "open",
            "MERGED" => "merged",
            "CLOSED" => "closed",
            _ => null,
        };
        if (state is null || !json.TryGetProperty("number", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var number))
        {
            return null;
        }

        var mergeable = TextOf(json, "mergeable") switch
        {
            "MERGEABLE" => "mergeable",
            "CONFLICTING" => "conflicting",
            _ => null,
        };
        var review = TextOf(json, "reviewDecision") switch
        {
            "APPROVED" => "approved",
            "CHANGES_REQUESTED" => "changes requested",
            "REVIEW_REQUIRED" => "review required",
            _ => null,
        };
        IReadOnlyList<PullRequestCheck> checks = json.TryGetProperty("statusCheckRollup", out var rollup) && rollup.ValueKind == JsonValueKind.Array
            ? rollup.EnumerateArray().Select(ParseCheck).OfType<PullRequestCheck>().ToList()
            : [];
        return new PullRequestState(number, TextOf(json, "title") ?? "", state, json.TryGetProperty("isDraft", out var draft) && draft.ValueKind == JsonValueKind.True,
            mergeable, review, checks, TextOf(json, "headRefName"), TextOf(json, "baseRefName"),
            DateTimeOffset.TryParse(TextOf(json, "updatedAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var updatedAt) ? updatedAt : null);
    }

    /// <summary>
    /// One of a pull request's checks. GitHub gives two shapes in one list: a check run has a <c>name</c> and a <c>conclusion</c> once its
    /// <c>status</c> says it is done, a commit status has a <c>context</c> and one <c>state</c>. Null for an item with neither name.
    /// </summary>
    private static PullRequestCheck? ParseCheck(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TextOf(item, "name") is { Length: > 0 } name)
        {
            return new PullRequestCheck(name, (TextOf(item, "status"), TextOf(item, "conclusion")) switch
            {
                (not "COMPLETED", _) => CheckOutcome.Running,
                (_, "SUCCESS" or "NEUTRAL") => CheckOutcome.Passed,
                (_, "SKIPPED") => CheckOutcome.Skipped,
                _ => CheckOutcome.Failing,
            });
        }

        return TextOf(item, "context") is { Length: > 0 } context
            ? new PullRequestCheck(context, TextOf(item, "state") switch
            {
                "SUCCESS" => CheckOutcome.Passed,
                "PENDING" or "EXPECTED" => CheckOutcome.Running,
                _ => CheckOutcome.Failing,
            })
            : null;
    }

    /// <summary>The string <paramref name="name"/> holds; null when it is not there or is no string.</summary>
    private static string? TextOf(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>One account's read: what it found, or nothing, and whether that nothing is GitHub's own "not found".</summary>
    private sealed record AccountRead(RepoActivity? Activity = null, int Rank = 0, bool NotFound = false);

    private async Task<AccountRead> ReadAsAsync(GitHubRepo repo, string account, IReadOnlyList<string> branches, CancellationToken ct)
    {
        var answer = await gh.AnswerAsAsync(account,
        [
            "api", "graphql", "-f", $"query={QueryFor(branches.Count)}", "-f", $"owner={repo.Owner}", "-f", $"name={repo.Name}",
            .. branches.SelectMany((branch, i) => new[] { "-f", $"b{i}=refs/heads/{branch}" }),
        ], ct).ConfigureAwait(false);

        // A cancelled run gives nothing, which is neither "cannot see it" nor a reason to start the other accounts.
        ct.ThrowIfCancellationRequested();
        if ((answer.Output ?? OnlyTheCountFailed(answer.FailureOutput)) is not { } output)
        {
            return new AccountRead(NotFound: IsNotFound(answer.FailureOutput));
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            var node = doc.RootElement.GetProperty("data").GetProperty("repository");
            if (node.ValueKind != JsonValueKind.Object)
            {
                return new AccountRead();
            }

            var issues = node.GetProperty("issues");
            var pullRequests = node.GetProperty("pullRequests");
            var issueCount = issues.GetProperty("totalCount").GetInt32();
            var pullRequestCount = pullRequests.GetProperty("totalCount").GetInt32();
            if (Newest(issues, isPullRequest: false) is not { } newestIssues
                || Newest(pullRequests, isPullRequest: true) is not { } newestPullRequests)
            {
                return new AccountRead();
            }

            // An empty repository has no default branch; then nothing is pulled (#407).
            var defaultBranch = node.TryGetProperty("defaultBranchRef", out var d) && d.ValueKind == JsonValueKind.Object
                && d.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var activity = new RepoActivity(repo, account, issueCount, pullRequestCount, newestIssues, newestPullRequests, defaultBranch,
                defaultBranch is null ? null : HeadOf(d), BranchHeadsOf(doc.RootElement, node, branches, defaultBranch));
            var permission = node.TryGetProperty("viewerPermission", out var p) ? p.GetString() : null;
            return new AccountRead(activity, Array.IndexOf(PermissionOrder, permission));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return new AccountRead();
        }
    }

    /// <summary>
    /// Where the default branch stands (#426): its newest commit and how many it holds. Read leniently, as the name is: an answer without
    /// them is still a read of the counts, and the tiles then say nothing about being behind.
    /// </summary>
    private static GitHubHead? HeadOf(JsonElement defaultBranchRef)
    {
        if (!defaultBranchRef.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.Object
            || !target.TryGetProperty("oid", out var oid) || oid.ValueKind != JsonValueKind.String || oid.GetString() is not { Length: > 0 } sha)
        {
            return null;
        }

        // Asked for under a name of its own (#429): GitHub's history and its count may not be null, so an error there nulls everything up
        // to the nearest field that may, which is this one and not the commit.
        var commits = defaultBranchRef.TryGetProperty("commits", out var counted) && counted.ValueKind == JsonValueKind.Object
            && counted.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Object
            && history.TryGetProperty("totalCount", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count) ? count : (int?)null;
        return new GitHubHead(sha, commits);
    }

    /// <summary>
    /// Where each of <paramref name="branches"/> stands (#428), as asked for by <see cref="QueryFor"/>: its commit, or null where GitHub has
    /// no such branch. One whose answer came with an error, or not at all, is left out, so it is not taken for a branch GitHub has not got.
    /// The default branch is left out too: asked for before it was known, it is read with its count all the same.
    /// </summary>
    private static Dictionary<string, GitHubHead?>? BranchHeadsOf(JsonElement root, JsonElement repository, IReadOnlyList<string> branches, string? defaultBranch)
    {
        if (branches.Count == 0)
        {
            return null;
        }

        var failed = root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            ? errors.EnumerateArray().Select(FieldOf).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        var heads = new Dictionary<string, GitHubHead?>(StringComparer.Ordinal);
        for (var i = 0; i < branches.Count; i++)
        {
            var field = $"branch{i}";
            if (branches[i] == defaultBranch || failed.Contains(field) || !repository.TryGetProperty(field, out var branch))
            {
                continue;
            }

            if (branch.ValueKind == JsonValueKind.Null)
            {
                heads[branches[i]] = null;
            }
            else if (branch.ValueKind == JsonValueKind.Object && branch.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
                && target.TryGetProperty("oid", out var oid) && oid.ValueKind == JsonValueKind.String && oid.GetString() is { Length: > 0 } sha)
            {
                heads[branches[i]] = new GitHubHead(sha, null);
            }
        }

        return heads;
    }

    /// <summary>The field of the repository an error is about (<c>branch0</c>, <c>defaultBranchRef</c>); null for one about something else.</summary>
    private static string? FieldOf(JsonElement error) =>
        error.ValueKind == JsonValueKind.Object && error.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.Array
        && path.GetArrayLength() > 1 && path[0].ValueEquals("repository") && path[1].ValueKind == JsonValueKind.String ? path[1].GetString() : null;

    /// <summary>A field <see cref="QueryFor"/> names after a branch: <c>branch0</c>, <c>branch1</c>, ...</summary>
    private static bool IsBranchField(string? field) =>
        field is { Length: > 6 } && field.StartsWith("branch", StringComparison.Ordinal) && field[6..].All(char.IsAsciiDigit);

    /// <summary>The items of a preview, odd ones left out; null when the read failed (see <see cref="Split"/>).</summary>
    private static IReadOnlyList<GitHubItem>? Newest(JsonElement kind, bool isPullRequest) =>
        Split(kind.GetProperty("nodes").EnumerateArray().Select(n => ParseItem(n, graphql: true, isPullRequest)))?.Items;

    /// <summary>
    /// The parsed rows (null for an odd one) as the items read and the count left out. Two rows or more and not one read means the
    /// format is not what it was, which is a read that failed: null. A single odd row is a skipped one.
    /// </summary>
    private static GitHubList? Split(IEnumerable<GitHubItem?> parsed)
    {
        var rows = parsed.ToList();
        var list = new GitHubList(rows.OfType<GitHubItem>().ToList(), rows.Count(item => item is null));
        return list.Items.Count == 0 && list.Skipped > 1 ? null : list;
    }

    /// <summary>
    /// What <c>gh api graphql</c> printed before exiting with an error, when every error is about the default branch's count of commits
    /// (#429), which rides in the one request for the pills under a name of its own, so its commit comes all the same, or about where another
    /// branch stands (#428). The counts and the lists are read, and the line's "behind" goes without a count, or without a comparison for that
    /// branch. An answer without the default branch's commit is no read: it would wipe a "behind" known from the last one.
    /// Null for any other answer.
    /// </summary>
    internal static string? OnlyTheCountFailed(string? printed)
    {
        if (printed is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(printed);
            var root = doc.RootElement;
            return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.Object
                && repository.TryGetProperty("defaultBranchRef", out var branch) && branch.ValueKind == JsonValueKind.Object
                && branch.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
                && target.TryGetProperty("oid", out var oid) && oid.ValueKind == JsonValueKind.String
                && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                && errors.EnumerateArray().All(Tolerated)
                ? printed
                : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }

        static bool Tolerated(JsonElement error) =>
            IsBranchField(FieldOf(error))
            || (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.Array
                && path.GetArrayLength() > 2
                && path[0].ValueEquals("repository") && path[1].ValueEquals("defaultBranchRef") && path[2].ValueEquals("commits"));
    }

    /// <summary>
    /// What <c>gh api graphql</c> printed before exiting with an error says the account cannot see the repository: no repository
    /// and nothing but NOT_FOUND errors. Any other error (forbidden, rate limit, a bad gateway) says nothing about who can.
    /// </summary>
    private static bool IsNotFound(string? printed)
    {
        if (printed is null)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(printed);
            var root = doc.RootElement;
            return root.GetProperty("data").GetProperty("repository").ValueKind == JsonValueKind.Null
                && root.GetProperty("errors") is { } errors
                && errors.GetArrayLength() > 0
                && errors.EnumerateArray().All(e => e.GetProperty("type").ValueEquals(NotFoundType));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>The item a row makes, or null when a value in it is odd: the row is left out, not the list.</summary>
    /// <param name="graphql">GraphQL wraps the label array in <c>nodes</c>, <c>gh issue list</c> does not.</param>
    private static GitHubItem? ParseItem(JsonElement row, bool graphql, bool isPullRequest)
    {
        try
        {
            var labelRows = row.GetProperty("labels");
            var labels = (graphql ? labelRows.GetProperty("nodes") : labelRows).EnumerateArray()
                .Select(l => new GitHubLabel(l.GetProperty("name").GetString() ?? "", l.GetProperty("color").GetString() ?? ""))
                .ToList();
            string? branch = null;
            string? author = null;
            string? baseBranch = null;
            var fromFork = false;
            string? headSha = null;
            var isDraft = false;
            if (isPullRequest)
            {
                var head = row.GetProperty("headRefName");
                if (head.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                {
                    return null;
                }

                branch = head.GetString();
                // Read where given; a missing or odd one leaves the row as it is, without the merge's details (#408).
                baseBranch = row.TryGetProperty("baseRefName", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
                fromFork = row.TryGetProperty("isCrossRepository", out var f) && f.ValueKind == JsonValueKind.True;
                headSha = row.TryGetProperty("headRefOid", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
                isDraft = row.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True;
                if (row.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object)
                {
                    // gh pr list can give an author without a login, and spells a bot app/name where GraphQL says name.
                    author = a.TryGetProperty("login", out var login) ? login.GetString() : null;
                    if (author is not null && author.StartsWith(AppPrefix, StringComparison.Ordinal))
                    {
                        author = author[AppPrefix.Length..];
                    }
                }
            }

            var title = row.GetProperty("title");
            var url = row.GetProperty("url");
            var updated = row.GetProperty("updatedAt");
            if (!row.GetProperty("number").TryGetInt32(out var number)
                || title.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                || url.ValueKind != JsonValueKind.String
                || updated.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(updated.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var updatedAt))
            {
                return null;
            }

            return new GitHubItem(number, title.GetString() ?? "", url.GetString()!, updatedAt, labels, branch, author, baseBranch, fromFork, headSha, isDraft);
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}
