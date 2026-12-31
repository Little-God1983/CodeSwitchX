using System.IO;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#540: the longer something waits, the more ways Raven takes: voice, a notification on the screen, the phone.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private FakePhone? _phone;
    private readonly List<ScreenSign?> _signs = [];

    private sealed class FakePhone : IPhone
    {
        public List<(string To, string Text)> Sent { get; } = [];

        public string? Fails { get; set; }

        /// <summary>While set, a message is on its way.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task<string?> SendAsync(Uri address, string text, CancellationToken ct)
        {
            Sent.Add((address.AbsoluteUri, text));
            await (Gate?.Task.WaitAsync(ct) ?? Task.CompletedTask);
            return Fails;
        }
    }

    private async Task<(RavenPanelViewModel Vm, FakeBrain Raven, ChatAsks Asks, ChatLedger Ledger)> ReachingVmAsync()
    {
        _phone = new FakePhone();
        var made = await RemindingVmAsync();
        made.Vm.PhoneAddress = "https://push.example/harbor-9f2c";
        made.Vm.SignChanged += _signs.Add;
        return made;
    }

    [WpfFact]
    public async Task The_second_reminder_is_shown_too_and_after_the_third_the_phone_is_told()
    {
        await ReachingVmAsync();

        await PassesAsync(15);
        _speech.Spoken.Count.ShouldBe(1);
        _signs.ShouldBeEmpty();

        await PassesAsync(30);
        _signs.ShouldHaveSingleItem().ShouldBe(new ScreenSign("Raven", "In Harbor, Docs pass is still waiting for your answer, for 40 minutes now.", Harbor, "docs"));
        _phone!.Sent.ShouldBeEmpty();

        await PassesAsync(60);
        _signs.Count.ShouldBe(2);
        _phone.Sent.ShouldHaveSingleItem().ShouldBe(("https://push.example/harbor-9f2c", "One thing waits for you."));

        await PassesAsync(120);
        _phone.Sent.Count.ShouldBe(1);
    }

    [WpfFact]
    public async Task The_notification_goes_with_the_answer()
    {
        await ReachingVmAsync();
        await PassesAsync(45);
        _signs.Count.ShouldBe(1);

        DocsAsks(false);
        await PassesAsync(1);

        _signs.Count.ShouldBe(2);
        _signs[1].ShouldBeNull();
    }

    [WpfTheory]
    [InlineData("on it")]
    [InlineData("snoozed")]
    [InlineData("muted")]
    [InlineData("reminders off")]
    [InlineData("turned off")]
    [InlineData("locked")]
    public async Task The_notification_goes_when_the_user_wants_no_more_of_it(string why)
    {
        var (vm, _, _, _) = await ReachingVmAsync();
        await PassesAsync(45);
        switch (why)
        {
            case "on it": await vm.SnoozeAsync(null, null); break;
            case "snoozed": await vm.SnoozeAsync(null, TimeSpan.FromHours(1)); break;
            case "muted": vm.IsMuted = true; break;
            case "reminders off": vm.Reminds = false; break;
            case "turned off": vm.ShowsSign = false; break;
            default: _pcLock!.Now(true); break;
        }

        await PassesAsync(0.5);

        _signs.Count.ShouldBe(2);
        _signs[1].ShouldBeNull();
    }

    /// <summary>The user goes without locking, and Windows locks by itself later: what came up in between they do not know of.</summary>
    [WpfFact]
    public async Task The_phone_hears_of_what_came_up_since_the_user_last_touched_the_PC()
    {
        var (_, _, asks, _) = await ReachingVmAsync();
        await PassesAsync(3);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(4);
        _pcLock!.Untouched = TimeSpan.FromMinutes(6);
        _pcLock.Now(true);

        await PassesAsync(10);

        _phone!.Sent.ShouldHaveSingleItem();
    }

    /// <summary>
    /// A chat in VS Code: its card is let go after ten minutes, which is when the phone is due, and only the Yard's row tells of the prompt then. Claude Code's own hook may have begun that row a
    /// moment before the card.
    /// </summary>
    [WpfTheory]
    [InlineData(0)]
    [InlineData(6)] // the PC locked by itself
    public async Task The_phone_hears_of_a_prompt_that_went_to_VS_Code_and_it_is_named_as_the_user_is_back(int untouched)
    {
        var (_, _, asks, _) = await ReachingVmAsync();
        DocsAsks(false);
        await PassesAsync(3);
        _pcLock!.Untouched = TimeSpan.FromMinutes(untouched);
        if (untouched == 0)
        {
            _pcLock.Now(true);
        }

        _time.Advance(TimeSpan.FromSeconds(5)); // not in step with the looks
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _ = asks.HoldAsync(PermittingIn("lamp", "p1"), CancellationToken.None);
        await PassesAsync(4);
        _pcLock.Now(true);
        await PassesAsync(60);
        _phone!.Sent.ShouldHaveSingleItem();
        var before = _speech.Spoken.Count;

        await LocksAsync(false);
        await PassesAsync(1);

        SaidFrom(before).ShouldContain("Lamp timer");
    }

    /// <summary>The same, and a build restarts the app while the card is still held.</summary>
    [WpfFact]
    public async Task After_a_restart_behind_the_lock_the_phone_hears_of_a_prompt_in_VS_Code_too()
    {
        var folder = Directory.CreateTempSubdirectory("csx-reach-").FullName;
        try
        {
            var file = new RemindersFile(Path.Combine(folder, "reminders.json"));
            var asked = _time.GetUtcNow() - TimeSpan.FromMinutes(5);
            var before = new Reminders(_time, file) { AwaySince = _time.GetUtcNow() - TimeSpan.FromHours(2) };
            before.See([new WaitingThing("lamp", asked, Lighthouse, "Lighthouse", "Lamp timer", WaitingFor.Permission, OnCard: true)]);
            await file.FlushAsync();
            _lockedAtStart = true;
            _remindersKept = file;
            await ReachingVmAsync();
            DocsAsks(false);
            _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: asked - TimeSpan.FromMilliseconds(200));

            await PassesAsync(60);

            _phone!.Sent.ShouldHaveSingleItem();
            await LocksAsync(false);
            await PassesAsync(1);
            Said().ShouldContain("Lamp timer");
            await file.FlushAsync();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A short look at the PC, and it is locked again before a sound of what waits came: nobody has heard of it.</summary>
    [WpfFact]
    public async Task What_a_second_lock_cut_off_goes_to_the_phone_too()
    {
        var (vm, _, _, _) = await ReachingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(5);
        await LocksAsync(false);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        _phone!.Sent.ShouldBeEmpty();

        await PassesAsync(10);

        _phone.Sent.ShouldHaveSingleItem();
    }

    /// <summary>A single prompt is not named but read from its card: locked again before a sound of that, nobody has heard of it either.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_single_card_a_second_lock_cut_off_goes_to_the_phone_too_and_is_told_after_it(bool runsHere)
    {
        var (_, _, asks, _) = await ReachingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _time.Advance(TimeSpan.FromSeconds(5));
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = runsHere }, CancellationToken.None);
        await PassesAsync(5);
        await LocksAsync(false);
        _speech.Gate = new TaskCompletionSource();
        var spoken = _speech.Spoken.Count;
        for (var i = 0; i < 18 && _speech.Spoken.Count == spoken; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleAsync();
        }

        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        _phone!.Sent.ShouldBeEmpty();

        await PassesAsync(60);
        _phone.Sent.ShouldHaveSingleItem();
        var before = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(1);

        SaidFrom(before).ShouldContain("Lamp timer");
    }

    /// <summary>Heard, or long ago: what the user was there for is not told to them as if they had been away.</summary>
    [WpfFact]
    public async Task A_lock_after_the_card_was_read_is_a_new_one()
    {
        var (_, _, asks, _) = await ReachingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(1);
        Said().ShouldContain("Lamp timer");

        await LocksAsync(true);
        await PassesAsync(60);

        _phone!.Sent.ShouldBeEmpty("they know of it");
    }

    /// <summary>A build restarts the app behind the lock: what came up before it, and since the lock, is told all the same.</summary>
    [WpfFact]
    public async Task After_a_restart_behind_the_lock_the_phone_hears_of_what_came_up_before_it()
    {
        var folder = Directory.CreateTempSubdirectory("csx-reach-").FullName;
        try
        {
            var file = new RemindersFile(Path.Combine(folder, "reminders.json"));
            var before = new Reminders(_time, file) { AwaySince = _time.GetUtcNow() - TimeSpan.FromHours(2) };
            before.AwaySince.ShouldNotBeNull();
            await file.FlushAsync();
            _lockedAtStart = true;
            _remindersKept = file;
            var (_, _, asks, _) = await ReachingVmAsync();
            DocsAsks(false);
            var ask = PermittingIn("lamp", "p1") with { RunsHere = true };
            _ = asks.HoldAsync(ask with { Step = ask.Step with { At = _time.GetUtcNow() - TimeSpan.FromHours(1) } }, CancellationToken.None);

            await PassesAsync(1);

            _phone!.Sent.ShouldHaveSingleItem();
            await file.FlushAsync();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [WpfFact]
    public async Task One_answered_while_its_message_is_on_its_way_does_no_harm_and_only_one_is_on_its_way()
    {
        var (_, _, asks, _) = await ReachingVmAsync();
        _pcLock!.Now(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        _phone!.Gate = new TaskCompletionSource();
        await PassesWhileHeldAsync(30);
        _phone.Sent.Count.ShouldBe(1);

        DocsAsks(false);
        _phone.Gate.SetResult();
        await PassesAsync(60);

        _phone.Sent.Count.ShouldBe(1);
    }

    /// <summary>As <see cref="PassesAsync(double)"/>, but with something held that would not come to rest.</summary>
    private async Task PassesWhileHeldAsync(int minutes)
    {
        for (var i = 0; i < minutes * 4; i++)
        {
            _time.Advance(RavenPanelViewModel.RemindersLookEvery);
            await SettleAsync();
        }
    }

    [WpfTheory]
    [InlineData("in front")]
    [InlineData("turned off")]
    public async Task No_notification_is_shown(string why)
    {
        var (vm, _, _, _) = await ReachingVmAsync();
        (vm.IsWindowActive, vm.ShowsSign) = (why == "in front", why != "turned off");

        await PassesAsync(45);

        _speech.Spoken.Count.ShouldBe(2, "Raven says it all the same");
        _signs.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Behind_the_lock_the_phone_is_told_of_what_came_up_since_and_the_user_hears_it_as_they_are_back()
    {
        var (vm, _, asks, _) = await ReachingVmAsync();
        vm.PhoneNames = true;
        vm.Shows(Lighthouse);
        vm.IsWindowActive = true; // Windows says no word of it as the lock comes over it
        _pcLock!.Now(true);
        await PassesAsync(30);
        _phone!.Sent.ShouldBeEmpty("the user knew of that question as they left");

        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(9);
        _phone.Sent.ShouldBeEmpty();
        await PassesAsync(2);
        _phone.Sent.ShouldHaveSingleItem().Text.ShouldStartWith("Two things wait for you: ");
        _phone.Sent[0].Text.ShouldContain("in Lighthouse, Lamp timer");
        await PassesAsync(120);
        _phone.Sent.Count.ShouldBe(1);
        (_speech.Spoken.Count, _signs.Count).ShouldBe((0, 0));

        vm.IsWindowActive = false;
        _pcLock.Now(false);
        await PassesAsync(1);
        Said().ShouldStartWith("Two things wait for you: ");
    }

    [WpfTheory]
    [InlineData("muted")]
    [InlineData("project muted")]
    [InlineData("reminders off")]
    [InlineData("no address")]
    [InlineData("no topic")]
    [InlineData("snoozed")]
    public async Task The_phone_is_left_alone(string why)
    {
        var (vm, _, asks, _) = await ReachingVmAsync();
        _pcLock!.Now(true);
        await PassesAsync(1);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        switch (why)
        {
            case "muted": vm.IsMuted = true; break;
            case "project muted": vm.MuteChat(1, true); vm.MuteChat(2, true); break;
            case "reminders off": vm.Reminds = false; break;
            case "no address": vm.PhoneAddress = ""; break;
            case "no topic": vm.PhoneAddress = "https://push.example/"; break;
            default: await vm.SnoozeAsync(null, TimeSpan.FromHours(5)); break;
        }

        await PassesAsync(60);

        _phone!.Sent.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task What_did_not_get_through_is_sent_again_after_ten_minutes()
    {
        await ReachingVmAsync();
        _phone!.Fails = "The server could not be reached.";
        await PassesAsync(105);
        _phone.Sent.Count.ShouldBe(1);

        _phone.Fails = null;
        await PassesAsync(10);
        _phone.Sent.Count.ShouldBe(2);

        await PassesAsync(60);
        _phone.Sent.Count.ShouldBe(2);
    }
}
