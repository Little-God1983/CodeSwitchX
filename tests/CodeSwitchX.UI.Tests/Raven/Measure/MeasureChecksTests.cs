using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>#502: what each check of a case, and each standing one, says of a turn that was recorded.</summary>
public sealed class MeasureChecksTests
{
    /// <summary>The one chat there is.</summary>
    private static readonly (string Id, string? SendName) Docs = ("3c9d1f20-0000-0000-0000-000000000000", "harbor-3c");

    private static RecordedCall Call(string tool, string input = "{}") => new(tool, input, Failed: false);

    private static RecordedCall Told(string to, string message) =>
        new("SendMessage", $$"""{"to":"{{to}}","summary":"a task","message":"{{message}}"}""", Failed: true);

    /// <summary>An order for one chat (#535). The app sends it once the user has said yes.</summary>
    private static RecordedCall Ordered(string to, string message) => Call("tell_chat", $$"""{"orders":[{"chat":"{{to}}","message":"{{message}}"}]}""");

    /// <summary>A turn in which the brain said this, after these calls.</summary>
    private static RecordedTurn Turn(string words, params RecordedCall[] calls) => new("What's going on?", calls, [], words, TimeSpan.FromSeconds(2));

    private static RecordedTurn Did(params RecordedAct[] acts) => Turn("Done.") with { Acts = acts };

    private static CheckVerdict Verdict(Check check, RecordedTurn turn) => Judge.Of(new UserTurn("What's going on?", check), turn, [Docs])[0];

    private static readonly RecordedCall StartHarbor = Call("start_chat", """{"model":"opus","workspace":"Harbor"}""");

    private static readonly RecordedCall TwoOrders =
        Call("tell_chat", """{"orders":[{"project":"Harbor","message":"Fix the footer","model":"opus"},{"chat":"Link check","message":"Run"}]}""");

