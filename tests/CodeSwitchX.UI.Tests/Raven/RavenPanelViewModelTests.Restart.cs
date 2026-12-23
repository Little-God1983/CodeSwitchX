using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #503: what Raven follows outlives a restart of the app, which comes with every stable build. The file by itself: <see cref="FollowUpsFileTests"/>; what is followed again of what
/// it has: <see cref="MissionsTests"/>.
/// </summary>
public sealed partial class RavenPanelViewModelTests : IAsyncDisposable
{
    /// <summary>Raven's folder, there once a panel saves what it follows.</summary>
    private readonly string _raven = Path.Combine(Path.GetTempPath(), "csx-panel-" + Guid.NewGuid().ToString("N"));

    /// <summary>The file as the run of the app that is on has it; null for a test of a panel that saves nothing.</summary>
    private FollowUpsFile? _followUpsFile;

    public async ValueTask DisposeAsync()
    {
        if (_followUpsFile is not null)
        {
            await _followUpsFile.FlushAsync();
        }

        if (Directory.Exists(_raven))
        {
            Directory.Delete(_raven, recursive: true);
        }
    }

    private FollowUpsFile FollowUps() => _followUpsFile = new FollowUpsFile(Path.Combine(_raven, "follow-ups.json"));

    /// <summary>What the next start of the app would find in the file, by the chats' ids.</summary>
    private async Task<List<string>> SavedAsync()
    {
        await _followUpsFile!.FlushAsync();
        return [.. new FollowUpsFile(Path.Combine(_raven, "follow-ups.json")).Load().Select(r => r.SessionId)];
    }

    /// <summary>The app starts, and its panel follows what the run before has left: muted, as most of these are about what is written.</summary>
    /// <param name="again">It ran before.</param>
    /// <param name="before">What happens before the panel follows anything.</param>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatLedger Ledger)> StartsAsync(bool again = false, Action<RavenPanelViewModel, FakeChatBrains>? before = null)
    {
        // No news in the first run: its panel is there still once the app is started again, and would tell it too.
        var (vm, brains, _, ledger) = await BriefedVmAsync(news: again, followUps: FollowUps(), again: again);
        foreach (var id in again ? [] : new[] { "lamp", "docs", "crane" })
        {
            _yard.Named(id, $"{id}-1a");
        }

        vm.IsMuted = true;
        before?.Invoke(vm, brains);
        await WithinAsync(vm.RestoreFollowUpsAsync());
        return (vm, brains, ledger);
    }

