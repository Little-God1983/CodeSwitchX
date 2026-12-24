using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Tests.Raven.Measure;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #502: the measuring of the prompts asks its brains without a panel, with a text it composes itself (<see cref="QuestionText"/>). Here that text is held to the
/// one the panel gives its brain in the same state, to the letter. When the panel words it otherwise these fail, and the composer is to follow.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    /// <summary>What the panel of <see cref="BriefedVmAsync"/> goes by.</summary>
    /// <param name="at">When it asked; now, when not given.</param>
    /// <param name="followed">What it follows, for the brain that is asked; nothing, when not given.</param>
    private async Task<Known> KnownAsync(ChatLedger ledger, ChatAsks? asks = null, DateTimeOffset? at = null, IReadOnlyList<Missions.FollowedLine>? followed = null)
    {
        static YardWorkspace Window(Guid id, string name, int number) => new(id, name, "Apps", "", [], [], number);
        return new Known([Window(Lighthouse, "Lighthouse", 1), Window(Harbor, "Harbor", 2), Window(Quay, "Quay", 3)], await _yard.ChatsAsync(CancellationToken.None),
            [.. ledger.InTheMaking.Concat(ledger.Entries).DistinctBy(e => e.SessionId)], followed ?? [], asks?.Open() ?? [], _notes, at ?? _time.GetUtcNow());
    }

    private static ChatAsk QuestionOf(string session, string id, DateTimeOffset at) => new(id,
        new HookEvent { SessionId = session, EventName = "PreToolUse", At = at, ToolName = "AskUserQuestion", ToolUseId = id },
        [new ChatQuestion("Which format?", "Format", [new ChatQuestionOption("Markdown", null), new ChatQuestionOption("HTML", null)], false)]);

    [WpfFact]
    public async Task The_Measure_asks_chat_zero_as_the_panel_does()
    {
        var (vm, _, asks, ledger) = await BriefedVmAsync(notes: _notes);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _yard.Now("lamp", SessionState.Working, since: _time.GetUtcNow());
        _ = asks.HoldAsync(QuestionOf("crane", "q1", _time.GetUtcNow()), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
        _yard.Now("crane", SessionState.Waiting, needsYou: true);

        await AsksInAsync(vm, 0, "What's going on?");

        var known = await KnownAsync(ledger, asks);
        _brain.Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 0, "What's going on?", known.Cards));
        _brain.Asked[0].ShouldContain("Chat 3, Quay (1 card waiting)");
    }

    [WpfFact]
    public async Task The_Measure_asks_a_window_s_chat_as_the_panel_does()
    {
        var (vm, brains, asks, ledger) = await BriefedVmAsync(notes: _notes);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await EndsWithAsync(ledger, "lamp", "the timer counts down");

        await AsksInAsync(vm, 1, "how far is it?");
        await AsksInAsync(vm, 2, "publish them");

        var known = await KnownAsync(ledger, asks);
        brains.Windows[Lighthouse].Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 1, "how far is it?", []));
        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 2, "publish them", []));
    }

    /// <summary>Each chat is given the notes that hold there: a window's its own and those for everything, chat 0 all of them.</summary>
    [WpfTheory]
    [InlineData(2, "(everything) Answer in short sentences; (Harbor) never delete branches.]")]
    [InlineData(3, "(everything) Answer in short sentences; (Quay) (old) push at noon.]")]
    [InlineData(0, "(everything) Answer in short sentences; (Harbor) never delete branches; (Quay) (old) push at noon.]")]
    public async Task The_Measure_asks_with_the_notes_as_the_panel_does(int chat, string notes)
    {
        _notes.Add(null, "Answer in short sentences.");
        _notes.Add(Harbor, "never delete branches");
        _notes.Add(Quay, "[old]\npush at noon");
        var (vm, brains, _, ledger) = await BriefedVmAsync(notes: _notes);

        await AsksInAsync(vm, chat, "merge it");

        var asked = chat == 0 ? _brain.Asked : ((FakeBrain)brains.For(chat == 2 ? Harbor : Quay)).Asked;
        asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger), chat, "merge it", []));
        asked[0].ShouldStartWith("[Notes the user told you to keep: " + notes);
    }

    /// <summary>A card goes with the first question after it came, in its own window's chat; the briefing says that it waits with every one.</summary>
    [WpfFact]
    public async Task The_Measure_tells_of_a_card_as_the_panel_does()
    {
        var (vm, brains, asks, ledger) = await BriefedVmAsync(notes: _notes);
        _ = asks.HoldAsync(QuestionOf("docs", "q1", _time.GetUtcNow()), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("crane", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Count(e => e.Ask is { ShownIn: not null }) == 2);
        _yard.Now("docs", SessionState.Waiting, needsYou: true);
        _yard.Now("crane", SessionState.Waiting, needsYou: true);

        await AsksInAsync(vm, 2, "the first one");
        await AsksInAsync(vm, 2, "or no, the other one");
        await AsksInAsync(vm, 3, "allow it");

        var known = await KnownAsync(ledger, asks);
        brains.Windows[Harbor].Asked.ShouldBe([QuestionText.Of(known, 2, "the first one", known.Cards), QuestionText.Of(known, 2, "or no, the other one", [])]);
        brains.Windows[Harbor].Asked[0].ShouldContain("asks, and waits for the answer here: \"Which format?\" (one of: Markdown, HTML). answer_question answers it.]\n");
        brains.Windows[Quay].Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 3, "allow it", known.Cards));
        brains.Windows[Quay].Asked[0].ShouldContain("permission to run a command: npm test (ask id p1). ");
    }

    [WpfFact]
    public async Task The_Measure_tells_of_two_cards_at_once_as_the_panel_does()
    {
        var (vm, brains, asks, ledger) = await BriefedVmAsync(notes: _notes);
        _ = asks.HoldAsync(PermittingIn("docs", "p1"), CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(5));
        _ = asks.HoldAsync(PermittingIn("docs", "p2"), CancellationToken.None);
        await Until(() => vm.Log.Count(e => e.Ask is { ShownIn: not null }) == 2);

        await AsksInAsync(vm, 2, "deny both");

        var known = await KnownAsync(ledger, asks);
        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 2, "deny both", known.Cards));
    }

    /// <summary>
    /// The panel also tells a window's brain that the user was given the news of a turn, for ten minutes. The composer leaves that out, and so a case has such a
    /// chat finish longer ago (<see cref="ScenarioChat.Finished"/>): then the panel has nothing of it to tell either.
    /// </summary>
    [WpfFact]
    public async Task The_Measure_leaves_out_news_the_panel_no_longer_hands_on()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync(news: true, notes: _notes);
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten");
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));
        var ago = TimeSpan.FromMinutes(new ScenarioChat("Harbor", "Docs pass", null).Finished("the pages are rewritten").Since);
        _time.Advance(ago);

        await AsksInAsync(vm, 2, "publish them");

        ago.ShouldBeGreaterThan(RavenPanelViewModel.ToldNewsLifetime);
        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger), 2, "publish them", []));
    }

    /// <summary>
    /// "Next question" with a card open and "go to chat 2" the panel takes itself: no brain hears of them. The cases that have the user say them do so once Raven has
    /// asked something, where they may be the answer (#507; <see cref="MeasureCasesTests"/>).
    /// </summary>
    [WpfTheory]
    [InlineData("Next question.", 1)]
    [InlineData("Go to chat 2.", 2)]
    public async Task The_Measure_says_what_the_panel_takes_itself_only_where_it_asks_a_brain(string words, int goesTo)
    {
        var (vm, _, asks, _) = await BriefedVmAsync();
        _ = asks.HoldAsync(QuestionOf("lamp", "q1", _time.GetUtcNow()), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));

        await AsksInAsync(vm, 0, words);
        _brain.Asked.ShouldBeEmpty();
        vm.SelectedChat.ShouldBe(ChatNumbered(vm, goesTo));

        _brain.Answer = _ => [new BrainText("Close the Docs pass chat?")];
        await AsksInAsync(vm, 0, "Close the docs chat in Harbor.");
        await AsksInAsync(vm, 0, words);

        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldEndWith($"]\n{words}");
        vm.SelectedChat.ShouldBe(vm.YardChat);
    }

    [WpfFact]
    public async Task The_Measure_reports_as_the_panel_does()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _notes.Add(Harbor, "never delete branches");
        var harbor = (FakeBrain)brains.For(Harbor);
        DateTimeOffset at = default;
        var answers = Answers(Gives("docs", "publish the pages"), Says("The pages are online."));
        harbor.Answer = text =>
        {
            at = _time.GetUtcNow();
            return answers(text);
        };

        await AsksInAsync(vm, 2, ThenTheReaders);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online | it asks whether to delete the old ones");
        await TellsAllAsync(vm);

        var report = new ReportTurn("Docs pass", [ThenTheReaders], "publish the pages");
        harbor.Reported.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger, at: at), 2, report, harbor));
        harbor.Reported[0].ShouldContain("[Report from CodeSwitchX");
    }

    /// <summary>
    /// What is followed goes along with every question, in the chat it was asked in and in any other, and with a report what else is (#503). By the rig's own lines of the same
    /// follow-ups: how a case's are made (<see cref="ScenarioYard.FollowedIn"/>) is held there.
    /// </summary>
    [WpfFact]
    public async Task The_Measure_tells_of_what_is_followed_as_the_panel_does()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        DateTimeOffset at = default;
        var answers = AnswersEach([.. Gives("docs", "publish the pages"), .. Gives("crane", "log the cranes")], Says("The docs."));
        harbor.Answer = text =>
        {
            at = _time.GetUtcNow();
            return answers(text);
        };
        await AsksInAsync(vm, 2, "have the pages published and the cranes logged");
        var noted = at;
        _yard.Now("docs", SessionState.Working);
        _time.Advance(TimeSpan.FromMinutes(5));
        var docs = new Missions.FollowedLine("Docs pass", "Harbor", "docs", UserLineTests.Said("have the pages published and the cranes logged"), "publish the pages", noted, Missions.Standing.Works, null);
        var crane = docs with { Title = "Crane log", Workspace = "Quay", SessionId = "crane", Sent = "log the cranes", Stands = Missions.Standing.AtRest };

        await AsksInAsync(vm, 2, "what are you waiting for?");
        await AsksInAsync(vm, 0, "what are you waiting for?");

        harbor.Asked[1].ShouldBe(QuestionText.Of(await KnownAsync(ledger, followed: [docs, crane]), 2, "what are you waiting for?", []));
        _brain.Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger, followed: [docs with { AskedElsewhere = "chat 2 Harbor" }, crane with
        {
            AskedElsewhere = "chat 2 Harbor",
        }]), 0, "what are you waiting for?", []));

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        harbor.Reported.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger, at: at, followed: [crane]), 2,
            new ReportTurn("Docs pass", ["have the pages published and the cranes logged"], "publish the pages"), harbor));
        harbor.Reported[0].ShouldContain("[Follow-ups: ");
    }

    /// <summary>A yes to what Raven had offered goes with that, in front of a question and in the report (#511).</summary>
    [WpfFact]
    public async Task The_Measure_tells_of_what_the_user_answered_as_the_panel_does()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        DateTimeOffset at = default;
        await SaysYesToTheLinkCheckAsync(vm, harbor);
        var noted = _time.GetUtcNow();
        harbor.Answer = _ =>
        {
            at = _time.GetUtcNow();
            return Says("The docs.");
        };
        _yard.Now("docs", SessionState.Working);
        _time.Advance(TimeSpan.FromMinutes(5));
        string[] said = ["have the pages published", "Yes, please."];
        string?[] answers = [null, LinksThen];

        await AsksInAsync(vm, 2, "what are you waiting for?");

        harbor.Asked[^1].ShouldBe(QuestionText.Of(await KnownAsync(ledger, followed: [new Missions.FollowedLine("Docs pass", "Harbor", "docs", QuestionText.LinesOf(said, answers),
            "publish the pages", noted, Missions.Standing.Works, null)]), 2, "what are you waiting for?", []));
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        harbor.Reported.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger, at: at), 2, new ReportTurn("Docs pass", said, "publish the pages") { Answers = answers }, harbor));
        harbor.Reported[0].ShouldContain($"\"Yes, please.\" (said right after Raven had asked them: \"{LinksThen}\")");
    }

    /// <summary>A watch hands no task out, and a request on its last step leaves no room for another: both are said in the report.</summary>
    [WpfFact]
    public async Task The_Measure_reports_of_a_watched_chat_as_the_panel_does()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var docs = (await _yard.ChatsAsync(CancellationToken.None)).Single(c => c.Id == "docs");
        DateTimeOffset at = default;
        harbor.Answer = text =>
        {
            at = _time.GetUtcNow();
            if (!text.Contains("[Report from CodeSwitchX"))
            {
                vm.Watch(YardMcp.ChatKey(Harbor, overview: false), docs); // as watch_chat does, while the brain answers
            }

            return Says("Fine.");
        };
        _yard.Now("docs", SessionState.Working);

        await AsksInAsync(vm, 2, "tell me when it is done");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var known = await KnownAsync(ledger, at: at);
        harbor.Reported.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(known, 2, new ReportTurn("Docs pass", ["tell me when it is done"], Task: null), harbor));
        QuestionText.Of(known, 2, new ReportTurn("Docs pass", ["tell me when it is done"], Task: null) { Step = Missions.MostSteps }, harbor)
            .ShouldContain("Take no further step now");
        QuestionText.Of(known, 2, new ReportTurn("Docs pass", ["tell me when it is done"], Task: null) { Restored = true }, harbor).ShouldContain("Take no further step now");
    }
}
