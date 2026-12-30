using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The box a chat that runs in CodeSwitchX is written to with (#530).</summary>
public sealed class ChatWriterViewModelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("csx-writer-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly OneAtATimeDispatcher _ui = new();
    private readonly FakeHostedChats _hosted = new();
    private readonly string _path;
    private readonly ChatViewModel _chat;

    public ChatWriterViewModelTests()
    {
        _path = Path.Combine(_folder, "a.jsonl");
        _chat = new ChatViewModel("a", new ConversationFile(_path), _ => false, _ui, _time, NullLogger<ChatViewModel>.Instance);
        _hosted.Put(new HostedChat("a", Guid.NewGuid(), _folder, _time.GetUtcNow(), FakeHostedChats.Status("a")));
    }

    public void Dispose()
    {
        _chat.Dispose();
        _ui.Failure?.Throw();
        Directory.Delete(_folder, recursive: true);
    }

    private async Task<ChatWriterViewModel> WriterAsync()
    {
        await _chat.LoadAsync(CancellationToken.None);
        return new ChatWriterViewModel(_chat, _hosted, _ui, _time);
    }

    private static string[] Waits(ChatWriterViewModel writer) => [.. writer.Waiting.Select(w => w.Text)];

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n ")]
    public async Task Blanks_are_not_sent(string blanks)
    {
        using var writer = await WriterAsync();
        writer.Text = blanks;

        await writer.SendCommand.ExecuteAsync(null);

        _hosted.Asked.ShouldBeEmpty();
        writer.Text.ShouldBe(blanks);
    }

    [Fact]
    public async Task A_sent_message_waits_above_the_box_until_the_conversation_has_it()
    {
        using var writer = await WriterAsync();
        string? sent = null;
        _hosted.On = _ =>
        {
            sent = _hosted.LastMessageId;
            return Task.CompletedTask;
        };
        writer.Text = "Brighter\r\nplease ";

        await writer.SendCommand.ExecuteAsync(null);

        _hosted.Asked.ShouldBe(["send a: Brighter\r\nplease"]);
        writer.Text.ShouldBe("");
        Waits(writer).ShouldBe(["Brighter\r\nplease"]);

        _hosted.Show(Status(HostedState.Working)); // it took it
        Waits(writer).ShouldBe(["Brighter\r\nplease"]);
        File.WriteAllLines(_path, [Lines.Prompt("Brighter\nplease", sent!)]);
        await _chat.LookNowAsync();

        writer.Waiting.ShouldBeEmpty();
        _chat.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task One_sent_during_a_turn_waits_until_the_turn_takes_it()
    {
        using var writer = await WriterAsync();
        writer.Text = "And the docs";
        _hosted.On = _ =>
        {
            _hosted.Show(Status(HostedState.Working, new WaitingMessage(_hosted.LastMessageId!, "And the docs", _time.GetUtcNow())));
            return Task.CompletedTask;
        };

        await writer.SendCommand.ExecuteAsync(null);
        _time.Advance(TimeSpan.FromMinutes(5));
        Waits(writer).ShouldBe(["And the docs"]);

        File.WriteAllLines(_path, [Lines.Queued("And the docs", "human", _hosted.LastMessageId)]);
        _hosted.Show(Status(HostedState.Working));

        await Patience.Shared.UntilAsync(() => writer.Waiting.Count == 0);
    }

    [Fact]
    public async Task A_command_that_leaves_no_words_in_the_conversation_does_not_wait_for_good()
    {
        using var writer = await WriterAsync();
        writer.Text = "/compact";
        await writer.SendCommand.ExecuteAsync(null);
        Waits(writer).ShouldBe(["/compact"]);

        _time.Advance(ChatWriterViewModel.TakenStays);

        await Patience.Shared.UntilAsync(() => writer.Waiting.Count == 0);
    }

    [Fact]
    public async Task After_a_restart_of_the_app_the_ones_that_wait_are_there()
    {
        _hosted.Show(Status(HostedState.Working, new WaitingMessage("m-1", "Brighter", _time.GetUtcNow())));

        using var writer = await WriterAsync();

        Waits(writer).ShouldBe(["Brighter"]);
        writer.IsAtWork.ShouldBeTrue();
    }

    [Fact]
    public async Task A_message_that_could_not_be_sent_is_back_in_the_box()
    {
        using var writer = await WriterAsync();
        var gate = new TaskCompletionSource();
        _hosted.On = _ => gate.Task;
        writer.Text = "Brighter";
        var sending = writer.SendCommand.ExecuteAsync(null);
        writer.Text = "And then";

        gate.SetException(new YardActionException("Claude Code was not found on this PC."));
        await sending;

        (writer.Text, writer.Problem).ShouldBe(("Brighter\r\n\r\nAnd then", "Claude Code was not found on this PC."));
        writer.Waiting.ShouldBeEmpty();

        _hosted.On = null;
        await writer.SendCommand.ExecuteAsync(null);
        writer.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task Left_meanwhile_it_is_kept_as_what_was_written()
    {
        var writer = await WriterAsync();
        var gate = new TaskCompletionSource();
        _hosted.On = _ => gate.Task;
        writer.Text = "Brighter";
        var sending = writer.SendCommand.ExecuteAsync(null);
        writer.Text = "And then";
        writer.Dispose();

        gate.SetException(new YardActionException("no"));
        await sending;

        _hosted.DraftOf("a").ShouldBe("Brighter\n\nAnd then");
    }

    [Fact]
    public async Task A_second_message_does_not_wait_for_the_first()
    {
        using var writer = await WriterAsync();
        var gate = new TaskCompletionSource();
        _hosted.On = _ => gate.Task;
        writer.Text = "Brighter";
        var first = writer.SendCommand.ExecuteAsync(null);
        writer.Text = "Warmer";
        writer.SendCommand.CanExecute(null).ShouldBeTrue("the start of a chat takes a few seconds");
        var second = writer.SendCommand.ExecuteAsync(null);

        _hosted.Asked.ShouldBe(["send a: Brighter", "send a: Warmer"]);
        Waits(writer).ShouldBe(["Brighter", "Warmer"]);
        gate.SetResult();
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Stop_shows_only_at_work()
    {
        using var writer = await WriterAsync();
        writer.IsAtWork.ShouldBeFalse();

        _hosted.Show(Status(HostedState.Working));
        writer.IsAtWork.ShouldBeTrue();
        await writer.StopCommand.ExecuteAsync(null);
        _hosted.Asked.ShouldBe(["stop a"]);

        _hosted.Show(Status(HostedState.Idle) with { Jobs = [new HostedJob("j", "npm start", HostedJob.Command)] });
        writer.IsAtWork.ShouldBeFalse("Stop ends a turn, no job");
    }

    [Fact]
    public async Task The_draft_comes_back_with_the_chat()
    {
        var writer = await WriterAsync();
        writer.Text = "Brigh";
        _hosted.DraftOf("a").ShouldBeNull();
        _time.Advance(TimeSpan.FromSeconds(1));
        await Patience.Shared.UntilAsync(() => _hosted.DraftOf("a") == "Brigh", "a look at the conversation may post on another thread: the saving then waits its turn");
        writer.Text = "Brighter";
        writer.Dispose();

        using var again = await WriterAsync();
        again.Text.ShouldBe("Brighter");

        await again.SendCommand.ExecuteAsync(null);
        _hosted.DraftOf("a").ShouldBeNullOrEmpty("it was sent");
    }

    [Fact]
    public async Task What_a_chat_that_ended_had_not_taken_is_back_in_the_box()
    {
        using var writer = await WriterAsync();
        writer.Text = "Brighter";
        await writer.SendCommand.ExecuteAsync(null);
        writer.Text = "And then";

        _hosted.Return("a", new WaitingMessage(_hosted.LastMessageId!, "Brighter", _time.GetUtcNow()));
        _hosted.Return("b", new WaitingMessage("m", "Not mine", _time.GetUtcNow()));
        _hosted.Put(_hosted.Get("a")! with { Status = null, Trouble = "Its Claude Code ended: exit code 1. Your next message starts it again." });

        // The look that began with the sending may post on another thread: what is posted here then waits its turn.
        await Patience.Shared.UntilAsync(() => writer.Problem is not null);
        writer.Problem.ShouldBe("Its Claude Code ended: exit code 1. Your next message starts it again.");
        writer.Text.ShouldBe("Brighter\r\n\r\nAnd then");
        writer.Waiting.ShouldBeEmpty();

        _hosted.Put(_hosted.Get("a")! with { Status = FakeHostedChats.Status("a"), Trouble = null });
        await Patience.Shared.UntilAsync(() => writer.Problem is null);
    }

    [Fact]
    public async Task A_message_on_its_way_is_there_when_the_user_comes_back_and_so_is_one_that_does_not_get_there()
    {
        var gate = new TaskCompletionSource();
        _hosted.On = _ => gate.Task;
        var left = await WriterAsync();
        left.Text = "Brighter";
        var sending = left.SendCommand.ExecuteAsync(null);
        left.Dispose();

        using var writer = await WriterAsync();
        Waits(writer).ShouldBe(["Brighter"]);

        gate.SetException(new YardActionException("Claude Code was not found on this PC."));
        await sending;

        (writer.Text, writer.Problem).ShouldBe(("Brighter", "Claude Code was not found on this PC."));
        writer.Waiting.ShouldBeEmpty();
        _hosted.DraftOf("a").ShouldBe("Brighter");
    }

    [Fact]
    public async Task What_comes_back_as_the_chat_is_left_is_in_its_draft()
    {
        var ui = new HeldDispatcher();
        await _chat.LoadAsync(CancellationToken.None);
        var writer = new ChatWriterViewModel(_chat, _hosted, ui, _time) { Text = "And then" };
        ui.Hold();

        _hosted.Return("a", new WaitingMessage("m-1", "Brighter", _time.GetUtcNow()));
        writer.Dispose();
        ui.LetGo();

        _hosted.DraftOf("a").ShouldBe("Brighter\r\n\r\nAnd then");
    }

    [Fact]
    public async Task What_came_back_unheard_is_kept_as_the_chat_is_left_and_is_there_again()
    {
        var left = await WriterAsync();
        left.Text = "And then";
        left.Dispose();
        _hosted.Return("a", new WaitingMessage("m-1", "Brighter", _time.GetUtcNow()), "Claude Code was not found on this PC.", heard: false);
        left.Dispose();

        using var writer = await WriterAsync();

        (writer.Text, writer.Problem).ShouldBe(("Brighter\n\nAnd then", "Claude Code was not found on this PC."));
    }

    [Fact]
    public async Task What_came_back_once_and_was_sent_is_no_front_any_more()
    {
        using var writer = await WriterAsync();
        _hosted.Return("a", new WaitingMessage("m-1", "Go", _time.GetUtcNow()));
        await Patience.Shared.UntilAsync(() => writer.Text == "Go");
        await writer.SendCommand.ExecuteAsync(null);
        writer.Text = "Good, then commit";

        _hosted.Return("a", new WaitingMessage("m-2", "Run all tests", _time.GetUtcNow()));

        await Patience.Shared.UntilAsync(() => writer.Text == "Run all tests\r\n\r\nGood, then commit");
    }

    [Fact]
    public async Task What_was_typed_right_behind_it_is_not_cut_off()
    {
        using var writer = await WriterAsync();
        _hosted.Return("a", new WaitingMessage("m-1", "Go", _time.GetUtcNow()));
        await Patience.Shared.UntilAsync(() => writer.Text == "Go");
        writer.Text = "Go on";

        _hosted.Return("a", new WaitingMessage("m-2", "Run all tests", _time.GetUtcNow()));

        await Patience.Shared.UntilAsync(() => writer.Text == "Run all tests\r\n\r\nGo on");
    }

    [Fact]
    public async Task What_the_box_opened_with_stays_in_front_of_what_comes_back_later()
    {
        await _hosted.SaveDraftAsync("a", "And then");
        _hosted.Return("a", new WaitingMessage("m-1", "Brighter", _time.GetUtcNow()));
        using var writer = await WriterAsync();

        _hosted.Return("a", new WaitingMessage("m-2", "Warmer", _time.GetUtcNow()));

        await Patience.Shared.UntilAsync(() => writer.Text.ReplaceLineEndings("\n") == "Brighter\n\nWarmer\n\nAnd then");
    }

    [Fact]
    public async Task It_is_on_its_way_before_the_box_is_saved_empty()
    {
        using var writer = await WriterAsync();
        await _hosted.SaveDraftAsync("a", "Brighter");
        writer.Text = "Brighter";
        string? draft = null;
        _hosted.On = _ =>
        {
            draft = _hosted.DraftOf("a");
            return Task.CompletedTask;
        };

        await writer.SendCommand.ExecuteAsync(null);

        draft.ShouldBe("Brighter", "the app may end in between");
        _hosted.DraftOf("a").ShouldBeNullOrEmpty();
    }

    [Fact]
    public async Task Sending_shows_the_end_of_the_conversation()
    {
        using var writer = await WriterAsync();
        var asked = 0;
        _chat.EndWanted += () => asked++;
        writer.Text = "Brighter";

        await writer.SendCommand.ExecuteAsync(null);

        asked.ShouldBe(1);
    }

    [Fact]
    public async Task What_comes_back_later_goes_behind_what_came_back_before()
    {
        using var writer = await WriterAsync();
        writer.Text = "And then";
        _hosted.Return("a", new WaitingMessage("m-1", "Brighter", _time.GetUtcNow()));
        await Patience.Shared.UntilAsync(() => writer.Text.Length > 10);

        _hosted.Return("a", new WaitingMessage("m-2", "Warmer", _time.GetUtcNow()));

        await Patience.Shared.UntilAsync(() => writer.Text == "Brighter\r\n\r\nWarmer\r\n\r\nAnd then");
    }

    [Fact]
    public async Task The_answer_shows_as_it_is_written_ten_times_a_second_at_most()
    {
        using var writer = await WriterAsync();
        _hosted.Show(Status(HostedState.Working) with { LiveText = "It" });
        Texts().ShouldBe(["It"]);

        _hosted.Write("a", " is", "It is");
        _hosted.Write("a", " on", "It is on");
        Texts().ShouldBe(["It"]);
        _time.Advance(ChatWriterViewModel.LiveEvery);
        Texts().ShouldBe(["It is on"]);

        File.WriteAllLines(_path, [Lines.Answer("It is on.", "a-1")]);
        _hosted.Show(Status(HostedState.Working) with { LastAnswerId = "a-1" });
        await Patience.Shared.UntilAsync(() => Texts() is ["It is on."]);

        string[] Texts() => [.. _chat.Items.Select(i => i.Text)];
    }

    private static ChatStatus Status(HostedState state, params WaitingMessage[] waiting) => FakeHostedChats.Status("a", state) with { Waiting = waiting };

    /// <summary>Runs a post at once, or once it is let go.</summary>
    private sealed class HeldDispatcher : IUiDispatcher
    {
        private readonly List<Action> _held = [];
        private bool _holds;

        public void Hold() => _holds = true;

        public void LetGo()
        {
            _holds = false;
            _held.ForEach(a => a());
        }

        public void Post<T>(Action<T> action, T state) => Post(() => action(state));

        public void Post(Action action)
        {
            if (_holds)
            {
                _held.Add(action);
            }
            else
            {
                action();
            }
        }
    }

    [Fact]
    public async Task What_Raven_sent_waits_in_its_words()
    {
        _hosted.Show(Status(HostedState.Working, new WaitingMessage("m-1", CrossSessionMessage.OfRaven("Fix the lamp"), _time.GetUtcNow())));

        using var writer = await WriterAsync();

        Waits(writer).ShouldBe(["Fix the lamp"]);
    }
}
