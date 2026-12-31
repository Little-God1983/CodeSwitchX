using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>
/// Raven is one for every project (#534): its tools take what is on screen where that is enough, the only one that fits of all where it is not, and
/// ask where nothing says which.
/// </summary>
public sealed class ChatScopeTests
{
    private readonly FakeYard _yard = new();
    private readonly FakeActions _actions = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_scope_is_read_from_the_chat_header()
    {
        var context = new DefaultHttpContext();
        ChatScope.Of(context).ShouldBe(ChatScope.None);
        ChatScope.Of(null).ShouldBe(ChatScope.None);

        context.Request.Headers[YardMcp.ChatHeader] = YardMcp.RavenChat;
        ChatScope.Of(context).ShouldBe(ChatScope.Raven);
        ChatScope.Raven.Key.ShouldBe(YardMcp.RavenChat);

        foreach (var other in new[] { FakeYard.DiffusionId.ToString("D"), "overview", "not a chat" })
        {
            context.Request.Headers[YardMcp.ChatHeader] = other;
            ChatScope.Of(context).ShouldBe(new ChatScope(false, Unknown: true), "a header that is not Raven's is no caller without one");
        }
    }

    [Fact]
    public async Task List_chats_lists_every_project_s_chats_unless_one_is_named()
    {
        var tools = new YardTools(_yard, scope: ChatScope.Raven);

        (await tools.ListChats(cancellationToken: Ct)).Count.ShouldBe(3);
        (await tools.ListChats(workspace: "all", cancellationToken: Ct)).Count.ShouldBe(3);
        (await tools.ListChats(workspace: "CodeSwitchX", cancellationToken: Ct)).Select(c => c.Title).ShouldBe(["Speech gate", "Raven brain"]);
    }

    [Fact]
    public async Task A_chat_Raven_starts_says_that_it_was_Raven()
    {
        await new YardActionTools(_yard, _actions, scope: ChatScope.Raven).StartChat("CodeSwitchX", cancellationToken: Ct);
        _actions.StartedFrom.ShouldBe(YardMcp.RavenChat);

        await new YardActionTools(_yard, _actions, scope: ChatScope.None).StartChat("CodeSwitchX", cancellationToken: Ct);
        _actions.StartedFrom.ShouldBeNull();
    }

    [Fact]
    public async Task Each_tool_that_acts_on_or_looks_at_one_project_says_which_the_talk_is_about()
    {
        var looking = new YardTools(_yard, scope: ChatScope.Raven, actions: _actions);
        var acting = new YardActionTools(_yard, _actions, scope: ChatScope.Raven);

        await looking.ListChats(workspace: "CodeSwitchX", cancellationToken: Ct);
        await looking.ListChats(cancellationToken: Ct);
        await looking.GetChat("cccc", Ct);
        await acting.StopChat("aaaa", Ct);
        await acting.WatchChat("aaaa", Ct);
        await acting.ChangeFollowUp("aaaa", cancellationToken: Ct);
        await acting.ChangeFollowUp(cancellationToken: Ct);
        await acting.OpenWorkspace("CodeSwitchX", cancellationToken: Ct);
        await acting.BackToYard(Ct);

        _actions.Acted.ShouldBe(
        [
            (YardMcp.RavenChat, FakeYard.CodeSwitchXId, null),
            (YardMcp.RavenChat, FakeYard.DiffusionId, "cccccccc-0003"),
            (YardMcp.RavenChat, FakeYard.CodeSwitchXId, "aaaaaaaa-0001"),
            (YardMcp.RavenChat, FakeYard.CodeSwitchXId, "aaaaaaaa-0001"),
            (YardMcp.RavenChat, FakeYard.CodeSwitchXId, "aaaaaaaa-0001"),
            (YardMcp.RavenChat, FakeYard.CodeSwitchXId, null),
        ], "every project's chats is about none of them, nor is the one follow-up there is; going back to the Yard ends no talk");
    }

    /// <summary>The project shows, so the talk is about it, also when its chat could not be brought to the front.</summary>
    [Fact]
    public async Task A_project_opened_with_its_chat_not_brought_to_the_front_is_what_the_talk_is_about()
    {
        _actions.Refusal = "CodeSwitchX is open, but the chat Speech gate is not in front.";

        await Should.ThrowAsync<McpException>(() => new YardActionTools(_yard, _actions, scope: ChatScope.Raven).OpenWorkspace(chat: "aaaa", cancellationToken: Ct));

        _actions.Acted.ShouldBe([(YardMcp.RavenChat, (Guid?)FakeYard.CodeSwitchXId, null)]);
    }

