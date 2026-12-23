using System.Text;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal enum CaseVerdict
{
    Passed,

    /// <summary>The brain answered, and a check does not hold.</summary>
    Failed,

    /// <summary>There is no answer to judge: that is no failed check, and tells nothing of the prompts.</summary>
    Error,
}

/// <summary>A turn of a case as it was played, and how it was judged.</summary>
internal sealed record TurnRun(RecordedTurn Turn, IReadOnlyList<CheckVerdict> Checks);

/// <summary>A case played once (#502).</summary>
/// <param name="Run">Which time this was, from 1.</param>
/// <param name="Error">Why it could not be judged: the brain failed or took too long, or the rig itself did not work. Null when it could.</param>
/// <param name="Turns">Those that were played; an error ends the case.</param>
/// <param name="Left">What of it could not be deleted afterwards.</param>
internal sealed record CaseRun(string Case, string Group, int Run, string? Error, IReadOnlyList<TurnRun> Turns, IReadOnlyList<string> Left)
{
    public CaseVerdict Verdict => Error is not null ? CaseVerdict.Error
        : Turns.Any(t => t.Checks.Any(c => c.Result == CheckResult.Failed)) ? CaseVerdict.Failed
        : CaseVerdict.Passed;
}

/// <summary>
/// Plays cases (#502): each with a Yard, a server of tools and a brain of its own, asked in the words the panel would ask it with, and judged by what it called
/// and said. The brain is made by whoever uses the rig: the real one for the measuring, one that goes by a script for the rig's own tests.
/// </summary>
internal sealed class MeasureRig
{
    /// <summary>How long a turn may take: some seconds is what one takes, and a brain gives a silent process up after 90.</summary>
    internal static readonly TimeSpan TurnLimit = TimeSpan.FromSeconds(120);

    /// <summary>How long a turn that is given up has to end, once its brain is gone.</summary>
    internal static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly Func<BrainSetup, IConductorBrain> _brains;
    private readonly TimeProvider _time;
    private readonly string _temporary;
    private readonly string _saved;

    /// <param name="temporary">Where each case has its folder for as long as it is played.</param>
    /// <param name="saved">Where Claude Code keeps conversations (<see cref="ClaudeCodePaths.ProjectsDirectory"/>): those of the cases are deleted there.</param>
    public MeasureRig(Func<BrainSetup, IConductorBrain> brains, TimeProvider time, string temporary, string saved)
    {
        _brains = brains;
        _time = time;
        _temporary = temporary;
        _saved = saved;
    }

    /// <summary>Plays each of the cases so many times, several at a time.</summary>
    /// <param name="ended">Told of each as it ends, one after the other.</param>
    /// <returns>By the order of the cases, and of each in the order of its runs.</returns>
    public async Task<IReadOnlyList<CaseRun>> PlayAsync(IReadOnlyList<MeasureCase> cases, int runs, int parallel, Action<CaseRun> ended, CancellationToken ct)
    {
        var played = new CaseRun[cases.Count * runs];
        var telling = new Lock();
        // All of the cases once, then all of them again: whoever watches has soon seen each of them.
        var places = from run in Enumerable.Range(0, runs) from at in Enumerable.Range(0, cases.Count) select (at, run);
        await Parallel.ForEachAsync(places, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (place, stop) =>
        {
            var one = played[(place.at * runs) + place.run] = await PlayAsync(cases[place.at], place.run + 1, stop);
            lock (telling)
            {
                ended(one);
            }
        });
        return played;
    }

