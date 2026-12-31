using System.Collections.Concurrent;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Chats.Tests;

/// <summary>The app's list of the chats that run in it (#530).</summary>
public sealed class HostedChatsTests : IDisposable
{
    private static readonly Guid Lamp = Guid.NewGuid();

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    private readonly string _folder = Directory.CreateTempSubdirectory("csx-hosted-").FullName;
    private readonly FakeStore _store = new();
    private readonly ListLogger<HostedChats> _log = new();
    private readonly HashSet<string> _conversations = [];
    private readonly FakeTabs _vsCode = new();
    private readonly FakeChatHost _host;
    private readonly SessionEngine _engine;
    private readonly HostedChats _chats;
    private readonly Dictionary<string, SessionSnapshot> _stored = [];
    private bool _inVsCode;
    private bool _inTerminal;
    private string? _claude = @"C:\claude.exe";

    public HostedChatsTests()
    {
        _host = new FakeChatHost(_time);
        SessionEngine? engine = null;
        _chats = new HostedChats(_host, _store, () => engine!, new ChatsElsewhere(_ => _inVsCode, _ => _inTerminal), () => _claude, _conversations.Contains, _time, _log,
            stored: (id, _) => Task.FromResult(_stored.GetValueOrDefault(id)));
        engine = new SessionEngine(new EventBus(NullLogger<EventBus>.Instance), new WorkspaceResolver(), _time, NullLogger<SessionEngine>.Instance,
            tabs: new HostedChatTabs(_chats, _vsCode));
        _engine = engine;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_message_to_a_chat_at_rest_starts_it_with_its_conversation()
    {
        await StartAsync(Record("a", model: "haiku", effort: "high", others: """["C:\\shade"]"""));
        _conversations.Add("a");

        await _chats.SendAsync("a", "m-1", "Brighter", Ct);

        var start = _host.Asked[0].ShouldBeOfType<StartChat>();
        (start.ChatId, start.Exe, start.Folder, start.Resume, start.Model, start.Effort).ShouldBe(("a", @"C:\claude.exe", _folder, true, "haiku", "high"));
        start.OtherFolders.ShouldBe([@"C:\shade"]);
        _host.Asked[1].ShouldBe(new SendText("1", "a", "m-1", "Brighter"));
        _chats.Get("a")!.Status!.State.ShouldBe(HostedState.Working);
    }

    [Fact]
    public async Task A_chat_without_a_conversation_starts_under_the_same_id()
    {
        await StartAsync();
        var changed = Changes();

        var id = await _chats.NewAsync(Lamp, _folder, [@"C:\shade"], "haiku", null, Ct);

        Guid.TryParse(id, out _).ShouldBeTrue();
        _host.Asked.ShouldBeEmpty("it is on the list at once, and starts when it is woken");
        var chat = _chats.Of(Lamp).ShouldHaveSingleItem();
        (chat.Id, chat.Folder, chat.Status).ShouldBe((id, _folder, null));
        changed.ShouldContain(id);

        await _chats.WakeAsync(id, Ct);

        var start = _host.Asked.ShouldHaveSingleItem().ShouldBeOfType<StartChat>();
        (start.ChatId, start.Resume, start.Model).ShouldBe((id, false, "haiku"));
        (await _store.LoadAsync(Ct)).ShouldHaveSingleItem().SessionId.ShouldBe(id);
    }

    [Theory]
    [InlineData(true, false, "This chat is open in VS Code. Close it there first.")]
    [InlineData(false, true, "This chat runs in a terminal. Close it there first.")]
    public async Task A_chat_that_runs_elsewhere_is_not_started(bool inVsCode, bool inTerminal, string why)
    {
        await StartAsync(Record("a"));
        (_inVsCode, _inTerminal) = (inVsCode, inTerminal);

        (await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct))).Message.ShouldBe(why);

        _host.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task One_that_runs_here_takes_a_message_whatever_is_said_of_it_elsewhere()
    {
        // Claude Code's own list has the process the host runs, which is none of VS Code's.
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        _inTerminal = true;

        await _chats.SendAsync("a", "m-1", "Brighter", Ct);

        _host.Asked.OfType<SendText>().Count().ShouldBe(1);
    }

