using CodeSwitchX.Core.GitHub;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Core.Tests.GitHub;

public class GitHubReaderTests
{
    private static readonly GitHubRepo Repo = new("acme", "tool");

    private sealed class FakeGh(IReadOnlyList<string> accounts, Func<string, IReadOnlyList<string>, string?> answer) : IGhCli
    {
        public IReadOnlyList<string> Accounts => accounts;

        public List<string> Asked { get; } = [];

        public List<IReadOnlyList<string>> Commands { get; } = [];

        /// <summary>What a login's run prints when it exits with an error.</summary>
        public Dictionary<string, string> Printed { get; } = [];

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => Task.FromResult(GhAccounts.Of(accounts));

        /// <summary>The commands that were run as list reads.</summary>
        public List<IReadOnlyList<string>> ListCommands { get; } = [];

        /// <summary>A list read that gives nothing ran out of its time.</summary>
        public bool ListTimedOut { get; set; }

        public async Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            ListCommands.Add(arguments);
            var output = await RunAsAsync(login, arguments, ct);
            return new GhAnswer(output, TimedOut: output is null && ListTimedOut);
        }

        public Task<string?> RunAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Asked.Add(login);
            Commands.Add(arguments);
            return Task.FromResult(answer(login, arguments));
        }

        /// <summary>What <c>gh pr checks</c> answers. Without it that gets what every command gets, which is no list of checks.</summary>
        public GhAnswer? Checks { get; set; }

        public async Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            var output = await RunAsAsync(login, arguments, ct);
            return arguments is ["pr", "checks", ..] && Checks is { } checks ? checks : new GhAnswer(output, Printed.GetValueOrDefault(login));
        }
    }

    private static string Graphql(string permission, int issues = 0, int pullRequests = 0, string issueNodes = "", string prNodes = "") =>
        "{\"data\":{\"repository\":{\"viewerPermission\":\"" + permission + "\","
        + "\"issues\":{\"totalCount\":" + issues + ",\"nodes\":[" + issueNodes + "]},"
        + "\"pullRequests\":{\"totalCount\":" + pullRequests + ",\"nodes\":[" + prNodes + "]}}}}";

    private static FakeGh Fake(string[] accounts, Dictionary<string, string?> answers) =>
        new(accounts, (login, _) => answers.GetValueOrDefault(login));

    private const string NotFound = """{"data":{"repository":null},"errors":[{"type":"NOT_FOUND","path":["repository"],"message":"Could not resolve to a Repository."}]}""";

    /// <summary>GitHub's answer when only the default branch's count of commits failed (#429): the data is there, with an error for that one field.</summary>
    private const string CountFailed = """
        {"data":{"repository":{"viewerPermission":"ADMIN","defaultBranchRef":{"name":"main","target":{"oid":"7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728"},"commits":null},
        "issues":{"totalCount":3,"nodes":[]},"pullRequests":{"totalCount":1,"nodes":[]}}},
        "errors":[{"type":"SERVICE_UNAVAILABLE","path":["repository","defaultBranchRef","commits","history","totalCount"],"message":"Timeout on history"}]}
        """;

    private static Task<RepoRead> Outcome(FakeGh gh, GitHubRepo? repo = null) =>
        new GitHubReader(gh).ReadAsync(repo ?? Repo, gh.Accounts, CancellationToken.None);

    private static async Task<RepoActivity?> Read(FakeGh gh, GitHubRepo? repo = null) => (await Outcome(gh, repo)).Activity;

    /// <summary>A read that asks where develop and gone stand (#428), GitHub answering with <paramref name="fields"/> beside the rest.</summary>
    private static async Task<(RepoActivity? Activity, FakeGh Gh)> ReadBranches(string fields, string? printed = null)
    {
        var answer = Graphql("ADMIN").Replace("\"viewerPermission\"", "\"defaultBranchRef\":{\"name\":\"main\",\"target\":{\"oid\":\"m\"}}," + fields + "\"viewerPermission\"", StringComparison.Ordinal);
        var gh = Fake(["acme"], new() { ["acme"] = printed is null ? answer : null });
        if (printed is not null)
        {
            gh.Printed["acme"] = answer.Insert(answer.Length - 1, "," + printed);
        }

        var read = await new GitHubReader(gh).ReadAsync(Repo, gh.Accounts, ["develop", "gone"], CancellationToken.None);
        return (read.Activity, gh);
    }

    [Fact]
    public async Task Where_the_branches_asked_for_stand_is_read_with_the_repository()
    {
        var (activity, gh) = await ReadBranches("""
            "branch0":{"target":{"oid":"7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728"}},"branch1":null,
            """);

        var heads = activity.ShouldNotBeNull().BranchHeads.ShouldNotBeNull();
        heads.Count.ShouldBe(2);
        heads["develop"].ShouldBe(new GitHubHead("7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728", null));
        heads["gone"].ShouldBeNull("GitHub has no such branch");
        activity.HeadOf("develop").ShouldBe(heads["develop"]);
        activity.Covers("gone").ShouldBeTrue();
        activity.Covers("feature/x").ShouldBeFalse();
        var command = gh.Commands.ShouldHaveSingleItem();
        command.ShouldContain(a => a.Contains("query($owner:String!,$name:String!,$b0:String!,$b1:String!)", StringComparison.Ordinal)
            && a.Contains("branch0:ref(qualifiedName:$b0){target{oid}}", StringComparison.Ordinal));
        command.ShouldContain("b0=refs/heads/develop");
        command.ShouldContain("b1=refs/heads/gone");
    }

    [Fact]
    public async Task An_error_on_one_branch_leaves_that_branch_out_and_reads_the_rest()
    {
        var (activity, _) = await ReadBranches("""
            "branch0":{"target":{"oid":"7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728"}},"branch1":null,
            """, printed: """
            "errors":[{"type":"SERVICE_UNAVAILABLE","path":["repository","branch1"],"message":"Timeout"}]
            """.Trim());

        var heads = activity.ShouldNotBeNull().BranchHeads.ShouldNotBeNull();
        heads.Keys.ShouldBe(new[] { "develop" }, "a failed answer is not \"GitHub has no such branch\"");
        activity.Covers("gone").ShouldBeFalse();
    }

    [Fact]
    public async Task Every_branch_asked_for_is_read_in_the_one_request()
    {
        // A repository whose folders are on many branches has every line compared (#435).
        var branches = Enumerable.Range(0, 13).Select(i => $"b{i:00}").ToList();
        var gh = new FakeGh(["acme"], (_, arguments) =>
        {
            var asked = arguments.Where(a => a.Contains("=refs/heads/", StringComparison.Ordinal)).ToList();
            var fields = string.Concat(asked.Select((a, i) => $"\"branch{i}\":{{\"target\":{{\"oid\":\"{a[(a.IndexOf("=refs/heads/", StringComparison.Ordinal) + 12)..]}\"}}}},"));
            return arguments.Any(a => a.Contains("issues(", StringComparison.Ordinal))
                ? Graphql("ADMIN").Replace("{\"viewerPermission\"", "{" + fields + "\"viewerPermission\"", StringComparison.Ordinal)
                : "{\"data\":{\"repository\":{" + fields.TrimEnd(',') + "}}}";
        });

        var read = await new GitHubReader(gh).ReadAsync(Repo, gh.Accounts, branches, CancellationToken.None);

        var heads = read.Activity.ShouldNotBeNull().BranchHeads.ShouldNotBeNull();
        heads.Keys.Order().ShouldBe(branches);
        heads["b12"].ShouldBe(new GitHubHead("b12", null));
        gh.Commands.Count.ShouldBe(1, "no cut: a repository's folders are on a few branches, each one ref lookup");
    }

    [Fact]
    public void A_read_without_branches_asks_the_query_it_always_did()
    {
        GitHubReader.QueryFor(0).ShouldNotContain("branch0");
        GitHubReader.QueryFor(2).ShouldContain("branch1:ref(qualifiedName:$b1)");
    }

    [Fact]
    public async Task An_error_on_the_default_branchs_count_of_commits_still_reads_the_repository()
    {
        // gh exits with an error for a partial answer; the pills must not go with the count they do not need (#429).
        var gh = Fake(["acme"], new() { ["acme"] = null });
        gh.Printed["acme"] = CountFailed;

        var activity = (await Read(gh)).ShouldNotBeNull();

        activity.OpenIssues.ShouldBe(3);
        activity.OpenPullRequests.ShouldBe(1);
        activity.DefaultHead.ShouldBe(new GitHubHead("7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728", null), "the commit is there, its count is not");
    }

    [Fact]
    public async Task An_answer_without_the_commit_still_fails_the_read()
    {
        // GraphQL nulls the commit when its count fails at a non-null field: no read, so the last one's "behind" stands (#429).
        var gh = Fake(["acme"], new() { ["acme"] = null });
        gh.Printed["acme"] = CountFailed.Replace("""{"oid":"7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728"}""", "null", StringComparison.Ordinal);

        (await Read(gh)).ShouldBeNull();
    }

    [Fact]
    public async Task An_error_on_the_counted_field_itself_is_read_as_one_on_the_count()
    {
        var gh = Fake(["acme"], new() { ["acme"] = null });
        gh.Printed["acme"] = CountFailed.Replace("""["repository","defaultBranchRef","commits","history","totalCount"]""", """["repository","defaultBranchRef","commits"]""", StringComparison.Ordinal);

        (await Read(gh)).ShouldNotBeNull().DefaultHead.ShouldBe(new GitHubHead("7d6783b6e4ca65062d1ab6cdfe82e5b5f29e0728", null));
    }

    [Fact]
    public async Task An_error_anywhere_else_still_fails_the_read()
    {
        var gh = Fake(["acme"], new() { ["acme"] = null });
        gh.Printed["acme"] = CountFailed.Replace("""["repository","defaultBranchRef","commits","history","totalCount"]""", """["repository","issues"]""", StringComparison.Ordinal);

        (await Read(gh)).ShouldBeNull();
    }

    [Theory]
    [InlineData("Zed", "acme")]
    [InlineData("acme", "Zed")]
    public async Task Owner_account_reads_its_own_repo_whatever_the_list_order(string first, string second)
    {
        var gh = Fake([first, second], new() { ["acme"] = Graphql("READ"), ["Zed"] = Graphql("ADMIN") });

        var activity = await Read(gh);

        activity!.Account.ShouldBe("acme");
        gh.Asked.ShouldBe(["acme"]);
    }

    [Theory]
    [InlineData("\"defaultBranchRef\":{\"name\":\"develop\"},", "develop")]
    [InlineData("\"defaultBranchRef\":null,", null)]
    [InlineData("", null)]
    public async Task The_default_branch_is_read_with_the_counts_and_an_empty_repository_has_none(string field, string? branch)
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN").Replace("\"viewerPermission\"", field + "\"viewerPermission\"", StringComparison.Ordinal) });

        var activity = await Read(gh);

        activity.ShouldNotBeNull().DefaultBranch.ShouldBe(branch);
        gh.Commands[0].ShouldContain(a => a.Contains("defaultBranchRef{name ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\",\"target\":{\"oid\":\"7d6783b6\"},\"commits\":{\"history\":{\"totalCount\":1155}}},", "7d6783b6", 1155)]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\",\"target\":{\"oid\":\"7d6783b6\"}},", "7d6783b6", null)]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\",\"target\":{\"oid\":\"7d6783b6\"},\"commits\":{\"history\":{\"totalCount\":\"many\"}}},", "7d6783b6", null)]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\",\"target\":null},", null, null)]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\",\"target\":{\"oid\":7}},", null, null)]
    [InlineData("\"defaultBranchRef\":{\"name\":\"main\"},", null, null)]
    [InlineData("\"defaultBranchRef\":null,", null, null)]
    public async Task The_default_branchs_newest_commit_and_commit_count_are_read_with_it(string field, string? sha, int? commits)
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN").Replace("\"viewerPermission\"", field + "\"viewerPermission\"", StringComparison.Ordinal) });

        var activity = await Read(gh);

        activity.ShouldNotBeNull().DefaultHead.ShouldBe(sha is null ? null : new GitHubHead(sha, commits));
        gh.Commands[0].ShouldContain(a => a.Contains("defaultBranchRef{name target{oid} commits:target{... on Commit{history{totalCount}}}}", StringComparison.Ordinal));
    }

    [Fact]
    public void A_default_branch_that_moved_is_another_result()
    {
        var read = new RepoActivity(Repo, "acme", 0, 0, [], [], "main", new GitHubHead("a1", 10));

        read.SameAs(read with { DefaultHead = new GitHubHead("a1", 10) }).ShouldBeTrue();
        read.SameAs(read with { DefaultHead = new GitHubHead("b2", 11) }).ShouldBeFalse("the tiles must hear of it: their lines may be behind now");
        read.SameAs(read with { DefaultHead = null }).ShouldBeFalse();
    }

    [Fact]
    public async Task Otherwise_the_highest_permission_reads_it()
    {
        var gh = Fake(["a", "b"], new() { ["a"] = Graphql("READ"), ["b"] = Graphql("ADMIN") });

        (await Read(gh, new GitHubRepo("other", "tool")))!.Account.ShouldBe("b");
    }

    [Theory]
    [InlineData("Zed", "amy")]
    [InlineData("amy", "Zed")]
    public async Task A_tie_goes_to_the_first_login_alphabetically(string first, string second)
    {
        var gh = Fake([first, second], new() { ["Zed"] = Graphql("READ"), ["amy"] = Graphql("READ") });

        (await Read(gh, new GitHubRepo("other", "tool")))!.Account.ShouldBe("amy");
    }

    [Theory]
    [InlineData("ADMIN", "MAINTAIN")]
    [InlineData("MAINTAIN", "WRITE")]
    [InlineData("WRITE", "TRIAGE")]
    [InlineData("TRIAGE", "READ")]
    public async Task The_order_is_ADMIN_MAINTAIN_WRITE_TRIAGE_READ(string higher, string lower)
    {
        // "a" holds the lower one and sorts first, so only the permission can make "b" win.
        var gh = Fake(["a", "b"], new() { ["a"] = Graphql(lower), ["b"] = Graphql(higher) });

        (await Read(gh, new GitHubRepo("other", "tool")))!.Account.ShouldBe("b");
    }

    [Fact]
    public async Task Falls_through_when_the_owner_account_cannot_see_it()
    {
        var gh = Fake(["acme", "other"], new() { ["acme"] = null, ["other"] = Graphql("READ") });

        (await Read(gh))!.Account.ShouldBe("other");
    }

    [Fact]
    public async Task No_account_sees_it_gives_null()
    {
        var gh = Fake(["a", "b"], new());

        (await Read(gh)).ShouldBeNull();
    }

    [Fact]
    public async Task No_accounts_gives_null()
    {
        (await Read(Fake([], new()))).ShouldBeNull();
    }

    [Fact]
    public async Task A_read_that_failed_is_no_verdict()
    {
        (await Outcome(Fake(["a", "b"], new()))).ShouldBe(RepoRead.Failed);
    }

    [Fact]
    public async Task No_accounts_is_no_verdict()
    {
        (await Outcome(Fake([], new()))).ShouldBe(RepoRead.Failed);
    }

    [Fact]
    public async Task Every_account_saying_not_found_is_a_verdict()
    {
        var gh = Fake(["acme", "other"], new());
        gh.Printed["acme"] = NotFound;
        gh.Printed["other"] = NotFound;

        (await Outcome(gh)).ShouldBe(RepoRead.NotFound);
        gh.Asked.ShouldBe(["acme", "other"]);
    }

    [Theory]
    [InlineData("acme", "other")] // the owner's account says not found, another one failed
    [InlineData("other", "acme")] // the other way round
    public async Task A_failed_account_among_the_not_founds_is_no_verdict(string saysNotFound, string failed)
    {
        var gh = Fake([saysNotFound, failed], new());
        gh.Printed[saysNotFound] = NotFound;

        (await Outcome(gh)).ShouldBe(RepoRead.Failed);
    }

    [Fact]
    public async Task One_account_seeing_it_outweighs_another_saying_not_found()
    {
        var gh = Fake(["acme", "other"], new() { ["other"] = Graphql("READ") });
        gh.Printed["acme"] = NotFound;

        (await Outcome(gh)).Activity!.Account.ShouldBe("other");
    }

    [Theory]
    [InlineData("""{"data":{"repository":null},"errors":[{"type":"FORBIDDEN"}]}""")]
    [InlineData("""{"data":{"repository":null},"errors":[{"type":"NOT_FOUND"},{"type":"RATE_LIMITED"}]}""")]
    [InlineData("""{"data":{"repository":null},"errors":[{"message":"no type"}]}""")]
    [InlineData("""{"data":{"repository":null},"errors":[{"type":5}]}""")]
    [InlineData("""{"data":{"repository":null},"errors":[]}""")]
    [InlineData("""{"data":{"repository":null}}""")]
    [InlineData("""{"data":{"repository":{"viewerPermission":"READ"}},"errors":[{"type":"NOT_FOUND"}]}""")]
    [InlineData("""{"data":null,"errors":[{"type":"NOT_FOUND"}]}""")]
    [InlineData("""{"message":"Bad credentials"}""")]
    [InlineData("[]")]
    [InlineData("502 Bad Gateway")]
    [InlineData("")]
    public async Task Only_GitHubs_not_found_is_a_verdict(string printed)
    {
        var gh = Fake(["acme"], new());
        gh.Printed["acme"] = printed;

        (await Outcome(gh)).ShouldBe(RepoRead.Failed);
    }

    [Fact]
    public async Task Counts_are_the_totals_not_the_rows()
    {
        var rows = string.Join(",", Enumerable.Range(1, 5).Select(i => IssueNode(i, "t" + i)));
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", issues: 19, pullRequests: 7, issueNodes: rows) });

        var activity = await Read(gh);

        activity!.OpenIssues.ShouldBe(19);
        activity.NewestIssues.Count.ShouldBe(5);
        activity.OpenPullRequests.ShouldBe(7);
        activity.NewestPullRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Pr_rows_carry_branch_and_author_and_issue_rows_labels()
    {
        var issue = IssueNode(4, "Fix \\\"quotes\\\" and \\ud83d\\ude80", """{"name":"bug","color":"d73a4a"}""");
        var pr = """
            {"number":9,"title":"Add it","url":"https://github.com/acme/tool/pull/9","updatedAt":"2026-11-01T10:00:00Z",
             "headRefName":"feature/add-it","author":{"login":"amy"},"labels":{"nodes":[]}}
            """;
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", 1, 1, issue, pr) });

        var activity = await Read(gh);

        var issueRow = activity!.NewestIssues.Single();
        issueRow.Number.ShouldBe(4);
        issueRow.Title.ShouldBe("Fix \"quotes\" and \U0001F680");
        issueRow.Url.ShouldBe("https://github.com/acme/tool/issues/4");
        issueRow.UpdatedAt.ShouldBe(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero));
        issueRow.Labels.ShouldBe([new GitHubLabel("bug", "d73a4a")]);
        issueRow.Branch.ShouldBeNull();
        var prRow = activity.NewestPullRequests.Single();
        prRow.Branch.ShouldBe("feature/add-it");
        prRow.Author.ShouldBe("amy");
    }

    [Fact]
    public async Task A_deleted_author_gives_a_null_Author()
    {
        var pr = """
            {"number":9,"title":"Add it","url":"u","updatedAt":"2026-11-01T10:00:00Z",
             "headRefName":"b","author":null,"labels":{"nodes":[]}}
            """;
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", 0, 1, prNodes: pr) });

        (await Read(gh))!.NewestPullRequests.Single().Author.ShouldBeNull();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"data":{"repository":null}}""")]
    [InlineData("""{"errors":[]}""")]
    public async Task Malformed_json_gives_null(string answer)
    {
        var gh = Fake(["acme"], new() { ["acme"] = answer });

        (await Read(gh)).ShouldBeNull();
    }

    [Fact]
    public async Task Query_is_sent_with_string_variables()
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN") });

        await Read(gh, new GitHubRepo("acme", "123"));

        var command = gh.Commands.Single();
        command.Take(3).ShouldBe(["api", "graphql", "-f"]);
        command.ShouldContain("owner=acme");
        command.ShouldContain("name=123");
        command.ShouldNotContain("-F");
    }

    [Fact]
    public async Task ListAsync_asks_that_account_with_the_right_command()
    {
        var rows = """
            [{"number":3,"title":"One","url":"u1","updatedAt":"2026-11-01T10:00:00Z","labels":[{"name":"bug","color":"ff0000"}]},
             {"number":2,"title":"Two","url":"u2","updatedAt":"2026-11-02T10:00:00Z","labels":[]}]
            """;
        var gh = new FakeGh([], (_, _) => rows);

        var items = await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None);

        gh.Asked.ShouldBe(["amy"]);
        gh.Commands.Single().ShouldBe(["issue", "list", "-R", "acme/tool", "--state", "open", "--limit", "1000", "--json", "number,title,url,updatedAt,labels"]);
        items!.Items.Select(i => i.Number).ShouldBe([3, 2]);
        items.Items[0].Labels.ShouldBe([new GitHubLabel("bug", "ff0000")]);
    }

    [Fact]
    public async Task ListAsync_for_pull_requests_reads_branch_and_author()
    {
        var rows = """
            [{"number":8,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"feature/x","author":{"login":"amy"}}]
            """;
        var gh = new FakeGh([], (_, _) => rows);

        var items = await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None);

        gh.Commands.Single().ShouldBe(["pr", "list", "-R", "acme/tool", "--state", "open", "--limit", "1000", "--json", "number,title,url,updatedAt,labels,headRefName,headRefOid,baseRefName,isCrossRepository,isDraft,author"]);
        var item = items.ShouldNotBeNull().Items.Single();
        item.Branch.ShouldBe("feature/x");
        item.Author.ShouldBe("amy");
    }

    [Fact]
    public async Task Pull_requests_carry_their_base_branch_and_whether_they_come_from_a_fork()
    {
        var rows = """
            [{"number":8,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"feature/x","baseRefName":"develop","isCrossRepository":true,"author":{"login":"amy"}},
             {"number":7,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"feature/y","author":{"login":"amy"}}]
            """;
        var preview = Graphql("ADMIN", pullRequests: 1, prNodes: """{"number":3,"title":"P","url":"u","updatedAt":"2026-11-01T10:00:00Z","headRefName":"f","baseRefName":"main","isCrossRepository":false,"author":{"login":"amy"},"labels":{"nodes":[]}}""");
        var gh = new FakeGh(["acme"], (_, arguments) => arguments[0] == "api" ? preview : rows);

        var items = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None)).ShouldNotBeNull().Items;
        var newest = (await Read(gh)).ShouldNotBeNull().NewestPullRequests.Single();

        (items[0].BaseBranch, items[0].IsCrossRepository).ShouldBe(("develop", true));
        (items[1].BaseBranch, items[1].IsCrossRepository).ShouldBe(((string?)null, false), "a row without them is still read");
        (newest.BaseBranch, newest.IsCrossRepository).ShouldBe(("main", false));
        gh.Commands.ShouldContain(c => c[0] == "api" && c.Any(a => a.Contains("baseRefName isCrossRepository isDraft", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ListAsync_reads_whether_a_pull_request_is_a_draft_and_takes_one_that_does_not_say_for_none()
    {
        // A missing or odd value never costs the row (#528): it then offers the plain merge, and GitHub's refusal says what is wrong.
        var rows = """
            [{"number":4,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"a","isDraft":true},
             {"number":3,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"b","isDraft":false},
             {"number":2,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"c"},
             {"number":1,"title":"PR","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"d","isDraft":"yes"}]
            """;
        var gh = new FakeGh([], (_, _) => rows);

        var list = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None)).ShouldNotBeNull();

        list.Items.Select(i => (i.Number, i.IsDraft)).ShouldBe([(4, true), (3, false), (2, false), (1, false)]);
        list.Skipped.ShouldBe(0);
    }

    [Fact]
    public async Task The_preview_reads_whether_a_pull_request_is_a_draft()
    {
        var draft = PullRequestNode(7).Replace("\"headRefName\"", "\"isDraft\":true,\"headRefName\"", StringComparison.Ordinal);
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", pullRequests: 2, prNodes: draft + "," + PullRequestNode(6)) });

        var activity = (await Read(gh)).ShouldNotBeNull();

        activity.NewestPullRequests.Select(i => (i.Number, i.IsDraft)).ShouldBe([(7, true), (6, false)]);
    }

    [Fact]
    public void A_pull_request_that_turned_ready_is_another_result()
    {
        // Or the tile's preview would keep the old mark (#528).
        Activity(pr: Pr() with { IsDraft = true }).SameAs(Activity(pr: Pr() with { IsDraft = true })).ShouldBeTrue();
        Activity(pr: Pr() with { IsDraft = true }).SameAs(Activity(pr: Pr())).ShouldBeFalse();
    }

    [Fact]
    public async Task ListAsync_keeps_a_row_whose_author_has_no_login()
    {
        var rows = """
            [{"number":8,"title":"Odd","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"feature/x","author":{"name":"Someone"}},
             {"number":7,"title":"Plain","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":"feature/y","author":{"login":"amy"}}]
            """;
        var gh = new FakeGh([], (_, _) => rows);

        var items = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None)).ShouldNotBeNull();

        items.Items.Select(i => i.Author).ShouldBe([null, "amy"]);
    }

    [Theory]
    [InlineData("app/helper-bot", "helper-bot")]
    [InlineData("appsmith", "appsmith")]
    [InlineData("amy", "amy")]
    public async Task ListAsync_spells_an_author_as_GraphQL_does(string login, string expected)
    {
        var rows = "[{\"number\":8,\"title\":\"PR\",\"url\":\"u\",\"updatedAt\":\"2026-11-01T10:00:00Z\",\"labels\":[],\"headRefName\":\"b\","
            + "\"author\":{\"is_bot\":true,\"login\":\"" + login + "\"}}]";
        var gh = new FakeGh([], (_, _) => rows);

        var items = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None)).ShouldNotBeNull();

        items.Items.Single().Author.ShouldBe(expected);
    }

    [Fact]
    public async Task ListAsync_gives_null_when_gh_fails()
    {
        var gh = new FakeGh([], (_, _) => null);

        (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldBeNull();
    }

    private const string GoodRow = """{"number":2,"title":"Fine","url":"u2","updatedAt":"2026-11-02T10:00:00Z","labels":[]}""";

    [Theory]
    [InlineData("""{"number":"1","title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    [InlineData("""{"number":1.5,"title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    [InlineData("""{"title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    [InlineData("""{"number":1,"title":7,"url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    [InlineData("""{"number":1,"title":"T","url":null,"updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    [InlineData("""{"number":1,"title":"T","url":"u","updatedAt":null,"labels":[]}""")]
    [InlineData("""{"number":1,"title":"T","url":"u","updatedAt":"last tuesday","labels":[]}""")]
    [InlineData("""{"number":1,"title":"T","url":"u","labels":[]}""")]
    [InlineData("""{"number":1,"title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":7}""")]
    [InlineData("""[1,2]""")]
    public async Task ListAsync_skips_an_odd_row_and_keeps_the_others(string odd)
    {
        var gh = new FakeGh([], (_, _) => "[" + odd + "," + GoodRow + "]");

        var list = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldNotBeNull();

        list.Items.Select(i => i.Number).ShouldBe([2]);
        list.Skipped.ShouldBe(1);
    }

    [Theory]
    [InlineData("""{"number":1,"title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[],"headRefName":4}""")]
    [InlineData("""{"number":1,"title":"T","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}""")]
    public async Task ListAsync_skips_a_pull_request_with_an_odd_branch(string odd)
    {
        var good = """{"number":2,"title":"Fine","url":"u2","updatedAt":"2026-11-02T10:00:00Z","labels":[],"headRefName":"b"}""";
        var gh = new FakeGh([], (_, _) => "[" + odd + "," + good + "]");

        var list = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.PullRequest, CancellationToken.None)).ShouldNotBeNull();

        list.Items.Select(i => i.Number).ShouldBe([2]);
        list.Skipped.ShouldBe(1);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"number":1}""")]
    [InlineData("""[{"number":1""")]
    [InlineData("")]
    public async Task ListAsync_gives_null_for_malformed_JSON(string output)
    {
        var gh = new FakeGh([], (_, _) => output);

        (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task ListAsync_is_read_as_a_list_and_the_graphql_read_is_not()
    {
        var gh = new FakeGh(["amy"], (_, args) => args[0] == "api" ? Graphql("ADMIN") : "[]");
        var reader = new GitHubReader(gh);

        await reader.ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None);
        await reader.ReadAsync(Repo, ["amy"], CancellationToken.None);

        gh.ListCommands.Single()[0].ShouldBe("issue");
        gh.Commands.Count.ShouldBe(2);
        GhCli.ListTimeout.ShouldBe(TimeSpan.FromSeconds(120));
    }

    private sealed class Lines : ILogger<GitHubReader>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Warnings.Add(logLevel + ": " + formatter(state, exception));
    }

    [Fact]
    public async Task A_list_in_no_readable_format_is_logged_without_names()
    {
        var gh = new FakeGh([], (_, _) => """[{"number":"a"},{"title":1}]""");
        var log = new Lines();

        (await new GitHubReader(gh, log).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldBeNull();

        log.Warnings.ShouldHaveSingleItem().ShouldStartWith("Warning: No row of a GitHub list");
    }

    [Fact]
    public async Task A_read_cancelled_by_the_caller_is_no_failure_and_logs_nothing()
    {
        var gh = new FakeGh([], (_, _) => null);
        var log = new Lines();
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        (await new GitHubReader(gh, log).ListAsync(Repo, "amy", GitHubItemKind.Issue, stop.Token)).ShouldBeNull();

        log.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, "ran out of its time")]
    [InlineData(false, "failed")]
    public async Task A_list_read_that_gives_nothing_is_logged_by_why_and_without_names(bool timedOut, string said)
    {
        var gh = new FakeGh([], (_, _) => null) { ListTimedOut = timedOut };
        var log = new Lines();

        (await new GitHubReader(gh, log).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldBeNull();

        var line = log.Warnings.ShouldHaveSingleItem();
        line.ShouldStartWith("Warning: Reading a GitHub list");
        line.ShouldContain(said);
        line.ShouldNotContain("tool");
    }

    [Fact]
    public async Task An_odd_node_in_the_preview_is_skipped_and_the_total_stays()
    {
        var odd = "{\"number\":\"x\",\"title\":\"T\",\"url\":\"u\",\"updatedAt\":null,\"labels\":{\"nodes\":[]}}";
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", issues: 9, issueNodes: odd + "," + IssueNode(4, "Fine")) });

        var activity = (await Read(gh)).ShouldNotBeNull();

        activity.OpenIssues.ShouldBe(9);
        activity.NewestIssues.Select(i => i.Number).ShouldBe([4]);
    }

    [Fact]
    public async Task The_query_asks_for_as_many_as_the_preview_keeps()
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN") });

        await Read(gh);

        RepoActivity.PreviewCount.ShouldBe(5);
        var query = gh.Commands.Single().First(a => a.StartsWith("query=", StringComparison.Ordinal));
        query.Split("first:" + RepoActivity.PreviewCount + ",", StringSplitOptions.None).Length.ShouldBe(3);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(999, 0, 999)]
    [InlineData(999, 1, 1500)]
    [InlineData(1000, 0, 1500)]
    [InlineData(500, 3, 503)]
    [InlineData(3, 1, 4)]
    public void A_list_below_the_limit_knows_the_count_skipped_rows_included_and_at_the_limit_keeps_the_known_one(int items, int skipped, int expected)
    {
        var list = new GitHubList(Enumerable.Range(1, items).Select(n => new GitHubItem(n, "t", "u", DateTimeOffset.UnixEpoch, [])).ToList(), skipped);

        list.TotalGiven(known: 1500).ShouldBe(expected);
    }

    [Fact]
    public void A_list_never_totals_below_what_it_shows()
    {
        var list = new GitHubList(Enumerable.Range(1, 1000).Select(n => new GitHubItem(n, "t", "u", DateTimeOffset.UnixEpoch, [])).ToList());

        list.ReachedLimit.ShouldBeTrue();
        list.TotalGiven(known: 40).ShouldBe(1000);
    }

    [Fact]
    public async Task ListAsync_gives_null_when_no_row_can_be_read()
    {
        var gh = new FakeGh([], (_, _) => """[{"number":"a"},{"title":1}]""");

        (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task An_empty_list_is_still_a_list()
    {
        var gh = new FakeGh([], (_, _) => "[]");

        (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldNotBeNull().Items.ShouldBeEmpty();
    }

    private const string OddNode = "{\"number\":\"x\",\"title\":\"T\",\"url\":\"u\",\"updatedAt\":null,\"labels\":{\"nodes\":[]},\"headRefName\":\"b\"}";

    [Fact]
    public async Task A_read_whose_issue_nodes_are_all_odd_is_a_failed_read()
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", issues: 9, issueNodes: OddNode + "," + OddNode) });

        var read = await Outcome(gh);

        read.Activity.ShouldBeNull();
        read.NobodySeesIt.ShouldBeFalse();
    }

    [Fact]
    public async Task A_read_whose_pull_request_nodes_are_all_odd_is_a_failed_read()
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", pullRequests: 2, prNodes: OddNode + "," + OddNode) });

        (await Read(gh)).ShouldBeNull();
    }

    [Fact]
    public async Task A_single_odd_issue_is_a_skipped_one_and_the_pull_requests_stay()
    {
        var gh = Fake(["acme"], new() { ["acme"] = Graphql("ADMIN", issues: 1, issueNodes: OddNode, pullRequests: 1, prNodes: PullRequestNode(7)) });

        var activity = (await Read(gh)).ShouldNotBeNull();

        activity.OpenIssues.ShouldBe(1);
        activity.NewestIssues.ShouldBeEmpty();
        activity.NewestPullRequests.Select(i => i.Number).ShouldBe([7]);
    }

    [Fact]
    public async Task A_single_odd_row_in_a_list_is_a_skipped_one()
    {
        var gh = new FakeGh([], (_, _) => """[{"number":"a"}]""");

        var list = (await new GitHubReader(gh).ListAsync(Repo, "amy", GitHubItemKind.Issue, CancellationToken.None)).ShouldNotBeNull();

        list.Items.ShouldBeEmpty();
        list.Skipped.ShouldBe(1);
        list.TotalGiven(known: 12).ShouldBe(1);
    }

    private static string PullRequestNode(int number) =>
        "{\"number\":" + number + ",\"title\":\"PR\",\"url\":\"u\",\"updatedAt\":\"2026-11-01T10:00:00Z\",\"headRefName\":\"b\",\"labels\":{\"nodes\":[]}}";

    [Theory]
    [InlineData(3, 4, 1, 5)]
    [InlineData(900, 998, 2, 1000)]
    public void A_list_never_totals_below_what_it_read_skipped_rows_included(int known, int items, int skipped, int expected)
    {
        var list = new GitHubList(Enumerable.Range(1, items).Select(n => new GitHubItem(n, "t", "u", DateTimeOffset.UnixEpoch, [])).ToList(), skipped);

        list.TotalGiven(known).ShouldBe(expected);
    }

    [Fact]
    public void SameAs_compares_the_lists_by_content()
    {
        RepoActivity Make(string title) => new(Repo, "acme", 1, 0,
            [new GitHubItem(1, title, "u", DateTimeOffset.UnixEpoch, [new GitHubLabel("bug", "f00")])], []);

        Make("a").SameAs(Make("a")).ShouldBeTrue();
        Make("a").SameAs(Make("b")).ShouldBeFalse();
    }

    private static GitHubItem Pr(string? branch = "feature", string? author = "amy", string label = "bug") =>
        new(1, "t", "u", DateTimeOffset.UnixEpoch, [new GitHubLabel(label, "f00")], branch, author);

    private static RepoActivity Activity(string account = "acme", int issues = 1, int pullRequests = 1, GitHubItem? pr = null, GitHubRepo? repo = null) =>
        new(repo ?? Repo, account, issues, pullRequests, [], [pr ?? Pr()]);

    [Theory]
    [MemberData(nameof(Differences))]
    public void SameAs_sees_every_difference(RepoActivity other)
    {
        Activity().SameAs(other).ShouldBeFalse();
        Activity().SameAs(Activity()).ShouldBeTrue();
    }

    public static TheoryData<RepoActivity> Differences => new()
    {
        Activity(account: "other"),
        Activity(issues: 2),
        Activity(pullRequests: 2),
        Activity(repo: new GitHubRepo("acme", "other")),
        Activity(pr: Pr(label: "feature")),
        Activity(pr: Pr(branch: "other")),
        Activity(pr: Pr(author: "bob")),
        Activity(pr: Pr(author: null)),
        new RepoActivity(Repo, "acme", 1, 1, [], []),
    };

    [Fact]
    public async Task A_cancelled_read_stops_at_the_account_it_cancelled_in()
    {
        using var stop = new CancellationTokenSource();
        var gh = new FakeGh(["a", "b", "c"], (_, _) =>
        {
            stop.Cancel();
            return null;
        });
        gh.Printed["a"] = gh.Printed["b"] = gh.Printed["c"] = NotFound;

        await Should.ThrowAsync<OperationCanceledException>(new GitHubReader(gh).ReadAsync(new GitHubRepo("other", "tool"), gh.Accounts, stop.Token));

        gh.Asked.ShouldBe(["a"]);
    }

    [Fact]
    public async Task A_read_cancelled_in_the_owners_account_asks_no_other()
    {
        using var stop = new CancellationTokenSource();
        var gh = new FakeGh(["acme", "b"], (_, _) =>
        {
            stop.Cancel();
            return null;
        });

        await Should.ThrowAsync<OperationCanceledException>(new GitHubReader(gh).ReadAsync(Repo, gh.Accounts, stop.Token));

        gh.Asked.ShouldBe(["acme"]);
    }

    /// <summary>What <c>gh pr view --json</c> prints of a pull request, with <paramref name="fields"/> in place of the usual ones of the same name.</summary>
    private static string PullRequestJson(params (string Name, string Json)[] fields)
    {
        var all = new Dictionary<string, string>
        {
            ["number"] = "72", ["title"] = "\"Fix the retry\"", ["state"] = "\"OPEN\"", ["isDraft"] = "false", ["mergeable"] = "\"MERGEABLE\"",
            ["reviewDecision"] = "\"\"", ["statusCheckRollup"] = "[]", ["headRefName"] = "\"feature/retry\"", ["baseRefName"] = "\"main\"",
            ["updatedAt"] = "\"2026-11-01T10:00:00Z\"",
        };
        foreach (var (name, json) in fields)
        {
            all[name] = json;
        }

        return "{" + string.Join(",", all.Select(f => $"\"{f.Key}\":{f.Value}")) + "}";
    }

    private static Task<PullRequestState?> PullRequest(string? output, ILogger<GitHubReader>? log = null) =>
        new GitHubReader(new FakeGh([], (_, _) => output), log).PullRequestAsync(Repo, "amy", 72, CancellationToken.None);

    /// <summary>What GitHub lists of a pull request whose build failed, and passed when it ran again.</summary>
    private const string EveryRun = """
        [{"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"FAILURE"},
         {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"}]
        """;

    /// <summary>The checks of pull request 72, GitHub listing <see cref="EveryRun"/> of it and <c>gh pr checks</c> answering with <paramref name="checks"/>.</summary>
    private static async Task<IReadOnlyList<PullRequestCheck>> Checks(GhAnswer checks, ILogger<GitHubReader>? log = null)
    {
        var gh = new FakeGh([], (_, _) => PullRequestJson(("statusCheckRollup", EveryRun))) { Checks = checks };
        return (await new GitHubReader(gh, log).PullRequestAsync(Repo, "amy", 72, CancellationToken.None)).ShouldNotBeNull().Checks;
    }

    [Fact]
    public async Task A_pull_request_is_read_as_that_account_with_its_checks()
    {
        // #488: "is PR 72 green, and can it be merged?"
        var gh = new FakeGh([], (_, _) => PullRequestJson(("isDraft", "true"), ("mergeable", "\"CONFLICTING\""), ("reviewDecision", "\"CHANGES_REQUESTED\""),
            ("statusCheckRollup", EveryRun)))
        {
            Checks = new GhAnswer("""[{"bucket":"pass","name":"build"},{"bucket":"fail","name":"deploy/preview"}]"""),
        };

        var pullRequest = (await new GitHubReader(gh).PullRequestAsync(Repo, "amy", 72, CancellationToken.None)).ShouldNotBeNull();

        gh.Asked.ShouldBe(["amy", "amy"]);
        gh.Commands.Count.ShouldBe(2);
        gh.Commands[0].ShouldBe(["pr", "view", "72", "--repo", "acme/tool", "--json",
            "number,title,state,isDraft,mergeable,reviewDecision,statusCheckRollup,headRefName,baseRefName,updatedAt"]);
        gh.Commands[1].ShouldBe(["pr", "checks", "72", "--repo", "acme/tool", "--json", "name,bucket"]);
        gh.ListCommands.ShouldBeEmpty("single reads, with a single read's time");
        pullRequest.Checks.ShouldBe([new PullRequestCheck("build", CheckOutcome.Passed), new PullRequestCheck("deploy/preview", CheckOutcome.Failing)]);
        (pullRequest with { Checks = [] }).ShouldBe(new PullRequestState(72, "Fix the retry", "open", IsDraft: true, "conflicting", "changes requested", [],
            "feature/retry", "main", new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task A_check_that_ran_again_counts_by_its_last_run_alone()
    {
        // Review of #488: a run that failed or was cancelled stays in GitHub's list beside the one that passed since, and was told as failing.
        (await Checks(new GhAnswer("""[{"bucket":"pass","name":"build"}]"""))).ShouldBe([new PullRequestCheck("build", CheckOutcome.Passed)]);
    }

    [Fact]
    public async Task The_checks_are_read_whatever_code_gh_exits_with()
    {
        // gh can say by its exit code that checks fail (1) or are pending (8): the list it printed is an answer all the same. gh 2.89 does so
        // without --json only, and gives 0 with it.
        var log = new Lines();

        (await Checks(new GhAnswer(null, FailureOutput: """[{"bucket":"fail","name":"lint"},{"bucket":"pending","name":"build"}]""", ErrorOutput: ""), log))
            .ShouldBe([new PullRequestCheck("lint", CheckOutcome.Failing), new PullRequestCheck("build", CheckOutcome.Running)]);

        log.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_checks_reported_is_none_and_no_read_that_failed()
    {
        var log = new Lines();

        (await Checks(new GhAnswer(null, FailureOutput: "", ErrorOutput: "no checks reported on the 'feature/retry' branch\n"), log)).ShouldBeEmpty();
        (await Checks(new GhAnswer("[]"), log)).ShouldBeEmpty();

        log.Warnings.ShouldBeEmpty();
    }

    public static TheoryData<GhAnswer> ChecksThatCannotBeRead =>
    [
        new GhAnswer(null, FailureOutput: "", ErrorOutput: "unknown flag: --json\n\nUsage:  gh pr checks [<number> | <url> | <branch>] [flags]\n"), // a gh from before May 2024
        new GhAnswer(null, TimedOut: true),
        new GhAnswer(null),
        new GhAnswer("not json at all"),
        new GhAnswer("""{"message":"Bad credentials"}"""),
        new GhAnswer("""[{"title":"build"},7]"""),
    ];

    [Theory]
    [MemberData(nameof(ChecksThatCannotBeRead))]
    public async Task Checks_that_cannot_be_read_are_those_of_GitHubs_own_list(GhAnswer answer)
    {
        var log = new Lines();

        (await Checks(answer, log)).ShouldBe([new PullRequestCheck("build", CheckOutcome.Failing), new PullRequestCheck("build", CheckOutcome.Passed)],
            "the pull request is still told, with every run there was");

        log.Warnings.ShouldHaveSingleItem().ShouldStartWith(answer.TimedOut ? "Warning: Reading a pull request's checks ran out of its time" : "Warning: Reading a pull request's checks failed");
    }

    [Theory]
    [InlineData("\"pass\"", CheckOutcome.Passed)]
    [InlineData("\"fail\"", CheckOutcome.Failing)]
    [InlineData("\"cancel\"", CheckOutcome.Failing)]
    [InlineData("\"pending\"", CheckOutcome.Running)]
    [InlineData("\"skipping\"", CheckOutcome.Skipped)]
    [InlineData("\"something_new\"", CheckOutcome.Running)]
    [InlineData("null", CheckOutcome.Running)]
    public async Task A_check_counts_by_the_bucket_gh_puts_it_in(string bucket, CheckOutcome outcome) =>
        (await Checks(new GhAnswer($$"""[{"name":"","bucket":"fail"},{"bucket":{{bucket}},"name":"build"}]"""))).ShouldBe([new PullRequestCheck("build", outcome)]);

    [Fact]
    public async Task The_checks_are_asked_for_beside_the_pull_request_not_after_it()
    {
        // Each may take gh's 20 seconds, and a brain whose tool is silent for 90 is stopped.
        var gh = new WaitsForTheChecks(PullRequestJson());

        var pullRequest = await new GitHubReader(gh).PullRequestAsync(Repo, "amy", 72, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        pullRequest.ShouldNotBeNull().Checks.ShouldBe([new PullRequestCheck("build", CheckOutcome.Passed)]);
    }

    /// <summary>A gh that gives the pull request only once it was asked for the checks too.</summary>
    private sealed class WaitsForTheChecks(string pullRequest) : IGhCli
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct) => throw new NotSupportedException();

        public async Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            if (arguments is ["pr", "checks", ..])
            {
                _asked.SetResult();
                return new GhAnswer("""[{"bucket":"pass","name":"build"}]""");
            }

            await _asked.Task;
            return new GhAnswer(pullRequest);
        }
    }

    [Fact]
    public async Task Without_an_answer_about_the_checks_both_shapes_in_GitHubs_list_are_read()
    {
        var checks = """
            [{"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
             {"__typename":"CheckRun","name":"lint","workflowName":"CI","status":"COMPLETED","conclusion":"NEUTRAL"},
             {"__typename":"StatusContext","context":"deploy/preview","state":"FAILURE","targetUrl":"https://ci.example.com/1"}]
            """;

        (await PullRequest(PullRequestJson(("statusCheckRollup", checks)))).ShouldNotBeNull().Checks.ShouldBe([new PullRequestCheck("build", CheckOutcome.Passed),
            new PullRequestCheck("lint", CheckOutcome.Passed), new PullRequestCheck("deploy/preview", CheckOutcome.Failing)]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task A_merged_pull_request_without_checks_has_none(string checks)
    {
        var pullRequest = (await PullRequest(PullRequestJson(("state", "\"MERGED\""), ("mergeable", "\"UNKNOWN\""), ("reviewDecision", "\"APPROVED\""), ("statusCheckRollup", checks)))).ShouldNotBeNull();

        pullRequest.State.ShouldBe("merged");
        pullRequest.IsDraft.ShouldBeFalse();
        pullRequest.Checks.ShouldBeEmpty();
        pullRequest.Mergeable.ShouldBeNull("GitHub has not worked it out");
        pullRequest.Review.ShouldBe("approved");
    }

    [Theory]
    [InlineData("OPEN", "MERGEABLE", "REVIEW_REQUIRED", "open", "mergeable", "review required")]
    [InlineData("CLOSED", "UNKNOWN", "", "closed", null, null)]
    [InlineData("OPEN", "SOMETHING_NEW", "SOMETHING_NEW", "open", null, null)]
    public async Task GitHubs_words_for_a_pull_request_are_said_plainly(string state, string mergeable, string review, string saidState, string? saidMergeable, string? saidReview)
    {
        var pullRequest = (await PullRequest(PullRequestJson(("state", $"\"{state}\""), ("mergeable", $"\"{mergeable}\""), ("reviewDecision", $"\"{review}\"")))).ShouldNotBeNull();

        (pullRequest.State, pullRequest.Mergeable, pullRequest.Review).ShouldBe((saidState, saidMergeable, saidReview));
    }

    [Theory]
    [InlineData("COMPLETED", "SUCCESS", CheckOutcome.Passed)]
    [InlineData("COMPLETED", "NEUTRAL", CheckOutcome.Passed)]
    [InlineData("COMPLETED", "SKIPPED", CheckOutcome.Skipped)]
    [InlineData("COMPLETED", "FAILURE", CheckOutcome.Failing)]
    [InlineData("COMPLETED", "TIMED_OUT", CheckOutcome.Failing)]
    [InlineData("COMPLETED", "CANCELLED", CheckOutcome.Failing)]
    [InlineData("COMPLETED", "ACTION_REQUIRED", CheckOutcome.Failing)]
    [InlineData("IN_PROGRESS", "", CheckOutcome.Running)]
    [InlineData("QUEUED", "", CheckOutcome.Running)]
    public async Task A_check_run_counts_by_its_conclusion_once_it_is_done(string status, string conclusion, CheckOutcome outcome)
    {
        var checks = $$"""[{"name":"build","status":"{{status}}","conclusion":"{{conclusion}}"}]""";

        (await PullRequest(PullRequestJson(("statusCheckRollup", checks)))).ShouldNotBeNull().Checks.ShouldBe([new PullRequestCheck("build", outcome)]);
    }

    [Theory]
    [InlineData("SUCCESS", CheckOutcome.Passed)]
    [InlineData("PENDING", CheckOutcome.Running)]
    [InlineData("EXPECTED", CheckOutcome.Running)]
    [InlineData("FAILURE", CheckOutcome.Failing)]
    [InlineData("ERROR", CheckOutcome.Failing)]
    public async Task A_status_counts_by_its_state(string state, CheckOutcome outcome)
    {
        var checks = $$"""[{"context":"deploy/preview","state":"{{state}}"}]""";

        (await PullRequest(PullRequestJson(("statusCheckRollup", checks)))).ShouldNotBeNull().Checks.ShouldBe([new PullRequestCheck("deploy/preview", outcome)]);
    }

    [Fact]
    public async Task A_check_without_a_name_is_left_out()
    {
        var checks = """[{"status":"COMPLETED","conclusion":"FAILURE"},7,null,{"name":"build","status":"COMPLETED","conclusion":"SUCCESS"}]""";

        (await PullRequest(PullRequestJson(("statusCheckRollup", checks)))).ShouldNotBeNull().Checks.ShouldBe([new PullRequestCheck("build", CheckOutcome.Passed)]);
    }

    [Fact]
    public async Task A_pull_request_with_only_the_fields_that_matter_is_still_read()
    {
        var pullRequest = (await PullRequest("""{"number":72,"title":null,"state":"OPEN","updatedAt":"last tuesday"}""")).ShouldNotBeNull();

        (pullRequest with { Checks = [] }).ShouldBe(new PullRequestState(72, "", "open", false, null, null, [], null, null, null));
        pullRequest.Checks.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"title":"Fix the retry","state":"OPEN"}""")]
    [InlineData("""{"number":"72","title":"Fix the retry","state":"OPEN"}""")]
    [InlineData("""{"number":72,"title":"Fix the retry"}""")]
    [InlineData("""{"number":72,"title":"Fix the retry","state":"SOMETHING_NEW"}""")]
    public async Task A_pull_request_that_cannot_be_read_is_none_and_logged_without_names(string output)
    {
        var log = new Lines();

        (await PullRequest(output, log)).ShouldBeNull();

        log.Warnings.ShouldBe(["Warning: A pull request was not in the format expected"]);
    }

    [Fact]
    public async Task A_pull_request_gh_gives_nothing_of_is_none_and_logged_unless_the_caller_cancelled()
    {
        var log = new Lines();
        (await PullRequest(null, log)).ShouldBeNull();
        log.Warnings.ShouldBe(["Warning: Reading a pull request failed"]);

        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        (await new GitHubReader(new FakeGh([], (_, _) => null), log).PullRequestAsync(Repo, "amy", 72, stop.Token)).ShouldBeNull();
        log.Warnings.Count.ShouldBe(1, "a read the caller cancelled is no failure");
    }

    private static string IssueNode(int number, string title, string labels = "") =>
        "{\"number\":" + number + ",\"title\":\"" + title + "\",\"url\":\"https://github.com/acme/tool/issues/" + number
        + "\",\"updatedAt\":\"2026-11-01T10:00:00Z\",\"labels\":{\"nodes\":[" + labels + "]}}";
}
