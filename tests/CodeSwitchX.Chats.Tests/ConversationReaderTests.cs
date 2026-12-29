using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Tests;

namespace CodeSwitchX.Chats.Tests;

/// <summary>What each kind of a transcript's lines becomes on screen (#516).</summary>
public sealed class ConversationReaderTests
{
    private readonly ConversationReader _reader = new();

    private T One<T>(string line) where T : ChatItem => _reader.Read(line).ShouldHaveSingleItem().ShouldBeOfType<T>();

    [Fact]
    public void What_the_user_wrote_is_a_prompt_with_its_time()
    {
        var prompt = One<PromptItem>(Lines.Prompt("Add a timer\nfor the lamp"));

        prompt.Text.ShouldBe("Add a timer\nfor the lamp");
        prompt.At.ShouldBe(DateTimeOffset.Parse(Lines.At, System.Globalization.CultureInfo.InvariantCulture));
        prompt.FromChat.ShouldBeFalse();
        prompt.Pictures.ShouldBe(0);
    }

    [Fact]
    public void Pictures_are_counted_and_the_file_open_in_VS_Code_is_no_word_of_the_users()
    {
        var prompt = One<PromptItem>(Lines.PromptWithPicture("Like this"));

        prompt.Text.ShouldBe("Like this");
        prompt.Pictures.ShouldBe(1);
    }

    [Fact]
    public void A_picture_alone_is_a_prompt() =>
        One<PromptItem>(Lines.User(new object[] { new { type = "image", source = new { } } }, "u1")).Text.ShouldBe("");

    [Fact]
    public void Pasted_text_is_shown_without_its_tags() =>
        One<PromptItem>(Lines.Prompt("Fix this: <pasted_content id=\"7\">error CS1002</pasted_content>")).Text.ShouldBe("Fix this: error CS1002");

    [Fact]
    public void A_message_from_another_chat_is_not_the_users()
    {
        var prompt = One<PromptItem>(Lines.FromOther("Run the link check", @"\\.\pipe\LOCAL\cc-msg-7"));

        prompt.FromChat.ShouldBeTrue();
        prompt.SenderSocket.ShouldBe(@"\\.\pipe\LOCAL\cc-msg-7");
        prompt.Text.ShouldBe("Run the link check");
    }

    [Fact]
    public void A_prompt_that_quotes_the_envelope_is_the_users_own()
    {
        var prompt = One<PromptItem>(Lines.Prompt("Why does it say <cross-session-message from=\"uds:x\">hi</cross-session-message>?"));

        prompt.FromChat.ShouldBeFalse();
        prompt.Text.ShouldContain("<cross-session-message");
    }

    [Fact]
    public void A_message_the_user_sent_while_the_chat_worked_is_a_prompt() =>
        One<PromptItem>(Lines.Queued("And the docs too", "human")).Text.ShouldBe("And the docs too");

    [Fact]
    public void One_sent_with_an_id_has_that_id() // else it would stand above the box as waiting for good (#530)
    {
        One<PromptItem>(Lines.Queued("And the docs too", "human", source: "m-1")).Id.ShouldBe("m-1");
        One<PromptItem>(Lines.Queued("And the docs too", "human")).Id.ShouldBe("q1");
    }

    [Fact]
    public void A_job_that_ended_while_the_chat_worked_is_a_note() =>
        One<NoteItem>(Lines.Queued("<task-notification>\n<status>completed</status>\n<summary>Build done</summary>\n</task-notification>", "task-notification"))
            .ShouldSatisfyAllConditions(n => n.Kind.ShouldBe(NoteKind.JobEnded), n => n.Text.ShouldBe("Build done"));

    [Fact]
    public void A_turn_the_user_stopped_is_a_note() =>
        One<NoteItem>(Lines.Prompt("[Request interrupted by user for tool use]")).ShouldSatisfyAllConditions(
            n => n.Kind.ShouldBe(NoteKind.Interrupted), n => n.Text.ShouldBe("Stopped"));

    [Fact]
    public void A_compaction_is_a_note_with_its_figures() =>
        One<NoteItem>(Lines.Compacted(180_400, 12_100)).ShouldSatisfyAllConditions(
            n => n.Kind.ShouldBe(NoteKind.Compacted), n => n.Text.ShouldBe("Compacted: 180k → 12k tokens"));

    [Fact]
    public void An_answer_keeps_its_markdown() => One<AnswerItem>(Lines.Answer("**Done.**\n\n- one")).Markdown.ShouldBe("**Done.**\n\n- one");

