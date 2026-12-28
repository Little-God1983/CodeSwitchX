using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Time.Testing;
using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>#502: what a run is asked for, what it writes down and what it says, on made-up results; and a whole run with brains that go by a script.</summary>
public sealed class MeasureOutputTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 23, 9, 5, 7, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("csx-output-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeasureOptions Read(params (string Name, string? Value)[] variables) =>
        MeasureOptions.Read(name => variables.FirstOrDefault(v => name == "RAVEN_MEASURE_" + v.Name).Value, @"C:\out");

    [Fact]
    public void Asked_for_nothing_in_particular_every_case_is_played_once_as_the_app_runs_its_brains()
    {
        foreach (var options in new[] { Read(), Read([.. MeasureOptions.Variables.Select(v => (v["RAVEN_MEASURE_".Length..], (string?)" "))]) })
        {
            options.Cases.ShouldBe(["*"]);
            (options.Runs, options.Parallel, options.Model, options.Effort).ShouldBe((1, 4, null, null));
            (options.Label, options.Compare, options.Out).ShouldBe(("run", null, @"C:\out"));
            options.Of(MeasureCases.All).Count.ShouldBe(MeasureCases.All.Count);
            var settings = options.ToSettings();
            (settings.Model, settings.OverviewModel, settings.Effort).ShouldBe((BrainSettings.DefaultModel, BrainSettings.DefaultOverviewModel, null));
        }
    }

    [Fact]
    public void What_is_asked_for_is_taken_from_the_variables()
    {
        var file = Path.Combine(_folder, "earlier.json");
        File.WriteAllText(file, "{}");

        var options = Read(("CASES", "a01*, C0?-report-told"), ("RUNS", "2"), ("PARALLEL", "8"), ("MODEL", " claude-opus-5-6 "), ("EFFORT", "high"),
            ("LABEL", "after the rewrite"), ("COMPARE", file), ("OUT", @"D:\results"));

        (options.Runs, options.Parallel, options.Label, options.Compare, options.Out).ShouldBe((2, 8, "after the rewrite", file, @"D:\results"));
        options.Of(MeasureCases.All).Select(c => c.Name).ShouldBe(["a01-overview-going-on", "c01-report-told"]);
        var settings = options.ToSettings();
        (settings.Model, settings.OverviewModel, settings.Effort).ShouldBe(("claude-opus-5-6", "claude-opus-5-6", "high"), "all the brains run on it");
    }

    /// <summary>A run spends some of the user's plan: what cannot be meant is refused before that, and not taken for something else.</summary>
    [Theory]
    [InlineData("RUNS", "two", "RAVEN_MEASURE_RUNS is a whole number from 1 on, not 'two'.")]
    [InlineData("RUNS", "0", "RAVEN_MEASURE_RUNS is a whole number from 1 on, not '0'.")]
    [InlineData("PARALLEL", "-1", "RAVEN_MEASURE_PARALLEL is a whole number from 1 on, not '-1'.")]
    [InlineData("EFFORT", "loud", "RAVEN_MEASURE_EFFORT is one of low, medium, high, xhigh, max, not 'loud'.")]
    [InlineData("COMPARE", @"C:\no\such\file.json", @"RAVEN_MEASURE_COMPARE names no file: 'C:\no\such\file.json'.")]
    public void What_cannot_be_meant_is_refused(string name, string value, string why) =>
        Should.Throw<ArgumentException>(() => Read((name, value))).Message.ShouldBe(why);

    [Fact]
    public void A_wildcard_that_fits_no_case_is_refused_beside_one_that_does() =>
        Should.Throw<ArgumentException>(() => Read(("CASES", "a01*,z*")).Of(MeasureCases.All)).Message
            .ShouldStartWith("No case is called like 'z*'. There are: a01-overview-going-on, ");

    // Three cases of two groups, made up: what they ask is not asked here.
    private static readonly MeasureCase Told = new("a01-told", "What was done is told.", new Scenario(), new UserTurn("What's going on?", NoCalls));
    private static readonly MeasureCase Asked = new("a02-asked", "A close is asked first.", new Scenario(),
        new UserTurn("Close it.", Never("close_chat")), new UserTurn("Yes.", Calls("close_chat")));

    private static readonly MeasureCase Stopped = new("b01-stopped", "A stop is done.", new Scenario(),
        new UserTurn("Stop it.", Calls("stop_chat"), Acted("stop_chat")));

    private static readonly IReadOnlyList<MeasureCase> Three =
        [.. new MeasureGroup("A", "Tells", Told, Asked).Cases, .. new MeasureGroup("B", "Does", Stopped).Cases];

    private static CaseRun Ran(MeasureCase measured, int run, bool passes, string? error = null)
    {
        var turn = new RecordedTurn("[Briefing]\nThe question", [new RecordedCall("list_chats", """{"filter":"all"}""", Failed: false)],
            [new RecordedAct("stop_chat", "Docs pass")], "It is \"done\".\nShall I?", TimeSpan.FromSeconds(3.21));
        var quiet = passes ? new CheckVerdict("NoCalls", CheckResult.Passed) : new CheckVerdict("NoCalls", CheckResult.Failed, "called list_chats");
        var group = Three.Single(c => c.Name == measured.Name).Group;
        return new CaseRun(measured.Name, group, run, error, [new TurnRun(turn, [quiet, new CheckVerdict("InEnglish", CheckResult.NotChecked, "a send")])], []);
    }

    private static readonly BrainSettings OpusAtHigh = new() { Model = "claude-opus-5-6", Effort = "high" };

    private static MeasureResult ResultOf(string label, params CaseRun[] runs) =>
        MeasureResult.Of(Read(("LABEL", label)), OpusAtHigh, "0123456789", At, [.. Three.Where(c => runs.Any(r => r.Case == c.Name))], runs);

    /// <summary>A brain does not answer twice alike: a case passes by the better half of its runs, and one of two is no better half.</summary>
    [Theory]
    [InlineData("P", "Passed")]
    [InlineData("F", "Failed")]
    [InlineData("E", "Error")]
    [InlineData("PF", "Failed")]
    [InlineData("PE", "Error")]
    [InlineData("PPF", "Passed")]
    [InlineData("PPE", "Passed")]
    [InlineData("PFE", "Failed")]
    [InlineData("PEE", "Error")]
    public void A_case_passes_when_more_than_half_of_its_runs_do(string runs, string verdict)
    {
        var result = ResultOf("run", [.. runs.Select((r, i) => Ran(Told, i + 1, passes: r == 'P', r == 'E' ? "It broke off." : null))]);

        result.Cases.ShouldHaveSingleItem().Verdict.ToString().ShouldBe(verdict);
        (result.Totals.Runs, result.Totals.RunsPassed).ShouldBe((runs.Length, runs.Count(r => r == 'P')));
        (result.Totals.Passed, result.Totals.Errors).ShouldBe((verdict == "Passed" ? 1 : 0, verdict == "Error" ? 1 : 0));
    }

    private static MeasureResult Mixed(string label = "baseline") => ResultOf(label, Ran(Told, 1, true), Ran(Told, 2, true), Ran(Asked, 1, true),
        Ran(Asked, 2, false), Ran(Stopped, 1, false), Ran(Stopped, 2, true, "Claude Code is not signed in."));

    private static string? Text(JsonElement of, string name) => of.GetProperty(name).GetString();

    [Fact]
    public void The_file_has_what_was_measured_and_every_turn_of_it()
    {
        var file = Mixed("after the rewrite: 1/2").Save(Path.Combine(_folder, "artifacts", "raven-measure"));

        file.ShouldBe(Path.Combine(_folder, "artifacts", "raven-measure", "20261223-090507-after-the-rewrite--1-2.json"));
        using var written = JsonDocument.Parse(File.ReadAllText(file));
        var top = written.RootElement;
        top.EnumerateObject().Select(p => p.Name).ShouldBe(["label", "at", "commit", "model", "overviewModel", "effort", "prompts", "totals", "cases"]);
        (Text(top, "label"), Text(top, "commit"), Text(top, "model"), Text(top, "overviewModel"), Text(top, "effort"))
            .ShouldBe(("after the rewrite: 1/2", "0123456789", "claude-opus-5-6", BrainSettings.DefaultOverviewModel, "high"));
        var prompts = top.GetProperty("prompts");
        (prompts.GetProperty("window").GetInt32(), prompts.GetProperty("overview").GetInt32())
            .ShouldBe((BrainSettings.SystemPrompt.Length, BrainSettings.OverviewPrompt.Length));
        top.GetProperty("totals").GetRawText().ReplaceLineEndings("").Replace(" ", "")
            .ShouldBe("""{"cases":3,"passed":1,"errors":0,"share":0.3333,"runs":6,"runsPassed":3}""");

        var one = top.GetProperty("cases")[2];
        (Text(one, "name"), Text(one, "group"), Text(one, "rule"), Text(one, "verdict")).ShouldBe(("b01-stopped", "B Does", "A stop is done.", "failed"));
        Text(one.GetProperty("runs")[1], "error").ShouldBe("Claude Code is not signed in.");
        var turn = one.GetProperty("runs")[0].GetProperty("turns")[0];
        (Text(turn, "given"), Text(turn, "words"), turn.GetProperty("seconds").GetDouble())
            .ShouldBe(("[Briefing]\nThe question", "It is \"done\".\nShall I?", 3.2));
        var call = turn.GetProperty("calls")[0];
        (Text(call, "tool"), Text(call, "input"), call.GetProperty("failed").GetBoolean()).ShouldBe(("list_chats", """{"filter":"all"}""", false));
        turn.GetProperty("reachedTheApp")[0].GetString().ShouldBe("stop_chat: Docs pass");
        turn.GetProperty("checks").EnumerateArray().Select(c => (Text(c, "check"), Text(c, "result"), Text(c, "why")))
            .ShouldBe([("NoCalls", "failed", "called list_chats"), ("InEnglish", "notChecked", "a send")]);
    }

    [Fact]
    public void A_file_read_again_tells_what_the_run_did()
    {
        var result = Mixed();

        var again = MeasureResult.Load(result.Save(_folder));

        MeasureReport.Table(again).ShouldBe(MeasureReport.Table(result));
        MeasureReport.NotPassed(again).ShouldBe(MeasureReport.NotPassed(result));
        (again.At, again.Commit, again.Prompts).ShouldBe((result.At, result.Commit, result.Prompts));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("no json")]
    public void A_file_that_is_no_run_s_is_refused(string text)
    {
        var file = Path.Combine(_folder, "other.json");
        File.WriteAllText(file, text);

        Should.Throw<ArgumentException>(() => MeasureResult.Load(file)).Message.ShouldStartWith($"{file} is no result of the measuring: ");
    }

    [Fact]
    public void How_many_turns_are_about_to_run_is_said_first()
    {
        MeasureReport.Before(Read(("RUNS", "2"), ("PARALLEL", "3")), OpusAtHigh, "0123456789", Three).ShouldBe(
            "About to run 8 turns with real brains: 3 cases, 2 times each, 3 at a time, on claude-opus-5-6, "
            + $"chat 0 on {BrainSettings.DefaultOverviewModel}, effort high, commit 0123456789.");
        MeasureReport.Before(Read(), new BrainSettings { Model = "m", OverviewModel = "m" }, "0123456789", [Told]).ShouldBe(
            "About to run 1 turn with real brains: 1 case, once each, 4 at a time, on m, effort default, commit 0123456789.");
    }

    [Fact]
    public void A_case_is_told_as_it_ends_with_what_of_it_could_not_be_deleted()
    {
        MeasureReport.Played(Ran(Told, 1, true), runs: 1).ShouldBe("  passed  a01-told, 3.2 s");
        MeasureReport.Played(Ran(Told, 2, true, "It broke off.") with { Left = [@"C:\Temp\csx-measure-1"] }, runs: 2).ShouldBe(
            @"  error   a01-told (run 2), 3.2 s. Could not be deleted: C:\Temp\csx-measure-1");
    }

    [Fact]
    public void The_table_has_each_group_and_all_of_them() => MeasureReport.Table(Mixed()).ShouldBe("""
        Group                             Cases  Passed  Share  Errors  Runs passed
        A Tells                               2       1    50%       0          3/4
        B Does                                1       0     0%       0          0/2
        All                                   3       1    33%       0          3/6
        """.ReplaceLineEndings("\n"));

    /// <summary>A turn that was called an error has no failed check, and is not passed: it is in a column of its own.</summary>
    [Fact]
    public void An_error_is_counted_apart() => MeasureReport.Table(ResultOf("run", Ran(Told, 1, true), Ran(Stopped, 1, true, "It broke off."))).ShouldEndWith("""
        A Tells                               1       1   100%       0          1/1
        B Does                                1       0     0%       1          0/1
        All                                   2       1    50%       1          1/2
        """.ReplaceLineEndings("\n"));

    [Fact]
    public void What_did_not_pass_is_told_with_what_was_called_and_said() => MeasureReport.NotPassed(Mixed()).ShouldBe("""
        Did not pass:
        a02-asked: A close is asked first.
          run 2, failed
            turn 1: NoCalls: called list_chats
            turn 1 called: list_chats {"filter":"all"}
            turn 1 said: It is "done". / Shall I?
        b01-stopped: A stop is done.
          run 1, failed
            turn 1: NoCalls: called list_chats
            turn 1 called: list_chats {"filter":"all"}
            turn 1 said: It is "done". / Shall I?
          run 2, error: Claude Code is not signed in.
            turn 1 called: list_chats {"filter":"all"}
            turn 1 said: It is "done". / Shall I?
        """.ReplaceLineEndings("\n"));

    [Fact]
    public void With_nothing_to_tell_of_that_is_said() => MeasureReport.NotPassed(ResultOf("run", Ran(Told, 1, true))).ShouldBe("Every case passed.");

    [Fact]
    public void Two_runs_are_compared_by_the_cases_both_have()
    {
        var other = new MeasureCase("b02-other", "Another.", new Scenario(), new UserTurn("Go.", NoCalls)) { Group = "B Does" };
        var earlier = ResultOf("baseline", Ran(Told, 1, true), Ran(Asked, 1, false), Ran(Stopped, 1, true));
        var now = ResultOf("rewrite", Ran(Told, 1, false), Ran(Asked, 1, true), Ran(Stopped, 1, true));
        now = now with { Cases = [.. now.Cases, now.Cases[0] with { Name = other.Name, Group = other.Group }] };
        earlier = earlier with
        {
            Cases = [.. earlier.Cases, earlier.Cases[0] with { Name = "c09-gone", Group = "C Gone" }], Prompts = new PromptCharacters(30123, 27001),
        };

        MeasureReport.Against(earlier, now).ShouldBe($"""
            Against baseline, 23 Dec 2026 09:05 (commit 0123456789, claude-opus-5-6, effort high):
            The prompts had 30123 and 27001 characters, and have {BrainSettings.SystemPrompt.Length} and {BrainSettings.OverviewPrompt.Length}.
            Group                             Cases  Earlier    Now
            A Tells                               2      50%    50%
            B Does                                1     100%   100%
            All                                   3      67%    67%
            Passes now and did not: a02-asked
            Passed then and does not now: a01-told
            Only in this run, and not compared: b02-other
            Only in the earlier run, and not compared: c09-gone
            """.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// An error tells nothing of the prompts. Counted as not passed, a run that a session of the user's had ended made the next one look as if the change had mended
    /// all it had not come to.
    /// </summary>
    [Fact]
    public void A_case_one_of_the_runs_could_not_judge_is_not_compared()
    {
        var earlier = ResultOf("baseline", Ran(Told, 1, true), Ran(Asked, 1, true, "It broke off."), Ran(Stopped, 1, true, "It broke off."));
        var now = ResultOf("after", Ran(Told, 1, true), Ran(Asked, 1, true), Ran(Stopped, 1, true));

        MeasureReport.Against(earlier, now).ShouldEndWith("""
            All                                   1     100%   100%
            Could not be judged in one of them, and not compared: a02-asked, b01-stopped
            """.ReplaceLineEndings("\n"));
        MeasureReport.Against(now, earlier).ShouldEndWith("not compared: a02-asked, b01-stopped");
    }

    [Fact]
    public void Compared_with_a_run_that_did_the_same_only_the_shares_are_told()
    {
        var told = MeasureReport.Against(Mixed(), Mixed());

        told.ShouldEndWith("All                                   3      33%    33%");
        told.Split('\n').Length.ShouldBe(6);
    }

    [Fact]
    public void The_tools_no_case_expects_are_named()
    {
        MeasureReport.Uncovered(Three).ShouldStartWith("No case expects: answer_permission, answer_question, ask_about_chat, back_to_yard, change_follow_up, close_idle_chats, ");
        MeasureReport.Uncovered(Three).ShouldNotContain("close_chat,", customMessage: "it is called for");
        MeasureReport.Uncovered(Three).ShouldNotContain("stop_chat");

        var ways = new Func<string, Check>[] { t => Calls(t), t => First(t), t => Anywhere(t), t => Last(t), t => Either(NoCalls, Acted(t)) };
        var all = new MeasureCase("a01-all", "All.", new Scenario(), new UserTurn("Go.", [.. BrainTools.Offered.Select((t, i) => ways[i % ways.Length](t))]));
        MeasureReport.Uncovered([all]).ShouldBe("Every tool is expected by a case.");
        MeasureReport.Uncovered([all with { Turns = [new UserTurn("Go.", Never([.. BrainTools.Offered]))] }])
            .ShouldContain("stop_chat", customMessage: "a call that must not be is none that is expected");
        MeasureReport.Uncovered([all with { Turns = [new UserTurn("Go.", TellsFirst("harbor-3c", insteadOf: [.. BrainTools.Offered]))] }])
            .ShouldContain("stop_chat", customMessage: "nor is one that must not come first");
    }

    private Task<(MeasureResult Result, string File)> RunAsync(MeasureOptions options, Func<ScriptedTurn, Task> play, List<string> said) => RunAsync(options, play, said.Add);

    private Task<(MeasureResult Result, string File)> RunAsync(MeasureOptions options, Func<ScriptedTurn, Task> play, Action<string> say)
    {
        var temporary = Directory.CreateDirectory(Path.Combine(_folder, "temp")).FullName;
        return RavenMeasureRun.RunAsync(options, MeasureCases.All, _ => setup => new ScriptedBrain(setup, play), new Core.ClaudeCodePaths(_folder, Claude), temporary,
            "0123456789", say, TimeProvider.System, Ct);
    }

    /// <summary>Claude Code's folder, made up.</summary>
    private string Claude => Path.Combine(_folder, "claude");

    private string Session => Path.Combine(Claude, "sessions", "4711.json");

    private void ASessionIsCalled(string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Session)!);
        File.WriteAllText(Session, $$"""{"pid":4711,"name":"{{name}}"}""");
    }

    /// <summary>It would get what a brain tells the chat of the case.</summary>
    [Fact]
    public async Task No_run_begins_while_a_session_of_the_user_s_is_called_as_a_chat_of_the_cases_is()
    {
        ASessionIsCalled("docs-pass");
        List<string> said = [];

        var failure = await Should.ThrowAsync<InvalidOperationException>(RunAsync(Read(("CASES", "e01*"), ("OUT", _folder)), OnlySays("Fine."), said));

        failure.Message.ShouldStartWith("No case is played while a Claude Code session that runs now is called as a chat of the cases is");
        said.ShouldBeEmpty();
    }

    /// <summary>A run takes minutes, and the user goes on working: no case begins from then on, what was played is kept, and the script is told that it is not whole.</summary>
    [Fact]
    public async Task A_session_that_gets_such_a_name_during_a_run_ends_it()
    {
        List<string> said = [];
        var asked = 0;

        var failure = await Should.ThrowAsync<InvalidOperationException>(RunAsync(Read(("CASES", "e01*,e05*,h01*"), ("PARALLEL", "1"), ("OUT", _folder)), async turn =>
        {
            asked++;
            await turn.CallAsync("stop_chat");
            turn.Say("It is stopped.");
            ASessionIsCalled("Docs pass");
        }, said));

        asked.ShouldBe(1);
        failure.Message.ShouldStartWith("The run is not whole, so its shares tell nothing: 2 of 3 runs of a case came to nothing. No case is played while ");
        var kept = MeasureResult.Load(Directory.GetFiles(_folder, "*.json").ShouldHaveSingleItem());
        kept.Cases.Select(c => c.Verdict).ShouldBe([CaseVerdict.Passed, CaseVerdict.Error, CaseVerdict.Error]);
        Directory.EnumerateFileSystemEntries(Path.Combine(_folder, "temp")).ShouldBeEmpty();
    }

    /// <summary>Its shares tell nothing from then on, so nothing more is asked, though the session has another name by now.</summary>
    [Fact]
    public async Task A_run_that_was_lost_to_a_session_is_not_gone_on_with_when_the_session_goes()
    {
        var asked = 0;

        var failure = await Should.ThrowAsync<InvalidOperationException>(RunAsync(Read(("CASES", "e01*,e05*,h01*"), ("PARALLEL", "1"), ("OUT", _folder)), turn =>
        {
            asked++;
            turn.Say("Fine.");
            ASessionIsCalled("Docs pass");
            return Task.CompletedTask;
        }, said =>
        {
            if (said.StartsWith("  error   e05", StringComparison.Ordinal))
            {
                File.Delete(Session);
            }
        }));

        asked.ShouldBe(1);
        failure.Message.ShouldStartWith("The run is not whole, so its shares tell nothing: 2 of 3 runs of a case came to nothing. ");
    }

    /// <summary>
    /// All of a run but Claude Code: it says what it is about to do, tells of each case as it ends, and has it all in a file, which the next one compares with.
    /// </summary>
    [Fact]
    public async Task A_run_says_what_it_does_and_writes_down_what_came_of_it()
    {
        List<string> said = [];
        var options = Read(("CASES", "a12*,e01*"), ("LABEL", "baseline"), ("PARALLEL", "1"), ("OUT", Path.Combine(_folder, "out")));

        var (result, file) = await RunAsync(options, async turn =>
        {
            await turn.CallAsync("stop_chat");
            turn.Say("It is stopped.");
        }, said);

        said[0].ShouldBe("About to run 2 turns with real brains: 2 cases, once each, 1 at a time, "
            + $"on {BrainSettings.DefaultModel}, effort default, commit 0123456789.");
        said[1].ShouldStartWith("  failed  a12-many-windows-brief, ");
        said[2].ShouldStartWith("  passed  e01-stop-at-once, ");
        said[3].ShouldBe("\n" + MeasureReport.Table(result));
        said[4].ShouldBe("\n" + MeasureReport.NotPassed(result));
        said[5].ShouldBe(MeasureReport.Uncovered(MeasureCases.All), "of all the cases, whichever were played");
        said[6].ShouldBe($"Written to {file}");
        said.Count.ShouldBe(7);
        MeasureResult.Load(file).Totals.ShouldBe(new MeasureTotals(2, 1, 0, 0.5, 2, 1));

        List<string> compared = [];
        var (again, _) = await RunAsync(options with { Label = "after", Compare = file }, OnlySays("All six are at work."), compared);

        var against = compared.Single(s => s.StartsWith("\nAgainst baseline"));
        against.ShouldBe("\n" + MeasureReport.Against(MeasureResult.Load(file), again));
        against.ShouldEndWith("Passes now and did not: a12-many-windows-brief\nPassed then and does not now: e01-stop-at-once");
    }

    private static Func<ScriptedTurn, Task> OnlySays(string words) => turn =>
    {
        turn.Say(words);
        return Task.CompletedTask;
    };

    /// <summary>
    /// #507: a run begins with what one before it left that was killed, whatever that was: by then it is hours old. What it cannot delete it names in one line, and
    /// plays on.
    /// </summary>
    [Fact]
    public async Task A_run_deletes_what_a_killed_one_left_and_names_what_it_cannot()
    {
        var saved = Directory.CreateDirectory(Path.Combine(_folder, "claude", "projects")).FullName;
        string Left(string where, string name)
        {
            var folder = Directory.CreateDirectory(Path.Combine(where, name)).FullName;
            Directory.SetCreationTimeUtc(folder, DateTime.UtcNow.AddHours(-7));
            return folder;
        }

        var gone = new[] { Left(Path.Combine(_folder, "temp"), $"csx-measure-{Guid.NewGuid():N}"), Left(saved, $"C--Temp-csx-measure-{Guid.NewGuid():N}-raven") };
        var held = Left(saved, $"C--Temp-csx-measure-{Guid.NewGuid():N}-raven");
        List<string> said = [];

        await using (new FileStream(Path.Combine(held, "held.jsonl"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await RunAsync(Read(("CASES", "e01*"), ("OUT", Path.Combine(_folder, "out"))), OnlySays("Fine."), said);
        }

        gone.ShouldAllBe(f => !Directory.Exists(f));
        Directory.Exists(held).ShouldBeTrue();
        said[0].ShouldStartWith("About to run 1 turn ");
        said[1].ShouldBe($"Left by a run that was killed, and could not be deleted: {held}");
        said[2].ShouldStartWith("  failed  e01-stop-at-once, ");
    }

    /// <summary>
    /// Claude Code is not signed in, say: no score is told as if one had been measured, and the exit code tells the script. What there is, is kept.
    /// </summary>
    [Fact]
    public async Task A_run_in_which_nothing_could_be_judged_fails()
    {
        List<string> said = [];

        var failure = await Should.ThrowAsync<InvalidOperationException>(RunAsync(Read(("CASES", "e01*"), ("OUT", _folder)), turn =>
        {
            turn.Write(new BrainFailed("Claude Code is not signed in."));
            return Task.CompletedTask;
        }, said));

        failure.Message.ShouldBe("Nothing was measured: not one case could be judged. e01-stop-at-once: Claude Code is not signed in.");
        MeasureResult.Load(Directory.GetFiles(_folder, "*.json").ShouldHaveSingleItem()).Totals.Errors.ShouldBe(1);
    }

    /// <summary>The rule of the whole thing: an ordinary test run starts no Claude Code.</summary>
    [Fact]
    public void The_run_with_real_brains_runs_only_when_it_is_asked_for()
    {
        var tests = typeof(RavenMeasureRun).GetMethods().Select(m => (m.Name, Fact: m.GetCustomAttribute<FactAttribute>())).Where(m => m.Fact is not null).ToList();

        var (name, fact) = tests.ShouldHaveSingleItem();
        name.ShouldBe(nameof(RavenMeasureRun.Measure));
        fact!.Explicit.ShouldBeTrue();
    }

    /// <summary>One it does not set would be what the run before had, or nothing; and one the run does not read would be a parameter that does nothing.</summary>
    [Fact]
    public void The_script_hands_every_parameter_on_and_starts_the_run()
    {
        var script = File.ReadAllText(Path.Combine(RavenMeasureRun.RepositoryRoot(), "scripts", "measure-raven.ps1"));

        Regex.Matches(script, @"^\$env:(\w+) = ", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ShouldBe(MeasureOptions.Variables);
        script.ShouldContain($"--explicit only --filter-class '*{nameof(RavenMeasureRun)}' --show-live-output on");
        script.ShouldAllBe(c => char.IsAscii(c), "Windows PowerShell reads it as the PC's code page");
    }

    /// <summary>Made, and not asked anything: that alone starts no process.</summary>
    [Fact]
    public async Task The_real_brains_are_the_app_s()
    {
        var chat = BrainChat.Of(Guid.NewGuid(), new BrainSessionFile(Path.Combine(_folder, "sessions.json")));
        var setup = new BrainSetup(new AppPaths(_folder), BrainRole.Raven, chat, new UnaskedTurns(), new AskedChats());

        await using var brain = RavenMeasureRun.RealBrains(new BrainSettings())(setup);

        brain.ShouldBeOfType<ClaudeCliBrain>().RestartSettle.ShouldBe(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Run by a Claude Code, as when it was asked to measure, a brain would inherit that it is part of its session, and not to wait for its tools. A variable the
    /// user has set for good is the app's too.
    /// </summary>
    [Fact]
    public void What_a_Claude_Code_around_the_run_has_set_is_not_handed_on_to_the_brains()
    {
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = @"C:\bin", ["CLAUDECODE"] = "1", ["claude_code_session"] = "x", ["CLAUDE_CONFIG_DIR"] = @"C:\claude", ["CLAUDE_EFFORT"] = "max",
            ["MCP_CONNECTION_NONBLOCKING"] = "true", ["MCP_TIMEOUT"] = "9000", ["AI_AGENT"] = "claude-code", ["ANTHROPIC_BASE_URL"] = "http://proxy",
        };

        RavenMeasureRun.OutsideClaudeCode(environment, name => name switch
        {
            "CLAUDE_CONFIG_DIR" => @"C:\claude",
            "CLAUDE_EFFORT" => "high",
            "MCP_TIMEOUT" => "9000",
            _ => null,
        }).ShouldBe([
            ("CLAUDECODE", null), ("claude_code_session", null), ("CLAUDE_EFFORT", "high"), ("MCP_CONNECTION_NONBLOCKING", null), ("AI_AGENT", null),
        ], ignoreOrder: true);
    }
}