    [Fact]
    public async Task Stop_it_stops_the_only_one_at_work_of_all_projects()
    {
        (await RavensTools().StopChat(cancellationToken: Ct)).ShouldBe("stopped");

        _actions.Stopped.ShouldNotBeNull().Title.ShouldBe("Speech gate");
    }

    [Fact]
    public async Task Stop_it_stops_the_chat_on_screen()
    {
        _yard.Chats[2] = _yard.Chats[2] with { State = SessionState.Working, OnScreen = true };

        await RavensTools().StopChat(cancellationToken: Ct);

        _actions.Stopped.ShouldNotBeNull().Title.ShouldBe("Installer icons");
    }

    /// <summary>#548: a question about it is asked of the one being read, and that can be opened again; the others are not offered in its place.</summary>
    [Theory]
    [InlineData(false, "an earlier chat that does not run", "reopen_chat with the id old-lamp opens it again")]
    [InlineData(true, "an idle chat that the Yard hides", "once it is back on the Yard")]
    public async Task What_is_asked_of_this_chat_is_not_asked_of_another_while_the_user_reads_an_earlier_one(bool hidden, string what, string way)
    {
        _yard.EarlierOnScreen = new ChatRead("old-lamp-0001", "Fix the lamp", hidden);
        var tools = RavensTools();

        foreach (var ask in new Func<Task>[] { () => tools.SummarizeChat(cancellationToken: Ct), () => tools.AskAboutChat("Did the tests pass?", cancellationToken: Ct),
            () => tools.ShowInChat("last_change", cancellationToken: Ct), () => tools.ReadChatAnswer(cancellationToken: Ct) })
        {
            var said = (await Should.ThrowAsync<McpException>(ask)).Message;
            said.ShouldStartWith($"The user has Fix the lamp on screen, {what}, so nothing was done.");
            said.ShouldContain(way);
            said.ShouldNotContain("Installer icons");
        }
    }

    /// <summary>#548: it is not said to be gone, as it cannot be opened again: it is still there.</summary>
    [Fact]
    public async Task Stop_it_stops_none_while_the_user_reads_an_idle_chat_the_Yard_hides()
    {
        _yard.EarlierOnScreen = new ChatRead("old-lamp-0001", "Fix the lamp", Hidden: true);

        (await Should.ThrowAsync<McpException>(() => RavensTools().StopChat(cancellationToken: Ct))).Message
            .ShouldStartWith("The user has Fix the lamp on screen, an idle chat that the Yard hides, so nothing was done.");
    }

    /// <summary>#548: they mean what they look at, which does not run, and no word of theirs was of the one that does.</summary>
    [Fact]
    public async Task Stop_it_stops_none_while_the_user_reads_an_earlier_chat()
    {
        _yard.EarlierOnScreen = new ChatRead("old-lamp-0001", "Fix the lamp");

        var error = await Should.ThrowAsync<McpException>(() => RavensTools().StopChat(cancellationToken: Ct));

        error.Message.ShouldStartWith("The user has Fix the lamp on screen, an earlier chat that does not run, so nothing was done.");
        error.Message.ShouldContain("Speech gate in CodeSwitchX (id aaaaaaaa)");
        _actions.Stopped.ShouldBeNull();
    }

