using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>The panel's Merge button and strip (#408).</summary>
public partial class GitHubListViewModelTests
{
    private readonly FakeMergeGh _merge = new();

    private YardGitJobs MergingJobs() => new(new GitPuller(_git.RunAsync), new ImmediateDispatcher(), _time, NullLogger.Instance, new GitHubMerger(_merge));

    /// <summary>
    /// A panel opened from a line in <c>C:\app</c> on <paramref name="branch"/>, whose one open pull request, #9, comes from branch <c>b</c>
    /// and merges into <paramref name="into"/>; the repository's default branch is main.
    /// </summary>
    private async Task<GitHubPanelViewModel> OpenForMerge(string? branch = "b", string into = "main", bool fromFork = false, Func<bool>? working = null, YardGitJobs? jobs = null,
        string? head = null, int? changed = 0, Action? readGit = null, bool draft = false)
    {
        var (activity, pill) = await PillAsync();
        var pr = pill.Activity.NewestPullRequests.Single() with { BaseBranch = into, IsCrossRepository = fromFork, HeadSha = head, IsDraft = draft };
        var repo = pill.Activity with { DefaultBranch = "main", NewestPullRequests = [pr] };
        return new GitHubPanelViewModel(repo, GitHubItemKind.PullRequest, new GitHubReader(_gh), activity, Browsers(), _clipboard, new ImmediateDispatcher(), _time,
            NullLogger.Instance, _closedLists.Add, new PanelCheckout(@"C:\app", branch, working ?? (() => false), jobs ?? MergingJobs(), ChangedFiles: changed, ReadGit: readGit));
    }

    private static GitHubRow Row(GitHubPanelViewModel model) => model.PullRequests.Rows.Single();

    /// <summary>gh's list of one open pull request, #9 from branch b, at head <paramref name="head"/>.</summary>
    private static string PullRequestNine(string head, bool draft = false) =>
        PullRequestsOf(1).Replace("\"number\":1", "\"number\":9", StringComparison.Ordinal)
            .Replace("\"headRefName\":\"b1\"", $"\"headRefName\":\"b\",\"headRefOid\":\"{head}\",\"isDraft\":{(draft ? "true" : "false")}", StringComparison.Ordinal);

    [Fact]
    public async Task Merge_only_opens_the_strip_and_merges_nothing()
    {
        var model = await OpenForMerge();

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldNotBeNull().Row.ShouldBe(Row(model));
        _merge.Runs.ShouldBeEmpty();
        _git.Ran.ShouldBeEmpty();
    }

    [Fact]
    public async Task On_the_pull_requests_branch_the_strip_offers_merge_and_pull_first()
    {
        var model = await OpenForMerge("b");

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldBe(new MergeStrip(Row(model), "Merge #9 into main?", "This workspace is on its branch. Merge and pull switches it to main and pulls.", true, "Merge only", "main"));
    }

    [Theory]
    [InlineData("main", 3, "This workspace is on main with 3 changed files, so the pull is left out.")]
    [InlineData("b", 1, "This workspace is on its branch with 1 changed file, so the switch is left out.")]
    public async Task Changed_files_leave_the_pull_out_and_say_so(string branch, int changed, string line)
    {
        // The pull stops at uncommitted changes: the strip must not promise it (#429).
        var model = await OpenForMerge(branch, changed: changed);

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeFalse();
        strip.MergeText.ShouldBe("Merge only");
        strip.CheckoutLine.ShouldBe(line);
    }

    [Fact]
    public async Task Changed_files_unknown_to_git_leave_the_pull_offered()
    {
        var model = await OpenForMerge("main", changed: null);

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldNotBeNull().OffersPull.ShouldBeTrue("the pull checks for itself; nothing known is no reason to hold it back");
    }

    [Fact]
    public async Task A_line_that_gets_changed_files_takes_the_pull_out_of_the_open_strip()
    {
        var model = await OpenForMerge("main");
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldNotBeNull().OffersPull.ShouldBeTrue();

        model.FollowBranch("main", 2);

        var strip = model.MergeStrip.ShouldNotBeNull("the strip stays open, worked out again");
        strip.OffersPull.ShouldBeFalse();
        strip.CheckoutLine.ShouldBe("This workspace is on main with 2 changed files, so the pull is left out.");
    }

    [Fact]
    public async Task Opening_the_strip_reads_git_again_and_a_commit_made_meanwhile_brings_the_pull_back()
    {
        // The count is up to a git round old (#429): changes committed a moment ago still read as changed files.
        var reads = 0;
        var model = await OpenForMerge("main", changed: 3, readGit: () => reads++);

        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldNotBeNull().OffersPull.ShouldBeFalse();
        reads.ShouldBe(1);

        model.FollowBranch("main", 0);

        model.MergeStrip.ShouldNotBeNull().OffersPull.ShouldBeTrue();
        model.MergeStrip.CheckoutLine.ShouldBe("This workspace is on main. Merge and pull brings it up to date.");
    }

    [Fact]
    public async Task A_new_count_that_changes_nothing_in_the_strip_leaves_it_as_it_is()
    {
        var model = await OpenForMerge("other");
        model.OpenMergeCommand.Execute(Row(model));
        var strip = model.MergeStrip.ShouldNotBeNull();

        model.FollowBranch("other", 5);

        model.MergeStrip.ShouldBeSameAs(strip, "off the branch, the changed files do not come into it");
    }

