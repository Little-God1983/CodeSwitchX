using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Tests;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.ChatHost.Tests;

/// <summary>The host over a real pipe, with a fake Claude Code as its chats' process (#530).</summary>
public sealed class ChatHostServerTests : IAsyncDisposable
{
    private readonly string _pipe = "csx-host-test-" + Guid.NewGuid().ToString("N");
    private readonly FakeTimeProvider _time = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly HostedProcessStarter _starter = new(grace: TimeSpan.FromSeconds(1));
    private readonly List<FakeChat> _chats = [];
    private readonly Task _run;

    public ChatHostServerTests() => _run = new ChatHostServer(_pipe, _starter, _time, "v1").RunAsync(_stop.Token);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await Patience.Shared.WithinAsync(_run);
        _starter.Dispose();
        _chats.ForEach(c => c.Dispose());
        _stop.Dispose();
    }

    [Fact]
    public async Task A_message_sent_is_answered()
    {
        var chat = Chat(FakeChat.Wait("Hello"), FakeChat.Running, FakeChat.Started, FakeChat.Writes("Hel"), FakeChat.Writes("lo"), FakeChat.Answers("Hello", "a-1"), FakeChat.Done, FakeChat.Idle);
        await using var app = await HostConnection.OpenAsync(_pipe);
        app.Welcome.HostVersion.ShouldBe("v1");
        app.Welcome.Chats.ShouldBeEmpty();

        (await app.AskAsync(a => chat.Start(a))).ShouldBeNull();
        (await app.AskAsync(a => new SendText(a, chat.Id, "m-1", "Hello"))).ShouldBeNull();

        await app.StatusAsync(chat.Id, s => s.LastAnswerId == "a-1" && !s.AtWork);
        app.Written(chat.Id).ShouldBe("Hello");
        chat.Input()[0].ShouldContain("\"initialize\"");
        chat.Input()[1].ShouldBe(ClaudeLines.Message("m-1", "Hello"));
    }

    [Fact]
    public async Task Claude_Code_is_started_as_measured()
    {
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);

        await app.AskAsync(a => new StartChat(a, chat.Id, FakeChat.Exe, chat.Folder, [@"C:\shade"], Resume: false, "haiku", "high"));

        (await chat.LeftAsync("args.txt")).ShouldBe(["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--replay-user-messages", "--permission-prompt-tool", "stdio", "--session-id", chat.Id, "--add-dir", @"C:\shade", "--model", "haiku", "--effort", "high"]);
    }

    [Fact]
    public async Task A_chat_with_a_conversation_goes_on_with_it()
    {
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);

        await app.AskAsync(a => chat.Start(a, resume: true));

        var args = await chat.LeftAsync("args.txt");
        args[^2..].ShouldBe(["--resume", chat.Id]);
        args.ShouldNotContain("--session-id");
    }

    [Fact]
    public async Task Who_connects_later_is_told_what_waits()
    {
        var chat = Chat(FakeChat.Wait("One"), FakeChat.Running, FakeChat.Started, FakeChat.Writes("Half an ans"), FakeChat.Asks);
        await using (var first = await HostConnection.OpenAsync(_pipe))
        {
            await first.AskAsync(a => chat.Start(a));
            await first.AskAsync(a => new SendText(a, chat.Id, "m-1", "One"));
            await first.StatusAsync(chat.Id, s => s.Prompts.Count == 1);
            await first.AskAsync(a => new SendText(a, chat.Id, "m-2", "Two"));
        }

        await using var second = await HostConnection.OpenAsync(_pipe);

        var status = second.Welcome.Chats.ShouldHaveSingleItem();
        status.LiveText.ShouldBe("Half an ans");
        status.Prompts.ShouldHaveSingleItem().RequestId.ShouldBe("ask-1");
        status.Waiting.ShouldHaveSingleItem().Text.ShouldBe("Two");
        status.State.ShouldBe(HostedState.Waiting);
    }

    [Fact]
    public async Task A_prompt_answered_goes_to_the_chat_once()
    {
        var chat = Chat(FakeChat.Asks, FakeChat.Wait("ask-1"), FakeChat.Idle);
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        await app.StatusAsync(chat.Id, s => s.Prompts.Count == 1);

        (await app.AskAsync(a => new AnswerPrompt(a, chat.Id, "ask-1", """{"behavior":"deny","message":"no"}"""))).ShouldBeNull();
        (await app.AskAsync(a => new AnswerPrompt(a, chat.Id, "ask-1", """{"behavior":"allow"}"""))).ShouldNotBeNull();

        await app.StatusAsync(chat.Id, s => s.Prompts.Count == 0);
        await Patience.Shared.UntilAsync(() => chat.Input().Length == 2);
        chat.Input()[1].ShouldBe(ClaudeLines.Answer("ask-1", """{"behavior":"deny","message":"no"}"""));
    }

    [Fact]
    public async Task A_request_nobody_can_answer_is_refused_and_the_chat_goes_on()
    {
        var chat = Chat("""{"type":"control_request","request_id":"r-9","request":{"subtype":"elicitation"}}""", FakeChat.Wait("r-9"), FakeChat.Answers("On", "a-1"));
        await using var app = await HostConnection.OpenAsync(_pipe);

        await app.AskAsync(a => chat.Start(a));

        await app.StatusAsync(chat.Id, s => s.LastAnswerId == "a-1");
    }

    [Fact]
    public async Task Two_chats_do_not_mix()
    {
        var one = Chat(FakeChat.Wait("One"), FakeChat.Writes("first"), FakeChat.Answers("first", "a-1"));
        var two = Chat(FakeChat.Wait("Two"), FakeChat.Writes("second"), FakeChat.Answers("second", "a-2"));
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => one.Start(a));
        await app.AskAsync(a => two.Start(a));

        await app.AskAsync(a => new SendText(a, two.Id, "m-2", "Two"));
        await app.AskAsync(a => new SendText(a, one.Id, "m-1", "One"));

        await app.StatusAsync(one.Id, s => s.LastAnswerId == "a-1");
        await app.StatusAsync(two.Id, s => s.LastAnswerId == "a-2");
        (app.Written(one.Id), app.Written(two.Id)).ShouldBe(("first", "second"));
    }

    [Fact]
    public async Task A_stop_reaches_the_chat()
    {
        var chat = Chat(FakeChat.Running, FakeChat.Wait("interrupt"), """{"type":"result","subtype":"error_during_execution"}""", FakeChat.Idle, FakeChat.Answers("Stopped", "a-1"));
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        await app.StatusAsync(chat.Id, s => s.State == HostedState.Working);

        (await app.AskAsync(a => new Interrupt(a, chat.Id))).ShouldBeNull();

        await app.StatusAsync(chat.Id, s => s.LastAnswerId == "a-1" && s.State == HostedState.Idle);
    }

    [Fact]
    public async Task A_process_that_dies_says_why()
    {
        var chat = Chat(FakeChat.Wait("One"), """{"stderr":"No conversation found"}""", """{"exit":1}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));

        await app.AskAsync(a => new SendText(a, chat.Id, "m-1", "One"));

        var status = (await app.StatusAsync(chat.Id, s => s.Ended is not null)).Chat;
        status.Ended.ShouldBe("exit code 1: No conversation found");
        status.Waiting.ShouldHaveSingleItem().Text.ShouldBe("One");
        (await app.AskAsync(a => new SendText(a, chat.Id, "m-2", "Two"))).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_program_that_cannot_start_is_an_answer()
    {
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);

        (await app.AskAsync(a => new StartChat(a, chat.Id, Path.Combine(chat.Folder, "none.exe"), chat.Folder, [], false, null, null))).ShouldNotBeNullOrWhiteSpace();

        await using var later = await HostConnection.OpenAsync(_pipe);
        later.Welcome.Chats.ShouldBeEmpty();
    }

    [Fact]
    public async Task One_chat_never_gets_two_processes()
    {
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);
        (await app.AskAsync(a => chat.Start(a))).ShouldBeNull();

        (await app.AskAsync(a => chat.Start(a))).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_chat_is_ended_when_told_and_can_start_again()
    {
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        var pid = await chat.PidAsync();

        (await app.AskAsync(a => new EndChat(a, chat.Id))).ShouldBeNull();

        FakeChat.IsAlive(pid).ShouldBeFalse();
        (await app.StatusAsync(chat.Id, s => s.Pid is null)).Chat.Ended.ShouldBeNull();
        (await app.AskAsync(a => chat.Start(a))).ShouldBeNull();
    }

    [Fact]
    public async Task One_that_does_not_end_by_itself_is_killed()
    {
        var chat = Chat("""{"deaf":true}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        var pid = await chat.PidAsync();

        (await app.AskAsync(a => new EndChat(a, chat.Id))).ShouldBeNull();

        FakeChat.IsAlive(pid).ShouldBeFalse();
    }

    [Fact]
    public async Task Ending_a_chat_that_does_not_run_forgets_it()
    {
        var chat = Chat("""{"exit":3}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        await app.StatusAsync(chat.Id, s => s.Ended is not null);

        (await app.AskAsync(a => new EndChat(a, chat.Id))).ShouldBeNull();
        (await app.AskAsync(a => new EndChat(a, "nobody"))).ShouldBeNull();

        await using var later = await HostConnection.OpenAsync(_pipe);
        later.Welcome.Chats.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_text_of_200000_characters_arrives_whole()
    {
        var text = string.Concat(Enumerable.Repeat("0123456789ä💡\"\\\n", 14_000));
        text.Length.ShouldBeGreaterThan(200_000);
        var chat = Chat(FakeChat.Wait("0123456789"), FakeChat.Answers("Read", "a-1"));
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));

        await app.AskAsync(a => new SendText(a, chat.Id, "m-1", text));

        await app.StatusAsync(chat.Id, s => s.LastAnswerId == "a-1");
        chat.Input()[1].ShouldBe(ClaudeLines.Message("m-1", text));
    }

    [Fact]
    public async Task A_line_of_4_MB_does_not_stop_the_others()
    {
        var big = Chat(FakeChat.Wait("One"), """{"big":4000000}""", FakeChat.Answers("After it", "a-1"));
        var other = Chat(FakeChat.Wait("Two"), FakeChat.Answers("Me too", "a-2"));
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => big.Start(a));
        await app.AskAsync(a => other.Start(a));

        await app.AskAsync(a => new SendText(a, big.Id, "m-1", "One"));
        await app.AskAsync(a => new SendText(a, other.Id, "m-2", "Two"));

        await app.StatusAsync(big.Id, s => s.LastAnswerId == "a-1");
        await app.StatusAsync(other.Id, s => s.LastAnswerId == "a-2");
    }

    [Fact]
    public async Task An_app_that_does_not_read_is_let_go_and_the_chat_goes_on()
    {
        var chat = Chat(FakeChat.Wait("One"), $$"""{"repeat":20000,"line":{{FakeChat.Writes("0123456789")}}}""", FakeChat.Answers("All", "a-1"));
        await using var hung = await HostConnection.OpenAsync(_pipe, reads: false);
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));

        await app.AskAsync(a => new SendText(a, chat.Id, "m-1", "One"));

        // The app that reads may be let go too when this PC is busy: what it is told on coming back counts.
        await Patience.Shared.UntilAsync(
            async () =>
            {
                await using var later = await HostConnection.OpenAsync(_pipe);
                return later.Welcome.Chats.Single().LastAnswerId == "a-1";
            },
            "the chat was held up");
    }

    [Fact]
    public async Task A_line_that_is_no_message_does_not_end_the_connection()
    {
        await using var app = await HostConnection.OpenAsync(_pipe);

        await app.SendAsync(new Welcome("odd", 1, []));

        (await app.AskAsync(a => new EndChat(a, "nobody"))).ShouldBeNull();
    }

    [Fact]
    public async Task Alone_and_idle_it_ends_after_ten_minutes()
    {
        var chat = Chat();
        await using (var app = await HostConnection.OpenAsync(_pipe))
        {
            await app.AskAsync(a => chat.Start(a));
            _time.Advance(TimeSpan.FromMinutes(20));
            _run.IsCompleted.ShouldBeFalse("an app is there");
        }

        var pid = await chat.PidAsync();
        await EndedAfterAsync(TimeSpan.FromMinutes(10));

        FakeChat.IsAlive(pid).ShouldBeFalse();
    }

    [Fact]
    public async Task Alone_with_a_job_running_it_stays()
    {
        var chat = Chat(FakeChat.Job, FakeChat.Wait("never"));
        await using (var app = await HostConnection.OpenAsync(_pipe))
        {
            await app.AskAsync(a => chat.Start(a));
            await app.StatusAsync(chat.Id, s => s.Jobs.Count == 1);
        }

        for (var i = 0; i < 100; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            await Task.Yield();
        }

        await using var later = await HostConnection.OpenAsync(_pipe);
        later.Welcome.Chats.ShouldHaveSingleItem().AtWork.ShouldBeTrue();
    }

    [Fact]
    public async Task Told_to_end_it_does_not_while_a_chat_is_at_work()
    {
        var chat = Chat(FakeChat.Running, FakeChat.Wait("never"));
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));
        await app.StatusAsync(chat.Id, s => s.State == HostedState.Working);

        (await app.AskAsync(a => new EndHost(a, EvenAtWork: false))).ShouldNotBeNull();
        FakeChat.IsAlive(await chat.PidAsync()).ShouldBeTrue();

        (await app.AskAsync(a => new EndHost(a, EvenAtWork: true))).ShouldBeNull();
        await Patience.Shared.WithinAsync(_run);
        FakeChat.IsAlive(await chat.PidAsync()).ShouldBeFalse();
    }

    private FakeChat Chat(params string[] script)
    {
        var chat = new FakeChat(script);
        _chats.Add(chat);
        return chat;
    }

    /// <summary>The host learns a moment after the pipe closed that the app is gone, so its ten minutes begin then: the clock goes on until it ends.</summary>
    private async Task EndedAfterAsync(TimeSpan alone)
    {
        _time.Advance(alone - TimeSpan.FromSeconds(1));
        _run.IsCompleted.ShouldBeFalse();
        await Patience.Shared.UntilAsync(
            () =>
            {
                _time.Advance(TimeSpan.FromSeconds(30));
                return _run.IsCompleted;
            },
            "the host stayed");
    }
}
