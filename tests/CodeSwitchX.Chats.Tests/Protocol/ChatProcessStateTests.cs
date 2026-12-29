using CodeSwitchX.Chats.Protocol;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Chats.Tests.Protocol;

/// <summary>What a running chat does, by the lines its Claude Code writes (2.1.358): the files are such lines with made-up words (#530).</summary>
public class ChatProcessStateTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    private readonly ChatProcessState _chat;

    public ChatProcessStateTests()
    {
        _chat = new ChatProcessState("c-1", _time);
        _chat.Started(42);
    }

    [Fact]
    public void A_chat_that_just_started_is_idle()
    {
        _chat.Status.Pid.ShouldBe(42);
        _chat.Status.State.ShouldBe(HostedState.Idle);
        _chat.Status.AtWork.ShouldBeFalse();
    }

    [Fact]
    public void A_message_waits_until_the_chat_takes_it()
    {
        _chat.Sent("m-1", "Say hello to the lamp.");
        _chat.Status.Waiting.ShouldHaveSingleItem().ShouldBe(new WaitingMessage("m-1", "Say hello to the lamp.", _time.GetUtcNow()));
        _chat.Status.AtWork.ShouldBeTrue();

        Play("stream-turn.jsonl", upTo: "\"queued\"");
        _chat.Status.Waiting.ShouldHaveSingleItem();

        Play("stream-turn.jsonl", upTo: "\"started\"");
        _chat.Status.Waiting.ShouldBeEmpty();
        _chat.Status.State.ShouldBe(HostedState.Working);
    }

    [Fact]
    public void One_sent_during_a_turn_waits_for_the_next_step()
    {
        _chat.Sent("m-1", "One");
        _chat.Sent("m-2", "Two");

        Play("stream-message-during-turn.jsonl", upTo: "tool_result");
        _chat.Status.Waiting.ShouldHaveSingleItem().Id.ShouldBe("m-2");

        Play("stream-message-during-turn.jsonl");
        _chat.Status.Waiting.ShouldBeEmpty();
        _chat.Status.AtWork.ShouldBeFalse();
    }

    [Theory]
    [InlineData("""{"type":"command_lifecycle","command_uuid":"m-1","state":"cancelled"}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"One"},"uuid":"m-1","isReplay":true}""")]
    public void A_message_dropped_or_read_waits_no_more(string line)
    {
        _chat.Sent("m-1", "One");

        _chat.Apply(line).Changed.ShouldBeTrue();

        _chat.Status.Waiting.ShouldBeEmpty();
    }

    [Fact]
    public void The_answer_grows_and_goes_with_its_line()
    {
        _chat.Sent("m-1", "Say hello to the lamp.");

        Play("stream-turn.jsonl", upTo: "\"Hel\"").ShouldBe("Hel");
        _chat.Status.LiveText.ShouldBe("Hel");
        _chat.Status.LastAnswerId.ShouldBeNull("the thought before it is no answer, and shows nowhere");
        _chat.Apply(Line("stream-turn.jsonl", "\"lo\"")).ShouldBe(new LineOutcome(Changed: false, Written: "lo", Unsupported: null));
        _chat.Status.LiveText.ShouldBe("Hello");

        _chat.Apply(Line("stream-turn.jsonl", "\"answer-1\"")).Changed.ShouldBeTrue();
        _chat.Status.LiveText.ShouldBe("");
        _chat.Status.LastAnswerId.ShouldBe("answer-1");
    }

    [Fact]
    public void A_turn_cut_off_takes_its_unfinished_answer_along()
    {
        Play("stream-turn.jsonl", upTo: "\"lo\"");

        _chat.Apply("""{"type":"result","subtype":"error_during_execution","is_error":true}""").Changed.ShouldBeTrue();

        _chat.Status.LiveText.ShouldBe("");
    }

    [Fact]
    public void A_prompt_waits_until_it_is_answered()
    {
        Play("stream-prompt.jsonl");

        var prompt = _chat.Status.Prompts.ShouldHaveSingleItem();
        prompt.RequestId.ShouldBe("ask-1");
        prompt.ToolName.ShouldBe("Bash");
        prompt.RequestJson.ShouldStartWith("{\"subtype\": \"can_use_tool\"");
        prompt.RequestJson.ShouldContain("permission_suggestions");
        _chat.Status.State.ShouldBe(HostedState.Waiting);

        _chat.Answered("ask-1").ShouldBeTrue();
        _chat.Status.Prompts.ShouldBeEmpty();
        _chat.Status.State.ShouldBe(HostedState.Working);
        _chat.Answered("ask-1").ShouldBeFalse();
    }

    [Fact]
    public void A_prompt_waits_until_it_is_taken_back()
    {
        Play("stream-prompt.jsonl");

        _chat.Apply("""{"type":"control_cancel_request","request_id":"ask-1"}""").Changed.ShouldBeTrue();

        _chat.Status.Prompts.ShouldBeEmpty();
        _chat.Answered("ask-1").ShouldBeFalse();
    }

    [Fact]
    public void A_request_no_view_can_answer_is_named()
    {
        var outcome = _chat.Apply("""{"type":"control_request","request_id":"r-9","request":{"subtype":"elicitation"}}""");

        outcome.ShouldBe(new LineOutcome(Changed: false, Written: null, Unsupported: "r-9"));
        _chat.Status.Prompts.ShouldBeEmpty();
    }

    [Fact]
    public void A_background_job_keeps_an_idle_chat_at_work()
    {
        Play("stream-background-job.jsonl", upTo: "\"idle\"");

        _chat.Status.State.ShouldBe(HostedState.Idle);
        _chat.Status.Jobs.ShouldHaveSingleItem().ShouldBe(new HostedJob("job-1", "Watch the lamp", HostedJob.Command));
        _chat.Status.AtWork.ShouldBeTrue();

        Play("stream-background-job.jsonl");
        _chat.Status.Jobs.ShouldBeEmpty();
        _chat.Status.AtWork.ShouldBeFalse();
    }

    [Fact]
    public void A_sub_agents_text_is_not_the_chats()
    {
        Play("stream-sub-agent.jsonl");

        _chat.Status.LiveText.ShouldBe("Looking.");
        _chat.Status.LastAnswerId.ShouldBeNull();
    }

    [Fact]
    public void Without_state_lines_a_turn_ends_with_its_result()
    {
        _chat.Sent("m-1", "One");
        _chat.Status.State.ShouldBe(HostedState.Working);
        _chat.Apply("""{"type":"user","message":{"role":"user","content":"One"},"uuid":"m-1","isReplay":true}""");
        _chat.Status.State.ShouldBe(HostedState.Working);

        _chat.Apply("""{"type":"result","subtype":"success"}""");

        _chat.Status.State.ShouldBe(HostedState.Idle);
        _chat.Status.AtWork.ShouldBeFalse();
    }

    [Fact]
    public void Without_state_lines_a_message_that_still_waits_is_the_next_turn()
    {
        _chat.Sent("m-1", "One");
        _chat.Apply("""{"type":"user","message":{"role":"user","content":"One"},"uuid":"m-1","isReplay":true}""");
        _chat.Sent("m-2", "Two");

        _chat.Apply("""{"type":"result","subtype":"success"}""");

        _chat.Status.State.ShouldBe(HostedState.Working);
    }

    [Fact]
    public void Since_is_when_the_state_began()
    {
        var began = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(1));
        Play("stream-turn.jsonl", upTo: "\"running\"");
        _chat.Status.Since.ShouldBe(began + TimeSpan.FromMinutes(1));

        _time.Advance(TimeSpan.FromMinutes(1));
        Play("stream-turn.jsonl", upTo: "\"lo\"");
        _chat.Status.Since.ShouldBe(began + TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_process_that_ended_leaves_no_prompt_and_no_job()
    {
        Play("stream-background-job.jsonl", upTo: "background_tasks_changed");
        Play("stream-prompt.jsonl");
        _chat.Sent("m-2", "Not taken");

        _chat.Stopped("exit code 1");

        var status = _chat.Status;
        (status.Pid, status.State, status.Ended, status.LiveText).ShouldBe((null, HostedState.Idle, "exit code 1", ""));
        status.Prompts.ShouldBeEmpty();
        status.Jobs.ShouldBeEmpty();
        status.Waiting.ShouldHaveSingleItem().Text.ShouldBe("Not taken", "the app puts it back in the box");
        status.AtWork.ShouldBeFalse("nothing runs any more, so nothing holds up the host");
    }

    [Fact]
    public void Started_again_it_begins_anew()
    {
        _chat.Sent("m-1", "Not taken");
        _chat.Stopped("exit code 1");

        _chat.Started(43);

        (_chat.Status.Pid, _chat.Status.Ended, _chat.Status.Waiting.Count).ShouldBe((43, null, 0));
    }

    [Theory]
    [InlineData("""{"type":"system","subtype":"session_state_changed","sta""")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("""{"type":"something_new","state":"running"}""")]
    [InlineData("""{"type":7}""")]
    [InlineData("""{"type":"stream_event","event":"text"}""")]
    [InlineData("""{"type":"control_request","request_id":7,"request":[]}""")]
    [InlineData("""{"type":"system","subtype":"background_tasks_changed","tasks":"none"}""")]
    public void A_line_it_cannot_read_changes_nothing(string line)
    {
        var before = _chat.Status;

        _chat.Apply(line).ShouldBe(new LineOutcome(Changed: false, Written: null, Unsupported: null));

        _chat.Status.ShouldBeEquivalentTo(before);
    }

    [Fact]
    public void Half_an_emoji_is_written_as_a_mark() =>
        _chat.Apply("""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"a\ud83d"}},"parent_tool_use_id":null}""").Written.ShouldBe("a\ufffd");

    /// <summary>Plays a file up to the first line with <paramref name="upTo"/>, that one among them, and gives what was written.</summary>
    private string Play(string file, string? upTo = null)
    {
        var written = "";
        foreach (var line in Recorded(file))
        {
            written += _chat.Apply(line).Written;
            if (upTo is not null && line.Contains(upTo, StringComparison.Ordinal))
            {
                return written;
            }
        }

        upTo.ShouldBeNull($"{file} has no such line");
        return written;
    }

    private static string Line(string file, string with) => Recorded(file).First(l => l.Contains(with, StringComparison.Ordinal));

    private static string[] Recorded(string file) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Lines", file));
}
