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

        public Task<string?> SendAsync(Uri address, string text, CancellationToken ct)
        {
            Sent.Add((address.AbsoluteUri, text));
            return Task.FromResult(Fails);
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
