using CodeSwitchX.Tests;

namespace CodeSwitchX.Core.Tests;

/// <summary>The rule every test of a run waits by (#500). Each of these has a <see cref="Patience"/> of its own: the shared one would be short from here on.</summary>
public class PatienceTests
{
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(20);

    [Fact]
    public void Every_wait_has_the_long_limit_until_one_gives_up_and_the_short_one_from_then_on()
    {
        var patience = new Patience(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));
        var given = new List<double>();
        string? Waits(bool comes)
        {
            try
            {
                patience.Within(limit =>
                {
                    given.Add(limit.TotalSeconds);
                    return comes;
                }, "it never came");
                return null;
            }
            catch (ShouldAssertException gaveUp)
            {
                return gaveUp.Message;
            }
        }

        Waits(comes: true).ShouldBeNull();
        Waits(comes: true).ShouldBeNull();
        Waits(comes: false).ShouldBe("it never came (waited 60 s)");
        Waits(comes: true).ShouldBeNull();
        Waits(comes: false).ShouldBe("it never came (waited 10 s: a wait before it in this run had given up, so the rest are short)");

        given.ShouldBe([60, 60, 60, 10, 10]);
    }

    /// <summary>What a wait says as it gives up on something that never comes.</summary>
    private static Task<string> SaysAsItGivesUpAsync(Patience patience, string way)
    {
        var ct = TestContext.Current.CancellationToken;
        return SaysAsync(way switch
        {
            "until a condition holds" => patience.UntilAsync(() => false, "it never came"),
            "until an awaited condition holds" => patience.UntilAsync(async () => await Task.FromResult(false), "it never came"),
            "until a condition holds, on this thread" => Task.Run(() => patience.Until(() => false, () => Thread.Sleep(1), "it never came"), ct),
            "for a blocked thread" => Task.Run(() => patience.Within(_ => false, "it never came"), ct),
            "for a task" => patience.WithinAsync(new TaskCompletionSource().Task),
            "for a task's result" => patience.WithinAsync(new TaskCompletionSource<int>().Task),
            "for a task with two waits in it" => patience.WithinAsync(new TaskCompletionSource().Task, waits: 2),
            _ => throw new ArgumentOutOfRangeException(nameof(way), way, null),
        });
    }

    private static async Task<string> SaysAsync(Task wait)
    {
        try
        {
            await wait.WaitAsync(Patience.Long, TestContext.Current.CancellationToken); // by the wrong limit it would wait for an hour
            return "it did not give up";
        }
        catch (ShouldAssertException gaveUp)
        {
            return gaveUp.Message;
        }
    }

    [Theory]
    [InlineData("until a condition holds")]
    [InlineData("until an awaited condition holds")]
    [InlineData("until a condition holds, on this thread")]
    [InlineData("for a blocked thread")]
    [InlineData("for a task")]
    [InlineData("for a task's result")]
    public async Task A_wait_that_gives_up_says_how_long_it_waited_and_changes_the_limit_of_those_after_it(string way)
    {
        var patience = new Patience(longLimit: Soon, shortLimit: Never);

        (await SaysAsItGivesUpAsync(patience, way)).ShouldEndWith(" (waited 0.02 s)");

        patience.Limit.ShouldBe(Never);
    }

    [Theory]
    [InlineData("until a condition holds")]
    [InlineData("until an awaited condition holds")]
    [InlineData("until a condition holds, on this thread")]
    [InlineData("for a blocked thread")]
    [InlineData("for a task")]
    [InlineData("for a task's result")]
    public async Task A_wait_after_one_that_gave_up_has_the_short_limit_and_says_so(string way)
    {
        var patience = new Patience(longLimit: Never, shortLimit: Soon);
        await SaysAsItGivesUpAsync(patience, "for a blocked thread");

        (await SaysAsItGivesUpAsync(patience, way)).ShouldEndWith(" (waited 0.02 s: a wait before it in this run had given up, so the rest are short)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_look_that_does_not_come_back_is_given_up_as_well_also_one_that_blocks_the_thread_it_begins_on(bool blocks)
    {
        var patience = new Patience(longLimit: Soon, shortLimit: Never);
        using var goOn = new ManualResetEventSlim();
        Func<Task<bool>> look = blocks ? () => Task.FromResult(goOn.Wait(Patience.Gate)) : () => new TaskCompletionSource<bool>().Task;

        (await SaysAsync(patience.UntilAsync(look, "it never came"))).ShouldBe("it never came: the last look at it did not come back (waited 0.02 s)");

        patience.Limit.ShouldBe(Never);
        goOn.Set();
    }

    [Fact]
    public async Task A_task_with_waits_of_its_own_in_it_gives_up_after_them()
    {
        var patience = new Patience(longLimit: Soon, shortLimit: Never);

        (await SaysAsItGivesUpAsync(patience, "for a task with two waits in it")).ShouldEndWith(" (waited 0.04 s)");
    }

    /// <summary>Else a wait inside the task that gives up at the same tick would be lost, and what came in its place would say neither how long nor what for.</summary>
    [Fact]
    public async Task A_task_that_ends_just_as_its_limit_passes_has_its_own_say()
    {
        var patience = new Patience(longLimit: Soon, shortLimit: Never);

        await EndsAsTheLimitPassesAsync(patience, task => task.TrySetResult());
        var failed = await Should.ThrowAsync<InvalidOperationException>(
            () => EndsAsTheLimitPassesAsync(patience, task => task.TrySetException(new InvalidOperationException("boom"))));

        failed.Message.ShouldBe("boom");
        patience.Limit.ShouldBe(Soon, "none gave up");
    }

    /// <summary>A wait for a task that <paramref name="end"/> ends once the limit has passed, before the wait goes on.</summary>
    private static Task EndsAsTheLimitPassesAsync(Patience patience, Action<TaskCompletionSource> end)
    {
        var task = new TaskCompletionSource();
        return Task.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DoesFirst(() => end(task)));
            return patience.WithinAsync(task.Task);
        }, TestContext.Current.CancellationToken);
    }

    private sealed class DoesFirst(Action first) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            first();
            base.Post(d, state);
        }
    }

    [Fact]
    public async Task What_comes_in_time_or_fails_by_itself_leaves_the_limit_as_it_was()
    {
        var patience = new Patience(longLimit: TimeSpan.FromMinutes(1), shortLimit: Soon);
        var looks = 0;

        await patience.UntilAsync(() => ++looks == 3);
        patience.Until(() => ++looks == 5, () => { });
        patience.Within(_ => true, "it never came");
        (await patience.WithinAsync(Task.FromResult(7))).ShouldBe(7);
        var failed = await Should.ThrowAsync<TimeoutException>(() => patience.WithinAsync(Task.FromException(new TimeoutException("the app gave up"))));

        failed.Message.ShouldBe("the app gave up");
        patience.Limit.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_gate_stays_closed_for_longer_than_any_wait_lasts()
    {
        Patience.Gate.ShouldBeGreaterThan(Patience.Long);
        Patience.Long.ShouldBeGreaterThan(Patience.Short);
    }
}
