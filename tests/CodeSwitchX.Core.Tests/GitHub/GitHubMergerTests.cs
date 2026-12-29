using CodeSwitchX.Core.GitHub;

namespace CodeSwitchX.Core.Tests.GitHub;

public class GitHubMergerTests
{
    private static readonly GitHubRepo Repo = new("acme", "tool");

    /// <summary>Each run takes the next of <paramref name="answers"/>; the last one is given again.</summary>
    private sealed class FakeGh(params GhAnswer[] answers) : IGhCli
    {
        public List<(string Login, IReadOnlyList<string> Arguments)> Runs { get; } = [];

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => Task.FromResult(GhAccounts.Of(["me"]));

        public Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Runs.Add((login, arguments));
            return Task.FromResult(answers[Math.Min(Runs.Count, answers.Length) - 1]);
        }

        /// <summary>Those of <see cref="Runs"/> with a single read's short time.</summary>
        public List<IReadOnlyList<string>> Reads { get; } = [];

        public Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Reads.Add(arguments);
            return ListAsAsync(login, arguments, ct);
        }
    }

    [Fact]
    public async Task It_merges_with_a_merge_commit_as_the_reading_account_and_keeps_the_branch()
    {
        var gh = new FakeGh(new GhAnswer(string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", null, false, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(true));
        gh.Runs.ShouldHaveSingleItem().Login.ShouldBe("reader");
        gh.Runs[0].Arguments.ShouldBe(["pr", "merge", "405", "-R", "acme/tool", "--merge"]);
    }

    [Fact]
    public async Task It_merges_only_the_head_the_panel_read()
    {
        var gh = new FakeGh(new GhAnswer(string.Empty));

        await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", "abc123", false, CancellationToken.None);

        gh.Runs[0].Arguments.ShouldBe(["pr", "merge", "405", "-R", "acme/tool", "--merge", "--match-head-commit", "abc123"]);
    }

    [Fact]
    public async Task A_branch_that_moved_since_the_read_is_refused_and_says_so()
    {
        var gh = new FakeGh(new GhAnswer(null, ErrorOutput: "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", "abc123", false, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "it changed since the panel read it. Look at it, then merge again.", Moved: true));
    }

    [Fact]
    public async Task A_base_branch_that_moved_is_no_moved_head()
    {
        var gh = new FakeGh(new GhAnswer(null, ErrorOutput: "GraphQL: Base branch was modified. Review and try the merge again. (mergePullRequest)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", "abc123", false, CancellationToken.None);

        outcome.Moved.ShouldBeFalse();
        outcome.Text.ShouldBe("GraphQL: Base branch was modified. Review and try the merge again. (mergePullRequest)");
    }

    [Theory]
    // what gh prints without a terminal: its strategy warning when it queues, and its warning for one queued before
    [InlineData("! The merge strategy for main is set by the merge queue\n")]
    [InlineData("! Pull request acme/tool#405 is already queued to merge\n")]
    public async Task A_merge_GitHub_only_queued_is_no_merge(string printed)
    {
        var gh = new FakeGh(new GhAnswer(string.Empty, ErrorOutput: printed));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", null, false, CancellationToken.None);

        outcome.Queued.ShouldBeTrue();
        outcome.Merged.ShouldBeFalse();
        outcome.Text.ShouldBe(printed.Contains("already", StringComparison.Ordinal) ? "is already in the merge queue." : "will be added to the merge queue.");
    }

    [Fact]
    public async Task On_a_queue_repository_the_strategy_warning_is_no_reason()
    {
        var gh = new FakeGh(new GhAnswer(null, ErrorOutput: "! The merge strategy for main is set by the merge queue\nGraphQL: Resource not accessible by integration (enqueuePullRequest)\n"));

        (await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None)).Text.ShouldBe("GraphQL: Resource not accessible by integration (enqueuePullRequest)");
    }

    [Fact]
    public async Task A_refusal_gives_GitHubs_reason_in_short()
    {
        var gh = new FakeGh(new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#399 is not mergeable: the merge commit cannot be cleanly created.\nTo have the pull request merged after all the requirements have been met, add the `--auto` flag.\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 399, "develop", null, false, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "it has conflicts with develop."));
    }

    [Fact]
    public async Task One_merged_already_counts_as_merged()
    {
        var gh = new FakeGh(new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#9 was already merged\n"));

        (await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None)).ShouldBe(new MergeOutcome(true, AlreadyMerged: true));
    }

    [Fact]
    public async Task An_empty_stderr_does_not_hide_the_reason_on_stdout()
    {
        var gh = new FakeGh(new GhAnswer(null, FailureOutput: "X Pull request acme/tool#9 is not mergeable: the base branch policy prohibits the merge.\n", ErrorOutput: string.Empty));

        (await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None)).Text.ShouldBe("the base branch policy prohibits the merge.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_merged_already_is_no_merge_of_this_run_though_gh_ends_well(bool draft)
    {
        // What gh 2.89 does without a terminal, seen on a real merged pull request (#528): it exits 0 and only warns on stderr.
        var merged = new GhAnswer(string.Empty, ErrorOutput: "! Pull request acme/tool#9 was already merged\n");
        var gh = draft ? new FakeGh(Stands("MERGED", head: "pushed-since"), merged) : new FakeGh(merged);

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", "abc123", draft, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(true, AlreadyMerged: true));
    }

    [Fact]
    public async Task A_run_out_of_time_says_to_look_on_GitHub()
    {
        var gh = new FakeGh(new GhAnswer(null, TimedOut: true));

        (await new GitHubMerger(gh).MergeAsync(Repo, "reader", 1, "main", null, false, CancellationToken.None)).Text.ShouldContain("Check the pull request on GitHub");
    }

    [Theory]
    // GitHub's answer when its own server fails, with a time and a request id nobody here reports (#469); gh prints it to either stream
    [InlineData(true, "abc123", "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z. Please include `0A00:00B000:0000C:0000D:00000000` when reporting this issue.\n")]
    [InlineData(false, null, "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z. Please include `0A00:00B000:0000C:0000D:00000000` when reporting this issue.\n")]
    [InlineData(true, null, "graphql: something went wrong while executing your query\n")]
    public async Task A_failure_on_GitHubs_side_may_have_merged_and_says_to_try_again(bool onStderr, string? headSha, string printed)
    {
        var gh = new FakeGh(onStderr ? new GhAnswer(null, ErrorOutput: printed) : new GhAnswer(null, FailureOutput: printed, ErrorOutput: string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 236, "main", headSha, false, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "GitHub had a problem on its side. If the pull request is still listed, merge again.", Unknown: true));
    }

    [Fact]
    public async Task What_GitHub_says_of_the_pull_request_counts_before_a_failure_on_its_side()
    {
        const string Failed = "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z.\n";
        var merged = new FakeGh(new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#9 was already merged\n" + Failed));
        var moved = new FakeGh(new GhAnswer(null, ErrorOutput: "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)\n" + Failed));

        (await new GitHubMerger(merged).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None)).ShouldBe(new MergeOutcome(true, AlreadyMerged: true));
        (await new GitHubMerger(moved).MergeAsync(Repo, "reader", 9, "main", "abc123", false, CancellationToken.None)).Moved.ShouldBeTrue();
    }

    /// <summary>What the read before a draft is marked ready gives (#528): where the pull request stands, and at which head.</summary>
    private static GhAnswer Stands(string state, string head = "abc123") => new($$"""{"headRefOid":"{{head}}","state":"{{state}}"}""" + "\n");

    [Fact]
    public async Task A_draft_is_marked_ready_as_the_reading_account_and_then_merged()
    {
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", null, true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(true, MadeReady: true));
        gh.Runs.Select(r => r.Login).ShouldBe(["reader", "reader", "reader"]);
        gh.Runs[0].Arguments.ShouldBe(["pr", "view", "405", "-R", "acme/tool", "--json", "headRefOid,state"]);
        gh.Runs[1].Arguments.ShouldBe(["pr", "ready", "405", "-R", "acme/tool"]);
        gh.Runs[2].Arguments.ShouldBe(["pr", "merge", "405", "-R", "acme/tool", "--merge"]);
    }

    [Fact]
    public async Task A_draft_whose_merge_is_refused_stays_ready_and_says_so()
    {
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(string.Empty), new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#9 is not mergeable: the merge commit cannot be cleanly created.\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "it has conflicts with main.", MadeReady: true));
    }

    [Fact]
    public async Task A_draft_that_cannot_be_marked_ready_is_not_merged_and_says_why()
    {
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(null, ErrorOutput: "GraphQL: Resource not accessible by integration (markPullRequestReadyForReview)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready"]);
        outcome.ShouldBe(new MergeOutcome(false,
            "it is a draft, and marking it ready failed: GraphQL: Resource not accessible by integration (markPullRequestReadyForReview)"));
    }

    [Fact]
    public async Task A_draft_that_cannot_be_marked_ready_without_a_word_from_gh_asks_whether_gh_is_signed_in()
    {
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(null, FailureOutput: string.Empty, ErrorOutput: string.Empty));

        (await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None))
            .ShouldBe(new MergeOutcome(false, "it is a draft, and marking it ready failed: is gh signed in?"));
    }

    [Fact]
    public async Task Marking_a_draft_ready_that_runs_out_of_time_merges_nothing()
    {
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(null, TimedOut: true));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready"]);
        outcome.ShouldBe(new MergeOutcome(false, "it is a draft, and gh took too long to mark it ready. Check the pull request on GitHub."));
        outcome.Unknown.ShouldBeFalse("no merge was sent: only the mark is in doubt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // gh's own words on stdout
    public async Task A_draft_merged_elsewhere_whose_state_could_not_be_read_is_still_sent_to_merge_which_says_so(bool onStderr)
    {
        var gh = new FakeGh(new GhAnswer(null), onStderr ? new GhAnswer(null, ErrorOutput: ReadyOnClosed) : new GhAnswer(null, FailureOutput: ReadyOnClosed, ErrorOutput: string.Empty),
            new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#9 was already merged\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready", "merge"]);
        outcome.ShouldBe(new MergeOutcome(true, AlreadyMerged: true));
    }

    /// <summary>What <c>gh pr ready</c> prints of a pull request that is closed or merged.</summary>
    private const string ReadyOnClosed = "X Pull request acme/tool#9 is closed. Only draft pull requests can be marked as \"ready for review\"\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_closed_draft_the_merge_refuses_as_a_draft_gives_the_reason_it_could_not_be_marked_ready(bool onStderr)
    {
        // "Merge again, and it is marked ready first" promises what was just refused (review of #528).
        var gh = new FakeGh(new GhAnswer(null), onStderr ? new GhAnswer(null, ErrorOutput: ReadyOnClosed) : new GhAnswer(null, FailureOutput: ReadyOnClosed, ErrorOutput: string.Empty),
            new GhAnswer(null, ErrorOutput: "GraphQL: Pull Request is still a draft (mergePullRequest)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "Pull request acme/tool#9 is closed. Only draft pull requests can be marked as \"ready for review\"", Draft: true));
    }

    [Theory]
    [InlineData("MERGED")]
    [InlineData("merged")]
    public async Task A_draft_that_is_no_longer_open_goes_straight_to_the_merge_whose_answer_says_what_it_is(string state)
    {
        // A chat pushed to it, marked it ready and merged it: its head moved too, and "it changed" would be the wrong word for it (review of #528).
        var gh = new FakeGh(Stands(state, head: "pushed-since"), new GhAnswer(null, ErrorOutput: "X Pull request acme/tool#9 was already merged\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", "abc123", true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "merge"]);
        outcome.ShouldBe(new MergeOutcome(true, AlreadyMerged: true));
    }

    [Fact]
    public async Task A_closed_draft_that_the_merge_refuses_as_a_draft_is_not_promised_the_ready_step()
    {
        // Closed, it cannot be marked ready: "merge again, and it is marked ready first" would be untrue. The list is read again, and the row leaves.
        var gh = new FakeGh(Stands("CLOSED", head: "abc123"), new GhAnswer(null, ErrorOutput: "GraphQL: Pull Request is still a draft (mergePullRequest)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", "abc123", true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "merge"], "nothing is marked ready that is closed");
        outcome.ShouldBe(new MergeOutcome(false, "it was closed on GitHub.", Draft: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failure_on_GitHubs_side_while_marking_a_draft_ready_merges_nothing_and_names_no_request_id(bool onStderr)
    {
        const string Failed = "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z. Please include `0A00:00B000:0000C:0000D:00000000` when reporting this issue.\n";
        var gh = new FakeGh(Stands("OPEN"), onStderr ? new GhAnswer(null, ErrorOutput: Failed) : new GhAnswer(null, FailureOutput: Failed, ErrorOutput: string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", "abc123", true, CancellationToken.None);

        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready"]);
        outcome.ShouldBe(new MergeOutcome(false, "it is a draft, and GitHub had a problem on its side while marking it ready. Merge again."));
    }

    [Fact]
    public async Task One_that_is_no_draft_is_not_marked_ready()
    {
        var gh = new FakeGh(new GhAnswer(string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None);

        gh.Runs.ShouldHaveSingleItem().Arguments[1].ShouldBe("merge");
        outcome.MadeReady.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_turned_into_a_draft_since_the_read_is_refused_as_a_draft(bool onStderr)
    {
        const string Refusal = "GraphQL: Pull Request is still a draft (mergePullRequest)\n";
        var gh = new FakeGh(onStderr ? new GhAnswer(null, ErrorOutput: Refusal) : new GhAnswer(null, FailureOutput: Refusal, ErrorOutput: string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, false, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "it is a draft now. Merge again, and it is marked ready first.", Draft: true));
    }

    [Fact]
    public async Task A_draft_marked_ready_that_GitHub_still_refuses_as_a_draft_says_neither_that_it_is_ready_nor_that_it_will_be()
    {
        // GitHub has not caught up with its own answer: "it is marked ready first" was just done, and "ready now" is not what it says (review of #528).
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(string.Empty), new GhAnswer(null, ErrorOutput: "GraphQL: Pull Request is still a draft (mergePullRequest)\n"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", null, true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "GitHub still has it as a draft. Merge again in a moment.", Draft: true));
    }

    [Fact]
    public async Task A_draft_whose_branch_moved_since_the_read_is_neither_marked_ready_nor_merged()
    {
        // Marking it ready at a commit nobody looked at may call reviewers and start checks for nothing (review of #528).
        var gh = new FakeGh(Stands("OPEN", head: "pushed-since"));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", "abc123", true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(false, "it changed since the panel read it. Look at it, then merge again.", Moved: true));
        var run = gh.Runs.ShouldHaveSingleItem();
        run.Login.ShouldBe("reader");
        run.Arguments.ShouldBe(["pr", "view", "405", "-R", "acme/tool", "--json", "headRefOid,state"]);
        gh.Reads.Count.ShouldBe(1, "a single read, with a single read's time");
    }

    public static TheoryData<GhAnswer> HeadsThatAreNoReasonToStop =>
    [
        Stands("OPEN"), // where the panel read it
        new GhAnswer("{\"headRefOid\":\"abc123\"}"),
        new GhAnswer("{\"headRefOid\":\"abc123\",\"state\":7}"),
        new GhAnswer(null, ErrorOutput: "GraphQL: Could not resolve to a PullRequest\n"),
        new GhAnswer(null, TimedOut: true),
        new GhAnswer("not json at all"),
        new GhAnswer("[]"),
        new GhAnswer("{}"),
        new GhAnswer("{\"headRefOid\":7,\"state\":\"OPEN\"}"),
    ];

    [Theory]
    [MemberData(nameof(HeadsThatAreNoReasonToStop))]
    public async Task A_draft_that_did_not_move_or_whose_head_cannot_be_read_is_marked_ready_and_merged(GhAnswer head)
    {
        var gh = new FakeGh(head, new GhAnswer(string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 405, "main", "abc123", true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(true, MadeReady: true));
        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready", "merge"]);
        gh.Reads.Count.ShouldBe(1, "marking it ready and the merge are writes, with the long time");
        gh.Runs[2].Arguments.ShouldBe(["pr", "merge", "405", "-R", "acme/tool", "--merge", "--match-head-commit", "abc123"], "the merge guards the head all the same");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task A_draft_whose_row_has_no_head_is_read_too_and_an_open_one_is_marked_ready_and_merged(string? headSha)
    {
        // Whether it is still open matters without a head as well (review of #528).
        var gh = new FakeGh(Stands("OPEN"), new GhAnswer(string.Empty));

        var outcome = await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", headSha, true, CancellationToken.None);

        outcome.ShouldBe(new MergeOutcome(true, MadeReady: true));
        gh.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready", "merge"]);
    }

    [Fact]
    public async Task One_that_is_no_draft_is_not_read_before_the_merge()
    {
        var gh = new FakeGh(new GhAnswer(string.Empty));

        await new GitHubMerger(gh).MergeAsync(Repo, "reader", 9, "main", "abc123", false, CancellationToken.None);

        gh.Reads.ShouldBeEmpty();
        gh.Runs.ShouldHaveSingleItem().Arguments[1].ShouldBe("merge");
    }

    [Theory]
    [InlineData("X Pull request acme/tool#9 is not mergeable: the base branch policy prohibits the merge.\n", "the base branch policy prohibits the merge.")]
    [InlineData("GraphQL: Resource not accessible by integration (mergePullRequest)\n", "GraphQL: Resource not accessible by integration (mergePullRequest)")]
    [InlineData("X some other failure\nhint: more\n", "some other failure")]
    [InlineData("", null)]
    public void Reason_is_GitHubs_in_short(string printed, string? reason) => GitHubMerger.Reason(printed, "main").ShouldBe(reason);
}
