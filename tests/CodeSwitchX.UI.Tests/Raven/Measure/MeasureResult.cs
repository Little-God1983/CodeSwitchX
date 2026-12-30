using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeSwitchX.Conductor;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What a run of the measuring came to (#502), as its file has it: the tables are made from this, of a run just over as of an earlier one.</summary>
/// <param name="Commit">Of the code whose prompts were measured; with "-dirty" behind it when there were changes that are in no commit.</param>
/// <param name="Model">Of Raven's brain. A file from before #534 has the other one's beside it, chat 0's, which is not read.</param>
internal sealed record MeasureResult(string Label, DateTimeOffset At, string Commit, string Model, string Effort, PromptCharacters Prompts,
    MeasureTotals Totals, IReadOnlyList<CaseResult> Cases)
{
    /// <summary>To be read by a person too: quotes and umlauts as they are.</summary>
    private static readonly JsonSerializerOptions AsWritten = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <param name="runs">Those of the cases, as the rig gives them.</param>
    public static MeasureResult Of(MeasureOptions options, BrainSettings settings, string commit, DateTimeOffset at, IReadOnlyList<MeasureCase> cases,
        IReadOnlyList<CaseRun> runs)
    {
        var results = cases.Select(c => CaseResult.Of(c, [.. runs.Where(r => r.Case == c.Name)])).ToList();
        return new MeasureResult(options.Label, at, commit, settings.Model, settings.Effort ?? MeasureReport.NoEffort,
            new PromptCharacters(BrainSettings.SystemPrompt.Length), MeasureTotals.Of(results), results);
    }

    /// <summary>Writes it into the folder, under the time it began and its label.</summary>
    /// <returns>The file.</returns>
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var label = string.Concat(Label.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-'));
        var file = Path.Combine(folder, $"{At.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{label}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(this, AsWritten));
        return file;
    }

    /// <exception cref="ArgumentException">The file is none of a run's.</exception>
    public static MeasureResult Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<MeasureResult>(File.ReadAllText(file), AsWritten) is { Cases: not null } result ? result
                : throw new JsonException("It has no cases.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"{file} is no result of the measuring: {ex.Message}", ex);
        }
    }
}

/// <summary>How long the prompt was: a run tells what it does, and this what it costs with every question.</summary>
/// <param name="Window">Of <see cref="BrainSettings.SystemPrompt"/>; before #534 a window chat's.</param>
/// <param name="Overview">Chat 0's, before #534.</param>
internal sealed record PromptCharacters(int Window, int Overview = 0)
{
    public override string ToString() => Overview == 0 ? $"The prompt had {Window} characters" : $"The prompts had {Window} and {Overview} characters";
}

/// <param name="Errors">The cases that could not be judged: counted as not passed.</param>
/// <param name="Share">How many of the cases passed, from 0 to 1.</param>
/// <param name="Runs">How often a case was played, all cases together.</param>
internal sealed record MeasureTotals(int Cases, int Passed, int Errors, double Share, int Runs, int RunsPassed)
{
    public static MeasureTotals Of(IReadOnlyList<CaseResult> cases)
    {
        var passed = cases.Count(c => c.Verdict == CaseVerdict.Passed);
        var share = cases.Count == 0 ? 0 : Math.Round((double)passed / cases.Count, 4);
        var runs = cases.SelectMany(c => c.Runs).ToList();
        return new MeasureTotals(cases.Count, passed, cases.Count(c => c.Verdict == CaseVerdict.Error), share,
            runs.Count, runs.Count(r => r.Verdict == CaseVerdict.Passed));
    }
}

internal sealed record CaseResult(string Name, string Group, string Rule, CaseVerdict Verdict, IReadOnlyList<RunResult> Runs)
{
    /// <summary>It passes when more than half of its runs do: a brain does not answer twice alike. One that does not, and failed no check, is an error.</summary>
    public static CaseResult Of(MeasureCase measured, IReadOnlyList<CaseRun> runs)
    {
        var verdict = runs.Count(r => r.Verdict == CaseVerdict.Passed) * 2 > runs.Count ? CaseVerdict.Passed
            : runs.Any(r => r.Verdict == CaseVerdict.Failed) ? CaseVerdict.Failed
            : CaseVerdict.Error;
        return new CaseResult(measured.Name, measured.Group, measured.Rule, verdict,
            [.. runs.Select(r => new RunResult(r.Run, r.Verdict, r.Error, [.. r.Turns.Select(TurnResult.Of)]))]);
    }
}

/// <param name="Error">Why it could not be judged; null when it could.</param>
internal sealed record RunResult(int Run, CaseVerdict Verdict, string? Error, IReadOnlyList<TurnResult> Turns);

/// <param name="Given">The whole text the brain was asked with.</param>
/// <param name="ReachedTheApp">What it had the app do.</param>
internal sealed record TurnResult(string Given, IReadOnlyList<RecordedCall> Calls, IReadOnlyList<string> ReachedTheApp, string Words, double Seconds,
    IReadOnlyList<CheckVerdict> Checks)
{
    public static TurnResult Of(TurnRun run) => new(run.Turn.Given, run.Turn.Calls, [.. run.Turn.Acts.Select(a => a.ToString())], run.Turn.Words,
        Math.Round(run.Turn.Took.TotalSeconds, 1), run.Checks);
}
