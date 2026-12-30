using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What Raven does with the chats that run in CodeSwitchX (#531).</summary>
public sealed partial class RavenActionsTests : IDisposable
{
    private readonly FakeHostedChats _hosted = new();
    private readonly string _conversation = Path.Combine(Path.GetTempPath(), $"csx-hosted-{Guid.NewGuid():N}.jsonl");

    public void Dispose() => File.Delete(_conversation);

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

        said.ShouldBe("In Diffusion-Full, Docs is closed. Its conversation stays in VS Code's session list, where the user can open it again.");
        _hosted.Asked.ShouldBe(["close here"]);
        _sequence.ShouldBeEmpty("VS Code has nothing to do with it");
        _shell.Forgotten.ShouldBe(["here"]);
    }

    [Fact]
    public async Task Of_one_that_began_here_it_is_said_that_only_a_terminal_opens_it_again()
    {
        var chat = Hosted();
        _hosted.Put(_hosted.Get("here")! with { BeganHere = true });
        _hosted.Used.Add("here");
        (await _actions.CloseChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is closed. Only a terminal can open it again.");

        _hosted.Put(new HostedChat("here", Diffusion.Id, @"E:\Repos\App", _time.GetUtcNow(), null, BeganHere: true));
        _hosted.Used.Clear();
        (await _actions.CloseChatAsync(chat, Ct)).ShouldBe("In Diffusion-Full, Docs is closed.", "nothing was said in it");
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

    [Fact]
    public async Task What_Raven_tells_a_chat_that_runs_here_is_marked_as_Ravens()
    {
        (await _actions.TellChatAsync(Hosted(), "Fix the lamp", asked: true, Ct)).ShouldBe("In Diffusion-Full, Docs has it.");
        await _actions.TellChatAsync(Hosted(), "Publish it", asked: false, Ct);

        _hosted.Asked.ShouldBe([$"send here: {CrossSessionMessage.OfRaven("Fix the lamp")}", $"send here: {CrossSessionMessage.OfRaven("Publish it", asked: false)}"]);
    }
}
