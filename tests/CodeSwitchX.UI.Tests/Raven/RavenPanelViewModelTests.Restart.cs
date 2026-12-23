using CodeSwitchX.Conductor;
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
