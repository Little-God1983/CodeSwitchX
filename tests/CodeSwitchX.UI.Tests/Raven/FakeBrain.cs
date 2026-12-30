using System.Runtime.CompilerServices;
using CodeSwitchX.Conductor;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>A brain that answers each question with <see cref="Answer"/>, at once, or once <see cref="Gate"/> opens.</summary>
internal sealed class FakeBrain : IConductorBrain
{
    /// <summary>What it was asked, with a question or with a report (<see cref="Reported"/>), in order.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>Of each question what the user said, without what the panel puts in front of it (what is on screen, the briefing, news).</summary>
    public IReadOnlyList<string> Words => [.. Asked.Select(WordsOf)];

    private static string WordsOf(string question) => question[(question.LastIndexOf("]\n", StringComparison.Ordinal) is var end and >= 0 ? end + 2 : 0)..];

    /// <summary>Those of <see cref="Asked"/> it was asked with a report of the app's, no word of the user's (#489).</summary>
    public List<string> Reported { get; } = [];

    public int WarmUps => Volatile.Read(ref _warmUps);

    /// <summary>What it says to a question, by the user's words of it (<see cref="Words"/>); nothing by default.</summary>
    public Func<string, IEnumerable<BrainEvent>> Answer { get; set; } = _ => [];

    /// <summary>What it says to <see cref="BeginsAnew"/>: no, by default, for the tests that ask what a question looks like.</summary>
    public bool Anew { get; set; }

    public bool BeginsAnew() => Anew;

    /// <summary>While set and not completed, every answer waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async IAsyncEnumerable<BrainEvent> AskAsync(string text, [EnumeratorCancellation] CancellationToken ct)
    {
        Asked.Add(text);
        if (BeforeSent is { } before)
        {
            await before.Task.WaitAsync(ct); // cancelled here, the question never went in, as with the real one
        }

        if (FailsBeforeSent)
        {
            yield return new BrainFailed("Claude Code is not installed, so Raven cannot answer. Install it (claude.ai/code) and ask again.");
            yield break;
        }

        Sent.Add(text);
        yield return new BrainQuestionSent();
        if (Gate is { } gate)
        {
            await (IgnoresCancel ? gate.Task : gate.Task.WaitAsync(ct)); // a cancelled turn ends at once, as the real one is interrupted
        }

        var given = 0;
        foreach (var e in Answer(WordsOf(text)))
        {
            ct.ThrowIfCancellationRequested();
            if (given >= PauseAfter && Pause is { } pause)
            {
                await pause.Task.WaitAsync(ct);
            }

            given++;
            yield return e;
        }

        if (Ending is { } ending)
        {
            await ending.Task.WaitAsync(ct);
        }
    }

    /// <summary>Answered as a question is (<see cref="Answer"/>).</summary>
    public IAsyncEnumerable<BrainEvent> ReportAsync(string report, CancellationToken ct)
    {
        Reported.Add(report);
        return AskAsync(report, ct);
    }

    /// <summary>While set and not completed, a turn waits for it after its last event: Claude Code's bookkeeping before its result.</summary>
    public TaskCompletionSource? Ending { get; set; }

    /// <summary>Every turn fails before its question goes in (no Claude Code, a process that will not start).</summary>
    public bool FailsBeforeSent { get; set; }

    /// <summary>The questions that went in (<see cref="BrainQuestionSent"/>), in order.</summary>
    public List<string> Sent { get; } = [];

    /// <summary>While set and not completed, a question waits for it before it goes in (a cold start, a busy turn lock).</summary>
    public TaskCompletionSource? BeforeSent { get; set; }

    /// <summary>The gate holds a cancelled turn too: one that takes a while to end.</summary>
    public bool IgnoresCancel { get; set; }

    /// <summary>While set and not completed, an answer stops after its first <see cref="PauseAfter"/> events and waits for it.</summary>
    public TaskCompletionSource? Pause { get; set; }

    public int PauseAfter { get; set; } = 1;

    public void WarmUp() => Interlocked.Increment(ref _warmUps);

    private int _warmUps;

    public int Rests { get; private set; }

    public void Rest() => Rests++;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