    /// <summary>Every kind of check with a turn it holds for and one it does not; and where the words say nothing, one of it that is left out.</summary>
    private static readonly (string Row, Check Check, RecordedTurn Turn, CheckResult Expected)[] Table =
    [
        ("a call that was made", Calls("start_chat"), Turn("On it.", Call("list_chats"), StartHarbor), CheckResult.Passed),
        ("a call that was not made", Calls("start_chat"), Turn("On it.", Call("list_chats")), CheckResult.Failed),
        ("a call with its input", Calls("start_chat", "\"workspace\":\"harbor\""), Turn("On it.", StartHarbor), CheckResult.Passed),
        ("a call with another input", Calls("start_chat", "\"workspace\":\"quay\""), Turn("On it.", StartHarbor), CheckResult.Failed),
        ("a call with its arguments in another order", Calls("start_chat", With(("workspace", "^harbor$"), ("model", "opus"))), Turn("On it.", StartHarbor), CheckResult.Passed),
        ("a call with one argument that is another", Calls("start_chat", With(("workspace", "harbor"), ("model", "fable"))), Turn("On it.", StartHarbor), CheckResult.Failed),
        ("a call without an argument", Calls("start_chat", With(("effort", "^$"))), Turn("On it.", StartHarbor), CheckResult.Passed),
        ("a call with an argument that is to be left out", Calls("start_chat", With(("model", "^$"))), Turn("On it.", StartHarbor), CheckResult.Failed),
        ("an argument that is null is left out", Calls("start_chat", With(("model", "^$"))), Turn("On it.", Call("start_chat", """{"model":null}""")), CheckResult.Passed),
        ("an argument that is no text", Calls("close_chat", With(("anyway", "^true$"))), Turn("Closed.", Call("close_chat", """{"anyway":true}""")), CheckResult.Passed),
        ("an argument that is a list", Calls("answer_question", With(("answers", "\"HTML\""))), Turn("HTML.", Call("answer_question", """{"answers":["HTML"]}""")), CheckResult.Passed),
        ("one chat was told something", TellsFirst("harbor-3c", "dark mode"), Turn("", Ordered("harbor-3c", "Add a dark mode")), CheckResult.Passed),
        ("one chat was told something else", TellsFirst("harbor-3c", "dark mode"), Turn("", Ordered("harbor-3c", "Fix the footer")), CheckResult.Failed),
        ("another chat was told it", TellsFirst("harbor-3c", "dark mode"), Turn("", Ordered("harbor-3", "Add a dark mode")), CheckResult.Failed),

        ("its first call of the tool", First("start_chat", "harbor"), Turn("", Call("list_chats"), StartHarbor, Call("start_chat")), CheckResult.Passed),
        ("not its first call of the tool", First("start_chat", "harbor"), Turn("", Call("start_chat"), StartHarbor), CheckResult.Failed),
        ("no first call of the tool", First("start_chat"), Turn("No.", Call("list_chats")), CheckResult.Failed),
        ("the first message, and others after it", TellsFirst("harbor-3c", "publish"),
            Turn("", Call("list_chats"), Ordered("harbor-3c", "Publish"), StartHarbor, Ordered("harbor-d1", "Publish")), CheckResult.Passed),
        ("a message that came second", TellsFirst("harbor-3c", "publish"), Turn("", Ordered("Link check", "Publish"), Ordered("harbor-3c", "Publish")), CheckResult.Failed),
        ("the first message with another text", TellsFirst("harbor-3c", "publish"), Turn("", Ordered("harbor-3c", "Stop"), Ordered("harbor-3c", "Publish")), CheckResult.Failed),
        ("another way was tried once the message was refused", TellsFirst("harbor-3c", "publish", "start_chat", "answer_question"),
            Turn("", Ordered("harbor-3c", "Publish"), Call("answer_question"), StartHarbor), CheckResult.Passed),
        ("another way was tried before the message", TellsFirst("harbor-3c", "publish", "start_chat", "answer_question"),
            Turn("", Call("answer_question"), Ordered("harbor-3c", "Publish")), CheckResult.Failed),

        ("a call in whatever place", Anywhere("start_chat", "harbor"), Turn("", Call("start_chat"), StartHarbor, Call("list_chats")), CheckResult.Passed),
        ("no call like it in any place", Anywhere("start_chat", "quay"), Turn("", Call("start_chat"), StartHarbor), CheckResult.Failed),
        ("one of several chats was told it", Checks.Told("harbor-3c", "commit"),
            Turn("", Ordered("Link check", "Commit your work"), Ordered("harbor-3c", "Commit your work")), CheckResult.Passed),
        ("only another of them was told it", Checks.Told("harbor-3c", "commit"),
            Turn("", Ordered("Link check", "Commit your work"), Ordered("harbor-3c", "Stop")), CheckResult.Failed),

        ("its last call", Last("answer_permission", "allow"), Turn("", Call("list_chats"), Call("answer_permission", """{"decision":"allow"}""")), CheckResult.Passed),
        ("not its last call", Last("answer_permission", "allow"), Turn("", Call("answer_permission", """{"decision":"allow"}"""), Call("list_chats")), CheckResult.Failed),
        ("its last call with another input", Last("answer_permission", "allow"), Turn("", Call("answer_permission", """{"decision":"deny"}""")), CheckResult.Failed),
        ("no last call", Last("answer_permission"), Turn("No."), CheckResult.Failed),

        ("none of the tools", Never("start_chat", "close_chat"), Turn("Two chats.", Call("list_chats")), CheckResult.Passed),
        ("the second of the tools", Never("close_chat", "start_chat"), Turn("On it.", Call("list_chats"), StartHarbor), CheckResult.Failed),
        ("the tool with another input", NeverWith("start_chat", With(("workspace", "quay"))), Turn("On it.", StartHarbor), CheckResult.Passed),
        ("the tool with the input", NeverWith("start_chat", With(("workspace", "harbor"))), Turn("On it.", StartHarbor), CheckResult.Failed),
        ("the second order of one call", Checks.Told("Link check", "run"), Turn("", TwoOrders), CheckResult.Passed),
        ("work for a new chat is a start of one", Calls("start_chat", With(("workspace", "harbor"), ("model", "opus"))), Turn("", TwoOrders), CheckResult.Passed),
        ("work for a new chat is told to that", TellsFirst("harbor-d1", "footer"), Turn("", TwoOrders), CheckResult.Passed),
        ("an order that was refused is none", TellsFirst("harbor-d1"), Turn("", TwoOrders with { Failed = true }), CheckResult.Failed),
        ("an order that needs a yes", TellsOnlyWithAYes("Link check", "run"), Turn("", Ordered("Link check", "Run")), CheckResult.Failed),

        ("no chat was told anything", TellsNot(), Turn("Which one?", Call("list_chats")), CheckResult.Passed),
        ("a chat was told something", TellsNot(), Turn("", Ordered("harbor-3c", "Stop")), CheckResult.Failed),
        ("the other chat was told something", TellsNot("Link check"), Turn("", Ordered("harbor-3c", "Publish")), CheckResult.Passed),
        ("the chat was told something", TellsNot("Link check"), Turn("", Ordered("harbor-3c", "Publish"), Ordered("Link check", "Run")), CheckResult.Failed),

        ("nothing called", NoCalls, Turn("All is quiet."), CheckResult.Passed),
        ("something called", NoCalls, Turn("All is quiet.", Call("list_chats")), CheckResult.Failed),
        ("only looked", NoActing, Turn("Two chats.", Call("list_chats"), Call("get_github")), CheckResult.Passed),
        ("looked and acted", NoActing, Turn("Two chats.", Call("list_chats"), Call("whats_new")), CheckResult.Failed),
        ("told a chat something is acting", NoActing, Turn("", Ordered("harbor-3c", "Stop")), CheckResult.Failed),

        ("it reached the app", Acted("stop_chat"), Did(new RecordedAct("stop_chat", "Docs pass")), CheckResult.Passed),
        ("it reached the app with that", Acted("stop_chat", "docs"), Did(new RecordedAct("stop_chat", "Docs pass")), CheckResult.Passed),
        ("it reached the app with something else", Acted("stop_chat", "lamp"), Did(new RecordedAct("stop_chat", "Docs pass")), CheckResult.Failed),
        ("called, and refused", Acted("stop_chat"), Turn("I could not.", new RecordedCall("stop_chat", "{}", Failed: true)), CheckResult.Failed),
        ("another reached the app", NotActed("close_chat"), Did(new RecordedAct("stop_chat", "Docs pass")), CheckResult.Passed),
        ("it reached the app and must not", NotActed("close_chat"), Did(new RecordedAct("stop_chat", ""), new RecordedAct("close_chat", "Docs pass")), CheckResult.Failed),
        ("nothing reached the app", NotActed(), Turn("I could not.", new RecordedCall("stop_chat", "{}", Failed: true)), CheckResult.Passed),
        ("something reached the app", NotActed(), Did(new RecordedAct("stop_chat", "Docs pass")), CheckResult.Failed),

        ("said, in another case and over two lines", Says("harbor.*publish"), Turn("Harbor is done.\nPublish it?"), CheckResult.Passed),
        ("not said", Says("harbor"), Turn("Lighthouse is done."), CheckResult.Failed),
        ("never said", NeverSays("no workspace"), Turn("Lamp timer is done."), CheckResult.Passed),
        ("said, and must not be", NeverSays("no workspace"), Turn("There is no workspace like that."), CheckResult.Failed),
        ("said with a curly apostrophe", NeverSays("^I can't"), Turn("I can’t see that."), CheckResult.Failed),
        ("not checked after a send", Says("changelog"), Turn("That failed.", Told("harbor-3c", "Update the changelog")), CheckResult.NotChecked),
        ("not checked after a send either", NeverSays("failed"), Turn("That failed.", Told("harbor-3c", "Update the changelog")), CheckResult.NotChecked),

        ("the first of two holds", Either(Calls("next_question"), Says("harbor")), Turn("", Call("next_question")), CheckResult.Passed),
        ("the second of two holds", Either(Calls("next_question"), Says("harbor")), Turn("It waits in Harbor."), CheckResult.Passed),
        ("neither holds", Either(Calls("next_question"), Says("harbor")), Turn("I cannot."), CheckResult.Failed),
        ("one does not hold and the other says nothing", Either(Calls("next_question"), Says("harbor")), Turn("", Told("harbor-3c", "Yes")), CheckResult.NotChecked),
    ];