    [Fact]
    public void A_step_is_given_again_with_its_result()
    {
        var running = One<StepItem>(Lines.Bash("t1", "dotnet test", "Run the tests"));
        var done = One<StepItem>(Lines.Result("t1", "12 failed", error: true));

        running.ShouldBe(new StepItem("t1", running.At, "Bash", "Run the tests", StepState.Running, null));
        done.ShouldBe(running with { State = StepState.Failed, Result = "12 failed" });
    }

    [Fact]
    public void A_step_says_what_it_is_about_on_one_short_line()
    {
        One<StepItem>(Lines.Bash("t1", "echo a\necho b")).About.ShouldBe("echo a echo b");
        One<StepItem>(Lines.Tool("t2", "Read", new { file_path = @"C:\repo\Lamp.cs" })).About.ShouldBe(@"C:\repo\Lamp.cs");
        One<StepItem>(Lines.Tool("t3", "Grep", new { pattern = new string('x', 500) })).About.Length.ShouldBeLessThanOrEqualTo(200);
        One<StepItem>(Lines.Tool("t4", "ListAgents", new { })).About.ShouldBe("");
    }

    [Fact]
    public void A_long_result_keeps_its_end_where_an_error_stands()
    {
        _reader.Read(Lines.Bash("t1", "build"));

        var result = One<StepItem>(Lines.Result("t1", new string('a', 9_000) + "error CS1002")).Result.ShouldNotBeNull();

        result.Length.ShouldBeLessThanOrEqualTo(4_000);
        result.ShouldEndWith("error CS1002");
    }

    [Fact]
    public void A_result_in_blocks_is_read_too()
    {
        _reader.Read(Lines.Bash("t1", "build"));

        One<StepItem>(Lines.Result("t1", new object[] { new { type = "text", text = "one" }, new { type = "image" }, new { type = "text", text = "two" } }))
            .Result.ShouldBe("one\ntwo");
    }

    [Fact]
    public void An_edit_gives_its_added_and_removed_lines()
    {
        var running = One<ChangeItem>(Lines.Tool("t1", "Edit", new { file_path = @"C:\repo\Lamp.cs", old_string = "a", new_string = "b" }));
        var patch = new[] { new { oldStart = 4, oldLines = 2, newStart = 4, newLines = 3, lines = new[] { " x", "-a", "+b", "+c" } } };
        var done = One<ChangeItem>(Lines.Result("t1", "updated", toolUseResult: new { filePath = @"C:\repo\Lamp.cs", structuredPatch = patch }));

        running.State.ShouldBe(StepState.Running);
        done.State.ShouldBe(StepState.Done);
        done.File.ShouldBe(@"C:\repo\Lamp.cs");
        (done.Added, done.Removed).ShouldBe((2, 1));
        done.Hunks.ShouldHaveSingleItem().ShouldSatisfyAllConditions(h => h.OldStart.ShouldBe(4), h => h.NewStart.ShouldBe(4), h => h.Lines.ShouldBe([" x", "-a", "+b", "+c"]));
    }

    [Fact]
    public void A_new_file_is_all_lines_added()
    {
        _reader.Read(Lines.Tool("t1", "Write", new { file_path = "a.txt", content = "one\r\ntwo\n" }));

        var done = One<ChangeItem>(Lines.Result("t1", "created", toolUseResult: new { type = "create", content = "one\r\ntwo\n", structuredPatch = Array.Empty<object>() }));

        done.Hunks.ShouldHaveSingleItem().Lines.ShouldBe(["+one", "+two"]);
        (done.Added, done.Removed).ShouldBe((2, 0));
    }

    [Fact]
    public void A_change_that_failed_says_why()
    {
        _reader.Read(Lines.Tool("t1", "Edit", new { file_path = "a.txt" }));

        var failed = One<ChangeItem>(Lines.Result("t1", "File has not been read yet", error: true, toolUseResult: "Error: File has not been read yet"));

        failed.State.ShouldBe(StepState.Failed);
        failed.Problem.ShouldBe("File has not been read yet");
        failed.Hunks.ShouldBeEmpty();
    }