    [Fact]
    public async Task Stop_it_asks_which_of_two()
    {
        _yard.Chats[2] = _yard.Chats[2] with { State = SessionState.Working };

        var error = await Should.ThrowAsync<McpException>(() => RavensTools().StopChat(cancellationToken: Ct));

        error.Message.ShouldContain("Speech gate in CodeSwitchX (id aaaaaaaa)");
        error.Message.ShouldContain("Installer icons in Diffusion-Full (id cccccccc)");
        error.Message.ShouldContain("ask them which");
        _actions.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Stop_it_where_no_chat_works_stops_nothing()
    {
        _yard.Chats[0] = _yard.Chats[0] with { State = SessionState.Idle };

        (await Should.ThrowAsync<McpException>(() => RavensTools().StopChat(cancellationToken: Ct))).Message.ShouldBe("No chat is working, so nothing was done. Say so.");

        _actions.Calls.ShouldBeEmpty();
    }

    /// <summary>#531: with none on screen, a chat that waits on its prompt stands still already.</summary>
    [Fact]
    public async Task Stop_it_means_the_chat_at_work_before_one_that_waits_on_a_prompt()
    {
        _yard.Chats[1] = _yard.Chats[1] with { RunsHere = true };

        await RavensTools().StopChat(cancellationToken: Ct);

        _actions.Stopped.ShouldNotBeNull().Title.ShouldBe("Speech gate");
    }

    /// <summary>#531: one that runs here is stopped while it waits for the user too.</summary>
    [Fact]
    public async Task Stop_it_stops_the_chat_on_screen_that_runs_here_and_waits_on_a_prompt()
    {
        _yard.Chats[2] = _yard.Chats[2] with { RunsHere = true, OnScreen = true, NeedsYou = true, State = SessionState.Waiting };

        await RavensTools().StopChat(cancellationToken: Ct);

        _actions.Stopped.ShouldNotBeNull().Title.ShouldBe("Installer icons");
    }

    /// <summary>#489: "tell me when it is done" is of the one chat at work, not of one that waits for the user.</summary>
    [Fact]
    public async Task Tell_me_when_it_is_done_watches_the_only_one_at_work()
    {
        (await RavensTools().WatchChat(cancellationToken: Ct)).ShouldBe("Speech gate is watched.");

        _actions.Watched.ShouldNotBeNull().AskedIn.ShouldBe(YardMcp.RavenChat);
    }

    [Fact]
    public async Task Open_it_opens_the_project_on_screen()
    {
        (await Should.ThrowAsync<McpException>(() => RavensTools().OpenWorkspace(cancellationToken: Ct))).Message.ShouldStartWith("Say which workspace");

        _yard.Workspaces[1] = _yard.Workspaces[1] with { OnScreen = true };
        await RavensTools().OpenWorkspace(cancellationToken: Ct);

        _actions.Opened.ShouldNotBeNull().Name.ShouldBe("Diffusion-Full");
    }

    /// <summary>The design's rule: for anything that sends, closes or answers, what is on screen is never enough.</summary>
    [Fact]
    public async Task Start_chat_without_a_project_asks_which()
    {
        _yard.Workspaces[1] = _yard.Workspaces[1] with { OnScreen = true };

        (await Should.ThrowAsync<McpException>(() => RavensTools().StartChat(cancellationToken: Ct))).Message.ShouldStartWith("Say which project");

        _actions.Calls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("this one")]
    [InlineData("all projects")]
    public async Task Closing_idle_chats_without_a_project_asks_which(string? said)
    {
        _yard.Workspaces[1] = _yard.Workspaces[1] with { OnScreen = true };

        var error = await Should.ThrowAsync<McpException>(() => RavensTools().CloseIdleChats(said, cancellationToken: Ct));

        error.Message.ShouldStartWith("Say which project's idle chats to close");
        _actions.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Muting_this_one_mutes_the_project_on_screen()
    {
        (await Should.ThrowAsync<McpException>(() => RavensTools().MuteProject(cancellationToken: Ct))).Message.ShouldStartWith("Say which project");

        _yard.Workspaces[1] = _yard.Workspaces[1] with { OnScreen = true };
        await RavensTools().MuteProject("this one", cancellationToken: Ct);

        _actions.MuteSet.ShouldBe((4, true));
    }

    private YardActionTools RavensTools(ChatAsks? asks = null) => new(_yard, _actions, asks, ChatScope.Raven);

    private static ChatAsks Asks() => new(new EventBus(NullLogger<EventBus>.Instance), new FakeTimeProvider(DateTimeOffset.UnixEpoch)) { Takes = _ => true };

    private static Task<ChatAskClosed?> HoldPrompt(ChatAsks asks, string id, string session, string command) => asks.HoldAsync(new ChatAsk(id,
        new HookEvent { SessionId = session, EventName = "PermissionRequest", At = DateTimeOffset.UnixEpoch, ToolName = "Bash", ToolUseId = id },
        [], new ChatPermission("Bash", "run a command", command, null)), CancellationToken.None);

    private static Task<ChatAskClosed?> HoldQuestion(ChatAsks asks, string id, string session) => asks.HoldAsync(new ChatAsk(id,
        new HookEvent { SessionId = session, EventName = "PreToolUse", At = DateTimeOffset.UnixEpoch, ToolName = "AskUserQuestion", ToolUseId = id },
        [new ChatQuestion("Which format?", "Format", [new ChatQuestionOption("Markdown", null), new ChatQuestionOption("HTML", null)], false)]), CancellationToken.None);

    [Fact]
    public async Task An_ask_id_picks_the_prompt_though_two_chats_ask()
    {
        var asks = Asks();
        var first = HoldPrompt(asks, "p1", "aaaaaaaa-0001", "npm test");
        var second = HoldPrompt(asks, "q9", "cccccccc-0003", "rm -rf build");

        (await RavensTools(asks).AnswerPermission("deny", ask: "q9", cancellationToken: Ct)).ShouldStartWith("Denied. The Installer icons chat");
        (await RavensTools(asks).AnswerPermission("deny", ask: "p1", cancellationToken: Ct)).ShouldStartWith("Denied. The Speech gate chat");

        (await first).ShouldNotBeNull();
        (await second).ShouldNotBeNull();
    }

    [Fact]
    public async Task Raven_is_shown_what_every_card_asks()
    {
        var asks = Asks();
        _ = HoldPrompt(asks, "p1", "cccccccc-0003", "npm test");
        var tools = new YardTools(_yard, asks, ChatScope.Raven);

        (await tools.ListChats(cancellationToken: Ct)).Single(c => c.Id == "cccccccc-0003").Asks.ShouldNotBeNull().ShouldContain("npm test");
        (await tools.GetChat("cccccccc", Ct)).Asks.ShouldNotBeNull().ShouldContain("npm test");
        (await tools.GetChat("bbbbbbbb", Ct)).LastNotification.ShouldNotBeNull();
    }

    [Fact]
    public async Task Raven_may_answer_a_card()
    {
        var asks = Asks();
        var held = HoldQuestion(asks, "q1", "cccccccc-0003");

        (await RavensTools(asks).AnswerQuestion(["html"], chat: "cccccccc", cancellationToken: Ct)).ShouldContain("The Installer icons chat has its answer (HTML)");

        (await held).ShouldNotBeNull().Answers.ShouldBe(["HTML"]);
    }

    /// <summary>A question and a permission prompt of two projects: each is the only one of its kind.</summary>
    [Fact]
    public async Task Answering_without_a_chat_takes_the_only_one_that_asks()
    {
        var asks = Asks();
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };
        var question = HoldQuestion(asks, "q1", "cccccccc-0003");
        var prompt = HoldPrompt(asks, "p1", "aaaaaaaa-0001", "npm test");

        (await RavensTools(asks).AnswerQuestion(["HTML"], cancellationToken: Ct)).ShouldContain("The Installer icons chat has its answer (HTML)");
        (await RavensTools(asks).AnswerPermission("deny", cancellationToken: Ct)).ShouldStartWith("Denied. The Speech gate chat");

        (await question).ShouldNotBeNull();
        (await prompt).ShouldNotBeNull();
        (await Should.ThrowAsync<McpException>(() => RavensTools(asks).AnswerQuestion(["HTML"], cancellationToken: Ct))).Message.ShouldStartWith("No chat asks a question");
    }

    /// <summary>The one on screen is not taken before another: the user may well mean the card Raven just read out.</summary>
    [Fact]
    public async Task Answering_without_a_chat_when_two_ask_asks_which()
    {
        var asks = Asks();
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };
        Task<ChatAskClosed?>[] held =
        [
            HoldQuestion(asks, "q1", "bbbbbbbb-0002"), HoldQuestion(asks, "q2", "cccccccc-0003"),
            HoldPrompt(asks, "p1", "bbbbbbbb-0002", "npm test"), HoldPrompt(asks, "p2", "cccccccc-0003", "npm test"),
        ];

        foreach (var answer in new Func<Task>[] { () => RavensTools(asks).AnswerQuestion(["HTML"], cancellationToken: Ct), () => RavensTools(asks).AnswerPermission("deny", cancellationToken: Ct) })
        {
            var error = await Should.ThrowAsync<McpException>(answer);
            error.Message.ShouldContain("Raven brain in CodeSwitchX (id bbbbbbbb)");
            error.Message.ShouldContain("Installer icons in Diffusion-Full (id cccccccc)");
        }

        held.ShouldAllBe(h => !h.IsCompleted);
    }