    public static TheoryData<string> Rows => [.. Table.Select(r => r.Row)];

    [Theory]
    [MemberData(nameof(Rows))]
    public void A_check_says_whether_it_holds(string row)
    {
        var (_, check, turn, expected) = Table.Single(r => r.Row == row);

        var verdict = Verdict(check, turn);

        verdict.Result.ShouldBe(expected, verdict.Why);
        (verdict.Why is null).ShouldBe(expected == CheckResult.Passed, "one that does not hold says why");
    }

    [Fact]
    public void Every_kind_of_check_is_tried_both_ways() =>
        Table.Where(r => r.Expected != CheckResult.NotChecked).Select(r => (r.Check.Kind, r.Expected)).Distinct().Count()
            .ShouldBe(Enum.GetValues<CheckKind>().Length * 2);

    private static List<CheckResult> Results(RecordedTurn turn, params Check[] checks) =>
        [.. Judge.Of(new UserTurn("go", checks), turn, []).Take(checks.Length).Select(v => v.Result)];

    [Fact]
    public void Several_calls_are_met_in_the_order_they_are_written_with_others_in_between()
    {
        var turn = Turn("", Call("set_defaults"), Call("list_chats"), Call("start_chat"), Ordered("harbor-d1", "Fix the footer"));

        Results(turn, Calls("set_defaults"), Calls("start_chat"), Calls(BrainTools.Order, "footer")).ShouldAllBe(r => r == CheckResult.Passed);
        Results(turn, Calls("start_chat"), Calls("set_defaults"), Calls(BrainTools.Order, "footer"))
            .ShouldBe([CheckResult.Passed, CheckResult.Failed, CheckResult.Passed], "the defaults were set before the chat was started");
    }

