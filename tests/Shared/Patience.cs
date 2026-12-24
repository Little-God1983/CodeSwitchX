using System.Diagnostics;
using System.Globalization;

namespace CodeSwitchX.Tests;

/// <summary>
/// How long a test waits for what it checks before it gives up, one for all tests of the process (#500). A wait ends as soon as that is
/// there, so the limit costs a green run nothing: it only ends a test that would hang, and no busy machine is to run into it.
/// <para>So a wait has <see cref="Long"/>, until one has given up; one that begins after that has <see cref="Short"/>. A run that is
/// already red need not be exact, it has to end: one broken line of the app can leave dozens of tests waiting, one after another, for what
/// never comes, and a minute for each of them reads as a hang.</para>
/// </summary>
internal sealed class Patience(TimeSpan longLimit, TimeSpan shortLimit)
{
    public static readonly TimeSpan Long = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan Short = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a gate, which holds up the code under test until the test lets it go, stays closed when the test never does: it opens in the
    /// end, so a failed test leaves no thread behind. Twice as long as a wait, whatever <see cref="Limit"/> is now. A gate that opens while the
    /// test still waits lets code through that wrongly waited for it, and the test sees nothing of that.
    /// </summary>
    public static readonly TimeSpan Gate = 2 * Long;

    /// <summary>What the tests of this process wait with.</summary>
    public static readonly Patience Shared = new(Long, Short);

    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(5);

    private volatile bool _gaveUp;

    /// <summary>What a wait that begins now has.</summary>
    public TimeSpan Limit => _gaveUp ? shortLimit : longLimit;

    /// <summary>Until <paramref name="condition"/> holds. It is looked at where the caller runs: on the panel's thread in the panel's tests.</summary>
    public async Task UntilAsync(Func<bool> condition, string otherwise = "the condition never came true")
    {
        var limit = Limit;
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            GiveUpAfter(limit, waited, otherwise);
            await Task.Delay(BetweenLooks, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The same for a condition that is itself waited for. A look that does not come back has the limit too, from its own beginning, also one that
    /// never gets as far as its first await: so each begins on a thread of its own, and none can hold up the test.
    /// </summary>
    public async Task UntilAsync(Func<Task<bool>> condition, string otherwise = "the condition never came true")
    {
        var limit = Limit;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var look = Task.Run(condition, TestContext.Current.CancellationToken);
            await EndAsync(look, limit, $"{otherwise}: the last look at it did not come back");
            if (await look)
            {
                return;
            }

            GiveUpAfter(limit, waited, otherwise);
            await Task.Delay(BetweenLooks, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The same on a thread that must not await: it does <paramref name="meanwhile"/> between two looks.</summary>
    public void Until(Func<bool> condition, Action meanwhile, string otherwise = "the condition never came true")
    {
        var limit = Limit;
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            GiveUpAfter(limit, waited, otherwise);
            meanwhile();
        }
    }

    /// <summary>For the end of <paramref name="task"/>, whose own failure is thrown as it is.</summary>
    /// <param name="waits">How often the limit, for a task that waits by it itself: a wait within gives up first and says what never came.</param>
    public Task WithinAsync(Task task, int waits = 1) => EndAsync(task, waits * Limit, "the task did not end");

    public async Task<T> WithinAsync<T>(Task<T> task)
    {
        await WithinAsync((Task)task);
        return await task;
    }

    /// <summary>For a wait that blocks its thread (an event, a thread to join): it gets the limit and says whether what it waited for came.</summary>
    public void Within(Func<TimeSpan, bool> wait, string otherwise)
    {
        var limit = Limit;
        if (!wait(limit))
        {
            throw GivenUp(limit, otherwise);
        }
    }

    private async Task EndAsync(Task task, TimeSpan limit, string otherwise)
    {
        try
        {
            await task.WaitAsync(limit, TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            if (!task.IsCompleted)
            {
                throw GivenUp(limit, otherwise);
            }

            await task; // the timeout is its own, or it ended just as the limit passed: what became of it counts
        }
    }

    private void GiveUpAfter(TimeSpan limit, Stopwatch waited, string otherwise)
    {
        if (waited.Elapsed >= limit)
        {
            throw GivenUp(limit, otherwise);
        }
    }

    /// <summary>Every wait gives up here, and says how long it waited: among many failures of a run, one with the long limit tells what is broken.</summary>
    private ShouldAssertException GivenUp(TimeSpan limit, string otherwise)
    {
        var rest = limit < longLimit ? ": a wait before it in this run had given up, so the rest are short" : string.Empty;
        _gaveUp = true;
        return new ShouldAssertException(string.Create(CultureInfo.InvariantCulture, $"{otherwise} (waited {limit.TotalSeconds:0.##} s{rest})"));
    }
}
