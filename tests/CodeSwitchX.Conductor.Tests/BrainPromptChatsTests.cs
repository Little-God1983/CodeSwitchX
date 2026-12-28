namespace CodeSwitchX.Conductor.Tests;

/// <summary>#517: what the user asks about a chat, wants to see of it or to hear from it has a tool each, in a window's chat and in chat 0.</summary>
public class BrainPromptChatsTests
{
    public static TheoryData<string> Both => [BrainSettings.SystemPrompt, BrainSettings.OverviewPrompt];

    [Theory]
    [MemberData(nameof(Both))]
    public void A_question_about_a_chat_a_place_in_it_and_its_answer_read_aloud_have_a_tool_each(string prompt)
    {
        prompt.ShouldContain("A question about what was said or done in a chat (\"why did it do that?\", \"did the tests pass?\"): call ask_about_chat with the whole question. ");
        prompt.ShouldContain("\"Show me the change to the parser\", \"where did it fail?\": show_in_chat. \"Read me what it wrote\": read_chat_answer. ");
        prompt.ShouldContain("Without a chat these take the one on screen.");
    }

    /// <summary>"Never guess what a chat did beyond that" stood behind the summary alone: one thing about a chat is asked for, before anything is said not to be known.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public void One_thing_about_earlier_work_is_asked_for_before_it_is_said_not_to_be_known(string prompt) =>
        prompt.ShouldContain("ask_about_chat for one thing about one, or summarize_chat for all one did; say what you found, never guess what a chat did beyond that");

    [Theory]
    [MemberData(nameof(Both))]
    public void Open_it_is_the_chat_on_screen_when_none_was_started_or_talked_about(string prompt) =>
        prompt.ShouldContain("\"Open it\" means the chat you started last, or the one just talked about, else the one on screen: call open_workspace with that chat.");

    /// <summary>Its answer goes to a brain that acts, which is given no chat's own words.</summary>
    [Fact]
    public void The_reader_answers_in_words_of_its_own() => ClaudeCliBrain.ChatReaderPrompt.ShouldContain("in your own words, never quoting more than a name or a few words, ");
}
