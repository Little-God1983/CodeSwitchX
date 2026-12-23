using System.Globalization;
using System.IO.Enumeration;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// What a run of the measuring is asked for (#502). A test takes no arguments, so <c>scripts/measure-raven.ps1</c> hands each of its parameters on in an
/// environment variable. What cannot be meant is refused before a brain is asked anything.
/// </summary>
internal sealed record MeasureOptions
{
    /// <summary>What the names of the variables begin with.</summary>
    private const string Prefix = "RAVEN_MEASURE_";

    /// <summary>The names of the variables; blank or not there, each is its default.</summary>
    public static readonly IReadOnlyList<string> Variables =
        [.. new[] { "CASES", "RUNS", "PARALLEL", "MODEL", "EFFORT", "LABEL", "COMPARE", "OUT" }.Select(v => Prefix + v)];

    /// <summary>Wildcards for the names of the cases: "a01*", "c*".</summary>
    public IReadOnlyList<string> Cases { get; init; } = ["*"];

    /// <summary>How often each case is played.</summary>
    public int Runs { get; init; } = 1;

    /// <summary>How many are played at a time, each with a Claude Code of its own.</summary>
    public int Parallel { get; init; } = 4;

    /// <summary>The model of all the brains; null for the app's defaults, a window's chat's and chat 0's.</summary>
    public string? Model { get; init; }

    /// <summary>The effort they think at; null for the app's default.</summary>
    public string? Effort { get; init; }

    /// <summary>What the run is called, in its file and by its name.</summary>
    public string Label { get; init; } = "run";

    /// <summary>The file of an earlier run to compare with; null for none.</summary>
    public string? Compare { get; init; }

    /// <summary>The folder of the result files.</summary>
    public required string Out { get; init; }

    /// <param name="variable">The value of an environment variable; null for one that is not set.</param>
    /// <param name="defaultOut"><see cref="Out"/> when no variable says it.</param>
    /// <exception cref="ArgumentException">A value cannot be meant; the message says which, and what it may be.</exception>
    public static MeasureOptions Read(Func<string, string?> variable, string defaultOut)
    {
        string? Value(string name) => variable(Prefix + name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        int Count(string name, int otherwise) => Value(name) is not { } text ? otherwise
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count
            : throw new ArgumentException($"{Prefix}{name} is a whole number from 1 on, not '{text}'.");

        var effort = Value("EFFORT");
        if (effort is not null && ChatModels.ResolveEffort(effort) is null)
        {
            throw new ArgumentException($"{Prefix}EFFORT is one of {string.Join(", ", ChatModels.EffortLevels)}, not '{effort}'.");
        }

        var compare = Value("COMPARE");
        if (compare is not null && !File.Exists(compare))
        {
            throw new ArgumentException($"{Prefix}COMPARE names no file: '{compare}'.");
        }

        return new MeasureOptions
        {
            Cases = Value("CASES") is { } cases ? cases.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : ["*"],
            Runs = Count("RUNS", 1),
            Parallel = Count("PARALLEL", 4),
            Model = Value("MODEL"),
            Effort = effort,
            Label = Value("LABEL") ?? "run",
            Compare = compare,
            Out = Value("OUT") ?? defaultOut,
        };
    }

    /// <summary>The cases that are asked for, in the order they are written.</summary>
    /// <exception cref="ArgumentException">One of the wildcards fits none: a run without the cases that were meant tells something else.</exception>
    public IReadOnlyList<MeasureCase> Of(IReadOnlyList<MeasureCase> all)
    {
        if (Cases.FirstOrDefault(w => !all.Any(c => Fits(w, c))) is { } none)
        {
            throw new ArgumentException($"No case is called like '{none}'. There are: {string.Join(", ", all.Select(c => c.Name))}.");
        }

        return [.. all.Where(c => Cases.Any(w => Fits(w, c)))];
    }

    private static bool Fits(string wildcard, MeasureCase measured) => FileSystemName.MatchesSimpleExpression(wildcard, measured.Name);

    /// <summary>How the brains run: as the app's do, but for what is asked for.</summary>
    public BrainSettings ToSettings() => new() { Model = Model ?? "", OverviewModel = Model ?? "", Effort = Effort };
}
