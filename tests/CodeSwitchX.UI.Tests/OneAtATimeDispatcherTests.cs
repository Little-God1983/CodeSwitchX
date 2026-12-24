using System.Collections.Concurrent;
using CodeSwitchX.Tests;

namespace CodeSwitchX.UI.Tests;

public class OneAtATimeDispatcherTests
{
    [Fact]
    public void A_post_has_run_when_Post_returns_while_no_other_runs()
    {
        var ui = new OneAtATimeDispatcher();
        var ran = new List<string>();

        ui.Post(() =>
        {
            ran.Add("outer begins");
            ui.Post(s => ran.Add(s), "inner");
            ran.Add("outer ends");
        });

        ran.ShouldBe(["outer begins", "inner", "outer ends"], "a post made by a post runs within it");
    }

    [Fact]
    public async Task A_post_made_while_another_threads_runs_waits_its_turn_and_its_poster_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        var ui = new OneAtATimeDispatcher();
        using var begun = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var ran = new ConcurrentQueue<string>();
        var first = Task.Run(() => ui.Post(() =>
        {
            begun.Set();
            goOn.Wait(Patience.Gate, ct);
            ran.Enqueue("first");
            ui.Post(() => ran.Enqueue("made by the first"));
        }), ct);
        Patience.Shared.Within(limit => begun.Wait(limit, ct), "the first post never ran");

        PostedByAnother(ui, () => ran.Enqueue("second"));

        goOn.Set();
        await Patience.Shared.WithinAsync(first);
        await Patience.Shared.UntilAsync(() => ran.Count == 3);
        ran.ToArray().ShouldBe(["first", "second", "made by the first"], "in the order they were made");
    }

    /// <summary>A post made by a thread of its own, which has gone on once this returns.</summary>
    private static void PostedByAnother(OneAtATimeDispatcher ui, Action post)
    {
        var poster = new Thread(() => ui.Post(post)) { IsBackground = true };
        poster.Start();
        Patience.Shared.Within(poster.Join, "the poster waits for its turn");
    }

    /// <summary>In the app the UI thread runs them, and whoever posts goes on: a test must not be caught by a post of the app that never ends.</summary>
    [Fact]
    public async Task Nobody_who_posts_is_held_up_by_a_post_that_waited_behind_theirs()
    {
        var ui = new OneAtATimeDispatcher();
        using var goOn = new ManualResetEventSlim();
        var mine = 0;

        await Patience.Shared.WithinAsync(Task.Run(() => ui.Post(() =>
        {
            PostedByAnother(ui, () => goOn.Wait(Patience.Gate));
            mine = Environment.CurrentManagedThreadId;
        }), TestContext.Current.CancellationToken));

        mine.ShouldNotBe(0, "it has run when Post returns, as ever");
        goOn.Set();
    }

    [Fact]
    public async Task A_post_that_waited_and_throws_is_kept_and_the_next_one_runs()
    {
        var ui = new OneAtATimeDispatcher();
        using var ran = new ManualResetEventSlim();

        ui.Post(() =>
        {
            PostedByAnother(ui, () => throw new InvalidOperationException("boom"));
            PostedByAnother(ui, ran.Set);
        });

        await Patience.Shared.UntilAsync(() => ran.IsSet);
        Should.Throw<InvalidOperationException>(() => ui.Failure.ShouldNotBeNull().Throw()).Message.ShouldBe("boom");
    }

    [Fact]
    public async Task A_thread_can_tell_whether_a_post_runs_on_it()
    {
        var ui = new OneAtATimeDispatcher();
        var runs = new ConcurrentQueue<bool>();
        runs.Enqueue(ui.RunsHere);

        ui.Post(() =>
        {
            runs.Enqueue(ui.RunsHere);
            var beside = new Thread(() => runs.Enqueue(ui.RunsHere)) { IsBackground = true };
            beside.Start();
            Patience.Shared.Within(beside.Join, "it only asks");
            PostedByAnother(ui, () => runs.Enqueue(ui.RunsHere));
        });

        await Patience.Shared.UntilAsync(() => runs.Count == 4);
        runs.ToArray().ShouldBe([false, true, false, true], "before; in a post; on a thread beside it; in one that waited");
    }

    [Fact]
    public async Task A_post_can_tell_whether_another_waits_behind_it()
    {
        var ui = new OneAtATimeDispatcher();
        var waiting = new ConcurrentQueue<bool>();

        ui.Post(() =>
        {
            waiting.Enqueue(ui.HasWaiting);
            PostedByAnother(ui, () => waiting.Enqueue(ui.HasWaiting));
            waiting.Enqueue(ui.HasWaiting);
        });

        await Patience.Shared.UntilAsync(() => waiting.Count == 3);
        waiting.ToArray().ShouldBe([false, true, false], "none was made yet; the other thread's; and none behind that one");
    }

    /// <summary>As another thread is about to run those that waited, the dispatcher is not free: a post made then would run beside them, or before.</summary>
    [Fact]
    public async Task A_post_made_as_those_that_waited_are_handed_over_comes_after_them()
    {
        var ui = new OneAtATimeDispatcher();
        var ran = new ConcurrentQueue<string>();
        ui.Post(() => PostedByAnother(ui, () => ran.Enqueue("waited")));

        ui.Post(() => ran.Enqueue("made after it"));

        await Patience.Shared.UntilAsync(() => ran.Count == 2);
        ran.ToArray().ShouldBe(["waited", "made after it"]);
    }

    /// <summary>The dispatcher says whether a post made now would wait: by that a test knows that the turn of a post it awaited is over too.</summary>
    [Fact]
    public async Task It_is_busy_as_long_as_a_post_runs_or_one_that_waited_is_about_to()
    {
        var ui = new OneAtATimeDispatcher();
        using var goOn = new ManualResetEventSlim();
        var busy = new ConcurrentQueue<bool>();
        busy.Enqueue(ui.IsBusy);

        ui.Post(() =>
        {
            busy.Enqueue(ui.IsBusy);
            PostedByAnother(ui, () => goOn.Wait(Patience.Gate));
        });
        busy.Enqueue(ui.IsBusy);
        goOn.Set();

        await Patience.Shared.UntilAsync(() => !ui.IsBusy);
        busy.ToArray().ShouldBe([false, true, true], "before; in a post; and while the one that waited behind it has its turn");
    }

    [Fact]
    public void A_post_that_throws_does_so_at_its_poster_and_the_next_one_runs()
    {
        var ui = new OneAtATimeDispatcher();
        var ran = false;

        Should.Throw<InvalidOperationException>(() => ui.Post(() => throw new InvalidOperationException("boom")));
        ui.RunsHere.ShouldBeFalse("its turn is over");
        ui.Post(() => ran = true);

        ran.ShouldBeTrue();
    }
}
