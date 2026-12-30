using CodeSwitchX.Ingest.Transcripts;

namespace CodeSwitchX.Ingest.Tests.Transcripts;

public sealed class TranscriptLastReplyTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "csx-last-" + Guid.NewGuid().ToString("N") + ".jsonl");

    public void Dispose() => File.Delete(_path);

    private static string Assistant(string text, bool sidechain = false) =>
        $$$"""{"type":"assistant","isSidechain":{{{(sidechain ? "true" : "false")}}},"message":{"role":"assistant","content":[{"type":"text","text":"{{{text}}}"}]}}""";

    private const string ToolUse =
        """{"type":"assistant","isSidechain":false,"message":{"role":"assistant","content":[{"type":"tool_use","id":"t","name":"Bash","input":{}}]}}""";

    private const string ToolResult =
        """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":"ok"}]}}""";

    [Fact]
    public void The_last_reply_of_the_main_chat_is_read_past_tool_calls_and_subagents()
    {
        File.WriteAllLines(_path, [Assistant("First."), Assistant("The retry now backs off and the test passes."), ToolUse, ToolResult,
            Assistant("A subagent's words.", sidechain: true)]);

        TranscriptLastReply.Read(_path).ShouldBe("The retry now backs off and the test passes.");
    }

    private static string Prompt(string text) =>
        $$$"""{"type":"user","message":{"role":"user","content":"{{{text}}}"}}""";

    /// <summary>#386: the "ok" a chat answers a keep-alive ping with is not what it last said to the user.</summary>
    [Fact]
    public void The_answer_to_a_keep_alive_ping_is_not_the_last_reply()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("The retry now backs off and the test passes."),
            Prompt("""Another Claude session sent a message:\n<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">\nKeep-alive from CodeSwitchX: reply with only ok.\n</cross-session-message>"""),
            Assistant("ok"), ToolUse, ToolResult]);

        TranscriptLastReply.Read(_path).ShouldBe("The retry now backs off and the test passes.");
    }

    [Fact]
    public void A_prompt_with_a_picture_ends_what_the_ping_hid()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("The retry now backs off."),
            Prompt("""<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">Keep-alive from CodeSwitchX: reply with only ok.</cross-session-message>"""),
            Assistant("ok"),
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"Why is this button off?"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AAAA"}}]}}""",
            Assistant("The button is misaligned because its margin is set twice.")]);

        TranscriptLastReply.Read(_path).ShouldBe("The button is misaligned because its margin is set twice.");
    }

    [Fact]
    public void A_chat_that_only_ever_answered_pings_said_nothing()
    {
        File.WriteAllLines(_path, [
            Prompt("""<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">Keep-alive from CodeSwitchX: reply with only ok.</cross-session-message>"""),
            Assistant("ok")]);

        TranscriptLastReply.Read(_path).ShouldBeNull();
    }

    [Fact]
    public void A_long_reply_keeps_its_end_cut_at_a_word()
    {
        File.WriteAllLines(_path, [Assistant("alpha beta gamma delta epsilon")]);

        TranscriptLastReply.Read(_path, maxChars: 15).ShouldBe("…delta epsilon");
    }

    // #301: a reply that ended in a table gave the teller "| Skipped | 580 rows, no measurable cost. |" to word.
    [Fact]
    public void A_reply_is_read_as_prose_without_its_tables_code_and_markdown()
    {
        File.WriteAllLines(_path, [Assistant(
            "## Review\\n\\n| # | Finding | Verdict |\\n|---|---|---|\\n| 1 | Capped list | Skipped |\\n\\n```powershell\\n.\\\\build.ps1\\n```\\n\\n"
            + "- All tests pass.\\n\\nTell me **which** to fix in `TileView.cs`, or say merge.")]);

        TranscriptLastReply.Read(_path).ShouldBe("Review. All tests pass. Tell me which to fix in TileView.cs, or say merge.");
    }

    // Review round 1 of #301: a line starting with an issue number lost its '#', rules and link targets were told.
    [Fact]
    public void Issue_numbers_rules_and_link_targets_are_read_as_prose_would_say_them()
    {
        File.WriteAllLines(_path, [Assistant(
            "#301 is fixed.\\n\\n---\\n\\n***\\n\\nOpened [PR #302](https://github.com/Little-God1983/CodeSwitchX/pull/302).")]);

        TranscriptLastReply.Read(_path).ShouldBe("#301 is fixed. Opened PR #302.");
    }

    [Fact]
    public void A_heading_and_list_items_end_as_sentences()
    {
        File.WriteAllLines(_path, [Assistant("## Done\\n- Fixed login\\n- Fixed logout\\n\\nAll green.")]);

        TranscriptLastReply.Read(_path).ShouldBe("Done. Fixed login. Fixed logout. All green.");
    }

    // Review round 1 of #301: inline triple backticks or a longer fence flipped the code flag, and the closing words were lost.
    [Fact]
    public void Inline_triple_backticks_and_longer_fences_leave_the_closing_words()
    {
        File.WriteAllLines(_path, [Assistant(
            "```npm test``` passes now.\\n\\n````md\\n```cs\\nx();\\n```\\n````\\n\\nShould I merge?")]);

        TranscriptLastReply.Read(_path).ShouldBe("npm test passes now. Should I merge?");
    }

    // Review round 2 of #301: numbered items and a bold line as heading ran into the next sentence; quoted code was told.
    [Fact]
    public void Numbered_items_and_a_bold_heading_end_as_sentences_and_quoted_code_is_left_out()
    {
        File.WriteAllLines(_path, [Assistant(
            "**Summary**\\n\\n1. Fixed login\\n2) Fixed logout\\n\\n> ```cs\\n> x();\\n> ```\\n> | a | b |\\n\\nAll green")]);

        TranscriptLastReply.Read(_path).ShouldBe("Summary. Fixed login. Fixed logout. All green");
    }

    // Review round 3 of #301: a quote indented past one space kept it, and its fence and bullet went unseen.
    [Fact]
    public void An_indented_quote_is_read_as_a_quote()
    {
        File.WriteAllLines(_path, [Assistant(">  ```cs\\n>  x();\\n>  ```\\n>   - Fixed login\\n\\nAll green.")]);

        TranscriptLastReply.Read(_path).ShouldBe("Fixed login. All green.");
    }

    [Fact]
    public void A_reply_that_is_only_a_table_says_nothing_rather_than_an_earlier_reply()
    {
        File.WriteAllLines(_path, [Assistant("Now the tests."), ToolUse, ToolResult, Assistant("| a | b |\\n|---|---|\\n| 1 | 2 |")]);

        TranscriptLastReply.Read(_path).ShouldBeNull();
    }

    [Fact]
    public void No_file_and_no_reply_are_null()
    {
        TranscriptLastReply.Read(_path).ShouldBeNull();
        TranscriptLastReply.Read(null).ShouldBeNull();
        File.WriteAllLines(_path, [ToolUse, ToolResult]);
        TranscriptLastReply.Read(_path).ShouldBeNull();
    }

    // #483: the news teller is given the turn, not the last words of its reply.
    [Fact]
    public void A_turn_is_the_prompt_and_the_whole_of_a_short_reply()
    {
        File.WriteAllLines(_path, [Prompt("Fix the login"), Assistant("Fixed."), Prompt("Now fix\\nthe retry"), Assistant("The retry now backs off.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Now fix the retry", "The retry now backs off.", null));
    }

    [Theory]
    [InlineData(851)] // just past whole: the start and the end must not meet in a doubled sentence
    [InlineData(900)]
    [InlineData(5000)]
    public void A_long_reply_is_given_by_its_start_and_its_end_cut_at_words(int length)
    {
        var words = new List<string>();
        for (var used = 0; used <= length; used += 8)
        {
            words.Add($"w{words.Count:D6}");
        }

        var reply = string.Join(' ', words)[..length].TrimEnd();
        reply = reply.PadRight(length, 'x');
        File.WriteAllLines(_path, [Prompt("Count"), Assistant(reply)]);

        var turn = TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull();

        var end = turn.End.ShouldNotBeNull();
        turn.Start.Length.ShouldBeLessThanOrEqualTo(TranscriptLastReply.StartChars + 1);
        turn.Start.ShouldEndWith("…");
        end.ShouldStartWith("…");
        end.Length.ShouldBeLessThanOrEqualTo(TranscriptLastReply.EndChars + 1);
        var whole = reply.Split(' ');
        var started = turn.Start[..^1].Split(' ');
        var ended = end[1..].Split(' ');
        started.ShouldBe(whole[..started.Length]);
        ended.ShouldBe(whole[^ended.Length..]);
        (started.Length + ended.Length).ShouldBeLessThanOrEqualTo(whole.Length, "no word is in both");
    }

    [Fact]
    public void A_reply_of_850_characters_is_whole()
    {
        var reply = string.Concat(Enumerable.Repeat("abcd ", 170))[..849] + "e";
        File.WriteAllLines(_path, [Assistant(reply)]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn(null, reply, null), "with no prompt found it is still a turn");
    }

    [Fact]
    public void The_prompt_of_a_turn_is_found_past_its_tools_and_subagents()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("I look first."), ToolUse, ToolResult, Assistant("A subagent's words.", sidechain: true),
            """{"type":"user","isSidechain":true,"message":{"role":"user","content":"A subagent's task"}}""", Assistant("The retry now backs off."), ToolUse, ToolResult]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "The retry now backs off.", null));
    }

    /// <summary>A job's end began the turn by itself, and Esc came before a word of it (#535): the user stopped that one too.</summary>
    [Fact]
    public void A_turn_a_job_began_and_the_user_stopped_says_so()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("The build runs."),
            Prompt(@"<task-notification>\n<task-id>b1</task-id>\n<status>completed</status>\n</task-notification>"), Prompt("[Request interrupted by user]")]);

        TranscriptLastReply.ReadTurn(_path)!.Interrupted.ShouldBeTrue();
    }

    /// <summary>Esc, and Stop in a chat that runs here: Claude Code writes this line behind what the chat had said by then (#535).</summary>
    [Theory]
    [InlineData("[Request interrupted by user]")]
    [InlineData("[Request interrupted by user for tool use]")]
    public void A_turn_the_user_stopped_says_so(string line)
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("I look first."), Prompt(line)]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "I look first.", null) { Interrupted = true });
    }

    [Fact]
    public void A_turn_after_one_the_user_stopped_was_not_stopped()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("I look first."), Prompt("[Request interrupted by user]"), Prompt("Only look"), Assistant("I looked.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Only look", "I looked.", null));
    }

    /// <summary>A skill loaded in the middle of a turn puts its text in as a user line that names the tool call it came from: the turn's prompt is before it.</summary>
    [Fact]
    public void The_prompt_of_a_turn_is_found_past_a_skill_s_text()
    {
        File.WriteAllLines(_path, [Prompt("Write the plan"), Assistant("I load the skill."), ToolUse,
            """{"type":"user","isSidechain":false,"isMeta":true,"sourceToolUseID":"t","message":{"role":"user","content":[{"type":"text","text":"Base directory for this skill: C:/skills/plans"}]}}""",
            Assistant("The plan is written.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Write the plan", "The plan is written.", null));
        TranscriptLastReply.Read(_path).ShouldBe("The plan is written.");
    }

    [Fact]
    public void A_turn_answered_before_a_keep_alive_ping_is_the_last_one()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("The retry now backs off."),
            Prompt("""<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">Keep-alive from CodeSwitchX: reply with only ok.</cross-session-message>"""),
            Assistant("ok")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "The retry now backs off.", null));
    }

    /// <summary>An older prompt never stands for one with no words to give.</summary>
    [Theory]
    [InlineData("""{"type":"user","message":{"role":"user","content":"<command-name>/review</command-name>"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"<local-command-stdout>done</local-command-stdout>"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"<task-notification>build ended</task-notification>"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"Another Claude session sent a message:\n<agent-message from=\"helper\">Here is what I found.</agent-message>"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"<agent-message from=\"helper\">Here is what I found.</agent-message>"}}""")]
    [InlineData("""{"type":"user","isMeta":true,"message":{"role":"user","content":"Go on where you stopped."}}""")]
    [InlineData("""{"type":"user","isCompactSummary":true,"message":{"role":"user","content":"This session is being continued."}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AAAA"}}]}}""")]
    public void A_prompt_that_is_no_request_in_words_gives_none(string prompt)
    {
        File.WriteAllLines(_path, [Prompt("An older request"), Assistant("Done."), prompt, Assistant("Two findings.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn(null, "Two findings.", null));
    }

    /// <summary>Without its wrapping, and with who sent it (#487): whose words they are, nothing else in the turn says.</summary>
    [Fact]
    public void A_task_from_another_session_is_given_without_its_wrapping_and_with_its_sender()
    {
        // Marked as Claude Code's own line, as it writes a message from another session.
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("Fixed."),
            """{"type":"user","isMeta":true,"message":{"role":"user","content":"Another Claude session sent a message:\n<cross-session-message from=\"uds:\\\\.\\pipe\\LOCAL\\cc-msg-1\" from-name=\"raven-72\" from-mode=\"prompting\">\nRun the tests\n</cross-session-message>"}}""",
            Assistant("All green.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Run the tests", "All green.", null, AskedBy: @"\\.\pipe\LOCAL\cc-msg-1"));
    }

    /// <summary>A prompt that tells of a message, or quotes one, is the user's own.</summary>
    [Fact]
    public void A_prompt_that_quotes_a_message_is_the_user_s()
    {
        File.WriteAllLines(_path, [Prompt("""Why did it get <cross-session-message from=\"uds:x\">?"""), Assistant("Another chat sent it.")]);

        var turn = TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull();

        turn.Asked.ShouldBe("""Why did it get <cross-session-message from="uds:x">?""");
        turn.AskedBy.ShouldBeNull();
    }

    /// <summary>Claude Code notes a picture in a line of its own: after the prompt that has it, or after a tool that read one.</summary>
    [Theory]
    [InlineData("""{"type":"user","isMeta":true,"message":{"role":"user","content":[{"type":"text","text":"[Image: source: C:/shots/1.png]"}]}}""")]
    [InlineData("""{"type":"user","isMeta":true,"message":{"role":"user","content":"[Image: original 3840x2160, displayed at 2000x1125. Multiply coordinates by 1.92 to map to original image.]"}}""")]
    public void The_prompt_of_a_turn_is_found_past_the_note_on_a_picture(string note)
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), note, Assistant("I look at the picture."), ToolUse, ToolResult, note, Assistant("Fixed.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "Fixed.", null));
    }

    /// <summary>Half an emoji in a line (a lone surrogate) is no text: the line is passed over, and nothing throws.</summary>
    [Fact]
    public void A_line_with_half_an_emoji_is_passed_over()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Prompt("""half \ud83d emoji"""), Assistant("""half \ud83d reply"""), Assistant("Fixed.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "Fixed.", null));
        TranscriptLastReply.Read(_path).ShouldBe("Fixed.");
    }

    [Fact]
    public void Text_the_user_pasted_is_their_prompt()
    {
        File.WriteAllLines(_path, [Prompt("""<pasted_content id=\"a1\">\nFix the retry please\n</pasted_content id=\"a1\">"""), Assistant("Fixed.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry please", "Fixed.", null));
    }

    [Theory]
    [InlineData("""Fix this: <pasted_content id=\"a1\">\nthe retry\n</pasted_content id=\"a1\">""", "Fix this: the retry")]
    [InlineData("""<pasted_content id=\"a1\">\n<Grid Margin='4'/>\n</pasted_content id=\"a1\">\nfix this""", "<Grid Margin='4'/> fix this")]
    public void Pasted_text_is_given_without_its_tags_wherever_it_is_and_whatever_it_begins_with(string prompt, string asked)
    {
        File.WriteAllLines(_path, [Prompt(prompt), Assistant("Fixed.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn(asked, "Fixed.", null));
    }

    [Fact]
    public void A_prompt_is_given_without_the_reminder_and_the_open_file_before_it()
    {
        File.WriteAllLines(_path, [
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"<ide_opened_file>src/App.cs</ide_opened_file>"},{"type":"text","text":"Fix the retry"}]}}""",
            Assistant("Fixed.")]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "Fixed.", null));
    }

    [Fact]
    public void A_long_prompt_is_cut_at_a_word()
    {
        var prompt = string.Join(' ', Enumerable.Repeat("retry", 50));
        File.WriteAllLines(_path, [Prompt(prompt), Assistant("Fixed.")]);

        var asked = TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull().Asked.ShouldNotBeNull();

        asked.ShouldBe(string.Join(' ', Enumerable.Repeat("retry", 33)) + "…", "33 words are 197 characters, a 34th would pass 200");
    }

    private static string At(string line, string time) => line[..^1] + $$""","uuid":"u","timestamp":"{{time}}"}""";

    /// <summary>#486: by the reply's time a reader tells a turn from the one before it, whose reply is still the last in the file.</summary>
    [Theory]
    [InlineData("The retry now backs off.")]
    [InlineData("""The log has \"timestamp\":\"2020-01-01T00:00:00.000Z\" in it.""")] // the reply's words are not the line's time
    public void The_time_of_a_turn_is_when_its_reply_was_written(string reply)
    {
        File.WriteAllLines(_path, [At(Prompt("Fix the retry"), "2026-05-04T09:58:00.000Z"), At(Assistant(reply), "2026-05-04T10:00:00.000Z"),
            At(ToolUse, "2026-05-04T10:00:05.000Z"), At(ToolResult, "2026-05-04T10:00:06.000Z")]);

        TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull().At.ShouldBe(new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void The_time_of_a_turn_answered_before_a_keep_alive_ping_is_its_own()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), At(Assistant(string.Concat(Enumerable.Repeat("It backs off. ", 100))), "2026-05-04T10:00:00.000Z"),
            Prompt("""<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">Keep-alive from CodeSwitchX: reply with only ok.</cross-session-message>"""),
            At(Assistant("ok"), "2026-05-04T10:55:00.000Z")]);

        var turn = TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull();

        turn.End.ShouldNotBeNull("a long reply, given by its start and its end, has its time too");
        turn.At.ShouldBe(new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData("""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Fixed."}]}}""")]
    [InlineData("""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Fixed."}]},"timestamp":"soon"}""")]
    public void A_turn_whose_reply_has_no_time_has_none(string reply)
    {
        File.WriteAllLines(_path, [At(Prompt("Fix the retry"), "2026-05-04T09:58:00.000Z"), reply]);

        TranscriptLastReply.ReadTurn(_path).ShouldBe(new LastTurn("Fix the retry", "Fixed.", null, At: null));
    }

    [Fact]
    public void No_file_and_no_reply_are_no_turn()
    {
        TranscriptLastReply.ReadTurn(_path).ShouldBeNull();
        TranscriptLastReply.ReadTurn(null).ShouldBeNull();
        File.WriteAllLines(_path, [Prompt("Fix the retry"), ToolUse, ToolResult]);
        TranscriptLastReply.ReadTurn(_path).ShouldBeNull();
    }

    /// <summary>A table alone is no prose, so there is nothing to sum up; but the chat has answered, and when, and that is no silence (#503).</summary>
    [Theory]
    [InlineData("| a | b |\\n|---|---|\\n| 1 | 2 |")]
    [InlineData("```\\nhttps://pages/home\\n```")]
    public void A_reply_without_prose_is_a_turn_without_words(string reply)
    {
        File.WriteAllLines(_path, [Prompt("Compare them"), At(Assistant(reply), "2026-05-04T10:00:00.000Z")]);

        var turn = TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull();

        turn.ShouldBe(new LastTurn("Compare them", "", null, new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero)));
        turn.HasWords.ShouldBeFalse();
        TranscriptLastReply.Read(_path).ShouldBeNull();
    }

    /// <summary>
    /// Another program holds the file for a moment, a backup or a scanner. That is not the same as a chat that has said nothing (#503): taken for that, one that is followed was given up. The
    /// last words alone are left out then, as ever.
    /// </summary>
    [Fact]
    public void A_file_that_cannot_be_read_now_is_told_apart_from_a_chat_that_has_said_nothing()
    {
        File.WriteAllLines(_path, [Prompt("Fix the retry"), Assistant("Fixed.")]);
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Should.Throw<IOException>(() => TranscriptLastReply.ReadTurn(_path));
            TranscriptLastReply.Read(_path).ShouldBeNull();
        }

        TranscriptLastReply.ReadTurn(_path).ShouldNotBeNull();
        TranscriptLastReply.ReadTurn(Path.Combine(_path, "gone", "a.jsonl")).ShouldBeNull("no such file, and none is to come");
    }
}
