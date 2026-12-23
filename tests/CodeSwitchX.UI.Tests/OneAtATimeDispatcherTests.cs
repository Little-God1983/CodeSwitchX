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
        var ran = new List<string>();
        var wasLetGo = false;
        var first = Task.Run(() => ui.Post(() =>
        {
            begun.Set();
            wasLetGo = Patience.Shared.Within(limit => goOn.Wait(limit, ct));
            ran.Add("first");
            ui.Post(() => ran.Add("made by the first"));
        }), ct);
        Patience.Shared.Within(limit => begun.Wait(limit, ct)).ShouldBeTrue("the first post runs");

        ui.Post(() => ran.Add("second")); // returns, though the first still runs

        goOn.Set();
        await Patience.Shared.WithinAsync(first);
        wasLetGo.ShouldBeTrue("the second's poster waited until the first gave up");
        ran.ShouldBe(["first", "second", "made by the first"], "in the order they were made, by the thread that was at it");
    }

    [Fact]
    public void A_post_can_tell_whether_another_waits_behind_it()
    {
        var ui = new OneAtATimeDispatcher();
        var waiting = new List<bool>();

        ui.Post(() =>
        {
            waiting.Add(ui.HasWaiting);
            var other = new Thread(() => ui.Post(() => waiting.Add(ui.HasWaiting))) { IsBackground = true };
            other.Start();
            Patience.Shared.Within(other.Join).ShouldBeTrue("its poster does not wait");
            waiting.Add(ui.HasWaiting);
        });

        waiting.ShouldBe([false, true, false], "none was made yet; the other thread's; and none behind that one");
    }

    [Fact]
    public void A_post_that_throws_does_so_at_its_poster_and_the_next_one_runs()
    {
        var ui = new OneAtATimeDispatcher();
        var ran = false;

        Should.Throw<InvalidOperationException>(() => ui.Post(() => throw new InvalidOperationException("boom")));
        ui.Post(() => ran = true);

        ran.ShouldBeTrue();
    }
}