    /// <summary>What the user has on screen is what "it" means (#517): of two chats at work, that one.</summary>
    [Fact]
    public async Task Of_two_chats_at_work_stop_takes_the_one_on_screen()
    {
        _yard.Chats.Add(_yard.Chats[0] with { Id = "eeeeeeee-0005", Title = "Docs pass", OnScreen = true });
        var tools = RavensTools();

        await tools.StopChat(cancellationToken: Ct);
        await tools.WatchChat(cancellationToken: Ct);

        _actions.Stopped.ShouldNotBeNull().Title.ShouldBe("Docs pass");
        _actions.Watched.ShouldNotBeNull().Chat.Title.ShouldBe("Docs pass");
    }

    /// <summary>"Stop it", said while looking at a chat that is idle, is no word on the one that works beside it.</summary>
    [Fact]
    public async Task With_an_idle_chat_on_screen_stop_stops_no_other()
    {
        _yard.Chats.Add(_yard.Chats[0] with { Id = "eeeeeeee-0005", Title = "Docs pass", State = SessionState.Idle, OnScreen = true });
        var tools = RavensTools();

        foreach (var act in new Func<Task>[] { () => tools.StopChat(cancellationToken: Ct), () => tools.WatchChat(cancellationToken: Ct) })
        {
            var error = await Should.ThrowAsync<McpException>(act);
            error.Message.ShouldContain("Docs pass on screen");
            error.Message.ShouldContain("Speech gate in CodeSwitchX (id aaaaaaaa)");
            error.Message.ShouldContain("Ask the user");
        }

        _actions.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Of_several_chats_the_summary_is_of_the_one_on_screen()
    {
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };

        await RavensTools().SummarizeChat(cancellationToken: Ct);

        _actions.Summarized.ShouldNotBeNull().Chat.Title.ShouldBe("Raven brain");
    }