    [Theory]
    [InlineData("other", "main", false, "This workspace stays on other.")]
    [InlineData("b", "main", true, "It comes from a fork. This workspace stays on b.")]
    public async Task Elsewhere_a_forks_branch_or_another_base_offer_merge_alone(string branch, string into, bool fromFork, string line)
    {
        var model = await OpenForMerge(branch, into, fromFork);

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeFalse();
        strip.MergeText.ShouldBe(into == "main" && !fromFork && branch == "b" ? "Merge only" : "Merge");
        strip.CheckoutLine.ShouldBe(line);
        strip.Question.ShouldBe($"Merge #9 into {into}?");
    }

    [Fact]
    public async Task A_working_chat_leaves_the_switch_out()
    {
        var model = await OpenForMerge("b", working: () => true);

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeFalse();
        strip.MergeText.ShouldBe("Merge only");
        strip.CheckoutLine.ShouldBe("A chat is working here, so the switch is left out.");
    }

    [Fact]
    public async Task Merge_and_pull_merges_as_the_reading_account_then_pulls_and_the_row_leaves()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        model.MergeStrip.ShouldBeNull();
        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9. app is on main, 3 new commits.");
        model.IsActionFailed.ShouldBeFalse();
        _merge.Runs.ShouldHaveSingleItem().Login.ShouldBe("me");
        _merge.Runs[0].Arguments.ShouldBe(["pr", "merge", "9", "-R", "acme/app", "--merge"]);
        model.PullRequests.Rows.ShouldBeEmpty();
        model.PullRequests.Count.ShouldBe(0);
        model.PullText.ShouldBe("Pull main");
    }

    [Fact]
    public async Task Merge_only_leaves_the_checkout_alone()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9.");
        _git.Ran.ShouldBeEmpty();
        model.PullText.ShouldBe("Switch to main and pull");
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_merge_GitHub_refuses_says_why_and_the_row_stays()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "X Pull request acme/app#9 is not mergeable: the merge commit cannot be cleanly created.\n");
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: it has conflicts with main.");
        model.IsActionFailed.ShouldBeTrue();
        _git.Ran.ShouldBeEmpty("nothing is pulled after a merge that did not happen");
        model.PullRequests.Rows.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_merge_whose_pull_is_refused_says_it_merged_but_did_not_switch()
    {
        _git.Status = " M a.txt\n";
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9, but didn't switch: 1 file has uncommitted changes.");
        model.IsActionFailed.ShouldBeTrue();
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task On_the_branch_it_merges_into_the_strip_offers_merge_and_pull_too()
    {
        var model = await OpenForMerge("main");

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldBe(new MergeStrip(Row(model), "Merge #9 into main?", "This workspace is on main. Merge and pull brings it up to date.", true, "Merge only", "main"));
    }

    [Fact]
    public async Task A_fork_merging_into_the_workspaces_branch_offers_merge_and_pull_too()
    {
        var model = await OpenForMerge("main", fromFork: true);

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeTrue("the merge lands on the branch the workspace is on, wherever it comes from");
        strip.CheckoutLine.ShouldBe("This workspace is on main. Merge and pull brings it up to date.");
    }

    [Fact]
    public async Task On_a_base_that_is_not_the_default_branch_merge_and_pull_pulls_that_branch()
    {
        // Pull requests that merge into develop, with the workspace on develop (#428): the merge alone would leave it behind.
        _git.Current = "develop";
        var model = await OpenForMerge("develop", into: "develop");

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeTrue();
        strip.MergeText.ShouldBe("Merge only");
        strip.CheckoutLine.ShouldBe("This workspace is on develop. Merge and pull brings it up to date.");

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        _merge.Runs.ShouldHaveSingleItem();
        _git.Ran.ShouldContain(r => r.Contains("origin/develop", StringComparison.Ordinal), "develop is pulled");
        _git.Ran.ShouldNotContain(r => r.Contains("main", StringComparison.Ordinal), "main is neither switched to nor pulled");
        model.PullText.ShouldBe("Switch to main and pull", "the workspace stays on develop");
    }

    [Fact]
    public async Task On_the_pull_requests_branch_with_another_base_merge_and_pull_switches_to_that_base()
    {
        // The pull goes to whatever branch the merge lands on (#428), as it went to the default one (#408).
        _git.Current = "b";
        var model = await OpenForMerge("b", into: "develop");

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldNotBeNull().OffersPull.ShouldBeTrue();
        model.MergeStrip.CheckoutLine.ShouldBe("This workspace is on its branch. Merge and pull switches it to develop and pulls.");

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        _git.Ran.ShouldContain(r => r.Contains("origin/develop", StringComparison.Ordinal));
        _git.Ran.ShouldNotContain(r => r.Contains("main", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_working_chat_on_the_branch_it_merges_into_leaves_the_pull_out()
    {
        var model = await OpenForMerge("main", working: () => true);

        model.OpenMergeCommand.Execute(Row(model));

        var strip = model.MergeStrip.ShouldNotBeNull();
        strip.OffersPull.ShouldBeFalse();
        strip.MergeText.ShouldBe("Merge only");
        strip.CheckoutLine.ShouldBe("A chat is working here, so the pull is left out.");
    }

    [Fact]
    public async Task Merge_and_pull_on_the_branch_it_merges_into_pulls_without_a_switch()
    {
        _git.Current = "main";
        var model = await OpenForMerge("main");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9. app is on main, 3 new commits.");
        model.IsActionFailed.ShouldBeFalse();
        _git.Ran.ShouldContain("merge --ff-only --quiet refs/remotes/origin/main");
        _git.Ran.ShouldNotContain(r => r.StartsWith("switch", StringComparison.Ordinal));
        model.PullText.ShouldBe("Pull main");
    }

    [Fact]
    public async Task A_merge_whose_pull_is_refused_on_the_branch_it_merges_into_says_it_did_not_pull()
    {
        _git.Current = "main";
        _git.Status = " M a.txt\n";
        var model = await OpenForMerge("main");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9, but didn't pull: 1 file has uncommitted changes.");
        model.IsActionFailed.ShouldBeTrue();
    }

    [Fact]
    public async Task One_merged_already_leaves_the_list_and_the_pull_follows()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "X Pull request acme/app#9 was already merged\n");
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("#9 was merged already. app is on main, 3 new commits.");
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_full_list_read_before_the_merge_does_not_bring_the_merged_row_back()
    {
        var model = await OpenForMerge("b");
        var load = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken);
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeOnlyCommand.Execute(null);
        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);

        _gh.PullRequestList.SetResult(PullRequestsOf(3).Replace("\"number\":3", "\"number\":9", StringComparison.Ordinal));
        await WithinAsync(load);

        model.PullRequests.Rows.Select(r => r.NumberText).ShouldBe(["#1", "#2"]);
        model.PullRequests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_branch_change_closes_an_open_strip()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.FollowBranch("b", 0);
        model.MergeStrip.ShouldNotBeNull("the same branch keeps it");
        model.FollowBranch("feature/y", 0);

        model.MergeStrip.ShouldBeNull("its choices were worked out from the branch the checkout left");
    }

    [Fact]
    public async Task A_merge_that_ran_out_of_time_still_ends_as_a_merge_job()
    {
        _merge.Answer = new GhAnswer(null, TimedOut: true);
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false));

        ended.ShouldHaveSingleItem().ChangedGitHub.ShouldBeTrue("the Yard reads GitHub again: it may have merged");
        ended[0].Merged.ShouldBeNull();
        ended[0].Reread.ShouldBeTrue("and so does the open panel (#469)");
    }

    [Fact]
    public async Task A_merge_GitHubs_server_failed_on_is_read_again_and_names_no_request_id()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z. Please include `0A00:00B000:0000C:0000D:00000000` when reporting this issue.\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 236, "main", null, () => false));

        ended.ShouldHaveSingleItem().ChangedGitHub.ShouldBeTrue("the Yard reads GitHub again: it may have merged (#469)");
        ended[0].Message.ShouldBe("Can't merge #236: GitHub had a problem on its side. If the pull request is still listed, merge again.");
        ended[0].Merged.ShouldBeNull();
        ended[0].Reread.ShouldBeTrue("the open panel reads its list again: \"still listed\" is said of that list");
    }

    [Theory]
    // either may have merged: GitHub's server failed on it (#469), or gh ran out of time
    [InlineData(false, "Can't merge #9: GitHub had a problem on its side. If the pull request is still listed, merge again.")]
    [InlineData(true, "Can't merge #9: gh took too long. Check the pull request on GitHub.")]
    public async Task A_merge_that_may_have_gone_through_reads_the_list_again_and_a_merged_row_leaves(bool timedOut, string line)
    {
        _merge.Answer = timedOut
            ? new GhAnswer(null, TimedOut: true)
            : new GhAnswer(null, ErrorOutput: "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z. Please include `0A00:00B000:0000C:0000D:00000000` when reporting this issue.\n");
        var model = await OpenForMerge("b");
        _ = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // the tab in front is read when the panel opens; its answer is held
        await Eventually(() => _gh.AskedCount("pr") == 1);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe(line);
        model.IsActionFailed.ShouldBeTrue();
        await Eventually(() => _gh.AskedCount("pr") == 2);
        model.PullRequests.IsRereading.ShouldBeTrue("Merge waits for the list");
        _gh.PullRequestList.SetResult("[]"); // it did go through: GitHub lists it no more
        await Eventually(() => !model.PullRequests.IsLoading);
        model.PullRequests.Rows.ShouldBeEmpty("merged after all, so the row leaves");
    }

    [Fact]
    public async Task A_list_that_cannot_be_read_again_keeps_the_row_and_the_line_and_merge_can_be_pressed_again()
    {
        // GitHub's server just failed (#469): the read that follows is the likeliest of all to fail too.
        const string Line = "Can't merge #9: GitHub had a problem on its side. If the pull request is still listed, merge again.";
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z.\n");
        var model = await OpenForMerge("b");
        _ = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // the tab in front is read when the panel opens; its answer is held
        await Eventually(() => _gh.AskedCount("pr") == 1);
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeOnlyCommand.Execute(null);
        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        await Eventually(() => _gh.AskedCount("pr") == 2);

        _gh.PullRequestList.SetResult(null); // gh gives no list

        await Eventually(() => !model.PullRequests.IsRereading && !model.PullRequests.IsLoading);
        model.PullRequests.LoadMessage.ShouldBe("Couldn't load the latest list. Showing what was last read.");
        Row(model).Item.Number.ShouldBe(9, "nothing says it merged: it stays listed");
        model.ActionMessage.ShouldBe(Line);
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldNotBeNull("Merge is not held back for good");
    }

    [Fact]
    public async Task A_merge_job_that_threw_may_have_merged_so_the_panel_reads_its_list_again()
    {
        _merge.Throws = new InvalidOperationException("boom");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false));

        ended.ShouldHaveSingleItem().Message.ShouldBe("#9 may or may not be merged: something went wrong. See the log and GitHub.");
        ended[0].ChangedGitHub.ShouldBeTrue();
        ended[0].Reread.ShouldBeTrue();
    }

    [Theory]
    // nobody knows whether there is anything to pull, so nothing is: the line says so, the row may leave the list all the same (#472)
    [InlineData(false, "Can't merge #9: GitHub had a problem on its side. If the pull request is still listed, merge again. Nothing was pulled.")]
    [InlineData(true, "Can't merge #9: gh took too long. Check the pull request on GitHub. Nothing was pulled.")]
    public async Task Merge_and_pull_that_may_have_merged_says_that_nothing_was_pulled(bool timedOut, string line)
    {
        _merge.Answer = timedOut
            ? new GhAnswer(null, TimedOut: true)
            : new GhAnswer(null, ErrorOutput: "GraphQL: Something went wrong while executing your query on 2026-12-11T21:56:05Z.\n");
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe(line);
        model.IsActionFailed.ShouldBeTrue();
        _git.Ran.ShouldBeEmpty("neither switched nor pulled");
    }

    [Fact]
    public async Task Merge_and_pull_whose_job_threw_before_the_pull_says_that_nothing_was_pulled()
    {
        _merge.Throws = new InvalidOperationException("boom");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", "main", () => false));

        ended.ShouldHaveSingleItem().Message.ShouldBe("#9 may or may not be merged: something went wrong. See the log and GitHub. Nothing was pulled.");
        _git.Ran.ShouldBeEmpty();
    }

    [Fact]
    public async Task Merge_and_pull_whose_job_threw_inside_the_pull_does_not_say_that_nothing_was_pulled()
    {
        // The merge went through and git then could not run: the switch or the pull may have happened, so the line claims nothing of them.
        var jobs = new YardGitJobs(new GitPuller((_, _, _, _) => throw new InvalidOperationException("no git")), new ImmediateDispatcher(), _time,
            NullLogger.Instance, new GitHubMerger(_merge));
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", "main", () => false));

        _merge.Runs.ShouldHaveSingleItem();
        ended.ShouldHaveSingleItem().Message.ShouldBe("#9 may or may not be merged: something went wrong. See the log and GitHub.");
    }

    [Theory]
    // a refusal is no unknown outcome: nothing merged, so no pull is missing
    [InlineData("X Pull request acme/app#9 is not mergeable: the merge commit cannot be cleanly created.\n")]
    [InlineData("GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)\n")]
    public async Task Merge_and_pull_that_GitHub_refused_says_nothing_of_a_pull(string refusal)
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: refusal);
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", "main", () => false, headSha: "old"));

        ended.ShouldHaveSingleItem().Message.ShouldStartWith("Can't merge #9: ");
        ended[0].Message.ShouldNotContain("pulled");
    }

    [Fact]
    public async Task A_refused_merge_changed_nothing_on_GitHub()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "X Pull request acme/app#9 is not mergeable: the merge commit cannot be cleanly created.\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false));

        ended.ShouldHaveSingleItem().ChangedGitHub.ShouldBeFalse("no read of GitHub for nothing");
    }

    [Fact]
    public async Task Merge_and_pull_does_not_leave_a_branch_with_commits_GitHub_has_not_got()
    {
        _git.Unpushed = 2;
        _git.Current = "b";
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9, but didn't switch: b has local commits that aren't on GitHub, so they are not in the merge.");
        _git.Ran.ShouldNotContain(r => r.StartsWith("switch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_merged_pull_request_beyond_the_rows_shown_still_lowers_the_count_once()
    {
        var model = await OpenForMerge("b");
        var before = model.PullRequests.Count;

        model.PullRequests.Drop(400);
        model.PullRequests.Drop(400);

        model.PullRequests.Count.ShouldBe(before - 1);
        model.PullRequests.Rows.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_merge_goes_for_the_head_the_row_was_read_at()
    {
        var model = await OpenForMerge("b", head: "abc123");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        _merge.Runs.ShouldHaveSingleItem().Arguments.ShouldBe(["pr", "merge", "9", "-R", "acme/app", "--merge", "--match-head-commit", "abc123"]);
    }

    [Fact]
    public async Task A_head_read_after_the_strip_opened_refuses_the_merge_here_and_merges_nothing()
    {
        var model = await OpenForMerge("b", head: "looked-at");
        model.OpenMergeCommand.Execute(Row(model));
        _gh.PullRequestList.SetResult(PullRequestNine("pushed-since"));
        await WithinAsync(model.PullRequests.LoadAsync(TestContext.Current.CancellationToken));

        model.MergeOnlyCommand.Execute(null);

        model.ActionMessage.ShouldBe("Can't merge #9: it changed since you opened Merge. Look at it, then merge again.");
        model.IsActionFailed.ShouldBeTrue();
        model.MergeStrip.ShouldBeNull();
        _merge.Runs.ShouldBeEmpty("a commit nobody looked at is not merged");
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeOnlyCommand.Execute(null);
        await Eventually(() => !model.IsBusy && _merge.Runs.Count == 1);
        _merge.Runs[0].Arguments.ShouldContain("pushed-since", "a strip opened again goes for the head it shows now");
    }

    [Fact]
    public async Task A_merge_GitHub_only_queued_keeps_the_row_and_pulls_nothing()
    {
        _merge.Answer = new GhAnswer(string.Empty, ErrorOutput: "! The merge strategy for main is set by the merge queue\n");
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("#9 will be added to the merge queue. Pull when GitHub has merged it.");
        model.IsActionFailed.ShouldBeFalse();
        model.PullRequests.Rows.Count.ShouldBe(1, "it is not merged yet");
        _git.Ran.ShouldBeEmpty("main does not have it yet");
    }

    [Fact]
    public async Task The_strip_of_a_draft_says_that_merging_marks_it_ready_first()
    {
        var model = await OpenForMerge("b", draft: true);

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldBe(new MergeStrip(Row(model), "Merge #9 into main?", "This workspace is on its branch. Merge and pull switches it to main and pulls.", true, "Merge only", "main",
            "It is a draft. Merging marks it ready for review first."));
    }

    [Fact]
    public async Task Merging_a_draft_marks_it_ready_and_then_merges_it()
    {
        var model = await OpenForMerge("b", draft: true);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9.");
        model.IsActionFailed.ShouldBeFalse();
        _merge.Runs.Select(r => r.Login).ShouldBe(["me", "me", "me"]);
        _merge.Runs[0].Arguments[1].ShouldBe("view", "where it stands now");
        _merge.Runs[1].Arguments.ShouldBe(["pr", "ready", "9", "-R", "acme/app"]);
        _merge.Runs[2].Arguments.ShouldBe(["pr", "merge", "9", "-R", "acme/app", "--merge"]);
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Merging_one_that_is_no_draft_marks_nothing_ready()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        _merge.Runs.ShouldHaveSingleItem().Arguments[1].ShouldBe("merge");
    }

    [Fact]
    public async Task A_draft_refused_after_it_was_marked_ready_says_so_and_the_list_is_read_again()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "X Pull request acme/app#9 is not mergeable: the merge commit cannot be cleanly created.\n");
        var model = await OpenForMerge("b", draft: true);
        _ = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // the tab in front is read when the panel opens; its answer is held
        await Eventually(() => _gh.AskedCount("pr") == 1);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: it has conflicts with main. It is marked ready now.");
        model.IsActionFailed.ShouldBeTrue();
        await Eventually(() => _gh.AskedCount("pr") == 2);
        _gh.PullRequestList.SetResult(PullRequestNine("new"));
        await Eventually(() => !model.PullRequests.IsLoading);
        Row(model).Item.IsDraft.ShouldBeFalse("the mark leaves the row");
    }

    [Fact]
    public async Task A_draft_that_could_not_be_marked_ready_is_not_merged_and_GitHub_is_read_again()
    {
        _merge.ReadyAnswer = new GhAnswer(null, ErrorOutput: "GraphQL: Resource not accessible by integration (markPullRequestReadyForReview)\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", "main", () => false, markReady: true));

        var outcome = ended.ShouldHaveSingleItem();
        outcome.Message.ShouldBe("Can't merge #9: it is a draft, and marking it ready failed: GraphQL: Resource not accessible by integration (markPullRequestReadyForReview)");
        outcome.Succeeded.ShouldBeFalse();
        outcome.Merged.ShouldBeNull();
        outcome.Reread.ShouldBeTrue("the row's mark may be wrong, whatever came of it");
        outcome.ChangedGitHub.ShouldBeTrue();
        _merge.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready"]);
        _git.Ran.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refusal_in_ghs_own_words_ends_before_the_line_says_that_the_draft_is_ready_now()
    {
        // gh's raw errors end without a full stop, where the reasons the app words itself have one (#528).
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Resource not accessible by integration (mergePullRequest)\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false, markReady: true));

        ended.ShouldHaveSingleItem().Message.ShouldBe("Can't merge #9: GraphQL: Resource not accessible by integration (mergePullRequest). It is marked ready now.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_queued_pull_request_is_read_again_in_the_panel_when_it_was_a_draft(bool draft)
    {
        // The row stays, as it is not merged yet, but its mark must go (#528).
        _merge.Answer = new GhAnswer(string.Empty, ErrorOutput: "! The merge strategy for main is set by the merge queue\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false, markReady: draft));

        ended.ShouldHaveSingleItem().Succeeded.ShouldBeTrue();
        ended[0].Reread.ShouldBe(draft);
        ended[0].ChangedGitHub.ShouldBeTrue();
    }

    [Fact]
    public async Task One_turned_into_a_draft_since_the_read_is_refused_and_the_list_brings_its_mark()
    {
        // Without the list read again the row would never get its mark, and every further press would be refused the same way (review of #528).
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Pull Request is still a draft (mergePullRequest)\n");
        var model = await OpenForMerge("b");
        _ = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // the tab in front is read when the panel opens; its answer is held
        await Eventually(() => _gh.AskedCount("pr") == 1);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: it is a draft now. Merge again, and it is marked ready first.");
        model.IsActionFailed.ShouldBeTrue();
        await Eventually(() => _gh.AskedCount("pr") == 2);
        _gh.PullRequestList.SetResult(PullRequestNine("head", draft: true));
        await Eventually(() => !model.PullRequests.IsLoading);
        Row(model).Item.IsDraft.ShouldBeTrue();
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldNotBeNull().DraftLine.ShouldBe("It is a draft. Merging marks it ready for review first.");
    }

    [Theory]
    [InlineData(true)] // the strip said that it marks it ready, and a list read since says that it is ready
    [InlineData(false)] // the strip said nothing of a draft, and a list read since says that it is one
    public async Task The_merge_does_what_the_open_strip_said_whatever_a_list_read_since_says(bool draft)
    {
        var model = await OpenForMerge("b", draft: draft);
        model.OpenMergeCommand.Execute(Row(model));
        _gh.PullRequestList.SetResult(PullRequestNine("head", draft: !draft));
        await WithinAsync(model.PullRequests.LoadAsync(TestContext.Current.CancellationToken));
        Row(model).Item.IsDraft.ShouldBe(!draft);

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        _merge.Runs.Select(r => r.Arguments[1]).ShouldBe(draft ? ["view", "ready", "merge"] : ["merge"]);
    }

    [Fact]
    public async Task Merge_and_pull_on_a_draft_marks_it_ready_merges_it_and_pulls()
    {
        var model = await OpenForMerge("b", draft: true);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Merged #9. app is on main, 3 new commits.");
        model.IsActionFailed.ShouldBeFalse();
        _merge.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "ready", "merge"]);
        _git.Ran.ShouldContain(r => r.Contains("origin/main", StringComparison.Ordinal), "main is pulled");
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Merge_and_pull_on_a_draft_merged_elsewhere_since_pulls_as_for_any_row_merged_already()
    {
        // A chat pushed to it, marked it ready and merged it: "it changed since" would leave the row and pull nothing (review of #528).
        _merge.ViewAnswer = new GhAnswer("{\"headRefOid\":\"pushed-since\",\"state\":\"MERGED\"}\n");
        _merge.Answer = new GhAnswer(null, ErrorOutput: "X Pull request acme/app#9 was already merged\n");
        var model = await OpenForMerge("b", head: "looked-at", draft: true);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("#9 was merged already. app is on main, 3 new commits.");
        model.IsActionFailed.ShouldBeFalse();
        _merge.Runs.Select(r => r.Arguments[1]).ShouldBe(["view", "merge"]);
        _git.Ran.ShouldContain(r => r.Contains("origin/main", StringComparison.Ordinal), "main is pulled");
        model.PullRequests.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_draft_whose_merge_may_have_gone_through_says_that_it_is_ready_and_that_nothing_was_pulled()
    {
        _merge.Answer = new GhAnswer(null, TimedOut: true);
        var model = await OpenForMerge("b", draft: true);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: gh took too long. Check the pull request on GitHub. It is marked ready now. Nothing was pulled.");
        model.IsActionFailed.ShouldBeTrue();
        _git.Ran.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_draft_whose_branch_moved_is_not_marked_ready_and_the_line_does_not_say_so()
    {
        _merge.ViewAnswer = new GhAnswer("{\"headRefOid\":\"pushed-since\",\"state\":\"OPEN\"}\n");
        var model = await OpenForMerge("b", head: "looked-at", draft: true);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: it changed since the panel read it. Look at it, then merge again.");
        _merge.Runs.ShouldHaveSingleItem().Arguments[1].ShouldBe("view");
    }

    [Fact]
    public async Task A_pull_request_that_moved_is_refused_and_the_list_is_read_again()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)\n");
        var model = await OpenForMerge("b", head: "old");
        _ = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // the tab in front is read when the panel opens; its answer is held
        await Eventually(() => _gh.AskedCount("pr") == 1);
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeOnlyCommand.Execute(null);

        await Eventually(() => !model.IsBusy && model.ActionMessage is not null);
        model.ActionMessage.ShouldBe("Can't merge #9: it changed since the panel read it. Look at it, then merge again.");
        model.IsActionFailed.ShouldBeTrue();
        await Eventually(() => _gh.AskedCount("pr") == 2);
        model.PullRequests.IsLoading.ShouldBeTrue("the list is read again; the next Merge goes for the new head");
        _gh.PullRequestList.SetResult(PullRequestNine("new"));
        await Eventually(() => !model.PullRequests.IsLoading);
        Row(model).Item.HeadSha.ShouldBe("new");
    }

    [Fact]
    public async Task A_moved_pull_request_refreshes_the_tiles_preview_too()
    {
        _merge.Answer = new GhAnswer(null, ErrorOutput: "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)\n");
        var jobs = MergingJobs();
        var ended = new List<GitJobOutcome>();
        jobs.Ended += (outcome, _) => ended.Add(outcome);

        await WithinAsync(jobs.MergeAsync(@"C:\app", "app", new GitHubRepo("acme", "app"), "me", 9, "main", null, () => false, headSha: "old"));

        ended.ShouldHaveSingleItem().ChangedGitHub.ShouldBeTrue("the tile's preview holds the old head too");
        ended[0].Reread.ShouldBeTrue();
    }

    [Fact]
    public async Task While_the_list_is_read_again_merge_waits_until_the_new_head_is_there()
    {
        var model = await OpenForMerge("b", head: "old");
        var first = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken); // a slow first read, still on its way
        await Eventually(() => _gh.AskedCount("pr") == 1);

        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);

        model.PullRequests.IsRereading.ShouldBeTrue();
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldBeNull("the rows still hold the old head");
        model.ActionMessage.ShouldBe("Reading the pull requests again. Merge when the list is there.");
        // both reads get gh's answer, which carries the new head (the fake answers every list read alike)
        _gh.PullRequestList.SetResult(PullRequestNine("new"));
        await WithinAsync(Task.WhenAll(first, again));
        await Eventually(() => !model.PullRequests.IsRereading && !model.PullRequests.IsLoading);
        await WithinAsync(model.PullRequests.Loaded);

        model.ActionMessage.ShouldBeNull("the read the line spoke of has ended (#469)");
        Row(model).Item.HeadSha.ShouldBe("new");
        model.OpenMergeCommand.Execute(Row(model));
        model.MergeStrip.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_read_again_before_the_first_load_still_completes_loaded()
    {
        var model = await OpenForMerge("b");

        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        _gh.PullRequestList.SetResult(PullRequestsOf(1));
        await WithinAsync(again);

        await WithinAsync(model.PullRequests.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)] // the first load's list comes in while the read again is on its way, which then fails
    [InlineData(false)] // the read again fails, and the first load's list comes in after it
    public async Task A_first_load_overtaken_by_a_read_again_that_failed_is_shown_after_all(bool firstLoadAnswersFirst)
    {
        // A large repository's first read is still on its way when a merge with an unknown outcome reads the list again, and GitHub, which
        // just failed on the merge, fails on that read too (#472).
        var firstLoad = new TaskCompletionSource<string?>();
        var readAgain = new TaskCompletionSource<string?>();
        _gh.PullRequestAnswers.AddRange([firstLoad, readAgain]);
        var model = await OpenForMerge("b");
        var first = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 1);
        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 2);

        if (firstLoadAnswersFirst)
        {
            firstLoad.SetResult(PullRequestsOf(7));
            await WithinAsync(first);
            Row(model).Item.Number.ShouldBe(9, "a newer read is on its way: the older list waits for what that one says");
            model.PullRequests.IsRereading.ShouldBeTrue();
            readAgain.SetResult(null);
            await WithinAsync(again);
        }
        else
        {
            readAgain.SetResult(null);
            await WithinAsync(again);
            Row(model).Item.Number.ShouldBe(9, "nothing but the tile's preview has been read yet");
            model.PullRequests.IsRereading.ShouldBeFalse("Merge is not held back by a read that has ended");
            model.PullRequests.LoadingMessage.ShouldBe("Loading the full list...", "the first load is still on its way, and its list will replace the rows");
            firstLoad.SetResult(PullRequestsOf(7));
            await WithinAsync(first);
        }

        await Eventually(() => !model.PullRequests.IsRereading && !model.PullRequests.IsLoading);
        model.PullRequests.Rows.Select(r => r.Item.Number).ShouldBe([1, 2, 3, 4, 5, 6, 7], "the full list the first load read, not the tile's preview");
        model.PullRequests.Count.ShouldBe(7);
        model.PullRequests.LoadMessage.ShouldBe("Couldn't load the latest list. Showing what was last read.");
    }

    [Fact]
    public async Task A_first_load_that_fails_after_the_read_again_failed_ends_the_loading_on_the_preview()
    {
        var firstLoad = new TaskCompletionSource<string?>();
        var readAgain = new TaskCompletionSource<string?>();
        _gh.PullRequestAnswers.AddRange([firstLoad, readAgain]);
        var model = await OpenForMerge("b");
        var first = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 1);
        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 2);
        readAgain.SetResult(null);
        await WithinAsync(again);
        model.PullRequests.IsLoading.ShouldBeTrue("the first load may still bring the list");

        firstLoad.SetResult(null);
        await WithinAsync(first);

        await Eventually(() => !model.PullRequests.IsLoading);
        Row(model).Item.Number.ShouldBe(9, "nothing was read: the tile's preview stays");
        model.PullRequests.LoadMessage.ShouldBe("Couldn't load the latest list. Showing what was last read.");
    }

    [Fact]
    public async Task A_list_older_than_the_one_shown_stays_out_when_the_newest_read_failed()
    {
        var firstLoad = new TaskCompletionSource<string?>();
        var readAgain = new TaskCompletionSource<string?>();
        var readOnceMore = new TaskCompletionSource<string?>();
        _gh.PullRequestAnswers.AddRange([firstLoad, readAgain, readOnceMore]);
        var model = await OpenForMerge("b");
        var first = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 1);
        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 2);
        readAgain.SetResult(PullRequestsOf(3));
        await WithinAsync(again);
        model.PullRequests.Rows.Count.ShouldBe(3);
        var onceMore = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 3);
        readOnceMore.SetResult(null);
        await WithinAsync(onceMore);
        model.PullRequests.IsLoading.ShouldBeFalse("the first load is older than the rows: nothing it brings will be shown");

        firstLoad.SetResult(PullRequestsOf(7)); // read before the three that are shown
        await WithinAsync(first);

        model.PullRequests.Rows.Count.ShouldBe(3, "the rows are from a later read than this list");
        model.PullRequests.LoadMessage.ShouldBe("Couldn't load the latest list. Showing what was last read.");
    }

    [Fact]
    public async Task A_first_load_overtaken_by_a_read_again_that_came_through_stays_out()
    {
        var firstLoad = new TaskCompletionSource<string?>();
        var readAgain = new TaskCompletionSource<string?>();
        var readOnceMore = new TaskCompletionSource<string?>();
        _gh.PullRequestAnswers.AddRange([firstLoad, readAgain, readOnceMore]);
        var model = await OpenForMerge("b");
        var first = model.PullRequests.LoadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 1);
        var again = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 2);
        firstLoad.SetResult(PullRequestsOf(7)); // kept: the read again is still on its way
        await WithinAsync(first);
        readAgain.SetResult(PullRequestsOf(3));
        await WithinAsync(again);
        var onceMore = model.PullRequests.RereadAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _gh.AskedCount("pr") == 3);

        readOnceMore.SetResult(null);
        await WithinAsync(onceMore);

        model.PullRequests.Rows.Count.ShouldBe(3, "the first load's list was given up when a newer one came through");
        model.PullRequests.LoadMessage.ShouldBe("Couldn't load the latest list. Showing what was last read.");
    }

    [Fact]
    public async Task A_pull_closes_an_open_strip()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));

        model.PullCommand.Execute(null);

        model.MergeStrip.ShouldBeNull("its choices were worked out from the branch the pull changes");
        await Eventually(() => !model.IsBusy);
    }

    [Fact]
    public async Task The_strip_stays_under_its_row_when_the_full_list_arrives()
    {
        var model = await OpenForMerge("b");
        model.OpenMergeCommand.Execute(Row(model));
        _gh.PullRequestList.SetResult("""[{"number":9,"title":"Ninth","url":"https://github.com/acme/app/pull/9","updatedAt":"2026-09-23T06:00:00Z","labels":[{"name":"x","color":"ffffff"}],"headRefName":"b","author":{"login":"me"}}]""");
        await WithinAsync(model.PullRequests.LoadAsync(TestContext.Current.CancellationToken));

        await StaThread.RunAsync(() =>
        {
            var view = PanelView(model);

            Descendants<TextBlock>(view).Count(t => t.Text == "Merge #9 into main?" && Shown(t, view)).ShouldBe(1, "a new row of the same pull request");
        });
    }

    [Fact]
    public async Task A_strip_button_that_closes_the_strip_hands_the_keyboard_to_its_rows_merge_button()
    {
        var model = await OpenForMerge("b");

        await StaThread.RunAsync(() =>
        {
            var (_, panel, source) = FocusedPanel(model);
            using var _ = source;
            model.OpenMergeCommand.Execute(Row(model));
            panel.UpdateLayout();
            var cancel = Descendants<Button>(panel).Single(b => AutomationProperties.GetName(b) == "Cancel the merge" && Shown(b, panel));
            Keyboard.Focus(cancel).ShouldBe(cancel);

            model.CancelMergeCommand.Execute(null);
            panel.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            AutomationProperties.GetName(Keyboard.FocusedElement.ShouldBeOfType<Button>()).ShouldBe("Merge #9");
        });
    }

    [Fact]
    public async Task Cancel_closes_the_strip_and_merges_nothing()
    {
        var model = await OpenForMerge();
        model.OpenMergeCommand.Execute(Row(model));

        model.CancelMergeCommand.Execute(null);

        model.MergeStrip.ShouldBeNull();
        _merge.Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task While_a_job_of_the_checkout_runs_merge_opens_nothing()
    {
        var model = await OpenForMerge("feature/x");
        _git.Hold();
        model.PullCommand.Execute(null);

        model.OpenMergeCommand.Execute(Row(model));

        model.MergeStrip.ShouldBeNull();
        _git.Release();
        await Eventually(() => !model.IsBusy);
    }

    [Fact]
    public async Task A_running_merge_names_itself_on_the_button()
    {
        var jobs = MergingJobs();
        var model = await OpenForMerge("b", jobs: jobs);
        _git.Hold();
        model.OpenMergeCommand.Execute(Row(model));

        model.MergeAndPullCommand.Execute(null);

        await Eventually(() => _git.Ran.Count > 0);
        model.PullText.ShouldBe("Merging #9\u2026");
        _git.Release();
        await Eventually(() => !model.IsBusy);
    }

    [Fact]
    public async Task Without_a_merger_there_is_no_merge()
    {
        (await OpenOnLine()).CanMerge.ShouldBeFalse();
        (await OpenForMerge()).CanMerge.ShouldBeTrue();
    }

    [Fact]
    public async Task The_view_puts_merge_on_pull_request_rows_and_the_strip_under_the_row()
    {
        var model = await OpenForMerge("b");
        model.Issues.Rows.ShouldNotBeEmpty();

        await StaThread.RunAsync(() =>
        {
            var view = PanelView(model);
            var merges = Descendants<Button>(view).Where(b => AutomationProperties.GetName(b) == "Merge #9").ToList();
            merges.Count.ShouldBe(1, string.Join(", ", merges.Select(b => b.GetType().Name)));
            var merge = merges[0];
            ((FrameworkElement)merge.Parent).Visibility.ShouldBe(Visibility.Visible);

            model.OpenMergeCommand.Execute(Row(model));
            view.UpdateLayout();

            var strip = Descendants<TextBlock>(view).Single(t => t.Text == "Merge #9 into main?" && Shown(t, view));
            strip.TranslatePoint(new Point(0, 0), view).Y.ShouldBeGreaterThan(merge.TranslatePoint(new Point(0, 0), view).Y, "the strip is under its row");
            var names = Descendants<Button>(view).Where(b => Shown(b, view)).Select(AutomationProperties.GetName).ToList();
            names.ShouldContain("Merge and pull");
            names.ShouldContain("Merge only");
            names.ShouldContain("Cancel the merge");

            model.ShowCommand.Execute(GitHubItemKind.Issue);
            view.UpdateLayout();
            Descendants<Button>(view).Where(b => AutomationProperties.GetName(b) is "Merge #1").ShouldAllBe(b => ((FrameworkElement)b.Parent).Visibility == Visibility.Collapsed);
        });
    }

    /// <summary>The element and every element above it up to <paramref name="root"/> are visible: a strip of another row is collapsed above its text.</summary>
    private static bool Shown(DependencyObject element, DependencyObject root)
    {
        for (var at = element; at is not null && at != root; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }
}
