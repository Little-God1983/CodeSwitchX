using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What Raven does with the chats that run in CodeSwitchX (#531).</summary>
public sealed partial class RavenActionsTests : IDisposable
{
    private readonly FakeHostedChats _hosted = new();
    private readonly string _conversation = Path.Combine(Path.GetTempPath(), $"csx-hosted-{Guid.NewGuid():N}.jsonl");

    /// <summary>Whether an earlier chat runs in a terminal now.</summary>
    private bool _inTerminal;

    /// <summary>How the conversation of an earlier chat began; null when it is no longer on this PC.</summary>
    private ConversationStart? _began = new(Listed: true, @"E:\Repos\App");

    public void Dispose() => File.Delete(_conversation);

    private static EarlierChat Earlier => new("lamp", "Fix the lamp", Diffusion.Id, DateTimeOffset.MinValue, "lamp.jsonl");

    /// <summary>#548: also where the project opens in VS Code, whose tabs cannot be looked for in a conversation that is closed.</summary>
    [Fact]
    public async Task An_earlier_chat_goes_on_here_and_is_shown()
    {
        var said = await _actions.ReopenChatAsync(Diffusion with { Folders = [new("App", @"E:\Repos\App"), new("Docs", @"E:\Repos\Docs")] }, Earlier, Ct);

        said.ShouldBe("In Diffusion-Full, Fix the lamp is open again, and on screen.");
        _hosted.Asked.ShouldBe([@"continue lamp in E:\Repos\App [E:\Repos\Docs]"]);
        _shell.ShownHere.ShouldBe([(Diffusion.Id, "lamp")]);
        _shell.Opened.ShouldBeEmpty("VS Code stays closed");
    }

    [Fact]
    public async Task An_earlier_chat_that_runs_elsewhere_stays_there_and_is_not_shown()
    {
        _inTerminal = true;

        (await Should.ThrowAsync<YardActionException>(() => _actions.ReopenChatAsync(Diffusion, Earlier, Ct))).Message
            .ShouldBe("Fix the lamp could not be opened again: This chat runs in a terminal. Close it there to continue it here.");
        _hosted.Has("lamp").ShouldBeFalse();
        _shell.ShownHere.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_earlier_chat_whose_conversation_was_deleted_is_not_begun_anew()
    {
        _began = null;

        (await Should.ThrowAsync<YardActionException>(() => _actions.ReopenChatAsync(Diffusion, Earlier, Ct))).Message
            .ShouldBe("Fix the lamp could not be opened again: Its conversation could not be found or read on this PC.");
        _hosted.Asked.ShouldBeEmpty();
    }

    /// <summary>It is on the list by then, and the next message starts it.</summary>
    [Fact]
    public async Task An_earlier_chat_that_is_on_the_list_and_did_not_start_is_shown_and_said_as_that()
    {
        _hosted.On = what =>
        {
            _hosted.Put(new HostedChat("lamp", Diffusion.Id, @"E:\Repos\App", default, null));
            throw new YardActionException("Claude Code could not be started.");
        };

        (await _actions.ReopenChatAsync(Diffusion, Earlier, Ct))
            .ShouldBe("In Diffusion-Full, Fix the lamp is on the list again, and on screen, but it did not start: Claude Code could not be started. The next message tries again.");
        _shell.ShownHere.ShouldBe([(Diffusion.Id, "lamp")]);
    }

    /// <summary>#548: opened again by Raven, it runs here, though its project opens in VS Code.</summary>
    [Fact]
    public async Task A_chat_that_runs_here_is_shown_here_also_in_a_project_that_opens_in_VS_Code()
    {
        _shell.ChatsHere.Add("lamp");

        (await _actions.OpenWorkspaceAsync(Diffusion, Chat("lamp", "Fix the lamp"), inVsCode: false, Ct)).ShouldBe("Diffusion-Full is open, with the chat \"Fix the lamp\" in front.");

        _shell.OpenedAt.ShouldBe(["lamp"], "the app shows the chat itself, and VS Code is not asked for it");
    }

    [Fact]
    public async Task An_earlier_chat_that_is_open_again_but_cannot_be_shown_is_said_as_that()
    {
        _shell.OpenProblem = "it is not on the Yard any more.";

        (await Should.ThrowAsync<YardActionException>(() => _actions.ReopenChatAsync(Diffusion, Earlier, Ct))).Message
            .ShouldBe("Fix the lamp is open again, but not on screen: it is not on the Yard any more.");
        _hosted.Has("lamp").ShouldBeTrue();
    }

    [Fact]
    public async Task An_earlier_chat_whose_project_is_gone_is_not_opened()
    {
        _registered = null;

        (await Should.ThrowAsync<YardActionException>(() => _actions.ReopenChatAsync(Diffusion, Earlier, Ct))).Message
            .ShouldBe("Fix the lamp could not be opened again: its workspace is not on the Yard any more.");
        _hosted.Asked.ShouldBeEmpty();
    }

    /// <summary>The chat runs here; what is sent to it is taken at once, and its turn goes on.</summary>
    private YardChat Hosted(HostedState state = HostedState.Idle)
    {
        _hosted.Put(new HostedChat("here", Diffusion.Id, @"E:\Repos\App", _time.GetUtcNow(), FakeHostedChats.Status("here", state)));
        return Chat("here", "Docs") with { Cwd = @"E:\Repos\App", State = state == HostedState.Idle ? SessionState.Idle : SessionState.Working };
    }

    [Fact]
    public async Task A_chat_runs_here_when_its_project_opens_here()
    {
        _shell.Here.Add(Diffusion.Id);

        var started = await StartAsync("Fable", "high", askedIn: YardMcp.RavenChat);

        _hosted.Asked.ShouldBe([@"new E:\Repos\DiffusionNexus []", $"wake {_hosted.LastNew}"]);
        _vsCode.Requests.ShouldBeEmpty();
        started.ShouldBe(new VoiceChatView(_hosted.LastNew!, Diffusion.Id, "Diffusion-Full", @"E:\Repos\DiffusionNexus", "claude-fable-5-1", "high", null));
        _actions.StartedByRaven(started.Id).ShouldBeTrue();
        _shell.Marks.ShouldBe([(started.Id, "Fable 5.1 · high")]);
        _shell.About.ShouldBe([(Diffusion.Id, started.Id)]);
    }

    [Fact]
    public async Task A_chat_that_runs_here_begins_in_the_folder_asked_for_and_the_others_go_along()
    {
        _shell.Here.Add(Diffusion.Id);
        var (app, docs) = (new YardFolder("App", @"E:\Repos\App"), new YardFolder("Docs", @"E:\Repos\Docs"));

        await _actions.StartChatAsync(Diffusion with { Folders = [app, docs] }, docs, null, null, null, Ct);

        _hosted.Asked[0].ShouldBe(@"new E:\Repos\Docs [E:\Repos\App]");
    }

    [Fact]
    public async Task A_chat_that_does_not_start_here_is_none()
    {
        _shell.Here.Add(Diffusion.Id);
        _hosted.On = what => what.StartsWith("wake", StringComparison.Ordinal) ? throw new YardActionException("Claude Code was not found on this PC.") : Task.CompletedTask;

        (await Should.ThrowAsync<YardActionException>(() => StartAsync())).Message.ShouldBe("Claude Code was not found on this PC.");

        _hosted.Of(Diffusion.Id).ShouldBeEmpty();
        _actions.StartedByRaven(_hosted.LastNew!).ShouldBeFalse();
    }

    [Fact]
    public async Task A_chat_that_runs_here_is_closed_here_and_nothing_is_said_of_VS_Code()
    {
        var said = await _actions.CloseChatAsync(Hosted(), Ct);

        said.ShouldBe("In Diffusion-Full, Docs is closed. It is among the project's earlier chats now, and can be opened again.");
        _hosted.Asked.ShouldBe(["close here"]);
        _sequence.ShouldBeEmpty("VS Code has nothing to do with it");
        _shell.Forgotten.ShouldBe(["here"]);
    }

    [Fact]
    public async Task Of_one_that_began_here_it_is_said_where_it_is_opened_again()
    {
        var chat = Hosted();
        _hosted.Put(_hosted.Get("here")! with { BeganHere = true });
        _hosted.Used.Add("here");
        (await _actions.CloseChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is closed. It is among the project's earlier chats now, and can be opened again.");

        _hosted.Put(new HostedChat("here", Diffusion.Id, @"E:\Repos\App", _time.GetUtcNow(), null, BeganHere: true));
        _hosted.Used.Clear();
        (await _actions.CloseChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is closed.", "nothing was said in it");
    }

    [Fact]
    public async Task One_that_held_a_draft_alone_is_not_said_to_be_among_the_earlier_chats()
    {
        _hosted.Put(new HostedChat("drafted", Diffusion.Id, @"E:\Repos\App", _time.GetUtcNow(), null, BeganHere: true));
        await _hosted.SaveDraftAsync("drafted", "Fix the");
        _hosted.IsUnused("drafted").ShouldBeFalse();

        (await _actions.CloseChatAsync(Chat("drafted", "Docs"), Ct)).ShouldBe("In Diffusion-Full, Docs is closed.");
    }

    [Fact]
    public async Task A_chat_that_runs_here_stops_at_once_and_its_end_is_no_news()
    {
        var chat = Hosted(HostedState.Working);
        var noNews = false;
        _hosted.On = what =>
        {
            noNews = _stops.StoppedLately("here"); // before: its end comes on another thread
            _hosted.Show(FakeHostedChats.Status("here"));
            return Task.CompletedTask;
        };

        (await _actions.StopChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is stopped. It keeps all it did; telling it to continue carries on.");

        _hosted.Asked.ShouldBe(["stop here"]);
        noNews.ShouldBeTrue();
    }

    [Fact]
    public async Task A_chat_that_runs_here_and_does_not_stop_is_said_to_be_still_at_it()
    {
        var stop = _actions.StopChatAsync(Hosted(HostedState.Working), Ct);

        await Patience.Shared.UntilAsync(() => _hosted.Asked.Count == 1);
        await AdvanceUntilDoneAsync(stop, RavenActions.StopWait);

        (await stop).ShouldBe("In Diffusion-Full, Docs was told to stop, and is still at it.");
    }

    [Fact]
    public async Task A_chat_that_runs_here_and_was_done_first_is_said_to_be()
    {
        var chat = Hosted() with { State = SessionState.Working }; // the Yard is a moment behind

        (await _actions.StopChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs finished its turn before the stop came.");

        _hosted.Asked.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "/compact")]
    [InlineData("keep the test plan", "/compact keep the test plan")]
    public async Task A_chat_that_runs_here_is_compacted_where_it_is(string? keep, string sent)
    {
        var chat = Hosted();
        await File.WriteAllLinesAsync(_conversation, [Lines.Prompt("Fix the lamp"), Lines.Answer("Done.")], Ct);
        _hosted.On = _ =>
        {
            File.AppendAllLines(_conversation, [Lines.Compacted(180_000, 9_000)]);
            return Task.CompletedTask;
        };

        (await _actions.CompactChatAsync(chat, keep, Ct)).ShouldBe("In Diffusion-Full, Docs is compacted.");

        _hosted.Asked.ShouldBe([$"send here: {sent}"]);
        _sequence.ShouldBeEmpty("no tab closes for it");
        _actions.IsCompacting("here").ShouldBeFalse();
    }

    [Fact]
    public async Task A_compaction_here_is_waited_for()
    {
        var chat = Hosted();
        await File.WriteAllLinesAsync(_conversation, [Lines.Prompt("Fix the lamp")], Ct);
        _hosted.On = _ =>
        {
            _hosted.Show(FakeHostedChats.Status("here", HostedState.Working));
            return Task.CompletedTask;
        };

        var compact = _actions.CompactChatNowAsync(chat, Ct);
        await Patience.Shared.UntilAsync(() => _hosted.Asked.Count == 1);
        _actions.IsCompacting("here").ShouldBeTrue();
        compact.IsCompleted.ShouldBeFalse();

        await File.AppendAllLinesAsync(_conversation, [Lines.Compacted(180_000, 9_000)], Ct);
        _hosted.Show(FakeHostedChats.Status("here"));

        (await Patience.Shared.WithinAsync(compact)).ShouldBe("In Diffusion-Full, Docs is compacted.");
    }

    [Fact]
    public async Task A_compaction_here_that_came_to_nothing_is_said_to_have()
    {
        var chat = Hosted();
        await File.WriteAllLinesAsync(_conversation, [Lines.Compacted(180_000, 9_000), Lines.Prompt("Fix the lamp")], Ct);

        var compact = _actions.CompactChatNowAsync(chat, Ct);
        await AdvanceUntilDoneAsync(compact, HostedChatWork.WrittenWait);

        (await Should.ThrowAsync<YardActionException>(() => compact)).Message.ShouldBe("In Diffusion-Full, Docs was not compacted. What it wrote there says why.");
        _actions.IsCompacting("here").ShouldBeFalse();
    }

    [Fact]
    public async Task A_chat_at_work_here_is_stopped_before_it_is_compacted()
    {
        var chat = Hosted(HostedState.Working);
        await File.WriteAllLinesAsync(_conversation, [Lines.Prompt("Fix the lamp")], Ct);
        _hosted.On = what =>
        {
            if (what == "stop here")
            {
                _hosted.Show(FakeHostedChats.Status("here"));
            }
            else
            {
                File.AppendAllLines(_conversation, [Lines.Compacted(180_000, 9_000)]);
            }

            return Task.CompletedTask;
        };

        (await _actions.CompactChatNowAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is compacted.");

        _hosted.Asked.ShouldBe(["stop here", "send here: /compact"]);
    }

    [Fact]
    public async Task A_chat_Raven_started_here_needs_no_name_of_VS_Code_s()
    {
        _shell.Here.Add(Diffusion.Id);
        var id = (await StartAsync()).Id;
        var now = _time.GetUtcNow();
        var ended = ChatNewsTests.Chat(id, SessionState.Idle, now) with { Title = "Fix the lamp", Cwd = @"E:\Repos\App" };

        _bus.Publish(new SessionChanged(ChatNewsTests.Chat(id, SessionState.Working, now), ended));

        await _actions.CloseChatAsync(Chat(id, "Fix the lamp"), Ct); // waits for a naming under way
        _sequence.ShouldBeEmpty();
    }

    /// <summary>Lets the time pass until it is done: when it begins to wait is not known.</summary>
    private async Task AdvanceUntilDoneAsync(Task task, TimeSpan step) => await Patience.Shared.UntilAsync(() =>
    {
        _time.Advance(step);
        return task.IsCompleted;
    });

}