    [Fact]
    public async Task The_lists_say_which_chat_is_on_screen()
    {
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };
        var tools = new YardTools(_yard);

        (await tools.ListChats(cancellationToken: Ct)).Where(c => c.OnScreen).ShouldHaveSingleItem().Title.ShouldBe("Raven brain");
        (await tools.GetChat("bbbb", Ct)).OnScreen.ShouldBeTrue();
    }

    /// <summary>#517: "why did it do that?", said while looking at a chat.</summary>
    [Fact]
    public async Task A_question_about_it_is_about_the_chat_on_screen()
    {
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };
        var tools = RavensTools();

        (await tools.AskAboutChat(" Why did it change the gate? ", cancellationToken: Ct)).ShouldBe("Raven brain says so.");
        _actions.AskedAbout.ShouldNotBeNull().Question.ShouldBe("Why did it change the gate?");
        _actions.Acted.ShouldBe([(YardMcp.RavenChat, (Guid?)FakeYard.CodeSwitchXId, "bbbbbbbb-0002")]);

        await tools.AskAboutChat("Did the tests pass?", "aaaa", Ct);
        _actions.AskedAbout.ShouldNotBeNull().Chat.Title.ShouldBe("Speech gate");

        (await Should.ThrowAsync<McpException>(() => tools.AskAboutChat(" ", cancellationToken: Ct))).Message.ShouldContain("question");
        _actions.Calls.Count.ShouldBe(2);
    }

    /// <summary>#517: "show me where it failed", said while looking at a chat.</summary>
    [Fact]
    public async Task A_place_is_shown_in_the_chat_on_screen()
    {
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };
        var tools = RavensTools();

        (await tools.ShowInChat(" Last Change ", " parser ", " ", cancellationToken: Ct)).ShouldBe("On screen now: Raven brain.");
        _actions.Shown.ShouldNotBeNull().Place.ShouldBe(new ChatPlace("last_change", "parser", null));
        _actions.Acted.ShouldBe([(YardMcp.RavenChat, (Guid?)FakeYard.CodeSwitchXId, "bbbbbbbb-0002")]);

        await tools.ShowInChat("words", words: "the timer", chat: "aaaa", cancellationToken: Ct);
        _actions.Shown.ShouldNotBeNull().Chat.Title.ShouldBe("Speech gate");
        _actions.Shown!.Value.Place.ShouldBe(new ChatPlace("words", null, "the timer"));
    }

    [Fact]
    public async Task A_part_nobody_knows_is_refused_with_the_list()
    {
        var tools = RavensTools();

        (await Should.ThrowAsync<McpException>(() => tools.ShowInChat("first_answer", cancellationToken: Ct))).Message
            .ShouldBe("There is no part 'first_answer': it is one of last_answer, last_request, last_change, last_failure, last_question, words. Nothing was shown.");
        (await Should.ThrowAsync<McpException>(() => tools.ShowInChat("words", cancellationToken: Ct))).Message.ShouldBe("Say which words to look for. Nothing was shown.");

        _actions.Calls.ShouldBeEmpty();
        _actions.Acted.ShouldBeEmpty();
    }

    /// <summary>#517: "read me its answer", said while looking at a chat.</summary>
    [Fact]
    public async Task The_answer_of_the_chat_on_screen_is_read_out()
    {
        _yard.Chats[1] = _yard.Chats[1] with { OnScreen = true };

        (await RavensTools().ReadChatAnswer(cancellationToken: Ct)).ShouldBe("It is read out once you are done.");

        _actions.ReadOut.ShouldNotBeNull().Chat.Title.ShouldBe("Raven brain");
        _actions.ReadOut!.Value.AskedIn.ShouldBe(YardMcp.RavenChat);
        _actions.Acted.ShouldBe([(YardMcp.RavenChat, (Guid?)FakeYard.CodeSwitchXId, "bbbbbbbb-0002")]);
    }
}