    [Fact]
    public void A_question_gives_its_options_and_then_its_answer()
    {
        var questions = new[] { new { question = "Which lamp first?", header = "Lamp", multiSelect = false, options = new[] { new { label = "Red", description = "" }, new { label = "Blue", description = "" } } } };
        var open = One<AskItem>(Lines.Tool("t1", "AskUserQuestion", new { questions }));
        var answered = One<AskItem>(Lines.Result("t1", "ok", toolUseResult: new { questions, answers = new Dictionary<string, string> { ["Which lamp first?"] = "Blue" } }));

        open.Answered.ShouldBeFalse();
        open.Questions.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            q => q.Header.ShouldBe("Lamp"), q => q.Text.ShouldBe("Which lamp first?"), q => q.Options.ShouldBe(["Red", "Blue"]), q => q.Answer.ShouldBeNull());
        answered.Answered.ShouldBeTrue();
        answered.Questions.ShouldHaveSingleItem().Answer.ShouldBe("Blue");
    }

    [Fact]
    public void A_result_of_a_step_it_never_saw_gives_nothing() => _reader.Read(Lines.Result("t9", "late")).ShouldBeEmpty();

    public static TheoryData<string> NotShown =>
    [
        Lines.Thinking(),
        Lines.User("What a sub-agent was told", "s1", side: true),
        Lines.User("This session is being continued", "s2", summary: true),
        Lines.User("<command-name>/compact</command-name>", "s3"),
        Lines.User("<local-command-stdout>Compacted</local-command-stdout>", "s4"),
        Lines.User("Base directory for this skill", "s5", meta: true),
        Lines.User("<system-reminder>Mind the time.</system-reminder>", "s6"),
        Lines.FromOther(KeepAlive.Text),
        """{"type":"ai-title","aiTitle":"Lamp timer"}""",
    ];

    [Theory]
    [MemberData(nameof(NotShown))]
    public void What_is_no_part_of_the_talk_is_not_shown(string line) => _reader.Read(line).ShouldBeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("""{"type":"user","message":{"content":"cut o""")]
    [InlineData("[1,2]")]
    [InlineData("""{"type":"user","message":7}""")]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"tool_use"},7,{"type":"text"}]}}""")]
    [InlineData("""{"type":"something new","uuid":"x"}""")]
    public void A_line_it_cannot_read_gives_nothing_and_throws_nothing(string line) => _reader.Read(line).ShouldBeEmpty();

    /// <summary>A text cut in the middle of an emoji is no reason to leave it out, or to leave its step without an end.</summary>
    [Fact]
    public void Half_an_emoji_is_shown_as_unreadable_and_the_rest_as_it_is()
    {
        One<PromptItem>("""{"type":"user","uuid":"u","message":{"content":"half \ud83d, whole \ud83d\ude00, lone \ude00, written \\ud83d"}}""").Text
            .ShouldBe("half \ufffd, whole \U0001F600, lone \ufffd, written \\ud83d");

        _reader.Read(Lines.Bash("t1", "dotnet build"));
        One<StepItem>(Lines.Result("t1", "cut HERE").Replace("HERE", "\\ud83d")).Result.ShouldBe("cut \ufffd");
    }

    /// <summary>"Read me its answer" of a chat that is kept warm: the answer to the ping is no answer of the user's.</summary>
    [Theory]
    [InlineData("ok")]
    [InlineData("OK.")]
    [InlineData("\"ok\"")]
    public void The_answer_to_a_ping_is_not_shown(string ok)
    {
        _reader.Read(Lines.FromOther(KeepAlive.Text));
        _reader.Read(Lines.Thinking());

        _reader.Read(Lines.Answer(ok)).ShouldBeEmpty();

        _reader.Read(Lines.Answer("The tests are through too.", "a2")).Count.ShouldBe(1, "that is more than was asked for");
        _reader.Read(Lines.Prompt("Is it done? Say ok or not."));
        One<AnswerItem>(Lines.Answer(ok, "a3")).Markdown.ShouldBe(ok);
    }

    /// <summary>Claude Code writes it itself where a turn ended with nothing said.</summary>
    [Fact]
    public void Claude_Codes_own_no_response_line_is_not_shown()
    {
        string Said(string model) => $$$"""{"type":"assistant","uuid":"a9","timestamp":"2026-12-28T10:00:00Z","message":{"role":"assistant","model":"{{{model}}}","content":[{"type":"text","text":"No response requested."}]}}""";

        _reader.Read(Said("<synthetic>")).ShouldBeEmpty();
        One<AnswerItem>(Said("claude-opus-5-6")).Markdown.ShouldBe("No response requested.");
    }
}