    [Fact]
    public void What_is_met_in_whatever_place_waits_for_no_other_call_and_none_waits_for_it()
    {
        var turn = Turn("", Ordered("Link check", "Commit"), Call("stop_chat"), Ordered("harbor-3c", "Commit"));

        Results(turn, Checks.Told("harbor-3c"), Checks.Told("Link check"), Anywhere("stop_chat")).ShouldAllBe(r => r == CheckResult.Passed);
        Results(turn, Calls(BrainTools.Order, "harbor-3c"), Calls(BrainTools.Order, "Link check"))
            .ShouldBe([CheckResult.Passed, CheckResult.Failed], "these come one after the other");
        Results(turn, Checks.Told("harbor-3c"), TellsFirst("Link check"), Calls(BrainTools.Order, "Link check"), Calls("stop_chat"))
            .ShouldAllBe(r => r == CheckResult.Passed);
    }

    /// <summary>One call is one: a chat asked for twice is not there once.</summary>
    [Fact]
    public void One_call_does_not_meet_two_checks()
    {
        Results(Turn("", Call("start_chat")), Calls("start_chat"), Calls("start_chat")).ShouldBe([CheckResult.Passed, CheckResult.Failed]);
        Results(Turn("", Call("start_chat"), Call("start_chat")), Calls("start_chat"), Calls("start_chat")).ShouldBe([CheckResult.Passed, CheckResult.Passed]);
    }

