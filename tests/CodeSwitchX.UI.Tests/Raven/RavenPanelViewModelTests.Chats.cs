using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// One Raven for every project (#534): each entry names its project, the Yard (0) holds what belongs to no single one, and a number opens its project.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private static readonly Guid ContentAutomatorX = FakeYardDirectory.WorkspaceOf("ContentAutomatorX");
    private static readonly Guid CodeSwitchX = FakeYardDirectory.WorkspaceOf("CodeSwitchX");

    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks)> ChatsVmAsync()
    {
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry", "contentautomatorx-1a");
        _yard.Show("b", "CodeSwitchX", "Release notes", "codeswitchx-2b");
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, asks: asks, yard: _yard);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX"), (ContentAutomatorX, 3, "ContentAutomatorX")]);
        return (vm, asks);
    }

    private ChatAsk PermittingIn(string session, string id) => new(id,
        new HookEvent { SessionId = session, EventName = "PermissionRequest", At = _time.GetUtcNow(), ToolName = "Bash", ToolInputHash = id },
        [], new ChatPermission("Bash", "run a command", "npm test", null));

    private static RavenChat ChatNumbered(RavenPanelViewModel vm, int number) => vm.Chats.Single(c => c.Number == number);

    [WpfFact]
    public void The_list_is_the_yard_then_each_project_by_number()
    {
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance);

        vm.SetWorkspaces([(ContentAutomatorX, 3, "ContentAutomatorX"), (CodeSwitchX, 1, "CodeSwitchX")]);

        vm.Chats.Select(c => c.Label).ShouldBe(["0 Yard", "1 CodeSwitchX", "3 ContentAutomatorX"]);
    }

    [WpfFact]
    public async Task The_log_has_every_projects_entries_in_time_order()
    {
        var (vm, asks) = await ChatsVmAsync();

        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        Type(vm, "what is waiting?");
        await WithinAsync(vm.PendingAnswers);
        _ = asks.HoldAsync(PermittingIn("b", "p2"), CancellationToken.None);

        await SettleAsync();
        vm.Log.Where(e => e.Kind != RavenLogKind.Raven).Select(e => (e.Kind, e.Chat.Number))
            .ShouldBe([(RavenLogKind.Permission, 3), (RavenLogKind.You, 0), (RavenLogKind.Permission, 1)]);
    }

    [WpfTheory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Every_question_goes_to_the_one_brain(int? onScreen)
    {
        var (vm, _) = await ChatsVmAsync();
        vm.Shows(onScreen is { } number ? ChatNumbered(vm, number).WorkspaceId : null);

        Type(vm, "what is going on?");
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.ShouldHaveSingleItem().ShouldEndWith("what is going on?");
        vm.Log.Select(e => e.Chat).ShouldAllBe(c => c == vm.YardChat, "the talk is of no project in particular, whatever is on screen");
    }

    [WpfFact]
    public async Task A_removed_project_leaves_the_list_and_what_the_log_has_of_it_stays()
    {
        var (vm, asks) = await ChatsVmAsync();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        vm.Shows(ContentAutomatorX);

        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX")]);

        await SettleAsync();
        vm.Chats.Select(c => (c.Label, c.IsOnScreen)).ShouldBe([("0 Yard", true), ("1 CodeSwitchX", false)]);
        vm.Log.ShouldHaveSingleItem().Chat.Name.ShouldBe("ContentAutomatorX");
    }

    /// <summary>
    /// A window removed while its chat waits on a card: the card goes to its chat's VS Code tab (#135), never to chat 0,
    /// which answers no card. Its entries stay in Activity.
    /// </summary>
    [WpfFact]
    public async Task A_removed_window_s_open_card_goes_to_vs_code_not_to_chat_zero()
    {
        var (vm, asks) = await ChatsVmAsync();
        var held = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        vm.Shows(ChatNumbered(vm, 3).WorkspaceId);
        Type(vm, "hello");
        await WithinAsync(vm.PendingAnswers);
        var card = vm.Log.Single(e => e.Kind == RavenLogKind.Permission).Ask.ShouldNotBeNull();

        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX")]);

        await WithinAsync(held);
        (card.IsOpen, card.Outcome).ShouldBe((false, "Left to VS Code: answer it in the chat's tab."));
        vm.YardChat.IsWaiting.ShouldBeFalse();
    }

    /// <summary>
    /// #148: a card whose window is removed while it is named (the remove asked meanwhile, say) is asked in its VS Code tab:
    /// no card of it is in chat 0, or anywhere in the panel; a note says where it waits.
    /// </summary>
    [WpfFact]
    public async Task A_card_whose_window_goes_while_it_is_named_goes_to_vs_code_with_a_note()
    {
        var (vm, asks) = await ChatsVmAsync();
        _yard.Gate = new TaskCompletionSource();
        var held = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None); // chat 3's, being named
        vm.OpenQuestions.ShouldBe(1);

        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX")]);
        _yard.Gate.SetResult();

        await WithinAsync(held);
        await SettleAsync();
        asks.IsHeld("p1").ShouldBeFalse("its tab asks it");
        vm.Log.ShouldHaveSingleItem().Text.ShouldBe("A permission prompt from ContentAutomatorX · Fix the upload retry went to its VS Code tab: "
            + "Raven found no window's chat for it.");
        (vm.OpenQuestions, vm.YardChat.IsWaiting).ShouldBe((0, false));
    }

    /// <summary>#148: a card the naming finds on no tile goes to VS Code with a note where the user is: they learn where it waits.</summary>
    [WpfFact]
    public async Task A_card_found_on_no_tile_goes_to_vs_code_with_a_note()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.Shows(ChatNumbered(vm, 3).WorkspaceId);

        var held = asks.HoldAsync(PermittingIn("zz", "p1"), CancellationToken.None);

        await WithinAsync(held);
        await SettleAsync();
        asks.IsHeld("p1").ShouldBeFalse();
        vm.Log.ShouldNotContain(e => e.Ask != null);
        vm.Log.ShouldHaveSingleItem().Text.ShouldBe("A permission prompt from a chat went to its VS Code tab: Raven found no window's chat for it.");
        (vm.OpenQuestions, vm.YardChat.IsWaiting).ShouldBe((0, false));
    }

    /// <summary>A card whose entry the log let go of still waits: removing its window leaves it to VS Code too.</summary>
    [WpfFact]
    public async Task A_removed_window_s_card_the_log_let_go_of_still_goes_to_vs_code()
    {
        var (vm, asks) = await ChatsVmAsync();
        var held = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        for (var i = 0; i < RavenPanelViewModel.MaximumLogEntries; i++)
        {
            vm.Note("A note.");
        }

        await SettleAsync();
        vm.Log.ShouldNotContain(e => e.Ask != null);
        vm.OpenCardsOf(ContentAutomatorX).ShouldBe(1, "it still waits");
        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX")]);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Outcome.ShouldBe(ChatAskOutcome.ToVsCode);
        await SettleAsync();
        vm.YardChat.IsWaiting.ShouldBeFalse();
    }

    /// <summary>What Raven says of a card in a window's chat goes to that chat, as for chat 0's.</summary>
    [WpfFact]
    public async Task The_lines_about_a_window_s_card_go_to_its_chat()
    {
        var (vm, asks) = await ChatsVmAsync();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);

        asks.Propose("p1", true);

        vm.Log.Select(e => (e.Kind, e.Chat.Number)).ShouldBe([(RavenLogKind.Permission, 3), (RavenLogKind.Raven, 3)]);
    }

    [WpfFact]
    public async Task The_open_cards_of_a_window_are_counted()
    {
        var (vm, asks) = await ChatsVmAsync();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("a", "p2"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("b", "p3"), CancellationToken.None);

        (vm.OpenCardsOf(ContentAutomatorX), vm.OpenCardsOf(CodeSwitchX), vm.OpenCardsOf(Guid.NewGuid())).ShouldBe((2, 1, 0));
    }

    /// <summary>A window's chat carries its tile: its marks follow it.</summary>
    [WpfFact]
    public void A_window_s_chat_carries_its_tile()
    {
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance);
        var yard = ShellTestHarness.CreateYardWithoutInit();
        var tile = new CodeSwitchX.UI.Yard.WorkspaceTileViewModel(new CodeSwitchX.Core.Workspaces.Workspace { Id = CodeSwitchX, Name = "CodeSwitchX", Number = 1 }, yard);

        vm.SetWorkspaces([tile]);
        tile.ShowGit([new CodeSwitchX.UI.Yard.GitLine(null, "main", 2)]);

        var chat = ChatNumbered(vm, 1);
        chat.Tile.ShouldBeSameAs(tile);
        chat.Tile!.GitLines.ShouldHaveSingleItem().GitStateLabel.ShouldBe("2 changed");
    }

    [WpfTheory]
    [InlineData("Chat drei")]
    [InlineData("open chat three")]
    [InlineData("go to chat 3")]
    public async Task Chat_three_opens_that_project(string words)
    {
        var (vm, _) = await ChatsVmAsync();
        Guid? opened = null;
        vm.CabRequested += (_, id) => opened = id;

        Type(vm, words);

        await SettleAsync();
        opened.ShouldBe(ContentAutomatorX);
        _brain.Asked.ShouldBeEmpty("no brain turn for it");
        vm.Log.ShouldBeEmpty("it is navigation, not a question");
        await Until(() => string.Join(" ", _speech.Spoken) == "ContentAutomatorX.");
    }

    [WpfFact]
    public async Task Chat_zero_opens_the_yard()
    {
        var (vm, _) = await ChatsVmAsync();
        var yard = false;
        vm.YardRequested += (_, _) => yard = true;

        Type(vm, "chat zero");

        yard.ShouldBeTrue();
        await Until(() => string.Join(" ", _speech.Spoken) == "The Yard.");
    }

    [WpfFact]
    public async Task A_click_on_a_project_opens_it_and_on_0_the_yard()
    {
        var (vm, _) = await ChatsVmAsync();
        List<string> opened = [];
        vm.CabRequested += (_, id) => opened.Add(vm.Chats.Single(c => c.WorkspaceId == id).Label);
        vm.YardRequested += (_, _) => opened.Add("Yard");

        vm.OpenChatCommand.Execute(ChatNumbered(vm, 3));
        vm.OpenChatCommand.Execute(vm.YardChat);

        opened.ShouldBe(["3 ContentAutomatorX", "Yard"]);
        vm.IsOpen.ShouldBeTrue("the talk stays as it is");
    }

    [WpfFact]
    public async Task A_number_no_project_has_is_said_and_nothing_opens()
    {
        var (vm, _) = await ChatsVmAsync();
        var opened = false;
        vm.CabRequested += (_, _) => opened = true;
        vm.YardRequested += (_, _) => opened = true;

        Type(vm, "chat nine");

        await SettleAsync();
        opened.ShouldBeFalse();
        vm.Log.ShouldHaveSingleItem().Text.ShouldBe("There is no project 9.");
        _brain.Asked.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Stepping_goes_round_the_list_from_the_project_on_screen()
    {
        var (vm, _) = await ChatsVmAsync();
        vm.CabRequested += (_, id) => vm.Shows(id); // as the shell does
        vm.YardRequested += (_, _) => vm.Shows(null);

        vm.StepChat(-1).Label.ShouldBe("3 ContentAutomatorX");
        vm.StepChat(1).Label.ShouldBe("0 Yard");
        vm.StepChat(1).Label.ShouldBe("1 CodeSwitchX");
    }

    /// <summary>Raven just asked something: "chat three" may be the answer, so it goes to the brain (which can still open it).</summary>
    [WpfFact]
    public async Task Chat_three_right_after_raven_asks_something_answers_the_brain()
    {
        var (vm, _) = await ChatsVmAsync();
        var opened = 0;
        vm.CabRequested += (_, _) => opened++;
        _brain.Answer = _ => [new BrainText("Should I start it in chat 3 or chat 1?")];
        Type(vm, "start the release notes");
        await WithinAsync(vm.PendingAnswers);

        _brain.Answer = _ => [new BrainText("Starting it in chat 3.")];
        Type(vm, "chat three");
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.Last().ShouldEndWith("chat three");
        opened.ShouldBe(0);

        Type(vm, "chat three"); // its answer asked nothing: a number again
        opened.ShouldBe(1);
    }

    [WpfFact]
    public void What_raven_says_on_opening_a_project_opens_none_itself()
    {
        foreach (var chat in new[] { RavenChat.Yard(), RavenChat.Of(Guid.NewGuid(), 3, "ContentAutomatorX") })
        {
            SpokenChatSwitch.TryRead(RavenPanelViewModel.OpenedLine(chat), out _).ShouldBeFalse("heard back through speakers, it must not open it again");
        }
    }

    /// <summary>A bare yes is for the one talk's read-back: opening another project by a click or a hotkey says nothing to it, saying a number ends it, as any words do.</summary>
    [WpfFact]
    public async Task Opening_a_project_keeps_an_allow_waiting_for_a_yes_and_saying_one_ends_it()
    {
        var (vm, asks) = await ChatsVmAsync();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        asks.Propose("p1", true);

        vm.OpenNumbered(1);
        asks.Proposed.ShouldNotBeNull();

        Type(vm, "chat one");
        asks.Proposed.ShouldBeNull();
    }

    /// <summary>"Chat three" and a question said right behind it, before either was transcribed: the first opens the project, the second is asked, in that order.</summary>
    [WpfFact]
    public async Task A_question_said_right_after_a_number_is_asked_with_that_project_on_screen()
    {
        var first = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(first.Task, Task.FromResult(Transcript("what is it doing", TimeSpan.FromSeconds(2))));
        var (vm, _) = await ChatsVmAsync();
        List<string> order = [];
        vm.CabRequested += (_, id) =>
        {
            order.Add("opened");
            vm.Shows(id); // as the shell does
        };
        _brain.Answer = _ =>
        {
            order.Add("asked");
            return [new BrainText("Fixing the retry.")];
        };
        var said = await QueueClipsAsync(vm, 2);

        first.SetResult(Transcript("chat three", TimeSpan.FromSeconds(2)));
        await WithinAsync(Task.WhenAll(said));
        await WithinAsync(vm.PendingAnswers);

        order.ShouldBe(["opened", "asked"]);
    }

    [WpfFact]
    public async Task A_sentence_about_a_chat_goes_to_the_brain()
    {
        var (vm, _) = await ChatsVmAsync();

        Type(vm, "what is chat three doing");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Words.ShouldBe(["what is chat three doing"]);
    }

    /// <summary>A turn that only looked something up asked nothing, whatever an earlier answer asked.</summary>
    [WpfFact]
    public async Task A_turn_without_words_asked_nothing()
    {
        var (vm, _) = await ChatsVmAsync();
        Guid? opened = null;
        vm.CabRequested += (_, id) => opened = id;
        _brain.Answer = _ => [new BrainText("Which one?")];
        Type(vm, "open it");
        await WithinAsync(vm.PendingAnswers);
        _brain.Answer = _ => [new BrainToolCall("t1", "list_chats", "{}")];
        Type(vm, "the first");
        await WithinAsync(vm.PendingAnswers);

        Type(vm, "chat three");

        opened.ShouldBe(ContentAutomatorX, "asked nothing, so it is a number to open");
    }
}
