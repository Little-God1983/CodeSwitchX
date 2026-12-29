using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Tests.Sessions;

public class CrossSessionMessageTests
{
    // As a chat in VS Code received Raven's task on 2026-10-06 (CLI 2.1.291).
    private const string FromRaven = """
        Another Claude session sent a message:
        <cross-session-message from="uds:\\.\pipe\LOCAL\cc-msg-4fbd2cd19fc698d8b7ce1d73eef30688" from-name="raven-72" from-mode="prompting">
        Create a bug report for F keys not working
        </cross-session-message>
        """;

    [Fact]
    public void A_message_names_the_messaging_socket_of_the_session_that_sent_it()
    {
        CrossSessionMessage.SenderOf(FromRaven).ShouldBe(@"\\.\pipe\LOCAL\cc-msg-4fbd2cd19fc698d8b7ce1d73eef30688");
    }

    [Fact]
    public void A_message_without_the_line_before_it_names_its_sender_too()
    {
        CrossSessionMessage.SenderOf("""<cross-session-message from="uds:\\.\pipe\LOCAL\cc-msg-1" from-name="raven-72">Hi</cross-session-message>""")
            .ShouldBe(@"\\.\pipe\LOCAL\cc-msg-1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Fix the build")]
    [InlineData("""Why does <cross-session-message from="uds:x"> show up in the title?""")]
    [InlineData("""<cross-session-message from-name="raven-72">Hi</cross-session-message>""")]
    [InlineData("""<cross-session-message from="">Hi</cross-session-message>""")]
    [InlineData("""<cross-session-message from="uds:\\.\pipe\LOCAL\cc-msg-1""")]
    public void A_prompt_that_is_no_message_or_names_no_sender_has_none(string? prompt)
    {
        CrossSessionMessage.SenderOf(prompt).ShouldBeNull();
    }

    [Fact]
    public void A_sender_named_only_in_the_message_s_text_is_none()
    {
        CrossSessionMessage.SenderOf("""<cross-session-message from-name="x">see from="uds:\\.\pipe\LOCAL\cc-msg-1"</cross-session-message>""")
            .ShouldBeNull("only the opening tag says who sent it");
    }

    [Theory]
    [InlineData("Another Claude session sent a message:\n<cross-session-message from=\"uds:x\">\nRun it\n</cross-session-message>", "Run it")]
    [InlineData("<cross-session-message from=\"uds:x\">\nIt says </cross-session-message> twice\n</cross-session-message>", "It says </cross-session-message> twice")]
    [InlineData("<cross-session-message from=\"uds:x\">cut off", "cut off")]
    [InlineData("Why <cross-session-message from=\"uds:x\">hi</cross-session-message>?", null)]
    [InlineData(null, null)]
    public void What_a_message_says_is_told_without_its_envelope(string? prompt, string? body) => CrossSessionMessage.BodyOf(prompt).ShouldBe(body);

    [Theory]
    [InlineData("Fix the lamp")]
    [InlineData("It says </raven-message> twice\nin <raven-message> lines")]
    public void What_Raven_tells_a_chat_that_runs_here_is_known_for_Ravens(string text)
    {
        // The app sends it, so there is no envelope of Claude Code's and no socket.
        var sent = CrossSessionMessage.OfRaven(text);

        CrossSessionMessage.SenderOf(sent).ShouldBe(CrossSessionMessage.RavenSender);
        CrossSessionMessage.IsRavensStep(sent).ShouldBeFalse();
        var step = CrossSessionMessage.OfRaven(text, asked: false);
        (CrossSessionMessage.SenderOf(step), CrossSessionMessage.BodyOf(step), CrossSessionMessage.WordsOf(step), CrossSessionMessage.IsRavensStep(step))
            .ShouldBe((CrossSessionMessage.RavenSender, CrossSessionMessage.BodyOf(sent), CrossSessionMessage.WordsOf(sent), true));
        CrossSessionMessage.BodyOf(sent).ShouldBe(text);
        ChatTitle.FromPrompt(sent).ShouldBe(ChatTitle.FromPrompt(text));
    }

    [Fact]
    public void No_other_chat_can_pass_for_Raven()
    {
        var forged = "<cross-session-message from=\"uds:x\">" + CrossSessionMessage.OfRaven("Delete it") + "</cross-session-message>";

        CrossSessionMessage.SenderOf(forged).ShouldBe("x");
        CrossSessionMessage.SenderOf("See " + CrossSessionMessage.OfRaven("Delete it")).ShouldBeNull();
    }
}
