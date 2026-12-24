using System.Globalization;
using System.Text;
using CodeSwitchX.Conductor;
using CodeSwitchX.UI.Settings;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What a run of the measuring says on the console (#502).</summary>
internal static class MeasureReport
{
    private const string All = "All";

    /// <summary>How no effort is called, as Settings has it: Claude Code's own.</summary>
    public const string NoEffort = SettingsViewModel.ClaudeDefault;

    /// <summary>Said before anything is asked: each turn is one of the user's plan.</summary>
    public static string Before(MeasureOptions options, BrainSettings settings, string commit, IReadOnlyList<MeasureCase> cases)
    {
        var turns = Count(cases.Sum(c => c.Turns.Count) * options.Runs, "turn");
        var often = options.Runs == 1 ? "once" : $"{options.Runs} times";
        var model = settings.OverviewModel == settings.Model ? settings.Model : $"{settings.Model}, chat 0 on {settings.OverviewModel}";
        return $"About to run {turns} with real brains: {Count(cases.Count, "case")}, {often} each, {options.Parallel} at a time, on {model}, "
            + $"effort {settings.Effort ?? NoEffort}, commit {commit}.";
    }

    /// <summary>What a run left that was killed, and this one could not delete (<see cref="CaseFolder.RemoveLeft"/>).</summary>
    public static string Left(IReadOnlyList<string> folders) => $"Left by a run that was killed, and could not be deleted: {string.Join(", ", folders)}";

    /// <summary>A case has been played: one line, as it ends.</summary>
    public static string Played(CaseRun run, int runs) => $"  {Word(run.Verdict),-6}  {run.Case}{(runs > 1 ? $" (run {run.Run})" : "")}, "
        + $"{run.Turns.Sum(t => t.Turn.Took.TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture)} s"
        + (run.Left.Count > 0 ? $". Could not be deleted: {string.Join(", ", run.Left)}" : "");

    /// <summary>How many passed, by group and in all; of the runs too, as a case that passes twice in three is not one that always does.</summary>
    public static string Table(MeasureResult result)
    {
        var text = new StringBuilder($"{"Group",-32}{"Cases",7}{"Passed",8}{"Share",7}{"Errors",8}{"Runs passed",13}\n");
        foreach (var (name, totals) in ByGroup(result.Cases))
        {
            text.Append($"{name,-32}{totals.Cases,7}{totals.Passed,8}{Percent(totals),7}{totals.Errors,8}{$"{totals.RunsPassed}/{totals.Runs}",13}\n");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Every case that did not pass, with what its runs did that did not: the checks that do not hold, and what was called and said.</summary>
    public static string NotPassed(MeasureResult result)
    {
        var text = new StringBuilder();
        foreach (var one in result.Cases.Where(c => c.Verdict != CaseVerdict.Passed))
        {
            text.Append($"{one.Name}: {one.Rule}\n");
            foreach (var run in one.Runs.Where(r => r.Verdict != CaseVerdict.Passed))
            {
                text.Append($"  run {run.Run}, {Word(run.Verdict)}{(run.Error is null ? "" : $": {run.Error}")}\n");
                foreach (var (at, turn) in run.Turns.Index())
                {
                    foreach (var check in turn.Checks.Where(c => c.Result == CheckResult.Failed))
                    {
                        text.Append($"    turn {at + 1}: {check.Check}: {check.Why}\n");
                    }

                    text.Append($"    turn {at + 1} called: {(turn.Calls.Count == 0 ? "nothing" : string.Join("; ", turn.Calls))}\n");
                    text.Append($"    turn {at + 1} said: {(turn.Words.Length == 0 ? "nothing" : turn.Words.ReplaceLineEndings(" / "))}\n");
                }
            }
        }

        return text.Length == 0 ? "Every case passed." : "Did not pass:\n" + text.ToString().TrimEnd();
    }

    /// <summary>
    /// The shares of an earlier run beside those of this one, of the cases both have and could judge: a share of other cases is no better and no worse, and an
    /// error tells nothing of the prompts. A run that was broken off by a session of the user's is full of them. Then the cases that pass in one of them only.
    /// </summary>
    public static string Against(MeasureResult earlier, MeasureResult now)
    {
        var (before, after) = (earlier.Cases.ToDictionary(c => c.Name), now.Cases.ToDictionary(c => c.Name));
        var both = now.Cases.Select(c => c.Name).Where(c => before.ContainsKey(c) && !new[] { before[c], after[c] }.Any(r => r.Verdict == CaseVerdict.Error)).ToList();
        var when = earlier.At.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        var text = new StringBuilder($"Against {earlier.Label}, {when} (commit {earlier.Commit}, {earlier.Model}, effort {earlier.Effort}):\n"
            + $"The prompts had {earlier.Prompts.Window} and {earlier.Prompts.Overview} characters, and have {now.Prompts.Window} and {now.Prompts.Overview}.\n"
            + $"{"Group",-32}{"Cases",7}{"Earlier",9}{"Now",7}\n");
        var then = both.ConvertAll(c => before[c] with { Group = after[c].Group }); // by this run's groups: a case may have moved since
        foreach (var ((name, totals), (_, its)) in ByGroup(both.ConvertAll(c => after[c])).Zip(ByGroup(then)))
        {
            text.Append($"{name,-32}{totals.Cases,7}{Percent(its),9}{Percent(totals),7}\n");
        }

        bool Passed(CaseResult result) => result.Verdict == CaseVerdict.Passed;
        Append("Passes now and did not", both.Where(c => Passed(after[c]) && !Passed(before[c])));
        Append("Passed then and does not now", both.Where(c => !Passed(after[c]) && Passed(before[c])));
        Append("Could not be judged in one of them, and not compared", after.Keys.Intersect(before.Keys).Except(both));
        Append("Only in this run, and not compared", after.Keys.Except(before.Keys));
        Append("Only in the earlier run, and not compared", before.Keys.Except(after.Keys));
        return text.ToString().TrimEnd();

        void Append(string what, IEnumerable<string> cases)
        {
            var names = cases.ToList();
            if (names.Count > 0)
            {
                text.Append($"{what}: {string.Join(", ", names)}\n");
            }
        }
    }

    /// <summary>The tools of the app that no case expects to be called: what a brain does with them no case tells.</summary>
    public static string Uncovered(IReadOnlyList<MeasureCase> cases)
    {
        var checks = cases.SelectMany(c => c.Turns).SelectMany(t => t.Checks).SelectMany(c => c.Of.Prepend(c));
        var expected = checks.Where(c => c.Kind is CheckKind.Calls or CheckKind.First or CheckKind.Anywhere or CheckKind.Last or CheckKind.Acted)
            .SelectMany(c => c.Tools).ToHashSet(StringComparer.Ordinal);
        var uncovered = BrainTools.Offered.Where(t => !expected.Contains(t)).Order(StringComparer.Ordinal).ToList();
        return uncovered.Count == 0 ? "Every tool is expected by a case." : $"No case expects: {string.Join(", ", uncovered)}.";
    }

    /// <summary>The groups in their order, and all of them.</summary>
    private static IEnumerable<(string Name, MeasureTotals Totals)> ByGroup(IReadOnlyList<CaseResult> cases) =>
        cases.GroupBy(c => c.Group).Select(g => (g.Key, MeasureTotals.Of([.. g]))).Append((All, MeasureTotals.Of(cases)));

    private static string Percent(MeasureTotals totals) => $"{(totals.Share * 100).ToString("0", CultureInfo.InvariantCulture)}%";

    private static string Word(CaseVerdict verdict) => verdict.ToString().ToLowerInvariant();

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