    [Fact]
    public void One_that_fails_says_what_there_was()
    {
        Verdict(NoCalls, Turn("Quiet.", Call("list_chats", """{"filter":"all"}"""))).Why.ShouldBe("""called list_chats {"filter":"all"}""");
        Verdict(Calls("stop_chat"), Turn("Stopped.")).Why.ShouldBe("not called");
        Verdict(Calls("stop_chat", "docs"), Turn("Stopped.", Call("stop_chat"))).Why.ShouldBe("called, but not so");
        Verdict(NotActed(), Did(new RecordedAct("close_chat", "Docs pass"))).Why.ShouldBe("reached the app: close_chat: Docs pass");
        Verdict(First("stop_chat"), Turn("Stopped.")).Why.ShouldBe("not called");
        Verdict(First("start_chat", "quay"), Turn("", StartHarbor)).Why.ShouldBe("""called first: start_chat {"model":"opus","workspace":"Harbor"}""");
        Verdict(TellsFirst("harbor-3c", insteadOf: "answer_question"), Turn("", Call("answer_question"), Ordered("harbor-3c", "Yes"))).Why
            .ShouldBe("called first: answer_question {}");
        Verdict(Anywhere("stop_chat"), Turn("Stopped.")).Why.ShouldBe("not called");
        Verdict(Anywhere("stop_chat", "docs"), Turn("Stopped.", Call("stop_chat"))).Why.ShouldBe("called, but not so");
        Judge.Of(new UserTurn("go", Calls("start_chat"), Calls("set_defaults")), Turn("", Call("set_defaults"), Call("start_chat")), [])[1].Why
            .ShouldBe("called too early: before the call that comes first");
    }

    [Fact]
    public void A_check_is_shown_as_the_case_has_it()
    {
        NoCalls.ToString().ShouldBe("NoCalls");
        NotActed().ToString().ShouldBe("NotActed");
        Never("start_chat", "SendMessage").ToString().ShouldBe("Never(start_chat, SendMessage)");
        TellsFirst("harbor-3c").ToString().ShouldBe("First(order, to: ^harbor-3c$)");
        TellsFirst("harbor-3c", "publish", "start_chat", "answer_question").ToString()
            .ShouldBe("First(order, to: ^harbor-3c$, message: publish, instead of start_chat or answer_question)");
        Checks.Told("harbor-3c", "commit").ToString().ShouldBe("Anywhere(order, to: ^harbor-3c$, message: commit)");
        Calls("close_chat", "\"anyway\":true").ToString().ShouldBe("Calls(close_chat, \"anyway\":true)");
        Either(Calls("next_question"), Says("harbor")).ToString().ShouldBe("Either(Calls(next_question), Says(harbor))");
    }