    /// <summary>The app is closed and started again: every brain is a new one, and the ledger has read what was saved of the chats' turns, or is about to.</summary>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatLedger Ledger)> RestartsAsync((RavenPanelViewModel Vm, FakeChatBrains Brains, ChatLedger Ledger) run,
        int minutes = 10, Action<RavenPanelViewModel, FakeChatBrains>? before = null)
    {
        await _followUpsFile!.FlushAsync();
        run.Vm.Dispose();
        run.Ledger.Dispose();
        _ledgerStore.Stored.Clear();
        _ledgerStore.Stored.AddRange(_ledgerStore.Saved.GroupBy(e => e.SessionId).Select(its => its.Last()));
        _time.Advance(TimeSpan.FromMinutes(minutes));
        return await StartsAsync(again: true, before);
    }

    /// <summary>
    /// The user hears what came of what they asked before the restart, from the brain of the chat they asked in, and what they said of it since they asked. A step their words
    /// named is theirs to decide now: what the chat did meanwhile nobody saw whole. One the brain takes all the same is followed for nobody.
    /// </summary>
    [WpfFact]
    public async Task What_was_followed_before_a_restart_is_reported_after_it_and_takes_no_step_by_itself()
    {
        var first = await StartsAsync();
        ((FakeBrain)first.Brains.For(Harbor)).Answer = AnswersEach(Gives("docs", "publish the pages"), ChangesFollowUp(first.Vm, null, by: Harbor));
        await AsksInAsync(first.Vm, 2, ThenTheReaders);
        await AsksInAsync(first.Vm, 2, "and in English");

        var (vm, brains, ledger) = await RestartsAsync(first);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], Gives("crane", "tell the readers", "The pages are online. Shall I have the readers told?"));
        await AsksInAsync(vm, 2, "what are you waiting for?");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[0]).ShouldBe(MissionsTests.FollowUps + "\n\"Docs pass\" in Harbor (id docs): given the task \"publish the pages\" 10 minutes ago, for the user's "
            + $"words \"{ThenTheReaders} / and in English\"; still at work.]\n");
        Reports(harbor).ShouldHaveSingleItem().ShouldEndWith($"[Report from CodeSwitchX, not the user's words. Earlier the user said to you, in this order: \"{ThenTheReaders}\"; "
            + "\"and in English\". " + MissionsTests.LaterHolds + "You gave the chat \"Docs pass\" in Harbor this task: \"publish the pages\". That chat's turn has ended: it finished "
            + "just now: the pages are online. " + MissionsTests.Tell + MissionsTests.NoStep + MissionsTests.Ended);
        (LastSaid(vm).Text, LastSaid(vm).Chat).ShouldBe(("The pages are online. Shall I have the readers told?", ChatNumbered(vm, 2)));
        Following(vm).ShouldBeEmpty();
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);
        Reports(harbor).Count.ShouldBe(1);
        (await SavedAsync()).ShouldBeEmpty("it is told");
    }

    /// <summary>The user says yes in one word, and from there on the request is as any: it goes on from what they asked before the restart, and a step after that is taken.</summary>
    [WpfFact]
    public async Task The_yes_to_a_report_after_a_restart_goes_on_with_the_request_as_ever()
    {
        const string request = "have the pages published, then the readers told, and then the lamp lit";
        var first = await StartsAsync();
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        await AsksInAsync(first.Vm, 2, request);
        var (vm, brains, ledger) = await RestartsAsync(first);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers(Gives("crane", "tell the readers"), Says("The pages are online. Shall I have the readers told?"), Gives("lamp", "light the lamp"));
        vm.SelectedChat = ChatNumbered(vm, 2); // where they read it
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        await AsksInAsync(vm, 2, "yes");
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);

        Following(vm).Select(e => e.Text).ShouldBe(["Following the \"Crane log\" chat: you are told what comes of it.", "Following the \"Lamp timer\" chat: you are told what comes of it."]);
        UserSaid(Reports(harbor)[1]).ShouldBe($"Earlier the user said to you, in this order: \"{request}\"; \"yes\".");
        Reports(harbor)[1].ShouldEndWith(TellsAndSteps);
    }

    /// <summary>
    /// The chat was through before the app was closed, and the user was talking: what came of it was not told yet. The ledger has it saved, and the panel is told of it whichever of
    /// the two is ready first as the app starts. Asked in chat 0, it is chat 0's brain that tells it, where the talk had gone.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_through_and_not_told_before_a_restart_is_told_after_it(bool ledgerFirst)
    {
        var first = await StartsAsync();
        _brain.Answer = Answers(Gives("docs", "publish the pages"));
        await AsksInAsync(first.Vm, 0, "have the docs published");
        first.Vm.PressMic(TalkInput.MicButton); // and the user talks on as the app is closed
        await EndsAskedAsync(first.Ledger, "docs", "publish the pages", "the pages are online");
        await Until(() => _ledgerStore.Saved.Count == 1);
        _ledgerStore.LoadGate = new TaskCompletionSource();
        if (ledgerFirst)
        {
            _ledgerStore.LoadGate.SetResult();
        }

        var (vm, _, ledger) = await RestartsAsync(first, minutes: 30, (_, _) => _brain.Answer = Answers([], Says("The pages are online.")));
        if (!ledgerFirst)
        {
            await TellsAllAsync(vm);
            Reports(_brain).ShouldBeEmpty();
            _ledgerStore.LoadGate.SetResult();
        }

        await Until(() => ledger.Of("docs") is not null);
        await SettleAsync();
        await TellsAllAsync(vm);

        Reports(_brain).ShouldHaveSingleItem().ShouldContain("That chat's turn has ended: it finished 30 minutes ago: the pages are online. ");
        (LastSaid(vm).Text, LastSaid(vm).Chat).ShouldBe(("The pages are online.", ChatNumbered(vm, 2)));
    }

    /// <summary>
    /// What nobody waits for any more is dropped, and goes from the file: the window it was asked in was removed, or the one its chat is in, or it is hours old. As it is where the app
    /// runs on.
    /// </summary>
    [WpfTheory]
    [InlineData(10, "docs")]
    [InlineData(6 * 60, "")]
    public async Task What_has_nobody_left_to_tell_is_not_followed_after_a_restart(int minutes, string follows)
    {
        var first = await StartsAsync();
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("crane", "log the cranes")]);
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("lamp", "light the lamp"));
        await AsksInAsync(first.Vm, 2, "have the docs published and the cranes logged");
        await AsksInAsync(first.Vm, 3, "have the lamp lit");
        (await SavedAsync()).ShouldBe(["docs", "crane", "lamp"]);

        await RestartsAsync(first, minutes, (vm, _) => vm.SetWorkspaces([(Lighthouse, 1, "Lighthouse"), (Harbor, 2, "Harbor")]));

        (await SavedAsync()).ShouldBe(follows.Length == 0 ? [] : [follows]);
    }

    /// <summary>
    /// The window is there soon after the start, and the user is quick. What they have done before what was followed is followed again goes into the file with that, and writes over none
    /// of it; and a chat that they give something anew is followed for that alone.
    /// </summary>
    [WpfFact]
    public async Task What_is_handed_out_before_a_restart_is_over_writes_over_nothing()
    {
        var first = await StartsAsync();
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("crane", "log the cranes")]);
        await AsksInAsync(first.Vm, 2, "have the docs published and the cranes logged");
        await _followUpsFile!.FlushAsync();
        first.Vm.Dispose();
        first.Ledger.Dispose();
        var (vm, brains, _, ledger) = await BriefedVmAsync(followUps: FollowUps(), again: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([.. Gives("docs", "check the links"), .. Gives("lamp", "light the lamp")]);

        await AsksInAsync(vm, 2, "have the links checked and the lamp lit");
        (await SavedAsync()).ShouldBe(["docs", "crane"], "nothing is saved before what the last run left is followed again");
        await WithinAsync(vm.RestoreFollowUpsAsync());

        (await SavedAsync()).ShouldBe(["crane", "docs", "lamp"]);
        await EndsAskedAsync(ledger, "docs", "check the links", "the links work");
        await TellsAllAsync(vm);
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe("Earlier the user asked you: \"have the links checked and the lamp lit\".");
    }

    private const string ClosedThen = "CodeSwitchX was closed when that turn ended, so this is from the chat's last words: whether the work ran to its end is not known. ";

    /// <summary>The docs chat is given the pages to publish, by the brain of Harbor's chat, and the app is closed.</summary>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatLedger Ledger)> PublishingAsTheAppClosesAsync(string words = ThenTheReaders)
    {
        var run = await StartsAsync();
        ((FakeBrain)run.Brains.For(Harbor)).Answer = AnswersEach(Gives("docs", "publish the pages"));
        await AsksInAsync(run.Vm, 2, words);
        return run;
    }

    /// <summary>The chat has said its last words so many minutes ago, asked this, and the ledger's teller would sum them up so.</summary>
    private void SaidLast(string id, int minutesAgo, string? asked, string said)
    {
        _saidAt[$"{id}.jsonl"] = _time.GetUtcNow().AddMinutes(-minutesAgo);
        _askedOf[$"{id}.jsonl"] = asked;
        _ledgerTeller.Answer = _ => [new BrainText(said)];
    }

    /// <summary>
    /// The chats that are followed have had their time to speak, and the panel is done with looking for what ended while the app was closed: the ledger has caught up with these, and
    /// was asked for nothing else.
    /// </summary>
    private async Task CatchesUpAsync(RavenPanelViewModel vm, ChatLedger ledger, params string[] with)
    {
        _time.Advance(RavenPanelViewModel.RestoreSettle);
        if (with.Length > 0)
        {
            await Until(() => ledger.InTheMaking.Count == with.Length);
            _time.Advance(ChatLedger.Settle);
        }

        await WithinAsync(vm.PendingAfterRestart);
        ledger.InTheMaking.ShouldBeEmpty();
        with.ShouldAllBe(id => ledger.Of(id) != null);
        await SettleAsync();
    }

    /// <summary>
    /// The chat was through while the app was closed, and no hook could tell of it: the follow-up would have waited in vain. The ledger is asked for that turn, once the chats that
    /// work have had their time to say so, and for the chat that is followed alone. What it has is from the chat's last words, and the report says what that leaves open.
    /// </summary>
    [WpfFact]
    public async Task What_ended_while_the_app_was_closed_is_reported_after_the_restart()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], Says("The pages are online, as far as I can tell."));
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        _saidAt["lamp.jsonl"] = _time.GetUtcNow();

        await CatchesUpAsync(vm, ledger, "docs");
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldContain("That chat's turn has ended: it finished 5 minutes ago: the pages are online. " + ClosedThen + MissionsTests.Tell
            + MissionsTests.NoStep);
        LastSaid(vm).Text.ShouldBe("The pages are online, as far as I can tell.");
        _ledgerTeller.Asked.ShouldHaveSingleItem("a real model is asked for each");
        ledger.Of("lamp").ShouldBeNull("nobody follows it");
        (await SavedAsync()).ShouldBeEmpty();
    }

    /// <summary>One that is in a turn tells of its end by a hook, and that is seen: its report leaves nothing open.</summary>
    [WpfTheory]
    [InlineData(SessionState.Working)]
    [InlineData(SessionState.Waiting)]
    [InlineData(SessionState.Starting)]
    public async Task A_chat_in_a_turn_after_the_restart_is_left_to_its_hooks(SessionState state)
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        _yard.Now("docs", state, needsYou: state == SessionState.Waiting, since: _time.GetUtcNow().AddMinutes(-20));
        await CatchesUpAsync(vm, ledger);
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(harbor).ShouldHaveSingleItem();
        report.ShouldContain("it finished just now: the pages are online. " + MissionsTests.Tell);
        report.ShouldNotContain(ClosedThen);
        _ledgerTeller.Asked.ShouldHaveSingleItem();
    }

    /// <summary>
    /// A chat that works is shown at rest as the app starts, as it is all that is stored of it, and its next hook says better. Looked at sooner, the words it said in the middle of
    /// its turn were told as what came of it.
    /// </summary>
    [WpfFact]
    public async Task A_chat_that_speaks_soon_after_the_restart_is_left_to_its_hooks()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "it is at the second page");

        _time.Advance(RavenPanelViewModel.RestoreSettle - TimeSpan.FromMilliseconds(1));
        await SettleAsync();
        _yard.Now("docs", SessionState.Working, since: _time.GetUtcNow());
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await WithinAsync(vm.PendingAfterRestart);
        await TellsAllAsync(vm);

        ledger.InTheMaking.ShouldBeEmpty();
        _ledgerTeller.Asked.ShouldBeEmpty();
        Reports((FakeBrain)brains.For(Harbor)).ShouldBeEmpty();
    }

    /// <summary>The chat has said nothing since it was given the task: the message is still to reach it, or its words cannot be read. Its turn's end is seen when it comes.</summary>
    [WpfFact]
    public async Task With_nothing_said_since_the_task_its_turn_s_end_is_still_waited_for()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 60, "mend the header", "the header is mended");
        await CatchesUpAsync(vm, ledger);
        _saidAt.Clear();
        FollowUpsIn(await AskedOfHarborAsync(vm, brains)).ShouldContain("; still at work.]");

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldNotContain(ClosedThen);
    }

    /// <summary>What the brain of Harbor's chat is asked with now.</summary>
    private async Task<string> AskedOfHarborAsync(RavenPanelViewModel vm, FakeChatBrains brains)
    {
        await AsksInAsync(vm, 2, "what are you waiting for?");
        return ((FakeBrain)brains.For(Harbor)).Asked[^1];
    }

    /// <summary>
    /// The user had typed something into the chat as the task came, and that turn's end was seen before the app was closed. The task's own ended after that: the ledger is asked for
    /// what is later than all it knows, or it would look no further than the turn it has.
    /// </summary>
    [WpfFact]
    public async Task The_task_s_own_turn_is_found_behind_one_that_was_seen()
    {
        var first = await PublishingAsTheAppClosesAsync();
        await EndsAskedAsync(first.Ledger, "docs", "mend the header", "the header is mended");
        await Until(() => _ledgerStore.Saved.Count == 1);
        var (vm, brains, ledger) = await RestartsAsync(first, minutes: 20);
        await Until(() => ledger.Of("docs") is not null);
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        await CatchesUpAsync(vm, ledger, "docs");
        await Until(() => ledger.Of("docs")!.Outcome == "the pages are online");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain("it finished 5 minutes ago: the pages are online. " + ClosedThen);
    }

    /// <summary>
    /// The last words are of a turn the user began in the chat while the app was closed: nothing says what came of the task, and what the next turn that is asked it comes to is seen.
    /// </summary>
    [WpfFact]
    public async Task Last_words_on_something_else_are_not_reported_as_the_task_s()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        SaidLast("docs", 5, "mend the header", "the header is mended");
        await CatchesUpAsync(vm, ledger, "docs");
        await TellsAllAsync(vm);
        Reports(harbor).ShouldBeEmpty();
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldNotContain(ClosedThen);
    }

    /// <summary>Two Raven chats had the docs chat do something: the ledger is asked for its turn once, and each of the reports says what it is made of.</summary>
    [WpfFact]
    public async Task Two_that_follow_one_chat_are_told_of_the_turn_nobody_saw_end_alike()
    {
        var first = await StartsAsync();
        _yard.Now("docs", SessionState.Working);
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("docs", "check the links"));
        await AsksInAsync(first.Vm, 2, "have the docs published");
        await AsksInAsync(first.Vm, 3, "and the links checked");
        _yard.Now("docs", SessionState.Idle);
        var (vm, brains, ledger) = await RestartsAsync(first);
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        await CatchesUpAsync(vm, ledger, "docs");
        await TellsAllAsync(vm);

        foreach (var window in new[] { Harbor, Quay })
        {
            Reports((FakeBrain)brains.For(window)).ShouldHaveSingleItem().ShouldContain("the pages are online. " + ClosedThen);
        }

        _ledgerTeller.Asked.ShouldHaveSingleItem();
    }

    /// <summary>The chat was closed too, and is off the Yard: there is nothing to tell any more, as where the app runs on.</summary>
    [WpfFact]
    public async Task A_chat_that_is_off_the_Yard_after_the_restart_is_followed_no_longer()
    {
        var (vm, _, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        (await SavedAsync()).ShouldBe(["docs"], "the Yard may not have it yet");
        _yard.Gone("docs");

        await CatchesUpAsync(vm, ledger);

        (await SavedAsync()).ShouldBeEmpty();
        vm.ChangeFollowUp(null, null, drop: true).ShouldBe("Nothing is followed now.");
    }

    [WpfFact]
    public async Task Closed_again_before_the_chats_had_their_time_the_app_catches_up_with_nothing()
    {
        var (vm, _, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        vm.PendingAfterRestart.IsCompleted.ShouldBeFalse("they still have their time");
        vm.Dispose();
        await WithinAsync(vm.PendingAfterRestart);

        ledger.Of("docs").ShouldBeNull();
        (await SavedAsync()).ShouldBe(["docs"], "the next start follows it");
    }

    /// <summary>With one brain for every chat, or no ledger, nothing is followed: neither what the file has nor anything new, and the file is let be.</summary>
    [WpfFact]
    public async Task A_panel_that_briefs_nobody_follows_nothing_again()
    {
        FollowUps().Save([new FollowUpRecord("t1", "docs", Harbor, "Docs pass", "Harbor", null, null, ["have the docs published"], "publish the pages", _time.GetUtcNow(), 1, true, false, false,
            null, null)]);
        (await SavedAsync()).ShouldBe(["docs"]);
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, yard: _yard, followUps: _followUpsFile);

        await WithinAsync(vm.RestoreFollowUpsAsync());

        vm.ChangeFollowUp(YardMcp.OverviewChat, null, drop: true).ShouldBe("Nothing is followed now.");
        (await SavedAsync()).ShouldBe(["docs"]);
    }
}