    [Fact]
    public async Task One_that_VS_Code_opened_too_takes_none()
    {
        // Two Claude Codes would write one conversation.
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        _inVsCode = true;

        (await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct))).Message.ShouldBe("This chat is open in VS Code. Close it there first.");

        _host.Asked.OfType<SendText>().ShouldBeEmpty();
        _chats.DraftOf("a").ShouldBe("Brighter");
    }

    [Theory]
    [InlineData("/clear")]
    [InlineData(" /Clear \n")]
    [InlineData("/new")]
    [InlineData("/reset all of it")]
    public async Task A_command_that_begins_another_chat_is_refused(string command)
    {
        // Claude Code goes on under another id with it (measured on 2.1.358): the app would show the old chat for good.
        await StartAsync(Record("a"));

        (await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", command, Ct))).Message
            .ShouldBe("That does not work in a chat that runs in CodeSwitchX. Start a new chat instead.");

        _host.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_message_on_its_way_is_kept_until_the_host_has_it()
    {
        await StartAsync(Record("a"));
        await _chats.SaveDraftAsync("a", "And then");
        var gate = new TaskCompletionSource();
        _host.Starts = gate.Task;

        var sending = _chats.SendAsync("a", "m-1", "Brighter", Ct);

        await Patience.Shared.UntilAsync(async () => (await _store.LoadAsync(Ct)).Single().Draft == "Brighter\n\nAnd then", "the app may end now");
        _chats.Get("a")!.Sending.ShouldHaveSingleItem().Text.ShouldBe("Brighter");
        _chats.DraftOf("a").ShouldBe("And then");

        gate.SetResult();
        await sending;

        _chats.Get("a")!.Sending.ShouldBeEmpty();
        await Patience.Shared.UntilAsync(async () => (await _store.LoadAsync(Ct)).Single().Draft == "And then");
    }

    [Fact]
    public async Task One_that_does_not_get_there_goes_back_to_the_user_with_the_reason()
    {
        await StartAsync(Record("a"));
        await _chats.SaveDraftAsync("a", "And then");
        _claude = null;
        string? told = null;
        _chats.Returned += id => told = id;

        await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct));

        told.ShouldBe("a");
        _chats.DraftOf("a").ShouldBe("Brighter\n\nAnd then");
        var taken = _chats.TakeDraft("a");
        (taken.Text, taken.Returned.Single().Id, taken.Reason).ShouldBe(("Brighter\n\nAnd then", "m-1", "Claude Code was not found on this PC."));
        _chats.DraftOf("a").ShouldBe("Brighter\n\nAnd then");
        _chats.TakeDraft("a").Returned.ShouldBeEmpty("one box has it");
        _chats.Get("a")!.Sending.ShouldBeEmpty();
        (await _store.LoadAsync(Ct)).Single().Draft.ShouldBe("Brighter\n\nAnd then");
    }

    [Fact]
    public async Task A_box_that_knows_nothing_of_it_does_not_write_over_it()
    {
        // The user goes on to another chat while the message is on its way back: the box saves what it has, and that is not all.
        await StartAsync(Record("a"));
        _claude = null;
        await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct));

        await _chats.SaveDraftAsync("a", "And then");
        await _chats.SaveDraftAsync("a", null);
        _chats.DraftOf("a").ShouldBe("Brighter");
        (await _store.LoadAsync(Ct)).Single().Draft.ShouldBe("Brighter");

        await _chats.SaveDraftAsync("a", "And then");
        _chats.DraftOf("a").ShouldBe("Brighter\n\nAnd then");
    }

    [Fact]
    public async Task Those_that_come_back_are_in_the_order_they_were_sent()
    {
        await StartAsync(Record("a"));
        await _chats.SaveDraftAsync("a", "And then");
        _claude = null;

        await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct));
        _time.Advance(TimeSpan.FromSeconds(1));
        await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-2", "Warmer", Ct));

        _chats.DraftOf("a").ShouldBe("Brighter\n\nWarmer\n\nAnd then");
    }

    [Fact]
    public async Task One_the_end_of_the_app_cuts_off_on_its_way_is_kept()
    {
        // The app lets go of the host as it ends; nobody called the message off.
        await StartAsync(Record("a"));
        _host.Starts = Task.FromCanceled(new CancellationToken(canceled: true));

        (await Should.ThrowAsync<YardActionException>(_chats.SendAsync("a", "m-1", "Brighter", Ct))).Message.ShouldBe("That did not get there: CodeSwitchX is closing.");

        _chats.DraftOf("a").ShouldBe("Brighter");
        (await _store.LoadAsync(Ct)).Single().Draft.ShouldBe("Brighter");
    }

    [Fact]
    public async Task A_new_chat_whose_first_message_does_not_get_there_stays()
    {
        await StartAsync();
        var id = await _chats.NewAsync(Lamp, _folder, [], null, null, Ct);
        var gate = new TaskCompletionSource();
        _host.Starts = gate.Task;
        _host.Refuses = m => m is StartChat ? "No room" : null;
        var sending = _chats.SendAsync(id, "m-1", "Brighter", Ct);

        _chats.IsUnused(id).ShouldBeFalse();
        var left = _chats.CloseUnusedAsync(id); // the user goes on to another chat meanwhile
        gate.SetResult();
        await Should.ThrowAsync<YardActionException>(sending);
        await left;

        _chats.Has(id).ShouldBeTrue();
        _chats.DraftOf(id).ShouldBe("Brighter");
    }

    [Fact]
    public async Task Without_Claude_Code_or_its_folder_a_chat_says_so()
    {
        await StartAsync(Record("a"), Record("b", folder: Path.Combine(_folder, "gone")));

        (await Should.ThrowAsync<YardActionException>(_chats.WakeAsync("b", Ct))).Message.ShouldBe($"The folder this chat runs in, {Path.Combine(_folder, "gone")}, no longer exists.");
        _claude = null;
        (await Should.ThrowAsync<YardActionException>(_chats.WakeAsync("a", Ct))).Message.ShouldBe("Claude Code was not found on this PC.");
    }

    [Fact]
    public async Task What_the_host_refuses_is_said()
    {
        await StartAsync(Record("a"));
        _host.Refuses = _ => "The chat host is ending.";

        (await Should.ThrowAsync<YardActionException>(_chats.WakeAsync("a", Ct))).Message.ShouldBe("The chat host is ending.");
        (await Should.ThrowAsync<YardActionException>(_chats.WakeAsync("nobody", Ct))).Message.ShouldBe("This chat does not run in CodeSwitchX any more.");
    }

    [Fact]
    public async Task Two_messages_at_once_start_one_process()
    {
        await StartAsync(Record("a"));
        var gate = new TaskCompletionSource();
        _host.Starts = gate.Task;

        var first = _chats.SendAsync("a", "m-1", "Brighter", Ct);
        var second = _chats.SendAsync("a", "m-2", "Warmer", Ct);
        gate.SetResult();
        await Patience.Shared.WithinAsync(Task.WhenAll(first, second));

        _host.Asked.OfType<StartChat>().Count().ShouldBe(1);
        _host.Asked.OfType<SendText>().Select(s => s.Text).ShouldBe(["Brighter", "Warmer"]);
    }

    [Fact]
    public async Task A_message_to_a_chat_that_ended_a_moment_ago_starts_it_again()
    {
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        var refusals = 1;
        _host.Refuses = asked =>
        {
            if (asked is not SendText || refusals-- <= 0)
            {
                return null;
            }

            _host.Show(_host.Status("a") with { Pid = null }); // it came to rest as the message was on its way
            return Reply.NotRunning;
        };

        await _chats.SendAsync("a", "m-1", "Brighter", Ct);

        _host.Asked.Select(a => a.GetType().Name).ShouldBe([nameof(StartChat), nameof(SendText), nameof(StartChat), nameof(SendText)]);
    }

    [Fact]
    public async Task A_late_answer_does_nothing()
    {
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        _host.Refuses = _ => Reply.PromptGone;
        await _chats.AnswerAsync("a", "r-1", "{}", Ct);

        _host.Refuses = _ => Reply.NotRunning;
        await _chats.AnswerAsync("a", "r-1", "{}", Ct);
        await _chats.StopTurnAsync("a", Ct);

        _host.Refuses = _ => "The program that runs the chats does not answer.";
        await Should.ThrowAsync<YardActionException>(_chats.AnswerAsync("a", "r-1", "{}", Ct));
    }

    [Fact]
    public async Task Closing_takes_it_off_the_list_and_ends_it()
    {
        await StartAsync(Record("a"));
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        var changed = Changes();

        await _chats.CloseAsync("a", Ct);

        _host.Asked[^1].ShouldBeOfType<EndChat>().ChatId.ShouldBe("a");
        _chats.Has("a").ShouldBeFalse();
        (await _store.LoadAsync(Ct)).ShouldBeEmpty();
        _engine.Get("a")!.State.ShouldBe(SessionState.Ended);
        changed.ShouldContain("a");
        await _chats.CloseAsync("a", Ct);
    }

    [Fact]
    public async Task A_chat_of_VS_Codes_is_continued_with_its_conversation()
    {
        await StartAsync();
        _conversations.Add("a");
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("SessionEnd", SessionSignal.SessionEnd);

        await _chats.ContinueAsync("a", Lamp, _folder, [], Ct);

        _host.Asked.ShouldHaveSingleItem().ShouldBeOfType<StartChat>().Resume.ShouldBeTrue();
        _chats.Has("a").ShouldBeTrue();
        (_engine.Get("a")!.State, _engine.Get("a")!.WorkspaceId).ShouldBe((SessionState.Idle, Lamp));
    }

    /// <summary>#548: the engine holds the last day's chats. The row was called "New chat" until something was said in it.</summary>
    [Fact]
    public async Task One_too_old_for_the_engine_goes_on_under_its_title()
    {
        await StartAsync();
        var used = _time.GetUtcNow().AddDays(-20);
        _stored["a"] = new SessionSnapshot { SessionId = "a", Title = "Fix the lamp", WorkspaceId = Lamp, State = SessionState.Ended, StartedAt = used, LastEventAt = used, StateSince = used, LastUseAt = used };

        await _chats.ContinueAsync("a", Lamp, _folder, [], Ct);
        Hook("SessionStart", SessionSignal.SessionStart);

        var chat = _engine.Get("a").ShouldNotBeNull();
        (chat.Title, chat.LastUseAt).ShouldBe(("Fix the lamp", used));
        chat.State.ShouldBeOneOf(SessionState.Idle, SessionState.Starting, SessionState.Stale);
    }

    [Fact]
    public async Task What_the_engine_knows_of_one_is_not_replaced_by_what_was_stored()
    {
        await StartAsync();
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        _engine.Rename("a", "The name it has now");
        Hook("SessionEnd", SessionSignal.SessionEnd);
        _stored["a"] = _engine.Get("a")! with { Title = "An older one" };

        await _chats.ContinueAsync("a", Lamp, _folder, [], Ct);
        _engine.Recall("a", _stored["a"]);

        _engine.Get("a")!.Title.ShouldBe("The name it has now");
    }

    [Fact]
    public async Task One_that_still_runs_in_VS_Code_is_not_taken_over()
    {
        await StartAsync();
        _inVsCode = true;

        await Should.ThrowAsync<YardActionException>(_chats.ContinueAsync("a", Lamp, _folder, [], Ct));

        _chats.Has("a").ShouldBeFalse();
    }

    [Fact]
    public async Task One_whose_start_fails_is_on_the_list_for_the_next_message()
    {
        await StartAsync();
        _claude = null;

        await Should.ThrowAsync<YardActionException>(_chats.ContinueAsync("a", Lamp, _folder, [], Ct));

        _chats.Has("a").ShouldBeTrue("its tab in VS Code is closed already");
    }

    [Fact]
    public async Task An_app_without_such_chats_starts_no_host_and_one_with_them_looks_for_it()
    {
        _host.Runs = true;
        await _chats.StartAsync(Ct);
        _host.IsConnected.ShouldBeFalse();

        await StartAsync(Record("a"));

        _host.IsConnected.ShouldBeTrue();
        _host.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_host_that_does_not_run_is_not_started_for_a_list_of_resting_chats()
    {
        await StartAsync(Record("a"));

        _host.IsConnected.ShouldBeFalse();
        _chats.Get("a")!.Status.ShouldBeNull();
    }

    [Fact]
    public async Task The_tab_of_a_hosted_chat_is_what_the_host_says()
    {
        await StartAsync(Record("a"));
        var tabs = new HostedChatTabs(_chats, _vsCode);
        _vsCode.Tab = new ChatTab(ChatTabStatus.Busy, null);

        tabs.TabOf("other").ShouldBe(_vsCode.Tab);
        (tabs.Keeps("a"), tabs.Keeps("other")).ShouldBe((true, false));
        tabs.TabOf("a").ShouldBe(new ChatTab(ChatTabStatus.Idle, null), "at rest");

        await _chats.WakeAsync("a", Ct);
        var idle = _host.Status("a");
        Tab(idle).ShouldBe(new ChatTab(ChatTabStatus.Idle, idle.Since));
        Tab(idle with { State = HostedState.Working }).ShouldBe(new ChatTab(ChatTabStatus.Busy, idle.Since));
        Tab(idle with { State = HostedState.Waiting }).ShouldBe(new ChatTab(ChatTabStatus.Waiting, idle.Since));
        Tab(idle with { Jobs = [new HostedJob("j", "npm start", HostedJob.Command)] })!.Status.ShouldBe(ChatTabStatus.Idle, "a server keeps no chat working (#458)");
        Tab(idle with { Jobs = [new HostedJob("j", "Look it up", "local_agent")] })!.Status.ShouldBe(ChatTabStatus.Busy);

        ChatTab? Tab(ChatStatus status)
        {
            _host.Show(status);
            return tabs.TabOf("a");
        }
    }

    [Fact]
    public async Task A_process_that_ended_by_itself_is_an_error_with_its_reason()
    {
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);

        _host.Show(_host.Status("a") with { Pid = null, Ended = "exit code 1: no login" });

        (_engine.Get("a")!.State, _engine.Get("a")!.LastNotification)
            .ShouldBe((SessionState.Errored, "Its Claude Code ended: exit code 1: no login. Your next message starts it again."));
        (_chats.Get("a")!.Status, _chats.Get("a")!.Trouble).ShouldBe((null, "Its Claude Code ended: exit code 1: no login. Your next message starts it again."));
        await Patience.Shared.UntilAsync(() => _host.Asked.OfType<EndChat>().Any(), "the host was not told to forget it");
        await _chats.WakeAsync("a", Ct);
        _chats.Get("a")!.Trouble.ShouldBeNull();
    }

    [Fact]
    public async Task What_it_had_not_taken_goes_back_to_the_user()
    {
        await StartAsync(Record("a"));
        await _chats.SaveDraftAsync("a", "And then");
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        await _chats.SendAsync("a", "m-2", "Warmer", Ct);

        _host.Show(_host.Chats["a"] with { Pid = null, Ended = "exit code 1" });

        await Patience.Shared.UntilAsync(() => _chats.DraftOf("a") == "Brighter\n\nWarmer\n\nAnd then");
        await Patience.Shared.UntilAsync(async () => (await _store.LoadAsync(Ct)).Single().Draft == "Brighter\n\nWarmer\n\nAnd then");
    }

    [Fact]
    public async Task A_box_that_is_on_screen_is_told()
    {
        await StartAsync(Record("a"));
        await _chats.SaveDraftAsync("a", "And then");
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        TakenDraft? taken = null;
        _chats.Returned += id => taken = _chats.TakeDraft(id);

        _host.Show(_host.Chats["a"] with { Pid = null, Ended = "exit code 1" });

        await Patience.Shared.UntilAsync(() => _host.Asked.OfType<EndChat>().Any());
        (taken!.Returned.Single().Text, taken.Reason).ShouldBe(("Brighter", null));
        await _chats.SaveDraftAsync("a", "And then");
        _chats.DraftOf("a").ShouldBe("And then", "taken, it is the box's to keep");
    }

    [Fact]
    public async Task A_host_that_died_is_said_in_the_chats_it_cut_off()
    {
        await StartAsync(Record("a"), Record("b"));
        await _chats.WakeAsync("b", Ct);
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit, "a");
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit, "b");
        Hook("Stop", SessionSignal.Stop, "b");

        _host.Die();

        (_engine.Get("a")!.State, _engine.Get("a")!.LastNotification).ShouldBe((SessionState.Errored, "The chat was cut off. Your next message continues it."));
        _engine.Get("b")!.State.ShouldBe(SessionState.Idle);
        await Patience.Shared.UntilAsync(() => _chats.DraftOf("a") == "Brighter");
        await _chats.WakeAsync("a", Ct);
        _host.Asked.OfType<StartChat>().Count().ShouldBe(3);
    }

    [Fact]
    public async Task After_an_hour_idle_a_chat_rests()
    {
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);

        _time.Advance(HostedChats.RestAfter - TimeSpan.FromMinutes(1));
        _host.Asked.OfType<EndChat>().ShouldBeEmpty();
        _time.Advance(TimeSpan.FromMinutes(1));

        await Patience.Shared.UntilAsync(() => _chats.Get("a")!.Status is null);
        _host.Asked.OfType<EndChat>().ShouldHaveSingleItem().ChatId.ShouldBe("a");
        _chats.Get("a")!.Trouble.ShouldBeNull();
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        _host.Asked.OfType<StartChat>().Count().ShouldBe(2);
    }

    [Theory]
    [InlineData("job")]
    [InlineData("prompt")]
    [InlineData("turn")]
    public async Task After_an_hour_a_chat_does_not_rest_with_anything_going_on(string what)
    {
        await StartAsync(Record("a"), Record("b"));
        await _chats.WakeAsync("a", Ct);
        await _chats.WakeAsync("b", Ct);
        _host.Show(what switch
        {
            "job" => _host.Status("a") with { Jobs = [new HostedJob("j", "the server", HostedJob.Command)] },
            "prompt" => _host.Status("a") with { Prompts = [new HostedPrompt("r", "Bash", "{}", _time.GetUtcNow())] },
            _ => _host.Status("a") with { State = HostedState.Working },
        });

        _time.Advance(HostedChats.RestAfter);

        await Patience.Shared.UntilAsync(() => _chats.Get("b")!.Status is null); // looked at in the same round
        _chats.Get("a")!.Status.ShouldNotBeNull();

        _host.Show(_host.Status("a") with { Since = _time.GetUtcNow() - TimeSpan.FromHours(3) });
        _time.Advance(HostedChats.RestAfter - TimeSpan.FromMinutes(1));
        _chats.Get("a")!.Status.ShouldNotBeNull("the hour begins as the last of it ends");
        _time.Advance(TimeSpan.FromMinutes(1));
        await Patience.Shared.UntilAsync(() => _chats.Get("a")!.Status is null);
    }

    [Fact]
    public async Task All_are_stopped_at_once_and_what_waited_is_kept()
    {
        await StartAsync(Record("a"), Record("b"));
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        await _chats.WakeAsync("b", Ct);
        _chats.AtWork.Select(c => c.Id).ShouldBe(["a"]);

        await _chats.StopAllAsync(Ct);

        _host.Asked[^1].ShouldBeOfType<EndHost>().EvenAtWork.ShouldBeTrue();
        (await _store.LoadAsync(Ct)).Single(c => c.SessionId == "a").Draft.ShouldBe("Brighter");
        (_chats.Has("a"), _chats.Has("b")).ShouldBe((true, true));
        _chats.AtWork.ShouldBeEmpty();
    }

    [Fact]
    public async Task What_waited_comes_back_once()
    {
        await StartAsync(Record("a"));
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);
        var last = _chats.Get("a")!.Status!;

        await _chats.StopAllAsync(Ct);
        _host.Show(last with { Pid = null, State = HostedState.Idle }); // the host's word on its end, heard later

        _chats.DraftOf("a").ShouldBe("Brighter");
    }

    [Fact]
    public async Task Without_a_host_there_is_nothing_to_stop()
    {
        await StartAsync(Record("a"));

        await _chats.StopAllAsync(Ct);

        _host.Asked.ShouldBeEmpty();
        _host.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task Stopped_by_the_user_a_chat_rests_whatever_it_does()
    {
        await StartAsync(Record("a"));
        await _chats.SendAsync("a", "m-1", "Brighter", Ct);

        await _chats.RestAsync("a", Ct);

        (_chats.Get("a")!.Status, _chats.Get("a")!.Trouble).ShouldBe((null, null));
        await Patience.Shared.UntilAsync(() => _chats.DraftOf("a") == "Brighter");
    }

    [Fact]
    public async Task A_chat_of_another_apps_is_left_alone()
    {
        await StartAsync(Record("a"));
        await _chats.WakeAsync("a", Ct);
        var changed = Changes();

        _host.Show(_host.Status("x") with { Pid = null, Ended = "exit code 1", Waiting = [new WaitingMessage("m", "Hi", _time.GetUtcNow())] });

        changed.ShouldBeEmpty();
        _host.Asked.OfType<EndChat>().ShouldBeEmpty();
    }

    [Fact]
    public async Task What_is_written_is_passed_on()
    {
        await StartAsync(Record("a"));
        List<(string, string)> written = [];
        _chats.Written += (id, text) => written.Add((id, text));

        _host.Write("a", "Hel");

        written.ShouldBe([("a", "Hel")]);
    }

    [Fact]
    public async Task A_new_chat_nobody_wrote_in_is_unused_and_can_go()
    {
        await StartAsync();
        var id = await _chats.NewAsync(Lamp, _folder, [], null, null, Ct);
        await _chats.WakeAsync(id, Ct);
        _chats.Get(id)!.BeganHere.ShouldBeTrue();
        _chats.IsUnused(id).ShouldBeTrue();

        await _chats.CloseUnusedAsync(id);

        _chats.Has(id).ShouldBeFalse();
        _host.Asked.OfType<EndChat>().Count().ShouldBe(1);
        await _chats.CloseUnusedAsync(id); // it is gone: nothing to do
    }

    [Theory]
    [InlineData("a conversation")]
    [InlineData("a draft")]
    [InlineData("a message on its way")]
    [InlineData("from VS Code")]
    public async Task One_with_anything_in_it_stays(string with)
    {
        await StartAsync();
        var id = "v";
        if (with == "from VS Code")
        {
            await _chats.ContinueAsync(id, Lamp, _folder, [], Ct);
        }
        else
        {
            id = await _chats.NewAsync(Lamp, _folder, [], null, null, Ct);
        }

        switch (with)
        {
            case "a conversation":
                _conversations.Add(id);
                break;
            case "a draft":
                await _chats.SaveDraftAsync(id, "Bri");
                break;
            case "a message on its way":
                await _chats.SendAsync(id, "m-1", "Brighter", Ct);
                break;
        }

        _chats.IsUnused(id).ShouldBeFalse();
        await _chats.CloseUnusedAsync(id);

        _chats.Has(id).ShouldBeTrue();
    }

    [Fact]
    public async Task A_removed_workspace_closes_its_chats()
    {
        await StartAsync(Record("a"), Record("b", workspace: Guid.NewGuid()));

        await _chats.CloseAllOfAsync(Lamp, Ct);

        (_chats.Has("a"), _chats.Has("b")).ShouldBe((false, true));
    }

    private async Task StartAsync(params HostedChatRecord[] list)
    {
        _store.Chats.Clear();
        _store.Chats.AddRange(list);
        await _chats.StartAsync(Ct);
    }

    private HostedChatRecord Record(string id, string? folder = null, string? model = null, string? effort = null, string? others = null, Guid? workspace = null) => new()
    {
        SessionId = id, WorkspaceId = workspace ?? Lamp, Folder = folder ?? _folder, Model = model, Effort = effort, OtherFolders = others, AddedAt = _time.GetUtcNow(),
    };

    private ConcurrentQueue<string> Changes()
    {
        var changes = new ConcurrentQueue<string>();
        _chats.Changed += changes.Enqueue;
        return changes;
    }

    private void Hook(string name, SessionSignal signal, string id = "a") =>
        _engine.Apply(new HookEvent { EventName = name, SessionId = id, Signal = signal, At = _time.GetUtcNow(), Cwd = _folder });

    private sealed class FakeTabs : IChatTabs
    {
        public ChatTab? Tab { get; set; }

        public ChatTab? TabOf(string sessionId) => Tab;
    }

    private sealed class FakeStore : IHostedChatStore
    {
        private static HostedChatRecord Copy(HostedChatRecord c) => new()
        {
            SessionId = c.SessionId, WorkspaceId = c.WorkspaceId, Folder = c.Folder, OtherFolders = c.OtherFolders, Model = c.Model, Effort = c.Effort, AddedAt = c.AddedAt, Draft = c.Draft,
        };

        public List<HostedChatRecord> Chats { get; } = [];

        public Task<IReadOnlyList<HostedChatRecord>> LoadAsync(CancellationToken ct = default)
        {
            lock (Chats)
            {
                return Task.FromResult<IReadOnlyList<HostedChatRecord>>([.. Chats.Select(Copy)]);
            }
        }

        public Task SaveAsync(HostedChatRecord chat, CancellationToken ct = default)
        {
            lock (Chats)
            {
                Chats.RemoveAll(c => c.SessionId == chat.SessionId);
                Chats.Add(Copy(chat));
            }

            return Task.CompletedTask;
        }

        public Task SaveDraftAsync(string sessionId, string? draft, CancellationToken ct = default)
        {
            lock (Chats)
            {
                foreach (var chat in Chats.Where(c => c.SessionId == sessionId))
                {
                    chat.Draft = draft;
                }
            }

            return Task.CompletedTask;
        }

        public Task RemoveAsync(string sessionId, CancellationToken ct = default)
        {
            lock (Chats)
            {
                Chats.RemoveAll(c => c.SessionId == sessionId);
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task What_Raven_sent_and_does_not_get_there_is_not_the_users_to_send()
    {
        await StartAsync(Record("a"));
        _claude = null;

        await Should.ThrowAsync<YardActionException>(_chats.SendForAppAsync("a", "m-1", CrossSessionMessage.OfRaven("Fix the lamp"), Ct));
        await Should.ThrowAsync<YardActionException>(_chats.SendForAppAsync("a", "m-2", "/compact", Ct));

        _chats.DraftOf("a").ShouldBeNull("Raven is told, and says so");
        (await _store.LoadAsync(Ct)).Single().Draft.ShouldBeNull();
    }

    [Fact]
    public async Task What_Raven_sent_and_a_chat_left_behind_comes_back_in_plain_words()
    {
        await StartAsync(Record("a"));
        await _chats.SendForAppAsync("a", "m-1", CrossSessionMessage.OfRaven("Fix the lamp"), Ct);

        _host.Show(_host.Chats["a"] with { Pid = null, Ended = "exit code 1" });

        await Patience.Shared.UntilAsync(() => _chats.DraftOf("a") == "Fix the lamp");
    }

    [Fact]
    public async Task A_compaction_a_chat_left_behind_does_not_come_back_as_the_users_words()
    {
        await StartAsync(Record("a"));
        await _chats.SendForAppAsync("a", "m-1", "/compact keep the plan", Ct);
        await _chats.SendAsync("a", "m-2", "Go on", Ct);

        _host.Show(_host.Chats["a"] with { Pid = null, Ended = "exit code 1" });

        await Patience.Shared.UntilAsync(() => _chats.DraftOf("a") is not null);
        _chats.DraftOf("a").ShouldBe("Go on");
    }

    [Fact]
    public async Task A_chat_is_busy_with_a_message_on_its_way_and_with_what_the_host_says_it_does()
    {
        await StartAsync(Record("a"));
        var chat = _chats.Get("a").ShouldNotBeNull();

        chat.IsBusy.ShouldBeFalse();
        (chat with { Sending = [new WaitingMessage("m-1", "Go on", default)] }).IsBusy.ShouldBeTrue();
        (chat with { Status = new ChatStatus("a", 7, HostedState.Idle, default, [], [], [new HostedJob("j", "a render", HostedJob.Command)], "", null, null) }).IsBusy.ShouldBeTrue();
    }
}
