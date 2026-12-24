using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #503: what Raven follows outlives a restart of the app, which comes with every stable build. The file by itself: <see cref="FollowUpsFileTests"/>; what is followed again of what
/// it has, and which turn ends it: <see cref="MissionsTests"/>.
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
    /// <param name="given">As for <see cref="BriefedVmAsync"/>.</param>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatLedger Ledger)> StartsAsync(bool again = false, Action<RavenPanelViewModel, FakeChatBrains>? before = null,
        Func<ChatLedger, IChatLedger>? given = null)
    {
        // No news in the first run: its panel is there still once the app is started again, and would tell it too.
        var (vm, brains, _, ledger) = await BriefedVmAsync(news: again, followUps: FollowUps(), again: again, given: given);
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
        int minutes = 10, Action<RavenPanelViewModel, FakeChatBrains>? before = null, Func<ChatLedger, IChatLedger>? given = null)
    {
        await _followUpsFile!.FlushAsync();
        run.Vm.Dispose();
        run.Ledger.Dispose();
        _ledgerStore.Stored.Clear();
        _ledgerStore.Stored.AddRange(_ledgerStore.Saved.GroupBy(e => e.SessionId).Select(its => its.Last()));
        _time.Advance(TimeSpan.FromMinutes(minutes));
        return await StartsAsync(again: true, before, given);
    }

    /// <summary>The chat is in a turn, or at rest again, as the engine knows it: no hook tells of it, and nobody is told that a turn has ended.</summary>
    private void Is(string id, SessionState state) => _yard.Now(id, state, needsYou: state == SessionState.Waiting, since: _time.GetUtcNow());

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
        Is("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "what are you waiting for?");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[0]).ShouldBe(MissionsTests.FollowUps + "\n\"Docs pass\" in Harbor (id docs): given the task \"publish the pages\" 10 minutes ago, for the user's "
            + $"words \"{ThenTheReaders} / and in English\"; still at work.]\n");
        Reports(harbor).ShouldHaveSingleItem().ShouldEndWith($"[Report from CodeSwitchX, not the user's words. Earlier the user said to you, in this order: \"{ThenTheReaders}\"; "
            + "\"and in English\". " + MissionsTests.LaterHoldsToDo + "You gave the chat \"Docs pass\" in Harbor this task: \"publish the pages\". " + MissionsTests.Restarted
            + "That chat's turn has ended: it finished just now: the pages are online. " + MissionsTests.Tell + MissionsTests.NoStep + MissionsTests.Ended);
        (LastSaid(vm).Text, LastSaid(vm).Chat).ShouldBe(("The pages are online. Shall I have the readers told?", ChatNumbered(vm, 2)));
        Following(vm).ShouldBeEmpty();
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);
        Reports(harbor).Count.ShouldBe(1);
        vm.PendingAfterRestart.IsCompleted.ShouldBeTrue("nothing is left to look for");
        (await SavedAsync()).ShouldBeEmpty("it is told");
    }

    /// <summary>
    /// The user said yes to what Raven had offered, and the app was closed (#511): the brain that is told of it is a new one, and knows of no offer. Without that it could only say that the user had
    /// said yes to something.
    /// </summary>
    [WpfFact]
    public async Task What_the_user_said_yes_to_before_a_restart_is_in_the_report_after_it()
    {
        var first = await StartsAsync();
        await SaysYesToTheLinkCheckAsync(first.Vm, (FakeBrain)first.Brains.For(Harbor));

        var (vm, brains, ledger) = await RestartsAsync(first);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], Says("The pages are online. Shall I have the link check run now?"));
        Is("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "what are you waiting for?");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[0]).ShouldContain($"for the user's words \"have the pages published / Yes, please. (said after Raven's question: {LinksThen})\"; ");
        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe(Answered(["have the pages published", "Yes, please."], null, LinksThen));
        report.ShouldEndWith(MissionsTests.Tell + MissionsTests.NoStep + MissionsTests.Ended);
    }

    /// <summary>
    /// A step the user names after the restart, of what was followed before it: it is in the report, which lets them decide all the same. What the chat did as the app was closed is
    /// no better known for it.
    /// </summary>
    [WpfFact]
    public async Task A_step_named_after_a_restart_is_in_the_report_and_not_taken()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(ChangesFollowUp(vm, null, by: Harbor));
        Is("docs", SessionState.Working);

        await AsksInAsync(vm, 2, "and when that is done, run the tests too");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe($"Earlier the user said to you, in this order: \"{ThenTheReaders}\"; \"and when that is done, run the tests too\".");
        report.ShouldEndWith(MissionsTests.Tell + MissionsTests.NoStep + MissionsTests.Ended);
        (await ChangesAsync()).ShouldBe(["Noted for the Docs pass chat: its report will repeat what the user said now. This call tells the chat itself nothing. A step still to be taken then "
            + "waits for the user's yes, as CodeSwitchX was restarted in between."]);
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
        Is("docs", SessionState.Working);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        await AsksInAsync(vm, 2, "yes");
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);

        Following(vm).Select(e => e.Text).ShouldBe(["Following the \"Crane log\" chat: you are told what comes of it.", "Following the \"Lamp timer\" chat: you are told what comes of it."]);
        UserSaid(Reports(harbor)[1]).ShouldBe(Answered([request, "yes"], null, "The pages are online. Shall I have the readers told?"));
        Reports(harbor)[1].ShouldEndWith(TellsAndStepsOrYes);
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
            await GraceAsync(vm);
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
        Is("crane", SessionState.Working);
        await EndsAskedAsync(ledger, "docs", "check the links", "the links work");
        await TellsAllAsync(vm);
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe("Earlier the user asked you: \"have the links checked and the lamp lit\".");
    }

    // What ended while the app was closed: no hook told of it, and the panel looks for it.

    private const string RanToItsEnd = " Whether the work ran to its end is not known. ";

    /// <summary>What a report says of a turn nobody saw end, whose last words came so many minutes ago.</summary>
    private static string NotSeenToEnd(int minutesAgo, string came) =>
        $"That chat's turn was not seen to end: its last words came {minutesAgo} minutes ago: {came}." + RanToItsEnd;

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
    /// The time comes that the panel looks at what it followed before the restart, and it is done with that: the ledger has caught up with the one chat, and was asked for nothing else.
    /// </summary>
    /// <param name="again">It has looked before: a minute goes by, and not the first twenty seconds.</param>
    /// <param name="with">The chat it catches up with; null for none.</param>
    private async Task LooksAsync(RavenPanelViewModel vm, ChatLedger ledger, bool again = false, string? with = null)
    {
        var (asked, rests) = (_ledgerTeller.Asked.Count, _ledgerTeller.Rests);
        _time.Advance(again ? RavenPanelViewModel.RestoreLook : RavenPanelViewModel.RestoreSettle);
        await SettleAsync();
        if (with is not null)
        {
            await Until(() => ledger.InTheMaking.Any(e => e.SessionId == with));
            await PassUntil(() => _ledgerTeller.Asked.Count > asked); // the ledger says that it makes the entry a moment before its wait for others begins
            await Until(() => _ledgerTeller.Rests > rests); // as for EndsNowAsync
        }

        await WithinAsync(vm.PendingLook);
        await SettleAsync();
        ledger.InTheMaking.ShouldBeEmpty();
        if (with is not null)
        {
            ledger.Of(with).ShouldNotBeNull();
        }
    }

    /// <summary>What the brain of Harbor's chat is asked with now.</summary>
    private async Task<string> AskedOfHarborAsync(RavenPanelViewModel vm, FakeChatBrains brains)
    {
        await AsksInAsync(vm, 2, "what are you waiting for?");
        return ((FakeBrain)brains.For(Harbor)).Asked[^1];
    }

    /// <summary>
    /// The chat was through while the app was closed: the follow-up would have waited in vain. The ledger is asked for that turn, once the chats that work have had their time to say
    /// so, and for the chat that is followed alone. What it has is from the chat's last words, and that is said wherever it is told: in the report, and in the briefing after it.
    /// </summary>
    [WpfFact]
    public async Task What_ended_while_the_app_was_closed_is_reported_after_the_restart()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], Says("The pages are online, as far as I can tell."));
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        _saidAt["lamp.jsonl"] = _time.GetUtcNow();

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldContain("this task: \"publish the pages\". " + MissionsTests.Restarted
            + NotSeenToEnd(5, "the pages are online") + MissionsTests.Tell + MissionsTests.NoStep);
        LastSaid(vm).Text.ShouldBe("The pages are online, as far as I can tell.");
        _ledgerTeller.Asked.ShouldHaveSingleItem("a real model is asked for each");
        ledger.Of("lamp").ShouldBeNull("nobody follows it");
        vm.PendingAfterRestart.IsCompleted.ShouldBeTrue("nothing is left to look for");
        (await SavedAsync()).ShouldBeEmpty();
        (await AskedOfHarborAsync(vm, brains)).ShouldContain("\nHarbor: \"Docs pass\" (id docs, send_to \"docs-1a\") was last heard of 5 minutes ago: the pages are online.]\n");
    }

    /// <summary>
    /// The user typed on in the chat while the app was closed: of its turns the last is all there is. It is told, as it may be all that came of it, and that the app did not see all the chat
    /// did: by its words alone it was not taken for the task's, and the follow-up waited for hours.
    /// </summary>
    [WpfFact]
    public async Task Of_a_chat_the_user_typed_on_in_the_last_turn_is_told()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "mend the header", "the header is mended");

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(
            MissionsTests.Restarted + NotSeenToEnd(5, "the header is mended") + MissionsTests.Tell + MissionsTests.NoStep);
        (await SavedAsync()).ShouldBeEmpty();
    }

    /// <summary>
    /// So is a turn that was seen to end before the app was closed, and was not taken for the task's then: it is the first there is, and is told as soon as the app has started. What
    /// was left to be seen as the app was closed is not waited for any more.
    /// </summary>
    [WpfFact]
    public async Task The_first_turn_known_to_have_ended_is_reported_whatever_it_was_asked()
    {
        var first = await PublishingAsTheAppClosesAsync();
        await EndsAskedAsync(first.Ledger, "docs", "mend the header", "the header is mended");
        await Until(() => _ledgerStore.Saved.Count == 1);
        await TellsAllAsync(first.Vm);
        Reports((FakeBrain)first.Brains.For(Harbor)).ShouldBeEmpty("in this run the task's own is still to come");

        var (vm, brains, ledger) = await RestartsAsync(first, minutes: 20);
        await Until(() => ledger.Of("docs") is not null);
        await SettleAsync();
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(
            MissionsTests.Restarted + "That chat's turn has ended: it finished 20 minutes ago: the header is mended. " + MissionsTests.Tell);
        await LooksAsync(vm, ledger);
        vm.PendingAfterRestart.IsCompleted.ShouldBeTrue("nothing is left to look for");
        _ledgerTeller.Asked.ShouldHaveSingleItem("for the turn before the restart");
    }

    /// <summary>
    /// A turn was let go before the app was closed, as the chat had begun another: the user has it as the chat's news, and what is looked for came after it.
    /// </summary>
    [WpfFact]
    public async Task What_came_after_a_turn_that_was_let_go_is_looked_for()
    {
        var first = await StartsAsync();
        Is("docs", SessionState.Working);
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        await AsksInAsync(first.Vm, 2, ThenTheReaders);
        await EndsAskedAsync(first.Ledger, "docs", "mend the header", "the header is mended");
        await Until(() => _ledgerStore.Saved.Count == 1);
        IsInAnotherTurn("docs"); // the task's own
        await TellsAllAsync(first.Vm);
        Reports((FakeBrain)first.Brains.For(Harbor)).ShouldBeEmpty();
        Is("docs", SessionState.Idle);

        var (vm, brains, ledger) = await RestartsAsync(first, minutes: 20);
        await Until(() => ledger.Of("docs") is not null);
        await SettleAsync();
        await GraceAsync(vm);
        Reports((FakeBrain)brains.For(Harbor)).ShouldBeEmpty("that one was let go");
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        ledger.Of("docs")!.Outcome.ShouldBe("the pages are online");
        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(NotSeenToEnd(5, "the pages are online") + MissionsTests.Tell);
    }

    /// <summary>
    /// One that is in a turn tells of its end by a hook, and that is seen, whatever it was asked. In a turn is one that waits for the user too, also where only its tab says so, and the
    /// engine has it at rest.
    /// </summary>
    [WpfTheory]
    [InlineData(SessionState.Working, false, "publish the pages")]
    [InlineData(SessionState.Waiting, true, "publish the pages")]
    [InlineData(SessionState.Starting, false, "publish the pages")]
    [InlineData(SessionState.Idle, true, "publish the pages")]
    [InlineData(SessionState.Working, false, "mend the header")]
    public async Task A_chat_in_a_turn_after_the_restart_is_left_to_its_hooks(SessionState state, bool needsYou, string asked)
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        _yard.Now("docs", state, needsYou, since: _time.GetUtcNow());
        await LooksAsync(vm, ledger);
        await LooksAsync(vm, ledger, again: true);
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", asked, "it is done");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain("it finished just now: it is done. " + MissionsTests.Tell);
        _ledgerTeller.Asked.ShouldHaveSingleItem();
    }

    /// <summary>
    /// The chat is in a turn as the panel looks, and comes to rest with no hook to tell of it: its Stop was lost, or the user broke it off. So the panel looks again, a minute later.
    /// </summary>
    [WpfFact]
    public async Task A_chat_that_comes_to_rest_with_no_hook_is_found_at_a_later_look()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        Is("docs", SessionState.Working);
        await LooksAsync(vm, ledger);
        Reports((FakeBrain)brains.For(Harbor)).ShouldBeEmpty();

        Is("docs", SessionState.Idle);
        SaidLast("docs", 0, "publish the pages", "the pages are online");
        await LooksAsync(vm, ledger, again: true, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(
            "That chat's turn was not seen to end: its last words came 1 minute ago: the pages are online." + RanToItsEnd + MissionsTests.Tell);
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
        Is("docs", SessionState.Working);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await SettleAsync();
        await WithinAsync(vm.PendingLook);
        await TellsAllAsync(vm);

        ledger.InTheMaking.ShouldBeEmpty();
        _ledgerTeller.Asked.ShouldBeEmpty();
        Reports((FakeBrain)brains.For(Harbor)).ShouldBeEmpty();
        (await SavedAsync()).ShouldBe(["docs"]);
    }

    /// <summary>
    /// The chat is at rest and has said nothing since it was given the task: that never reached it, or its words cannot be read. Nothing is left to wait for, and the user reads that
    /// where they would have read the report. Waited for, it was "still at work" for six hours.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_nothing_said_since_the_task_the_user_reads_that_nothing_is_followed(bool known)
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 60, "mend the header", "the header is mended");
        _yard.Titled("docs", "Pages online");
        if (!known)
        {
            _yard.Gone("docs"); // closed for long: the engine has forgotten it too
        }

        await LooksAsync(vm, ledger);

        var title = known ? "Pages online" : "Docs pass";
        Notes(vm).ShouldBe([(ChatNumbered(vm, 2), $"Nothing was seen of the \"{title}\" chat's task since CodeSwitchX was restarted: it is no longer followed.")]);
        vm.PendingAfterRestart.IsCompleted.ShouldBeTrue();
        (await SavedAsync()).ShouldBeEmpty();
        FollowUpsIn(await AskedOfHarborAsync(vm, brains)).ShouldBeEmpty();
        _ledgerTeller.Asked.ShouldBeEmpty();
    }

    /// <summary>
    /// No tile shows the chat: its tab was closed, or it sat idle for long. The engine knows it all the same, and what its turn came to is told; in a turn there, it is left to end.
    /// </summary>
    [WpfTheory]
    [InlineData(SessionState.Ended, false)]
    [InlineData(SessionState.Working, true)]
    public async Task What_a_chat_did_that_the_Yard_does_not_show_is_reported_too(SessionState state, bool later)
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        _hidden["docs"] = _yard.Find("docs")! with { State = state };
        _yard.Gone("docs");

        if (later)
        {
            await LooksAsync(vm, ledger);
            (await SavedAsync()).ShouldBe(["docs"], "it is in a turn, as the engine has it");
            _hidden["docs"] = _hidden["docs"] with { State = SessionState.Idle };
        }

        await LooksAsync(vm, ledger, again: later, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(NotSeenToEnd(later ? 6 : 5, "the pages are online"));
        Notes(vm).ShouldBeEmpty();
    }

    /// <summary>The Yard could not be read at the first look, which says nothing of the chats: they are neither dropped for that nor caught up with in the middle of a turn.</summary>
    [WpfFact]
    public async Task A_Yard_that_does_not_answer_at_the_first_look_is_asked_again()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        _yard.Gate = new TaskCompletionSource();
        _time.Advance(RavenPanelViewModel.RestoreSettle);
        await SettleAsync();
        _time.Advance(TimeSpan.FromSeconds(3)); // it is waited for no longer
        await WithinAsync(vm.PendingLook);
        ledger.InTheMaking.ShouldBeEmpty();
        (await SavedAsync()).ShouldBe(["docs"]);

        _yard.Gate.SetResult();
        await LooksAsync(vm, ledger, again: true, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain("the pages are online." + RanToItsEnd);
    }

    /// <summary>The ledger as the panel has it, whose announcements do not come: what it makes, only who asks for it knows.</summary>
    private sealed class UnannouncedLedger(ChatLedger ledger) : IChatLedger
    {
        public event Action<ChatLedgerEntry>? Changed
        {
            add { }
            remove { }
        }

        public ChatLedgerEntry? Of(string sessionId) => ledger.Of(sessionId);

        public IReadOnlyList<ChatLedgerEntry> Entries => ledger.Entries;

        public IReadOnlyList<ChatLedgerEntry> InTheMaking => ledger.InTheMaking;

        public Task<ChatLedgerEntry?> EntryAsync(string sessionId, DateTimeOffset turnEndedAt, CancellationToken ct) => ledger.EntryAsync(sessionId, turnEndedAt, ct);

        public Task<CaughtUp> CatchUpAsync(string sessionId, DateTimeOffset after, CancellationToken ct) => ledger.CatchUpAsync(sessionId, after, ct);
    }

    /// <summary>What the ledger comes back with is before the panel as soon as it is asked for, though it is announced a moment later: what is found is not given up meanwhile.</summary>
    [WpfFact]
    public async Task What_is_found_is_reported_before_the_ledger_has_announced_it()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync(), given: l => new UnannouncedLedger(l));
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain("the pages are online." + RanToItsEnd);
        Notes(vm).ShouldBeEmpty();
    }

    /// <summary>Two Raven chats had the docs chat do something: the ledger is asked for its turn once, and each of the reports says what it is made of.</summary>
    [WpfFact]
    public async Task Two_that_follow_one_chat_are_told_of_the_turn_nobody_saw_end_alike()
    {
        var first = await StartsAsync();
        Is("docs", SessionState.Working);
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("docs", "check the links"));
        await AsksInAsync(first.Vm, 2, "have the docs published");
        await AsksInAsync(first.Vm, 3, "and the links checked");
        Is("docs", SessionState.Idle);
        var (vm, brains, ledger) = await RestartsAsync(first);
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(NotSeenToEnd(5, "the pages are online") + MissionsTests.Tell);
        Reports((FakeBrain)brains.For(Quay)).ShouldHaveSingleItem().ShouldContain(NotSeenToEnd(5, "the pages are online") + MissionsTests.Tell);
        _ledgerTeller.Asked.ShouldHaveSingleItem();
    }

    /// <summary>
    /// Two follow one chat, asked for at different times, and its last words came in between: they are the first one's, and to the second nothing has come since. Asked for from the later time on,
    /// the ledger had nothing, and both were given up.
    /// </summary>
    [WpfFact]
    public async Task Words_that_came_between_two_tasks_are_told_for_the_first_of_them()
    {
        var first = await StartsAsync();
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("docs", "check the links"));
        await AsksInAsync(first.Vm, 2, "have the docs published");
        _time.Advance(TimeSpan.FromMinutes(5));
        await AsksInAsync(first.Vm, 3, "and the links checked");
        var (vm, brains, ledger) = await RestartsAsync(first);
        SaidLast("docs", 12, "publish the pages", "the pages are online");

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(NotSeenToEnd(12, "the pages are online"));
        Reports((FakeBrain)brains.For(Quay)).ShouldBeEmpty();
        Notes(vm).ShouldBe([(ChatNumbered(vm, 2), "Nothing was seen of the \"Docs pass\" chat's task since CodeSwitchX was restarted: it is no longer followed.")], "where the talk had gone");
    }

    /// <summary>
    /// The look took a chat at work for one at rest, as it has no tab that says better, and its words from the middle of the turn are to be told. The turn's true end comes before they are, as the
    /// user was talking: that is what is told. Told already, they are what the report has, and the end is the chat's news.
    /// </summary>
    [WpfFact]
    public async Task The_true_end_of_a_turn_is_told_when_it_comes_before_the_report_on_the_chat_s_last_words()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        vm.PressMic(TalkInput.MicButton); // the user talks
        await LooksAsync(vm, ledger, with: "docs");
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await TellsAllAsync(vm);

        Reports((FakeBrain)brains.For(Harbor)).ShouldHaveSingleItem().ShouldContain(MissionsTests.Restarted + "That chat's turn has ended: it finished just now: the pages are online. ");
        (await SavedAsync()).ShouldBeEmpty();
    }

    /// <summary>
    /// The report on the chat's last words is on its way, to a brain that has only just started and takes its time, and the turn's true end is announced in that moment. What the report has it was made
    /// with, so the end is the chat's news. Taken for what the report is to tell, it was told by neither.
    /// </summary>
    [WpfFact]
    public async Task The_true_end_that_comes_while_the_report_on_the_last_words_is_on_its_way_is_news()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        vm.IsMuted = false;
        vm.SelectedChat = ChatNumbered(vm, 2);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], Says("It was at the second page when I last heard of it."));
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        await LooksAsync(vm, ledger, with: "docs");
        harbor.BeforeSent = new TaskCompletionSource();
        await TellingBeginsAsync(vm, () => Reports(harbor).Count == 1);
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await SettleAsync();
        harbor.BeforeSent.SetResult();
        await TellsAllAsync(vm);
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldContain("its last words came 5 minutes ago: it is at the second page.");
        Said().ShouldBe("It was at the second page when I last heard of it. Chat Harbor finished: the pages are online.");
        vm.Log.Where(e => e.Kind == RavenLogKind.News).ShouldHaveSingleItem().Lines.ShouldNotBeNull().ShouldHaveSingleItem().Text.ShouldBe("Harbor · Docs pass: finished");
    }

    /// <summary>The user talks before that report gets to its brain, so it is still to be told; and the turn's true end has come by the time it is. Then it tells of that.</summary>
    [WpfFact]
    public async Task A_report_on_the_last_words_that_did_not_get_to_its_brain_is_on_the_true_end_when_it_is_told_again()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        var harbor = (FakeBrain)brains.For(Harbor);
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        await LooksAsync(vm, ledger, with: "docs");
        harbor.BeforeSent = new TaskCompletionSource();
        await TellingBeginsAsync(vm, () => Reports(harbor).Count == 1);
        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        harbor.BeforeSent = null;
        _saidAt.Clear();

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await TellsAllAsync(vm);

        Reports(harbor).Count.ShouldBe(2);
        Reports(harbor)[1].ShouldContain("That chat's turn has ended: it finished just now: the pages are online. ");
    }

    /// <summary>
    /// A message is refused while the panel still looks, a minute apart, for what that had taken the place of: the look goes on as it was, and no other is begun beside it. With two of them the
    /// chat was looked at twice as often, and one gave up what the other was about to find.
    /// </summary>
    [WpfFact]
    public async Task The_panel_looks_once_a_minute_however_many_messages_are_refused_meanwhile()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "it is at the second page");
        Is("docs", SessionState.Working);
        await LooksAsync(vm, ledger);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(AnotherCall("another call", Gives("docs", "check the links", failed: true)));
        await AsksInAsync(vm, 2, "have the links checked");
        Is("docs", SessionState.Idle);
        SaidLast("docs", 0, "publish the pages", "the pages are online");

        _time.Advance(RavenPanelViewModel.RestoreLook - TimeSpan.FromSeconds(1));
        await SettleAsync();
        await WithinAsync(vm.PendingLook);
        ledger.InTheMaking.ShouldBeEmpty("the minute is not over, and no other look began with the refusal");
        _time.Advance(TimeSpan.FromSeconds(1));
        await Until(() => ledger.InTheMaking.Count == 1);
        await PassUntil(() => vm.PendingLook.IsCompleted);
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldContain("the pages are online." + RanToItsEnd);
    }

    /// <summary>
    /// The user gives the chat something new in the first seconds, which takes the place of what was followed; and that message is refused. What was followed is so again, and looked for,
    /// though nothing was left to look for as the panel looked.
    /// </summary>
    [WpfFact]
    public async Task What_a_task_that_was_not_sent_had_taken_the_place_of_is_looked_for_again()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers(AnotherCall("another call", Gives("docs", "check the links", failed: true)));
        harbor.Pause = new TaskCompletionSource(); // it is made, and its answer is not there yet
        vm.SelectedChat = ChatNumbered(vm, 2);
        Type(vm, "have the links checked");
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Action));
        await LooksAsync(vm, ledger);
        vm.PendingAfterRestart.IsCompleted.ShouldBeTrue("the new task is followed as any");

        harbor.Pause.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);

        Reports(harbor).ShouldHaveSingleItem().ShouldContain("this task: \"publish the pages\". " + MissionsTests.Restarted + "That chat's turn was not seen to end");
    }

    /// <summary>
    /// The brain is asked with the report, and not a word of it comes: it fails, does not take it, or the user talks first. No news of this run has the turn, so its card is written then:
    /// given up without one, it was gone without a word. It says of the turn what is known. So it is of one whose last words came right after the start: nobody saw it end in this run either.
    /// </summary>
    /// <param name="ended">What the card says of the turn: whether it was seen to end, before the app was closed.</param>
    [WpfTheory]
    [InlineData("the user talks", EndNotSeen)]
    [InlineData("it fails", EndNotSeen)]
    [InlineData("it does not take it", EndNotSeen)]
    [InlineData("it fails", "finished")]
    [InlineData("it fails", "failed")]
    [InlineData("it fails", EndNotSeen, 0)]
    [InlineData("it does not take it", EndNotSeen, 0)]
    public async Task A_report_after_a_restart_that_comes_to_nothing_leaves_a_card(string how, string ended, int saidMinutesAgo = 5)
    {
        var unseen = ended == EndNotSeen;
        var first = await PublishingAsTheAppClosesAsync();
        if (!unseen)
        {
            first.Vm.PressMic(TalkInput.MicButton); // the user talks on as the app is closed
            Outcomes(("docs", "the pages are online"));
            _time.Advance(TimeSpan.FromSeconds(60));
            TurnEnds("docs", SessionState.Idle, failed: ended == "failed");
            _time.Advance(ChatLedger.Settle);
            await Until(() => _ledgerStore.Saved.Count == 1);
        }

        var (vm, brains, ledger) = await RestartsAsync(first);
        vm.IsMuted = false;
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([], how == "it fails" ? [new BrainFailed("The limit is reached.")] : Says("The docs are published."));
        harbor.FailsBeforeSent = how == "it does not take it";
        if (unseen)
        {
            SaidLast("docs", saidMinutesAgo, "publish the pages", "the pages are online");
            await LooksAsync(vm, ledger, with: "docs");
        }

        await Until(() => ledger.Of("docs") is not null);
        await SettleAsync();
        if (how == "the user talks")
        {
            harbor.Gate = new TaskCompletionSource();
            await TellingBeginsAsync(vm, () => harbor.Sent.Count == 1);
            await TalksOverAsync(vm);
            harbor.Gate = null;
        }

        await TellsAllAsync(vm);
        await TellsAllAsync(vm);

        var card = vm.Log.Where(e => e.Kind == RavenLogKind.News).ShouldHaveSingleItem();
        card.Chat.ShouldBe(ChatNumbered(vm, 2));
        card.Lines.ShouldNotBeNull().ShouldHaveSingleItem().Text.ShouldBe($"Harbor · Docs pass: {ended} (older than 2 minutes)");
        vm.WhatsNewForBrain(YardMcp.OverviewChat, null).ShouldContain($"- Harbor, chat \"Docs pass\" (chat id docs): {ended}: the pages are online");
        Said().ShouldNotContain("published");
        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text.EndsWith("chat: its news card has it.", StringComparison.Ordinal)).ShouldBe(how == "it does not take it" ? 1 : 0);
        (await SavedAsync()).ShouldBeEmpty();
    }

    private const string EndNotSeen = "was not seen to end its turn";

    /// <summary>
    /// Two Raven chats follow the docs, and one turn ended both: it has one card, once both reports have come to nothing, and none where one of them told of it.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_reports_of_one_turn_leave_one_card_between_them_or_none(bool firstTells)
    {
        var first = await StartsAsync();
        Is("docs", SessionState.Working);
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("docs", "check the links"));
        await AsksInAsync(first.Vm, 2, "have the docs published");
        await AsksInAsync(first.Vm, 3, "and the links checked");
        Is("docs", SessionState.Idle);
        var (vm, brains, ledger) = await RestartsAsync(first);
        ((FakeBrain)brains.For(Harbor)).Answer = Answers([], firstTells ? Says("The pages are online.") : [new BrainFailed("The limit is reached.")]);
        ((FakeBrain)brains.For(Quay)).Answer = Answers([], [new BrainFailed("The limit is reached.")]);
        SaidLast("docs", 5, "publish the pages", "the pages are online");

        await LooksAsync(vm, ledger, with: "docs");
        await TellsAllAsync(vm);
        await TellsAllAsync(vm);

        brains.Windows.Values.Sum(b => Reports(b).Count).ShouldBe(2);
        vm.Log.Where(e => e.Kind == RavenLogKind.News).SelectMany(e => e.Lines!).Select(l => l.Text).ShouldBe(firstTells ? [] : [$"Harbor · Docs pass: {EndNotSeen} (older than 2 minutes)"]);
    }

    /// <summary>
    /// The user wants to hear no more of what is followed as its report is next, on a turn no news of this run has. Its brain is told that what the turn comes to is told as any chat's news, and so it has its
    /// card then: one, where two Raven chats had followed it.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_followed_no_longer_has_its_card_though_no_news_has_the_turn(bool byTwo)
    {
        var first = await StartsAsync();
        Is("docs", SessionState.Working);
        ((FakeBrain)first.Brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        ((FakeBrain)first.Brains.For(Quay)).Answer = Answers(Gives("docs", "check the links"));
        await AsksInAsync(first.Vm, 2, "have the docs published");
        if (byTwo)
        {
            await AsksInAsync(first.Vm, 3, "and the links checked");
        }

        Is("docs", SessionState.Idle);
        var (vm, brains, ledger) = await RestartsAsync(first);
        vm.IsMuted = false;
        ((FakeBrain)brains.For(Harbor)).Answer = AnswersEach(ChangesFollowUp(vm, "docs", drop: true, by: Harbor));
        SaidLast("docs", 5, "publish the pages", "the pages are online");
        vm.PressMic(TalkInput.MicButton); // the user talks as it is found
        await LooksAsync(vm, ledger, with: "docs");
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await AsksInAsync(vm, 2, "never mind the docs");
        await TellsAllAsync(vm);

        (await ChangesAsync()).ShouldBe(["No longer followed: the Docs pass chat. What its turn comes to is told as any chat's news."]);
        brains.Windows.Values.SelectMany(Reports).ShouldBeEmpty();
        vm.Log.Where(e => e.Kind == RavenLogKind.News).SelectMany(e => e.Lines!).Select(l => l.Text).ShouldBe([$"Harbor · Docs pass: {EndNotSeen} (older than 2 minutes)"]);
        Said().ShouldBe("Noted.");
        (await SavedAsync()).ShouldBeEmpty();
    }

    /// <summary>
    /// Two had asked the docs chat something at different times, and each is due with a turn of its own: the first with one that was seen to end before the second had asked, and the second with the
    /// chat's last words. No news has either, and with the chat followed no more both have their card.
    /// </summary>
    [WpfFact]
    public async Task Of_two_that_are_followed_no_longer_each_turn_has_its_card()
    {
        var first = await StartsAsync();
        var now = _time.GetUtcNow();
        FollowUpRecord Asked(Guid by, string task, int minutesAgo) => new(task, "docs", Harbor, "Docs pass", "Harbor", by, by, [$"have the docs chat {task}"], task, now.AddMinutes(-minutesAgo), 1,
            Aloud: false, OnlyWritten: false, WasWorking: false, null, null);
        _followUpsFile!.Save([Asked(Harbor, "publish the pages", 30), Asked(Quay, "check the links", 10)]);
        await _ledgerStore.SaveAsync(new ChatLedgerEntry("docs", Harbor, LedgerKind.Finished, now.AddMinutes(-20), "publish the pages", "the pages are online", null), CancellationToken.None);
        var (vm, brains, ledger) = await RestartsAsync(first);
        ((FakeBrain)brains.For(Harbor)).Answer = AnswersEach(ChangesFollowUp(vm, "docs", drop: true, by: Harbor));
        SaidLast("docs", 5, "check the links", "the links work");
        vm.PressMic(TalkInput.MicButton); // the user talks as it is found
        await LooksAsync(vm, ledger, with: "docs");
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await AsksInAsync(vm, 2, "never mind the docs");
        await TellsAllAsync(vm);

        brains.Windows.Values.SelectMany(Reports).ShouldBeEmpty();
        vm.Log.Where(e => e.Kind == RavenLogKind.News).SelectMany(e => e.Lines!).Select(l => l.Text).ShouldBe([
            "Harbor · Docs pass: finished (older than 2 minutes)", $"Harbor · Docs pass: {EndNotSeen} (older than 2 minutes)",
        ]);
    }

    /// <summary>A turn that ended since the app was started is news as ever, and has its card from there: one, and not another.</summary>
    [WpfFact]
    public async Task A_report_that_comes_to_nothing_leaves_a_turn_of_this_run_to_its_news()
    {
        var (vm, brains, ledger) = await RestartsAsync(await PublishingAsTheAppClosesAsync());
        ((FakeBrain)brains.For(Harbor)).Answer = Answers([], [new BrainFailed("The limit is reached.")]);
        Is("docs", SessionState.Working);

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        await TellsAllAsync(vm);

        vm.Log.Where(e => e.Kind == RavenLogKind.News).ShouldHaveSingleItem().Lines.ShouldNotBeNull().ShouldHaveSingleItem().Text.ShouldBe("Harbor · Docs pass: finished");
    }

    [WpfFact]
    public async Task Closed_again_before_the_chats_had_their_time_the_app_looks_for_nothing()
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

        (await vm.ChangeFollowUpAsync(YardMcp.OverviewChat, null, drop: true)).ShouldBe("Nothing is followed now." + WatchInstead);
        (await SavedAsync()).ShouldBe(["docs"]);
    }
}
