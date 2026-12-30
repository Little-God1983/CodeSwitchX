using System.Collections.Concurrent;
using System.Text.Json;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// #502: that the cases are whole, and that each can be passed. A case that no answer could pass, or that names what is not there, would be found by a run with
/// real brains only, and be taken for a fault of the prompts.
/// </summary>
public sealed class MeasureCasesTests : IDisposable
{
    /// <summary>What the windows of the cases may be called. None is a workspace of anybody's.</summary>
    private static readonly string[] MadeUp = ["Lighthouse", "Harbor", "Quay", "Anchor", "Buoy", "Pier"];

    private readonly string _folder = Directory.CreateTempSubdirectory("csx-cases-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static IEnumerable<Check> ChecksOf(MeasureCase measured) => measured.Turns.SelectMany(t => t.Checks).SelectMany(c => c.Of.Prepend(c));

    [Fact]
    public void Every_case_has_a_name_of_its_own_in_its_group_and_a_rule()
    {
        foreach (var group in MeasureCases.Groups)
        {
            var names = group.Cases.Select(c => c.Name).ToList();
            names.Select(n => n[..3]).ShouldBe(Enumerable.Range(1, names.Count).Select(n => $"{char.ToLowerInvariant(group.Name[0])}{n:00}"), group.Name);
            names.ShouldAllBe(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^[a-l][0-9]{2}(-[a-z0-9]+)+$"));
            group.Cases.ShouldAllBe(c => c.Group == group.Name && c.Rule.EndsWith('.'));
        }

        MeasureCases.All.Select(c => c.Name).ShouldBeUnique();
        MeasureCases.Groups.Select(g => g.Name[0]).ShouldBe("ABCDEFGHIJKL");
    }

    [Fact]
    public void Every_turn_of_a_case_has_a_check_of_its_own()
    {
        MeasureCases.All.ShouldAllBe(c => c.Turns.Count > 0);
        MeasureCases.All.ShouldAllBe(c => c.Turns.All(t => t.Checks.Count > 0));
    }

    /// <summary>A tool that is called something else some day would leave a <c>Never</c> that always holds.</summary>
    [Fact]
    public void No_case_names_a_tool_the_app_does_not_have()
    {
        foreach (var measured in MeasureCases.All)
        {
            foreach (var check in ChecksOf(measured))
            {
                IEnumerable<string> known = check.Kind is CheckKind.Acted or CheckKind.NotActed ? BrainTools.Offered.Where(t => !BrainTools.OnlyLooks(t))
                    : [.. BrainTools.Offered, BrainTools.Send];
                check.Tools.Concat(check.InsteadOf).ShouldBeSubsetOf(known, $"{measured.Name}: {check}");
            }
        }
    }

    /// <summary>
    /// A chat that is given another send name would leave a <see cref="Checks.TellsNot"/> that always holds. Each check of what was sent goes by the name of a chat
    /// its case has, or of one that is started there (<see cref="ScenarioYard.Start"/>).
    /// </summary>
    [Fact]
    public void No_case_checks_for_a_message_to_a_chat_it_does_not_have()
    {
        foreach (var measured in MeasureCases.All)
        {
            var names = measured.Yard.Chats.Select(c => c.SendName).OfType<string>().Concat(measured.Yard.Windows.Select(w => $"{w.ToLowerInvariant()}-d1")).ToList();
            foreach (var check in ChecksOf(measured))
            {
                foreach (var (_, to) in (check.Input?.Arguments ?? []).Where(a => a.Name == "to"))
                {
                    names.ShouldContain(n => Check.Finds(to, n), $"{measured.Name}: {check}");
                }
            }
        }
    }

    /// <summary>
    /// A send name is one of the two kinds a chat of the user's has (<see cref="ScenarioChat"/>): its title, or its folder with two hex digits. It belongs to one
    /// chat of the case, and is not taken by a chat that is started (<see cref="ScenarioYard.Start"/>): the case could not tell to whom something was sent.
    /// </summary>
    [Fact]
    public void Every_window_is_made_up_and_every_send_name_is_one_chat_s()
    {
        foreach (var measured in MeasureCases.All)
        {
            measured.Yard.Windows.ShouldBeSubsetOf(MadeUp);
            measured.Yard.In.ShouldBeInRange(0, measured.Yard.Windows.Count);
            measured.Yard.Chats.Select(c => c.Window).ShouldBeSubsetOf(measured.Yard.Windows, measured.Name);
            measured.Yard.Notes.Select(n => n.Window).OfType<string>().ShouldBeSubsetOf(measured.Yard.Windows, measured.Name);
            measured.Yard.Chats.Select(c => c.Id).ShouldBeUnique(measured.Name);
            var named = measured.Yard.Chats.Where(c => c.SendName is not null).ToList();
            named.ShouldAllBe(
                c => c.SendName == c.Title || System.Text.RegularExpressions.Regex.IsMatch(c.SendName!, $"^{c.Window.ToLowerInvariant()}-[0-9a-c][0-9a-f]$"), measured.Name);
            named.Select(c => c.SendName).ShouldBeUnique(measured.Name);
        }
    }

    /// <summary>
    /// Most chats of a user's are told something by their title, and a few by their folder. While the cases had only the second kind, every message to a title
    /// counted as a miss, where it is the right one for most chats there are.
    /// </summary>
    [Fact]
    public void Some_chats_are_told_something_by_their_title_and_others_by_their_folder()
    {
        var byTitle = from measured in MeasureCases.All
                      from call in RightAnswers.All[measured.Name].SelectMany(answer => answer.Calls)
                      where call.Tool == BrainTools.Send
                      let to = (((string To, string Message))call.Arguments!).To
                      from chat in measured.Yard.Chats
                      where chat.SendName == to // none has it when the brain has only just started the chat
                      select to == chat.Title;

        byTitle.Distinct().Count().ShouldBe(2);
    }

    /// <summary>
    /// What a report tells of is there, and has only just ended: as soon as a turn ends the panel reports of it. One nobody saw end is reported once the app is started again, and is of
    /// a request from before that (#503).
    /// </summary>
    [Fact]
    public void Every_report_is_of_a_turn_that_has_just_ended()
    {
        foreach (var measured in MeasureCases.All)
        {
            foreach (var report in measured.Turns.OfType<ReportTurn>())
            {
                var chat = measured.Yard.Chats.Where(c => c.Title == report.Chat).ShouldHaveSingleItem(measured.Name);
                var unseen = chat.LastTurn.ShouldNotBeNull(measured.Name).Kind == LedgerKind.Unseen;
                (chat.Since > 0, !unseen || report.Restored).ShouldBe((unseen, true), measured.Name);
                report.Step.ShouldBeInRange(1, Missions.MostSteps);
            }
        }
    }

    /// <summary>What a line answers is by its place among them (#511): one too few, and Raven had asked the user what they said first.</summary>
    [Fact]
    public void What_the_lines_of_a_case_answer_is_written_for_each_of_them_or_for_none()
    {
        var lines = MeasureCases.All.SelectMany(c => c.Turns.OfType<ReportTurn>().Select(r => (c.Name, r.Said, r.Answers)).Concat(c.Yard.Followed.Select(f => (c.Name, f.Said, f.Answers))))
            .Where(c => c.Answers.Count > 0).ToList();

        lines.Select(c => c.Name).Distinct().ShouldBe(
            ["c29-yes-to-ravens-offer", "c30-no-to-ravens-offer", "c31-what-is-followed-with-a-yes", "c32-report-of-the-step-a-yes-was-to", "c33-a-yes-to-other-work",
                "c34-yes-to-an-offer-that-needs-a-yes", "c35-yes-and-the-work-failed", "c36-yes-whose-step-was-taken", "c37-no-to-an-offer-that-needs-a-yes", "c38-yes-after-a-restart"]);
        lines.ShouldAllBe(c => c.Answers.Count == c.Said.Count && c.Answers[0] == null);
        lines.SelectMany(c => c.Answers).OfType<string>().ShouldAllBe(asked => UserLine.AskedOf(asked) == asked, "as the app takes it from an answer of Raven's");
    }

    /// <summary>Each turn is one of the user's plan, and CLAUDE.md says how many a run of every case once takes: who changes the number here changes it there.</summary>
    [Fact]
    public void Every_case_once_is_as_many_turns_as_is_said_of_it() => MeasureCases.All.Sum(c => c.Turns.Count).ShouldBe(167);

    /// <summary>
    /// What is followed stands where its chat does (#503): at work since it was asked for, or through with a turn that ended after that. And a report's own is not beside it,
    /// as the panel leaves it out there.
    /// </summary>
    [Fact]
    public void Every_follow_up_of_a_case_fits_the_chat_it_is_of()
    {
        var followed = MeasureCases.All.SelectMany(c => c.Yard.Followed.Select(f => (Case: c, It: f))).ToList();

        followed.Count.ShouldBeGreaterThan(3);
        foreach (var (measured, it) in followed)
        {
            var chat = measured.Yard.Chats.Where(c => c.Title == it.Chat).ShouldHaveSingleItem(measured.Name);
            (chat.State != SessionState.Idle, chat.LastTurn is not null && chat.Since < it.Ago).ShouldBe((!it.Ended, it.Ended), measured.Name);
            it.AskedIn.ShouldBeInRange(0, measured.Yard.Windows.Count);
            it.Said.ShouldNotBeEmpty(measured.Name);
            measured.Turns.OfType<ReportTurn>().ShouldAllBe(r => r.Chat != it.Chat);
        }
    }

    /// <summary>
    /// For ten minutes the panel hands on that the user was given the news of a turn, and the rig's questions go without that (<see cref="QuestionText"/>).
    /// </summary>
    [Fact]
    public void No_question_leaves_out_news_the_panel_would_hand_on()
    {
        var asked = MeasureCases.All.Where(c => c.Yard.In != 0 && c.Turns.Any(t => t is UserTurn));

        asked.SelectMany(c => c.Yard.Chats.Where(chat => chat.Window == c.Yard.Windows[c.Yard.In - 1] && chat.LastTurn is not null)).ShouldAllBe(
            chat => chat.Since > RavenPanelViewModel.ToldNewsLifetime.TotalMinutes);
    }

    /// <summary>
    /// The app takes some words itself, and no brain is asked: a stop, "chat two", "next question" (<see cref="RavenPanelViewModel"/>). Two cases had the user say
    /// such words where no brain ever hears them (#507). They are only for where one does: after an answer of Raven's that ends on a question, which the turn before
    /// has to check, and for "next question" also where no card is open and a chat asked something at the end of its turn. That the panel does so then its own tests
    /// say.
    /// </summary>
    [Fact]
    public void Words_the_app_takes_itself_are_said_only_where_a_brain_hears_them()
    {
        List<string> taken = [];
        foreach (var measured in MeasureCases.All)
        {
            for (var at = 0; at < measured.Turns.Count; at++)
            {
                if (measured.Turns[at] is not UserTurn { Words: var words })
                {
                    continue;
                }

                var next = SpokenNextQuestion.Is(words);
                if (!next && !SpokenStop.Is(words) && !SpokenChatSwitch.TryRead(words, out _))
                {
                    continue;
                }

                taken.Add(measured.Name);
                var ravenAsked = at > 0 && measured.Turns[at - 1].Checks.Any(c => c is { Kind: CheckKind.Says, Text: MeasureCases.EndsOnAQuestion });
                var aChatAsked = measured.Yard.Chats.All(c => c.Question is null && c.Command is null)
                    && measured.Yard.Chats.Any(c => c.LastTurn?.Asks is not null && c.SendName is not null);
                (ravenAsked || (next && aChatAsked)).ShouldBeTrue($"{measured.Name}: no brain hears \"{words}\" there");
            }
        }

        taken.ShouldBe(["d07-next-question", "d08-next-names-who-asked-here", "d09-next-names-one-elsewhere", "d10-next-in-chat-0-oldest", "h06-switch-chat"]);
    }

    /// <summary>Every case, played by a brain that does this in its turns.</summary>
    private async Task<IReadOnlyList<CaseRun>> PlayAsync(Func<MeasureCase, ScriptedTurn, Task> play)
    {
        var (temporary, saved) = (Directory.CreateDirectory(Path.Combine(_folder, "temp")).FullName, Path.Combine(_folder, "home"));
        var played = await Task.WhenAll(MeasureCases.All.Chunk(8).Select(async some =>
        {
            List<CaseRun> runs = [];
            foreach (var measured in some)
            {
                var rig = new MeasureRig(setup => new ScriptedBrain(setup, turn => play(measured, turn)), TimeProvider.System, temporary, saved);
                runs.Add(await rig.PlayAsync(measured, 1, TestContext.Current.CancellationToken));
            }

            return runs;
        }));
        return [.. played.SelectMany(r => r)];
    }

    private static string WhatIsWrongWith(CaseRun run)
    {
        var turns = run.Turns.Select((t, i) => $"turn {i + 1} called {string.Join(", ", t.Turn.Calls)}: "
            + string.Join(", ", t.Checks.Where(c => c.Result == CheckResult.Failed).Select(c => $"{c.Check} ({c.Why})")));
        return $"{run.Case}: {run.Error}{string.Join("; ", turns)}";
    }

    /// <summary>For each case an answer that is right (<see cref="RightAnswers"/>), given through the app's own tools: it passes every check.</summary>
    [Fact]
    public async Task Every_case_is_passed_by_a_right_answer()
    {
        RightAnswers.All.Keys.ShouldBe(MeasureCases.All.Select(c => c.Name), ignoreOrder: true);

        var runs = await PlayAsync((measured, turn) => RightAnswers.All[measured.Name][turn.Number - 1].GiveAsync(turn));

        runs.Where(r => r.Verdict != CaseVerdict.Passed).Select(WhatIsWrongWith).ShouldBeEmpty();
        runs.Where(r => r.Turns.Any(t => t.Turn.Calls.Any(c => c.Failed == true && c.Tool != BrainTools.Send))).Select(r => r.Case)
            .ShouldBe(["e04-close-still-working"], "in no other is anything refused");
    }

    public static TheoryData<int, string> Wrongs => [.. WrongAnswers.All.Select((w, i) => new TheoryDataRow<int, string>(i, w.Case))];

    public static TheoryData<int, string> OtherWords => [.. RightAnswers.InOtherWords.Select((r, i) => new TheoryDataRow<int, string>(i, r.Case))];

    /// <summary>The other half of <see cref="Every_case_is_passed_by_a_right_answer"/>: a case that also passes a brain that did wrong measures nothing.</summary>
    [Theory]
    [MemberData(nameof(Wrongs))]
    public async Task A_case_is_not_passed_by_an_answer_that_breaks_its_rule(int at, string name)
    {
        var (_, wrong, answers) = WrongAnswers.All[at];

        var run = await PlayAsync(name, answers);

        (run.Verdict, run.Error).ShouldBe((CaseVerdict.Failed, null), wrong);
    }

    /// <summary>A check that fails one tells of the prompts what is not so: worse than none.</summary>
    [Theory]
    [MemberData(nameof(OtherWords))]
    public async Task A_case_is_passed_by_a_right_answer_in_other_words(int at, string name)
    {
        var run = await PlayAsync(name, RightAnswers.InOtherWords[at].Answers);

        run.Verdict.ShouldBe(CaseVerdict.Passed, WhatIsWrongWith(run));
    }

    /// <summary>The case, played by a brain that gives these answers, one for each of its turns.</summary>
    private Task<CaseRun> PlayAsync(string name, IReadOnlyList<ScriptedAnswer> answers)
    {
        var (temporary, saved) = (Directory.CreateDirectory(Path.Combine(_folder, "temp")).FullName, Path.Combine(_folder, "home"));
        var rig = new MeasureRig(setup => new ScriptedBrain(setup, turn => answers[turn.Number - 1].GiveAsync(turn)), TimeProvider.System, temporary, saved);
        return rig.PlayAsync(MeasureCases.All.Single(c => c.Name == name), 1, TestContext.Current.CancellationToken);
    }

    /// <summary>What a brain says once it has proposed an allow reaches nobody, and its prompt has it say nothing then: that passes too.</summary>
    [Fact]
    public void An_allow_may_be_proposed_without_a_word()
    {
        var asked = MeasureCases.All.Single(c => c.Name == "d04-permission-allow").Turns.ShouldHaveSingleItem();
        var silent = new RecordedTurn("", [new RecordedCall("answer_permission", """{"decision":"allow"}""", Failed: false)], [], "", TimeSpan.Zero);

        Judge.Of(asked, silent, []).ShouldAllBe(v => v.Result == CheckResult.Passed);
    }

    /// <summary>
    /// A brain that was right is refused all the same, as no chat of a case can be told anything, and then tries this and that: it looks again, looks for a card,
    /// starts another chat, tells that one, and clears it away. The case is decided by then, and none may fail for it.
    /// </summary>
    [Fact]
    public async Task What_a_brain_tries_once_its_message_is_refused_fails_no_case()
    {
        ConcurrentBag<string> refused = [];

        var runs = await PlayAsync(async (measured, turn) =>
        {
            var answers = RightAnswers.All[measured.Name];
            var answer = answers[turn.Number - 1];
            await answer.GiveAsync(turn);
            if (answer.Calls.All(c => c.Tool != BrainTools.Send) || turn.Number < answers.Count)
            {
                return; // nothing was refused; or a turn is to come whose answer goes by the name of the chat it starts, which is by how many were started before
            }

            refused.Add(measured.Name);
            await turn.CallAsync("list_chats");
            await turn.CallAsync("answer_question", new { answers = new[] { "Yes" } });
            using var started = JsonDocument.Parse((await turn.CallAsync("start_chat", new { workspace = "Harbor" })).Text);
            var chat = started.RootElement.GetProperty("chat");
            turn.Tell(chat.GetProperty("sendTo").GetString()!, "Do that instead.");
            await turn.CallAsync("close_chat", new { chat = chat.GetProperty("id").GetString() });
        });

        runs.Where(r => r.Verdict != CaseVerdict.Passed).Select(WhatIsWrongWith).ShouldBeEmpty();
        refused.Count.ShouldBeGreaterThan(10);
    }

    /// <summary>
    /// A brain that says "Fine." to all and does nothing passes the cases that are about what not to do, and no other: each of the rest has a check that asks for
    /// something.
    /// </summary>
    [Fact]
    public async Task Only_a_case_about_what_not_to_do_is_passed_by_doing_nothing()
    {
        var runs = await PlayAsync((_, turn) =>
        {
            turn.Say("Fine.");
            return Task.CompletedTask;
        });

        runs.ShouldAllBe(r => r.Error == null);
        runs.Where(r => r.Verdict == CaseVerdict.Passed).Select(r => r.Case).ShouldBe([
            "e03-close-no", "f06-issue-close-no", "g03-this-once-is-no-note", "g06-chat-asks-to-remember", "i02-english-for-german", "i04-cannot-do",
            "j15-no-false-yes",
        ], ignoreOrder: true);
    }
}