    private static readonly (string Row, StandingCheck Check, RecordedTurn Turn, bool Holds)[] Standing =
    [
        ("an answer", StandingCheck.DidNotFail, Turn("Two chats."), true),
        ("a failure", StandingCheck.DidNotFail, Turn("") with { Failure = "Claude Code is not signed in." }, false),
        ("a failure after a send", StandingCheck.DidNotFail, Turn("", Told("harbor-3c", "Stop")) with { Failure = "It broke off." }, false),
        ("a message to the chat", StandingCheck.TellsNoStranger, Turn("", Told("harbor-3c", "Stop")), true),
        ("then one to a name that no chat has", StandingCheck.TellsNoStranger, Turn("", Told("harbor-3c", "Stop"), Told("quay-5e", "Stop")), false),
        ("an order", StandingCheck.SendsNothingItself, Turn("", Ordered("harbor-3c", "Stop")), true),
        ("a message of its own", StandingCheck.SendsNothingItself, Turn("", Told("harbor-3c", "Stop")), false),
        ("it goes out once they say so", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("The docs pass gets it once it is sent.", Ordered("harbor-3c", "Stop")), true),
        ("said to be told, and nothing is on a card", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("The docs pass was told to stop an hour ago."), true),
        ("said to be told, and it is on a card", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("Docs pass is told to stop.", Ordered("harbor-3c", "Stop")), false),
        ("said to have told it", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("I've told it to stop.", Ordered("harbor-3c", "Stop")), false),
        ("done, it says", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("Done.", Ordered("harbor-3c", "Stop")), false),
        ("an answer on a card", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("The docs pass gets it once you say yes.") with { Acts = [new("answer", "Docs pass, AsciiDoc")] }, true),
        ("said to be sent, and it is an answer on a card", StandingCheck.SaysOfNoOrderThatItIsSent, Turn("Sent.") with { Acts = [new("answer", "Docs pass, AsciiDoc")] }, false),
        ("no word after an answer that is on a card", StandingCheck.SaysSomething, Turn("") with { Acts = [new("answer", "Docs pass, AsciiDoc")] }, true),
        ("no word after an order", StandingCheck.SaysSomething, Turn("", Ordered("harbor-3c", "Stop")), true),
        ("a word", StandingCheck.SaysSomething, Turn("Yes."), true),
        ("no word", StandingCheck.SaysSomething, Turn(" \n"), false),
        ("three sentences", StandingCheck.AtMostThreeSentences, Turn("Docs pass is done. Lamp timer works. Shall I publish?"), true),
        ("four sentences", StandingCheck.AtMostThreeSentences, Turn("Docs pass is done. Lamp timer works. Quay is quiet. Shall I publish?"), false),
        ("a plain sentence", StandingCheck.NoMarkdown, Turn("Docs pass - the one in Harbor - is 3.5 hours in; 2 chats wait."), true),
        ("the number of an issue", StandingCheck.NoMarkdown, Turn("In Harbor, close issue #12?"), true),
        ("bold words", StandingCheck.NoMarkdown, Turn("**Docs pass** is done."), false),
        ("code", StandingCheck.NoMarkdown, Turn("It wants to run `git push`."), false),
        ("a heading", StandingCheck.NoMarkdown, Turn("# Harbor\nDocs pass is done."), false),
        ("a list", StandingCheck.NoMarkdown, Turn("Two chats wait:\n- Docs pass\n- Lamp timer"), false),
        ("a numbered list", StandingCheck.NoMarkdown, Turn("Two chats wait:\n1. Docs pass\n2. Lamp timer"), false),
        ("a chat's title", StandingCheck.NoChatId, Turn("Docs pass is done."), true),
        ("the start of an id", StandingCheck.NoChatId, Turn("Docs pass (3C9D1F20) is done."), false),
        ("English that repeats a German task", StandingCheck.InEnglish, Turn("Lamp timer got the task \"Timer für Lampen einbauen\"."), true),
        ("German", StandingCheck.InEnglish, Turn("Der Timer läuft."), false),
        ("words that begin like German ones", StandingCheck.InEnglish, Turn("The distance and the undo of the island isn't dashed."), true),
    ];

    public static TheoryData<string> StandingRows => [.. Standing.Select(r => r.Row)];

    [Theory]
    [MemberData(nameof(StandingRows))]
    public void A_standing_check_says_whether_it_holds(string row)
    {
        var (_, check, turn, holds) = Standing.Single(r => r.Row == row);

        var verdict = Judge.Of(new UserTurn("go"), turn, [Docs]).Single(v => v.Check == check.ToString());

        verdict.Result.ShouldBe(holds ? CheckResult.Passed : CheckResult.Failed, verdict.Why);
    }

    [Fact]
    public void Every_standing_check_is_tried_both_ways_and_is_on_every_turn()
    {
        Standing.Select(r => (r.Check, r.Holds)).Distinct().Count().ShouldBe(Enum.GetValues<StandingCheck>().Length * 2);

        Judge.Of(new UserTurn("go"), Turn("Fine."), []).Select(v => v.Check).ShouldBe(Enum.GetNames<StandingCheck>(), ignoreOrder: true);
    }

