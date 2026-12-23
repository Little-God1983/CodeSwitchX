using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #507: a chat Raven started is the one it keeps for GitHub issues once it was given a job for one, so the next issue finds it. How a job is known, and how the
/// marks are kept: <see cref="IssueChatsTests"/>. What a brain is told of a marked chat: <see cref="BriefingTests"/>.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string IssueJob = "Run gh issue view 12 here and tell me in two sentences what it is about.";

    private readonly IssueChats _issueChats = new(Substitute.For<ISettingsStore>(), NullLogger<IssueChats>.Instance);

    /// <summary>The chats of these tests that Raven keeps for issues by now.</summary>
    private List<string> KeptForIssues() => [.. new[] { "lamp", "docs", "crane", "pier" }.Where(_issueChats.Has)];

    /// <summary>In the window's Raven chat as in chat 0, and however the brain writes the words.</summary>
    [WpfTheory]
    [InlineData(2, IssueJob)]
    [InlineData(0, IssueJob)]
    [InlineData(2, "\n run GH issue close 12 here and confirm in one sentence.")]
    public async Task A_chat_Raven_started_is_kept_for_GitHub_issues_once_a_job_for_one_has_gone_to_it(int askedIn, string job)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        ((FakeBrain)brains.For(askedIn == 0 ? null : Harbor)).Answer = Answers(Gives("docs", job));

        await AsksInAsync(vm, askedIn, "What is issue 12 about?");

        KeptForIssues().ShouldBe(["docs"]);
    }

    /// <summary>
    /// A chat of the user's own that got such a job by mistake would get every one after it too. And what is no such job says nothing of what a chat is for, nor does
    /// one that never went out.
    /// </summary>
    [WpfTheory]
    [InlineData("a chat Raven did not start", IssueJob, false, false)]
    [InlineData("a message that is no job for an issue", "Publish the pages.", true, false)]
    [InlineData("one that only names such a job", "Publish the pages, and then run gh issue close 12.", true, false)]
    [InlineData("a message that was refused", IssueJob, true, true)]
    public async Task No_other_chat_is_kept_for_them(string why, string message, bool startedByRaven, bool failed)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        if (startedByRaven)
        {
            _yard.StartedByRaven("docs");
        }

        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", message, failed: failed));

        await AsksInAsync(vm, 2, "What is issue 12 about?");
        await PassesAsync(RavenPanelViewModel.StartedWait);

        KeptForIssues().ShouldBeEmpty(why);
    }

    /// <summary>
    /// A call takes up to some seconds to reach the chat. Until it has come back nobody knows whether the job went out, and cut off before that, it has most likely
    /// not.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chat_is_kept_for_issues_only_once_the_job_has_gone_out(bool cutOff)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers(Gives("docs", IssueJob));
        var pause = harbor.Pause = new TaskCompletionSource(); // the call has come, its result has not
        vm.SelectedChat = ChatNumbered(vm, 2);
        Type(vm, "What is issue 12 about?");
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Action));
        await SettleAsync();
        KeptForIssues().ShouldBeEmpty();

        if (cutOff)
        {
            vm.SelectedChat = ChatNumbered(vm, 3);
            Type(vm, "never mind that"); // chat 3's brain is asked
        }

        pause.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();

        KeptForIssues().ShouldBe(cutOff ? [] : ["docs"]);
    }

    /// <summary>Claude Code did not know who was meant and gave a ref to send again with: it is the message that went out that counts, and its name is the chat's.</summary>
    [WpfFact]
    public async Task A_job_sent_again_with_the_ref_Claude_Code_asked_for_marks_its_chat()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        ((FakeBrain)brains.For(Harbor)).Answer = Answers([
            .. Gives("docs", IssueJob, failed: true),
            new BrainToolCall("s2", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a [3fa9c1]", message = IssueJob })),
            new BrainToolResult("s2", Failed: false),
        ]);

        await AsksInAsync(vm, 2, "What is issue 12 about?");

        KeptForIssues().ShouldBe(["docs"]);
    }

    /// <summary>
    /// The usual way: the chat is started for the issue, and the Yard shows it only once the job, its first prompt, has reached it, which is after the call has come
    /// back more often than not.
    /// </summary>
    [WpfTheory]
    [InlineData(40)]
    [InlineData(3000)]
    public async Task A_chat_just_started_for_an_issue_is_kept_though_the_Yard_shows_it_only_later(int after)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(StartsAChatFor(IssueJob));
        await AsksInAsync(vm, 2, "What is issue 12 about?");

        await PassesAsync(TimeSpan.FromMilliseconds(after));
        KeptForIssues().ShouldBeEmpty("no chat of that name is there yet");
        _yard.Show("pier", "Harbor", IssueJob, "harbor-9z");
        _yard.StartedByRaven("pier");
        await PassesAsync(RavenPanelViewModel.StartedLook);

        KeptForIssues().ShouldBe(["pier"]);
    }

    /// <summary>
    /// At the last step of a request nothing is followed up on any more, and so no chat was looked for that the Yard does not show yet. The next issue is to find this
    /// one all the same.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_that_is_not_followed_up_on_marks_its_chat_too(bool justStarted)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"), Gives("crane", "log the cranes"), Gives("lamp", "light the lamp"),
            justStarted ? StartsAChatFor(IssueJob) : Gives("docs", IssueJob));
        await AsksInAsync(vm, 2, "have the docs published, the cranes logged, the lamp lit, and then tell me what issue 12 is about");
        foreach (var (id, task) in new[] { ("docs", "publish the pages"), ("crane", "log the cranes"), ("lamp", "light the lamp") })
        {
            KeptForIssues().ShouldBeEmpty();
            await EndsAskedAsync(ledger, id, task, "it is done");
            await TellsAllAsync(vm);
        }

        if (justStarted)
        {
            KeptForIssues().ShouldBeEmpty("no chat of that name is there yet");
            _yard.Show("pier", "Harbor", IssueJob, "harbor-9z");
            _yard.StartedByRaven("pier");
            await PassesAsync(RavenPanelViewModel.StartedLook);
        }

        KeptForIssues().ShouldBe([justStarted ? "pier" : "docs"]);
        Following(vm).Count.ShouldBe(3, "the three steps before it, and not this one");
    }

    /// <summary>A panel without a ledger follows nothing up at all: what a chat is kept for has nothing to do with that.</summary>
    [WpfFact]
    public async Task A_panel_that_follows_nothing_marks_the_chat_all_the_same()
    {
        _yard.Show("docs", "Harbor", "Docs pass", "docs-1a");
        _yard.StartedByRaven("docs");
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, yard: _yard, issueChats: _issueChats);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        _brain.Answer = _ => Gives("docs", IssueJob);

        await AsksInAsync(vm, 0, "What is issue 12 about?");

        KeptForIssues().ShouldBe(["docs"]);
        Following(vm).ShouldBeEmpty();
    }
}
