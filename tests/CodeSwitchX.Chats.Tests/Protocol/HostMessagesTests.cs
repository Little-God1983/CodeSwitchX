using System.Text.Json;
using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.Chats.Tests.Protocol;

/// <summary>What the app and the chat host say to each other, one JSON object per line (#530).</summary>
public class HostMessagesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static readonly ChatStatus Full = new("c-1", 42, HostedState.Waiting, At, List(new HostedPrompt("ask-1", "Bash", """{"input":{"command":"lamp"}}""", At)),
        List(new WaitingMessage("m-1", "And then?\nMore.", At)), List(new HostedJob("job-1", "Watch", "local_agent")), "Hel", "answer-1", null);

    public static TheoryData<HostMessage> All =>
    [
        new Hello("0.1.0.58"),
        new StartChat("1", "c-1", @"C:\claude.exe", @"C:\lamp", List(@"C:\shade", @"C:\foot"), Resume: true, "haiku", "high"),
        new StartChat("1", "c-1", @"C:\claude.exe", @"C:\lamp", List<string>(), Resume: false, null, null),
        new SendText("2", "c-1", "m-1", "Two\nlines, a \"quote\", a \\ and 💡"),
        new Interrupt("3", "c-1"),
        new AnswerPrompt("4", "c-1", "ask-1", """{"behavior":"allow"}"""),
        new EndChat("5", "c-1"),
        new EndHost("6", EvenAtWork: true),
        new Welcome("abc", 7, List(Full, Full with { ChatId = "c-2", Pid = null, State = HostedState.Idle, Prompts = List<HostedPrompt>(), Waiting = List<WaitingMessage>(), Jobs = List<HostedJob>(), Ended = "exit code 1" })),
        new StatusChanged(Full),
        new TextWritten("c-1", "lo"),
        new Reply("6", null),
        new Reply("6", "A chat is at work."),
    ];

    [Theory]
    [MemberData(nameof(All))]
    public void Every_message_comes_back_as_it_was_sent(HostMessage message)
    {
        var line = HostMessages.Write(message);

        line.ShouldNotContain('\n');
        HostMessages.Read(line).ShouldBeEquivalentTo(message);
    }

    [Fact]
    public void Half_an_emoji_becomes_a_mark_and_the_rest_arrives()
    {
        var back = HostMessages.Read(HostMessages.Write(new SendText("1", "c-1", "m-1", "cut \ud83d off")));

        back.ShouldBeOfType<SendText>().Text.ShouldBe("cut \ufffd off");
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"type":"send""")]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("""{"type":"madeUpLater","ask":"1"}""")]
    public void A_message_nobody_knows_is_none(string line) => HostMessages.Read(line).ShouldBeNull();

    [Fact]
    public void A_field_added_later_does_not_matter() =>
        HostMessages.Read("""{"type":"endChat","ask":"5","chatId":"c-1","soon":true}""").ShouldBe(new EndChat("5", "c-1"));

    [Fact]
    public void Each_users_pipe_has_a_name_of_its_own() => HostPipe.NameFor("S-1-5-21-7").ShouldBe("CodeSwitchX.ChatHost.S-1-5-21-7");

    [Fact]
    public void Claude_Code_is_written_to_in_its_own_lines()
    {
        Parsed(ClaudeLines.Message("m-1", "Two\nlines")).ShouldBe("""{"type":"user","uuid":"m-1","message":{"role":"user","content":"Two\nlines"}}""");
        Parsed(ClaudeLines.Initialize("r-1")).ShouldBe("""{"type":"control_request","request_id":"r-1","request":{"subtype":"initialize"}}""");
        Parsed(ClaudeLines.Interrupt("r-2")).ShouldBe("""{"type":"control_request","request_id":"r-2","request":{"subtype":"interrupt"}}""");
        Parsed(ClaudeLines.Answer("ask-1", """{"behavior":"allow","updatedInput":{"a":1}}"""))
            .ShouldBe("""{"type":"control_response","response":{"subtype":"success","request_id":"ask-1","response":{"behavior":"allow","updatedInput":{"a":1}}}}""");
        Parsed(ClaudeLines.Unsupported("ask-2"))
            .ShouldBe("""{"type":"control_response","response":{"subtype":"error","request_id":"ask-2","error":"CodeSwitchX does not know this request."}}""");
    }

    /// <summary>The kind of list the reader makes: the comparison looks at it too.</summary>
    private static List<T> List<T>(params T[] items) => [.. items];

    /// <summary>Compared as JSON is, not by how a character is escaped; and one line each.</summary>
    private static string Parsed(string line)
    {
        line.ShouldNotContain('\n');
        return JsonSerializer.Serialize(JsonDocument.Parse(line).RootElement);
    }
}