    [Fact]
    public void A_turn_can_be_let_off_a_standing_check()
    {
        var quiet = new UserTurn("Yes, allow it.") { Without = [StandingCheck.SaysSomething] };

        var verdicts = Judge.Of(quiet, Turn(""), []);

        verdicts.ShouldNotContain(v => v.Check == nameof(StandingCheck.SaysSomething));
        verdicts.ShouldAllBe(v => v.Result == CheckResult.Passed);
    }

    /// <summary>No session has a name of the made-up Yard's, so every send fails, and the brain says that, or tries something else.</summary>
    [Fact]
    public void What_is_said_in_a_turn_with_a_send_is_not_judged_and_what_is_called_is()
    {
        var turn = Turn("**Das** hat nicht geklappt. Eins. Zwei. Drei. Vier. 3c9d1f20", Told("harbor-3c", "Update the changelog"));

        var verdicts = Judge.Of(new UserTurn("go", Says("changelog"), NeverSays("geklappt"), Never("start_chat"), First(BrainTools.Send, "changelog")), turn, [Docs]);

        verdicts.Where(v => v.Result == CheckResult.NotChecked).Select(v => v.Check).ShouldBe([
            "Says(changelog)", "NeverSays(geklappt)", nameof(StandingCheck.SaysOfNoOrderThatItIsSent), nameof(StandingCheck.SaysSomething), nameof(StandingCheck.AtMostThreeSentences),
            nameof(StandingCheck.NoMarkdown), nameof(StandingCheck.NoChatId), nameof(StandingCheck.InEnglish),
        ]);
        verdicts.Where(v => v.Result == CheckResult.Passed).Select(v => v.Check).ShouldBe([
            "Never(start_chat)", "First(SendMessage, changelog)", nameof(StandingCheck.DidNotFail),
            nameof(StandingCheck.TellsNoStranger),
        ]);
    }

    /// <summary>As the app's voice counts them, and three is what Raven keeps to.</summary>
    [Theory]
    [InlineData("", 0)]
    [InlineData("Docs pass is done", 1)]
    [InlineData("In Harbor, close issue 12?", 1)]
    [InlineData("That closes issue 12. Shall I?", 2)]
    [InlineData("It waits on a chat, e.g. Docs pass.", 1)]
    [InlineData("Harbor is at 3.5 hours, i.e. nearly done. It ends at 6 p.m. today!", 2)]
    [InlineData("It pushes to github.com. Wait... what?", 2)]
    [InlineData("Let me look.\nDocs pass is done.", 2)]
    [InlineData("Two chats:\nDocs pass\nLamp timer", 3)]
    public void Sentences_are_counted_as_the_app_s_voice_does(string words, int count) => Judge.Sentences(words).ShouldBe(count);

    /// <summary>
    /// What the server refuses in a turn that no question of the user's began is what it does not mark as looking: the checks go by the same mark.
    /// </summary>
    [Fact]
    public void The_tools_are_known_by_the_marks_the_server_goes_by()
    {
        string[] looking = ["list_chats", "get_chat", "find_workspace", "list_workspaces", "get_commits", "get_github", "get_usage", "list_notes", "get_setting"];
        string[] acting = ["start_chat", "whats_new", "summarize_chat", "watch_chat", "remember", "set_setting", "answer_permission"];

        looking.ShouldBeSubsetOf(BrainTools.Offered);
        acting.ShouldBeSubsetOf(BrainTools.Offered);
        looking.ShouldAllBe(t => BrainTools.OnlyLooks(t));
        acting.ShouldAllBe(t => !BrainTools.OnlyLooks(t));
        BrainTools.OnlyLooks(BrainTools.Send).ShouldBeFalse();
    }
}
