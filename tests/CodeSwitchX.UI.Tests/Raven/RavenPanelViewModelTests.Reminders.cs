using System.IO;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: Raven comes back to what waits, until it is answered or snoozed, and is quiet while the PC is locked.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string DocsStillWait = "By the way, in Harbor, Docs pass still waits for your answer.";

    private RemindersFile? _remindersFile;
    private FakePcLock? _pcLock;
    private bool _lockedAtStart;

    /// <summary>What the app before this one has left; null for nothing.</summary>
    private RemindersFile? _remindersKept;
    private RavenPanelViewModel? _reminding;

    private sealed class FakePcLock(bool locked = false) : IPcLock
    {
        public bool IsLocked => locked;

        /// <summary>For how long nobody has touched the keyboard or the mouse.</summary>
        public TimeSpan Untouched { get; set; }

        public event Action<bool>? Changed;

        public void Now(bool locked) => Changed?.Invoke(locked);
    }

    /// <summary>As <see cref="DocsAskVmAsync"/>, with the reminders on: Harbor's chat has ended its turn on a question, and nothing was said of it.</summary>
    private async Task<(RavenPanelViewModel Vm, FakeBrain Raven, ChatAsks Asks, ChatLedger Ledger)> RemindingVmAsync(bool openMic = false, bool news = false)
    {
        // A folder that is none: the reminders are kept in memory alone.
        _remindersFile = _remindersKept ?? new RemindersFile(Path.Combine(Path.GetTempPath(), $"csx-none-{Guid.NewGuid():N}?", "reminders.json"));
        _pcLock = new FakePcLock(_lockedAtStart);
        var (vm, raven, asks, ledger) = await BriefedVmAsync(openMic: openMic, news: news);
        _reminding = vm;
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        DocsAsks(true);
        await PassesAsync(0.5);
        return (vm, raven, asks, ledger);
    }

    /// <summary>The time goes by, and what Raven does by itself is over after each look.</summary>
    private async Task PassesAsync(double minutes)
    {
        for (var left = TimeSpan.FromMinutes(minutes); left > TimeSpan.Zero; left -= RavenPanelViewModel.RemindersLookEvery)
        {
            // In two steps: the test's clock calls what is due in a step at its end, and a look in the same step as the pause before Raven speaks would begin that pause anew, each time.
            _time.Advance(TrafficWatcher.DefaultPause);
            await SettleVoiceAsync();
            _time.Advance(RavenPanelViewModel.RemindersLookEvery - TrafficWatcher.DefaultPause);
            await SettleVoiceAsync();
            await WithinAsync(_reminding?.PendingAnswers ?? Task.CompletedTask); // what it tells of may still be read on the pool: the next step would make it old
            await SettleVoiceAsync();
        }
    }

    private static List<string> Reminded(RavenPanelViewModel vm) => [.. vm.Log.Where(e => e.Kind == RavenLogKind.Raven).Select(e => e.Text)];

    [WpfFact]
    public async Task A_question_left_lying_is_told_again_after_ten_minutes_and_the_line_is_renewed()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        vm.IsOpen = false; // a folded panel does not silence Raven

        await PassesAsync(9);
        Said().ShouldBe("");

        await PassesAsync(2);
        Said().ShouldBe(DocsStillWait);

        await PassesAsync(31);
        Reminded(vm).ShouldHaveSingleItem().ShouldBe("In Harbor, Docs pass is still waiting for your answer, for 40 minutes now.");
        _speech.Spoken.Count.ShouldBe(2);
    }

    [WpfFact]
    public async Task What_has_its_answer_is_not_reminded_of()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await PassesAsync(5);

        DocsAsks(false);
        await PassesAsync(30);

        Said().ShouldBe("");
    }

    [WpfFact]
    public async Task A_card_and_a_failure_are_reminded_of_with_the_question()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        _yard.Now("crane", SessionState.Errored, since: _time.GetUtcNow());
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await SettleVoiceAsync();

        await PassesAsync(12);

        Reminded(vm)[^1].ShouldStartWith("By the way, three things still wait for you: ");
        Reminded(vm)[^1].ShouldContain("in Harbor, Docs pass, for 10 minutes");
        Reminded(vm)[^1].ShouldContain("in Quay, Crane log, which failed 10 minutes ago");
        Reminded(vm)[^1].ShouldContain("in Lighthouse, Lamp timer, for 10 minutes");
    }

    [WpfTheory]
    [InlineData("muted")]
    [InlineData("project muted")]
    [InlineData("turned off")]
    [InlineData("on screen")]
    public async Task It_keeps_quiet(string why)
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        void Quiet(bool quiet)
        {
            switch (why)
            {
                case "muted": vm.IsMuted = quiet; break;
                case "project muted": vm.MuteChat(2, quiet); break;
                case "turned off": vm.Reminds = !quiet; break;
                default:
                    vm.Shows(Harbor);
                    vm.IsWindowActive = quiet;
                    break;
            }
        }

        Quiet(true);
        await PassesAsync(60);
        Reminded(vm).ShouldBeEmpty();

        Quiet(false);
        await PassesAsync(1);
        Reminded(vm).ShouldHaveSingleItem().ShouldBe(DocsStillWait);
    }

    [WpfFact]
    public async Task While_the_PC_is_locked_Raven_is_quiet_and_tells_all_that_waits_once_the_user_is_back()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        _pcLock!.Now(true);
        await SettleVoiceAsync();
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(45);
        Said().ShouldBe("");

        _pcLock.Now(false);
        await SettleVoiceAsync();
        Said().ShouldBe("");
        await PassesAsync(1);

        Said().ShouldBe("Two things wait for you: in Harbor, Docs pass, for 45 minutes; and in Lighthouse, Lamp timer, for 45 minutes.");
        await PassesAsync(10);
        Reminded(vm).ShouldHaveSingleItem().ShouldStartWith("By the way, two things still wait for you: "); // that was the first time
    }

    [WpfFact]
    public async Task With_only_a_card_waiting_as_the_user_is_back_the_card_itself_is_read()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        DocsAsks(false);
        _pcLock!.Now(true);
        await SettleVoiceAsync();
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(20);

        _pcLock.Now(false);
        await PassesAsync(1);

        Said().ShouldStartWith("In Lighthouse, ");
        Said().ShouldNotContain("for 20 minutes");
        Reminded(vm).ShouldBeEmpty();
    }

    [WpfFact]
    public async Task What_went_to_VS_Code_while_the_PC_was_locked_is_named_once_as_the_user_is_back()
    {
        await RemindingVmAsync();
        DocsAsks(false);
        _pcLock!.Now(true);
        await SettleVoiceAsync();
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);

        _pcLock.Now(false);
        await PassesAsync(60);

        Said().ShouldBe("In Lighthouse, Lamp timer waits for your answer, for 20 minutes now.");
    }

    [WpfFact]
    public async Task The_user_on_it_hears_no_more_of_it_and_a_snooze_ends_with_a_reminder()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await PassesAsync(11);
        _speech.Spoken.Count.ShouldBe(1);

        (await vm.SnoozeAsync(null, TimeSpan.FromHours(1))).ShouldBe("No reminders for an hour.");
        await PassesAsync(59);
        _speech.Spoken.Count.ShouldBe(1);
        await PassesAsync(2);
        _speech.Spoken.Count.ShouldBe(2);

        (await vm.SnoozeAsync(null, null)).ShouldBe("Fine, no more reminders of Docs pass until something new comes of it.");
        await PassesAsync(120);
        _speech.Spoken.Count.ShouldBe(2);
    }

    [WpfFact]
    public async Task With_everything_snoozed_a_finished_chat_s_question_is_only_written_and_a_failure_is_told()
    {
        var (vm, _, _, ledger) = await RemindingVmAsync(news: true);
        await PassesAsync(1);
        await vm.SnoozeAsync(null, TimeSpan.FromHours(1));
        var before = _speech.Spoken.Count;

        await EndsWithAsync(ledger, "crane", "the log is kept | it asks whether to publish it");
        await PassesAsync(1);
        _speech.Spoken.Count.ShouldBe(before);

        Changes("lamp", SessionState.Working, SessionState.Errored);
        await PassesAsync(1);
        _speech.Spoken.Count.ShouldBeGreaterThan(before);
    }

    [WpfFact]
    public async Task Raven_knows_what_it_reminded_of()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        await PassesAsync(11);

        Type(vm, "I'm on it");
        await WithinAsync(vm.PendingAnswers);

        raven.Asked.ShouldHaveSingleItem().ShouldContain("a reminder of what waits for them: Harbor, \"Docs pass\" (chat id docs) waits for an answer");
    }
}
