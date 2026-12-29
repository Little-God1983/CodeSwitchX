using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #507: a chat Raven started is one it keeps for GitHub issues once it was given a job for one, so the next issue finds it, and as long as it is told nothing else.
/// How a job is known, and how the marks are kept: <see cref="IssueChatsTests"/>. What a brain is told of a marked chat: <see cref="BriefingTests"/>.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string IssueJob = "Run gh issue view 12 here and tell me in two sentences what it is about.";

    /// <summary>On a bus of its own: what it hears of the chats' hooks is held by its own tests.</summary>
    private readonly IssueChats _issueChats = new(new EventBus(NullLogger<EventBus>.Instance), Substitute.For<ISettingsStore>(), NullLogger<IssueChats>.Instance);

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
    /// Two sentences of one talk: "What is issue 12 about?", and then "have it fix that", which goes to the same chat. From there on the chat has work in it, and the
    /// next issue's job landed in the middle of it. A message that was refused changes nothing.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chat_that_read_an_issue_and_is_told_to_fix_it_is_kept_for_issues_no_more(bool refused)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        ((FakeBrain)brains.For(Harbor)).Answer = AnswersEach(Gives("docs", IssueJob), Gives("docs", "Fix that, and run the tests.", failed: refused));

        await AsksInAsync(vm, 2, "What is issue 12 about?");
        KeptForIssues().ShouldBe(["docs"]);
        await AsksInAsync(vm, 2, "Have it fix that.");

        KeptForIssues().ShouldBe(refused ? ["docs"] : []);
    }

    /// <summary>
    /// And the other way round: a chat Raven started to mend the footer was the one for every issue from then on, once it had been told to comment on one. The Yard
    /// shows such a chat only after its first prompt has reached it, here to a panel that follows nothing up: it is looked for all the same.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_chat_that_was_started_for_work_is_not_kept_for_issues_by_a_job_for_one(bool followed)
    {
        FakeBrain brain;
        RavenPanelViewModel vm;
        if (followed)
        {
            (vm, var brains, _) = await MissionsVmAsync(muted: true);
            brain = (FakeBrain)brains.For(Harbor);
        }
        else
        {
            (vm, brain) = (await FollowsNothingVmAsync(), _brain);
        }

        brain.Answer = AnswersEach(StartsAChatFor("Mend the footer."), [
            new BrainToolCall("s2", "SendMessage", JsonSerializer.Serialize(new { to = "harbor-9z", message = "Run gh issue comment 12 here." })),
            new BrainToolResult("s2", Failed: false),
        ]);
        await AsksInAsync(vm, followed ? 2 : 0, "Mend the footer in Harbor.");
        await PassesAsync(RavenPanelViewModel.StartedLook);
        _yard.Show("pier", "Harbor", "Mend the footer.", "harbor-9z");
        _yard.StartedByRaven("pier");
        await PassesAsync(RavenPanelViewModel.StartedLook);

        await AsksInAsync(vm, followed ? 2 : 0, "Have it comment on issue 12 that it is mended.");

        KeptForIssues().ShouldBeEmpty();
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
    /// Claude Code has titled two chats alike, so both have one send name, and which of them the job reached the app does not know. Kept for issues, the wrong one would
    /// get the next in the middle of its work. A mark that is there says that a chat has none, and stays.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_told_by_a_name_two_chats_have_keeps_neither_for_issues(bool oneIsAlready)
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        TwoChatsCalledDocs();
        if (oneIsAlready)
        {
            _issueChats.Told("pier", issueJob: true, startedByRaven: true);
        }

        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", IssueJob));

        await AsksInAsync(vm, 2, "What is issue 12 about?");

        KeptForIssues().ShouldBe(oneIsAlready ? ["pier"] : []);
    }

    /// <summary>And work told by such a name may have reached either.</summary>
    /// <param name="asked">The user's question led to it, and not a chat's message.</param>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Work_told_by_a_name_two_chats_have_takes_the_mark_from_both(bool asked)
    {
        const string work = "Fix that, and run the tests.";
        _issueChats.Told("docs", issueJob: true, startedByRaven: true);
        _issueChats.Told("pier", issueJob: true, startedByRaven: true);
        if (asked)
        {
            var (vm, brains, _) = await MissionsVmAsync(muted: true);
            TwoChatsCalledDocs();
            ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", work));
            await AsksInAsync(vm, 2, "Have it fix that.");
        }
        else
        {
            _yard.Show("docs", "Harbor", "Docs pass", "docs-1a");
            TwoChatsCalledDocs();
            var unasked = new UnaskedTurns();
            await FollowsNothingVmAsync(unasked);
            await TellsUnaskedAsync(unasked, work);
        }

        KeptForIssues().ShouldBeEmpty();
    }

    /// <summary>
    /// A title may end just like a ref of Claude Code's, with a date or a commit (#503). The message goes to the chat of that name, asked for or not, and one that is called by the half of
    /// it keeps its mark.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Work_told_by_a_name_that_ends_like_a_ref_takes_the_mark_from_the_chat_of_that_name_alone(bool asked)
    {
        const string title = "Release notes [20261223]", work = "Fix that, and run the tests.";
        _yard.Show("notes", "Harbor", title, title);
        _yard.Show("docs", "Harbor", "Release notes", "Release notes");
        _issueChats.Told("notes", issueJob: true, startedByRaven: true);
        _issueChats.Told("docs", issueJob: true, startedByRaven: true);
        var unasked = new UnaskedTurns();
        var vm = await FollowsNothingVmAsync(unasked);
        var call = new BrainToolCall("s1", "SendMessage", JsonSerializer.Serialize(new { to = title, message = work }));

        if (asked)
        {
            _brain.Answer = Answers([call, new BrainToolResult("s1", Failed: false)]);
            await AsksInAsync(vm, 0, "Have it fix that.");
        }
        else
        {
            unasked.Report(new UnaskedTurn(null, "", [new UnaskedCall(call, Failed: false)], null));
            await SettleAsync();
        }

        (_issueChats.Has("notes"), _issueChats.Has("docs")).ShouldBe((false, true));
    }

    /// <summary>
    /// The chat that read the issue was still at it as the app was closed. What it was asked last is known once the panel has looked for what came of it (#503): "fix it", typed into it
    /// meanwhile, puts work into it, though no hook told of that. The job itself does not, nor a turn nobody has words for.
    /// </summary>
    [WpfTheory]
    [InlineData("Fix it, and run the tests.", false)]
    [InlineData(IssueJob, true)]
    [InlineData(null, true)]
    public async Task What_a_followed_chat_was_asked_while_the_app_was_closed_counts_for_its_mark_too(string? asked, bool kept)
    {
        var first = await StartsAsync();
        _yard.StartedByRaven("docs");
        ((FakeBrain)first.Brains.For(Harbor)).Answer = AnswersEach(Gives("docs", IssueJob));
        await AsksInAsync(first.Vm, 2, "What is issue 12 about?");
        var (vm, brains, ledger) = await RestartsAsync(first);
        KeptForIssues().ShouldBe(["docs"]);

        SaidLast("docs", 5, asked, "it is about the footer");
        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        KeptForIssues().ShouldBe(kept ? ["docs"] : []);
        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain("it is about the footer");
    }

    /// <summary>Raven has started the docs chat, and another that is called as it is.</summary>
    private void TwoChatsCalledDocs()
    {
        _yard.Show("pier", "Harbor", "Docs pass", "docs-1a");
        _yard.StartedByRaven("pier");
        _yard.StartedByRaven("docs");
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
        void ShowTheNewChat()
        {
            _yard.Show("pier", "Harbor", IssueJob, "harbor-9z");
            _yard.StartedByRaven("pier");
        }

        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        if (!justStarted)
        {
            ShowTheNewChat();
        }

        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"), Gives("crane", "log the cranes"), Gives("lamp", "light the lamp"),
            StartsAChatFor(IssueJob));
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
            ShowTheNewChat();
            await PassesAsync(RavenPanelViewModel.StartedLook);
        }

        KeptForIssues().ShouldBe(["pier"]);
        Following(vm).Count.ShouldBe(3, "the three steps before it, and not this one");
    }

    /// <summary>The same at the last step: the message that makes a work chat of it is not followed up on, and counts all the same.</summary>
    [WpfFact]
    public async Task Work_that_is_not_followed_up_on_takes_the_mark_away_too()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", IssueJob), Gives("crane", "log the cranes"), Gives("lamp", "light the lamp"), Gives("docs", "Fix it."));
        await AsksInAsync(vm, 2, "tell me what issue 12 is about, have the cranes logged, the lamp lit, and then the issue fixed");
        foreach (var (id, task) in new[] { ("docs", IssueJob), ("crane", "log the cranes"), ("lamp", "light the lamp") })
        {
            KeptForIssues().ShouldBe(["docs"]);
            await EndsAskedAsync(ledger, id, task, "it is done");
            await TellsAllAsync(vm);
        }

        KeptForIssues().ShouldBeEmpty();
        Following(vm).Count.ShouldBe(3, "the three steps before it, and not this one");
    }

    /// <summary>
    /// A chat has written to Raven, whose brain answers it in a turn nobody asked for (#181): "yes, fix it" puts work into the chat that read the issue there too.
    /// </summary>
    /// <param name="failed">
    /// The call was an error, and nothing went out. That Claude Code refused a message is none to it, and in such a turn the brain does not say so either: as of one that
    /// went out it has false here, and the mark goes.
    /// </param>
    [WpfTheory]
    [InlineData("Yes, fix it.", false, false)]
    [InlineData("Yes, fix it.", true, true)]
    [InlineData("Run gh issue comment 12 here.", false, true)]
    public async Task What_a_chat_is_told_in_a_turn_nobody_asked_for_takes_its_mark_away_too(string message, bool failed, bool kept)
    {
        _yard.Show("docs", "Harbor", "Docs pass", "docs-1a");
        _yard.StartedByRaven("docs");
        var unasked = new UnaskedTurns();
        await FollowsNothingVmAsync(unasked);
        _issueChats.Told("docs", issueJob: true, startedByRaven: true);

        await TellsUnaskedAsync(unasked, message, failed);

        KeptForIssues().ShouldBe(kept ? ["docs"] : []);
    }

    /// <summary>
    /// No word of the user's led to such a job. The chat is one Raven started and has told nothing, so whatever goes on in it the user has typed: marked, it would get
    /// the next issue in the middle of that.
    /// </summary>
    [WpfFact]
    public async Task A_job_told_in_a_turn_nobody_asked_for_keeps_no_chat_for_issues()
    {
        _yard.Show("docs", "Harbor", "Docs pass", "docs-1a");
        _yard.StartedByRaven("docs");
        var unasked = new UnaskedTurns();
        await FollowsNothingVmAsync(unasked);

        await TellsUnaskedAsync(unasked, IssueJob);

        KeptForIssues().ShouldBeEmpty();
    }

    /// <summary>Chat 0's brain tells the docs chat this in a turn of its own.</summary>
    private static async Task TellsUnaskedAsync(UnaskedTurns unasked, string message, bool failed = false)
    {
        var call = new BrainToolCall("s1", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a", message }));
        unasked.Report(new UnaskedTurn(null, "", [new UnaskedCall(call, failed)], null));
        await SettleAsync();
    }

    /// <summary>
    /// What the user typed into the chat in VS Code the ledger has too, once that turn is over: "fix it" there puts work into the chat as it does said to Raven. It is what
    /// tells of it when no hook has, as for the turns before this run of the app.
    /// </summary>
    /// <param name="asked">Null for a turn that a command, a background job's end or another chat's message began: of that it is not known what the chat was given.</param>
    [WpfTheory]
    [InlineData("Fix it, and run the tests.", false)]
    [InlineData("run gh issue view 13 here", true)]
    [InlineData(null, true)]
    public async Task What_the_ledger_has_a_turn_asked_takes_the_mark_away_too(string? asked, bool kept)
    {
        var (_, _, ledger) = await MissionsVmAsync(muted: true);
        _issueChats.Told("docs", issueJob: true, startedByRaven: true);

        await EndsAskedAsync(ledger, "docs", asked, "it is done");
        await SettleAsync();

        KeptForIssues().ShouldBe(kept ? ["docs"] : []);
    }

    /// <summary>
    /// A job for an issue that the user types is their own affair: also in a chat Raven started it says nothing of whether the next one may go there. Only one that Raven
    /// has given it does.
    /// </summary>
    [WpfFact]
    public async Task A_job_for_an_issue_that_the_user_types_keeps_no_chat_for_them()
    {
        var (_, _, ledger) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");

        await EndsAskedAsync(ledger, "docs", "Run gh issue view 13 here", "it is about the footer");
        await SettleAsync();

        KeptForIssues().ShouldBeEmpty();
    }

    /// <summary>And a chat Raven started, in which the user has typed work of their own since, is not kept for issues by a job for one.</summary>
    [WpfFact]
    public async Task A_chat_the_user_has_typed_work_into_is_not_kept_for_issues_by_a_job_for_one()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _yard.StartedByRaven("docs");
        await EndsAskedAsync(ledger, "docs", "Mend the footer.", "the footer is mended");
        await SettleAsync();
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", "Run gh issue comment 12 here."));

        await AsksInAsync(vm, 2, "Have it comment on issue 12 that it is mended.");

        KeptForIssues().ShouldBeEmpty();
    }

    /// <summary>A panel with no ledger and one brain for every chat: it follows nothing up.</summary>
    private async Task<RavenPanelViewModel> FollowsNothingVmAsync(UnaskedTurns? unasked = null)
    {
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, yard: _yard, unasked: unasked, issueChats: _issueChats);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        return vm;
    }

    /// <summary>What a chat is kept for has nothing to do with whether what it does is followed up on.</summary>
    [WpfFact]
    public async Task A_panel_that_follows_nothing_marks_the_chat_all_the_same()
    {
        _yard.Show("docs", "Harbor", "Docs pass", "docs-1a");
        _yard.StartedByRaven("docs");
        var vm = await FollowsNothingVmAsync();
        _brain.Answer = _ => Gives("docs", IssueJob);

        await AsksInAsync(vm, 0, "What is issue 12 about?");

        KeptForIssues().ShouldBe(["docs"]);
        Following(vm).ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Other_work_told_to_a_chat_that_runs_in_CodeSwitchX_takes_its_mark_away()
    {
        _yard.Show("docs", "Harbor", "Docs pass");
        _yard.RunsHere("docs");
        var unasked = new UnaskedTurns();
        await FollowsNothingVmAsync(unasked);
        _issueChats.Told("docs", issueJob: true, startedByRaven: true);

        unasked.Report(new UnaskedTurn(null, "", [new UnaskedCall(new BrainToolCall("t1", "tell_chat", """{"chat":"docs","message":"Fix it"}"""), false)], null));
        await SettleAsync();

        KeptForIssues().ShouldBeEmpty();
    }
}
