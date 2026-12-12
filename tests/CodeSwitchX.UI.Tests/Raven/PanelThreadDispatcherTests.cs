namespace CodeSwitchX.UI.Tests.Raven;

public class PanelThreadDispatcherTests
{
    [Fact]
    public void Off_a_panel_thread_the_dispatcher_refuses_and_names_the_attribute_the_test_needs()
    {
        var refusal = Should.Throw<InvalidOperationException>(() => new PanelThreadDispatcher());

        refusal.Message.ShouldContain("WpfFact");
    }

    [WpfFact]
    public void A_post_on_the_panel_thread_has_run_when_Post_returns()
    {
        var ui = new PanelThreadDispatcher();
        var ran = false;
        string? state = null;

        ui.Post(() => ran = true);
        ui.Post(s => state = s, "said");

        ran.ShouldBeTrue();
        state.ShouldBe("said");
    }

    [WpfFact]
    public async Task A_post_from_another_thread_runs_on_the_panel_thread_before_Post_returns()
    {
        var ui = new PanelThreadDispatcher();
        var panelThread = Environment.CurrentManagedThreadId;
        int? ranOn = null;
        int? stateRanOn = null;
        string? state = null;
        var ranBeforeReturn = false;
        var stateRanBeforeReturn = false;
        var posterThread = 0;

        await Task.Run(() =>
        {
            posterThread = Environment.CurrentManagedThreadId;
            ui.Post(() => ranOn = Environment.CurrentManagedThreadId);
            ranBeforeReturn = ranOn is not null;
            ui.Post(s =>
            {
                state = s;
                stateRanOn = Environment.CurrentManagedThreadId;
            }, "said");
            stateRanBeforeReturn = stateRanOn is not null;
        });

        posterThread.ShouldNotBe(panelThread);
        ranBeforeReturn.ShouldBeTrue();
        ranOn.ShouldBe(panelThread);
        stateRanBeforeReturn.ShouldBeTrue();
        stateRanOn.ShouldBe(panelThread);
        state.ShouldBe("said");
    }
}