    /// <summary>Plays the case once. Never throws but for cancellation; whatever happens, what it made is deleted.</summary>
    public async Task<CaseRun> PlayAsync(MeasureCase measured, int run, CancellationToken ct)
    {
        var folder = new CaseFolder(_temporary, _saved);
        List<TurnRun> turns = [];
        string? error = null;
        IReadOnlyList<string> left;
        try
        {
            await using var stage = await CaseStage.SetAsync(new AppPaths(folder.Root), measured.Yard, _time, ct);
            await using var brain = _brains(stage.Brain); // goes before the server it calls
            foreach (var turn in measured.Turns)
            {
                var taken = await TakeAsync(brain, stage, turn, ct);
                turns.Add(new TurnRun(taken, Judge.Of(turn, taken, stage.ChatIds)));
                if (taken.Failure is not null)
                {
                    error = taken.Failure;
                    break;
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            error = $"The rig did not work: {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            left = await folder.DeleteAsync(_time);
        }

        return new CaseRun(measured.Name, measured.Group, run, error, turns, left);
    }

    private async Task<RecordedTurn> TakeAsync(IConductorBrain brain, CaseStage stage, MeasureTurn turn, CancellationToken ct)
    {
        var given = stage.TextOf(turn, brain);
        var before = stage.Acts.Count;
        var began = _time.GetTimestamp();
        var listener = new Listener();
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Through the door the app takes for each: in a report's turn few of the tools act (#489).
        var taking = listener.ListenAsync(turn is ReportTurn ? brain.ReportAsync(given, over.Token) : brain.AskAsync(given, over.Token));
        var inTime = await Task.WhenAny(taking, Task.Delay(TurnLimit, _time, over.Token)) == taking;
        ct.ThrowIfCancellationRequested(); // broken off: whatever the brain makes of that, it is no answer to judge
        if (inTime)
        {
            await taking;
            await over.CancelAsync(); // the limit is not waited for any more
        }
        else
        {
            listener.GiveUp($"The turn took longer than {TurnLimit.TotalSeconds:0} seconds.");
            await over.CancelAsync();
            await brain.DisposeAsync(); // its process with it, which may not listen any more
            await Task.WhenAny(taking, Task.Delay(EndLimit, _time, CancellationToken.None));
            _ = taking.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); // told already
        }

        return listener.Heard(given, [.. stage.Acts.Skip(before)], _time.GetElapsedTime(began));
    }

    /// <summary>Writes down what a brain does in a turn. Asked for it while the turn may still go on, once it is given up.</summary>
    private sealed class Listener
    {
        private readonly Lock _gate = new();
        private readonly List<RecordedCall> _calls = [];
        private readonly Dictionary<string, int> _callOf = new(StringComparer.Ordinal);

        /// <summary>What was said, in pieces: a call ends one.</summary>
        private readonly List<StringBuilder> _said = [new()];
        private string? _failure;

        public async Task ListenAsync(IAsyncEnumerable<BrainEvent> turn)
        {
            await foreach (var e in turn)
            {
                lock (_gate)
                {
                    Take(e);
                }
            }
        }

        public void GiveUp(string why)
        {
            lock (_gate)
            {
                _failure = why;
            }
        }

        public RecordedTurn Heard(string given, IReadOnlyList<RecordedAct> acts, TimeSpan took)
        {
            lock (_gate)
            {
                var words = string.Join('\n', _said.Select(s => s.ToString().Trim()).Where(s => s.Length > 0));
                return new RecordedTurn(given, [.. _calls], acts, words, took) { Failure = _failure };
            }
        }

        private void Take(BrainEvent e)
        {
            switch (e)
            {
                case BrainText { Delta: var piece }:
                    _said[^1].Append(piece);
                    break;
                case BrainToolCall call:
                    _callOf[call.Id] = _calls.Count;
                    _calls.Add(new RecordedCall(call.Tool, call.Input));
                    _said.Add(new StringBuilder());
                    break;
                case BrainToolResult result when _callOf.TryGetValue(result.Id, out var at):
                    _calls[at] = _calls[at] with { Failed = result.Failed };
                    break;
                case BrainFailed { Reason: var reason }:
                    _failure ??= reason;
                    break;
                case BrainNotice { Warning: true, Text: var warning }:
                    // It has no tools, or its Claude Code is too old for them: what it answers all the same tells nothing of the prompts.
                    _failure ??= warning;
                    break;
            }
        }
    }
}
