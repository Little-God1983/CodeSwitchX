using System.Collections;
using System.Runtime.CompilerServices;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// Measures what real brains do with Raven's prompts, as the code has them (#502): <c>scripts/measure-raven.ps1</c> runs it. It is a test only to be where the
/// brain, the tools and the panel's words all are. Every turn of it is one of the user's plan, so it runs only when it is asked for.
/// </summary>
public sealed class RavenMeasureRun(ITestOutputHelper output)
{
    /// <remarks>The runner puts the name before all that is said, and any other test run lists it as skipped.</remarks>
    [Fact(Explicit = true, DisplayName = "measure-raven")]
    public async Task Measure()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = RepositoryRoot();
        var options = MeasureOptions.Read(Environment.GetEnvironmentVariable, Path.Combine(repository, "artifacts", "raven-measure"));
        // First of all: where Claude Code has its folder is one of them, and the sessions that are looked at are to be those a brain finds.
        foreach (var (name, value) in OutsideClaudeCode(Environment.GetEnvironmentVariables(), Lasting))
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        // Without a tag's name; and that there are changes is said, as two states of the prompts are told apart by it.
        var commit = await GitInspector.RunGitAsync(repository, "describe --always --dirty --abbrev=10 --exclude *", ct);
        await RunAsync(options, MeasureCases.All, RealBrains, ClaudeCodePaths.Default(), Path.GetTempPath(), commit?.Trim() ?? "not known", output.WriteLine,
            TimeProvider.System, ct);
    }

    /// <summary>A brain's message goes to whatever session has the name it gives: no chat of the user's may be called as one of the cases' is.</summary>
    /// <exception cref="InvalidOperationException">One is, now.</exception>
    internal static void NoneIsReal(IReadOnlyList<MeasureCase> cases, ClaudeCodePaths claude)
    {
        if (RealSessions.Taken(cases, RealSessions.Names(claude.ClaudeDirectory)) is { Count: > 0 } taken)
        {
            throw new InvalidOperationException("No case is played while a Claude Code session that runs now is called as a chat of the cases is, and would "
                + $"get a brain's messages ({string.Join(", ", taken)}). Close it or give it another name, and run again.");
        }
    }

    /// <summary>The brain of a Raven chat, on the real Claude Code, as the app makes it (<c>App.ConfigureServices</c>).</summary>
    internal static Func<BrainSetup, IConductorBrain> RealBrains(BrainSettings settings) => setup =>
        new ClaudeCliBrain(setup.Paths, settings, NullLogger<ClaudeCliBrain>.Instance, setup.Role, setup.Chat, setup.Unasked, setup.Asked)
        {
            RestartSettle = TimeSpan.FromSeconds(1),
        };

    /// <summary>The whole of a run, but for whose brains the rig has: the run's own tests have scripted ones.</summary>
    /// <param name="brainsOf">What makes the brains that run so.</param>
    /// <param name="claude">
    /// Claude Code's folders: whose sessions run is looked at there before the run and before each case, and the cases' conversations go, with those an earlier run
    /// left that was killed (<see cref="CaseFolder.RemoveLeft"/>).
    /// </param>
    /// <param name="temporary">Where each case has its folder, and where one is deleted that such a run left.</param>
    /// <returns>The result, and the file it is in.</returns>
    /// <exception cref="InvalidOperationException">
    /// Not one case could be judged, so there is nothing the run tells; or a session of the user's is called as a chat of the cases is (<see cref="NoneIsReal"/>).
    /// </exception>
    internal static async Task<(MeasureResult Result, string File)> RunAsync(MeasureOptions options, IReadOnlyList<MeasureCase> all,
        Func<BrainSettings, Func<BrainSetup, IConductorBrain>> brainsOf, ClaudeCodePaths claude, string temporary, string commit, Action<string> say,
        TimeProvider time, CancellationToken ct)
    {
        var cases = options.Of(all);
        NoneIsReal(cases, claude);
        var earlier = options.Compare is { } file ? MeasureResult.Load(file) : null;
        var settings = options.ToSettings();
        var at = time.GetLocalNow();
        say(MeasureReport.Before(options, settings, commit, cases));
        if (CaseFolder.RemoveLeft(temporary, claude.ProjectsDirectory, time.GetUtcNow()) is { Count: > 0 } left)
        {
            say(MeasureReport.Left(left));
        }

        var brains = brainsOf(settings);
        string? met = null;
        var rig = new MeasureRig(setup =>
        {
            try
            {
                NoneIsReal(cases, claude); // once more for each case: a run takes minutes, and the user goes on working
            }
            catch (InvalidOperationException ex)
            {
                met = ex.Message;
            }

            // Once one was met the run is lost, though the session goes again: no more of the user's plan is spent on it.
            return met is null ? brains(setup) : throw new InvalidOperationException(met);
        }, time, temporary, claude.ProjectsDirectory);
        var runs = await rig.PlayAsync(cases, options.Runs, options.Parallel, run => say(MeasureReport.Played(run, options.Runs)), ct);

        var result = MeasureResult.Of(options, settings, commit, at, cases, runs);
        var written = result.Save(options.Out); // first of all: whatever goes wrong with the telling, what was asked is kept
        // Each on lines of its own, below the name the runner begins with.
        say("\n" + MeasureReport.Table(result));
        say("\n" + MeasureReport.NotPassed(result));
        if (earlier is not null)
        {
            say("\n" + MeasureReport.Against(earlier, result));
        }

        say(MeasureReport.Uncovered(all));
        say($"Written to {written}");
        if (met is not null)
        {
            throw new InvalidOperationException($"The run is not whole, so its shares tell nothing: {runs.Count(r => r.Verdict == CaseVerdict.Error)} of {runs.Count} "
                + $"runs of a case came to nothing. {met}");
        }

        return runs.Any(r => r.Verdict != CaseVerdict.Error) ? (result, written)
            : throw new InvalidOperationException($"Nothing was measured: not one case could be judged. {runs[0].Case}: {runs[0].Error}");
    }

    /// <summary>
    /// What the variables begin with that a Claude Code sets for all it starts: by some a brain would take itself for a part of its session, and by
    /// MCP_CONNECTION_NONBLOCKING begin its first turn without waiting for the Yard's tools.
    /// </summary>
    private static readonly IReadOnlyList<string> OfClaudeCode = ["CLAUDE", "MCP_", "AI_AGENT"];

    /// <summary>
    /// What to change in the environment, which the brains inherit, for a run that was started by a Claude Code (<see cref="OfClaudeCode"/>): the app, which the
    /// user starts, has none of that. A variable they have set for good stays as it is there.
    /// </summary>
    /// <param name="environment">This process's.</param>
    /// <param name="lasting">What a variable is for a program the user starts; null for none.</param>
    /// <returns>The variables that are to be another, with null for one that is to go.</returns>
    internal static IReadOnlyList<(string Name, string? Value)> OutsideClaudeCode(IDictionary environment, Func<string, string?> lasting)
    {
        var claudes = environment.Keys.Cast<string>().Where(n => OfClaudeCode.Any(o => n.StartsWith(o, StringComparison.OrdinalIgnoreCase)));
        return [.. claudes.Where(n => (string?)environment[n] != lasting(n)).Select(n => (n, lasting(n)))];
    }

    private static string? Lasting(string name) =>
        Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);

    /// <summary>Above the test's output, or above this file when the output is elsewhere.</summary>
    internal static string RepositoryRoot([CallerFilePath] string thisFile = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(thisFile)! })
        {
            for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, "CodeSwitchX.slnx")))
                {
                    return folder.FullName;
                }
            }
        }

        throw new InvalidOperationException("CodeSwitchX.slnx is neither above the test output nor above this source file.");
    }
}
