using System.IO;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#540: what of the reminders goes to the phone, and when.</summary>
public sealed class RemindersPhoneTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.Zero));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "csx-phone-" + Guid.NewGuid().ToString("N"));
    private readonly RemindersFile _file;
    private Reminders _reminders;

    public RemindersPhoneTests()
    {
        _file = new RemindersFile(Path.Combine(_folder, "reminders.json"));
        _reminders = new Reminders(_time, _file);
    }

    public async ValueTask DisposeAsync()
    {
        await _file.FlushAsync();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private WaitingThing Thing(string chat) => new(chat, _time.GetUtcNow(), null, "Harbor", chat, WaitingFor.Answer);

    /// <summary>The minutes at which the phone gets something, looked at every minute and sent at once, with what it names; what is due is told aloud too while the PC is not locked.</summary>
    private List<(int Minute, string Named)> Run(int minutes, IReadOnlyList<WaitingThing> waiting, DateTimeOffset? lockedAt = null)
    {
        List<(int, string)> sent = [];
        for (var minute = 0; minute <= minutes; minute++)
        {
            _reminders.See(waiting);
            if (lockedAt is null && _reminders.Due(_ => true) is { Count: > 0 } due)
            {
                _reminders.Told(due);
            }

            if (_reminders.ForPhone(_ => true, lockedAt) is { Count: > 0 } forPhone)
            {
                sent.Add((minute, string.Join("+", forPhone.Select(d => d.SessionId))));
                _reminders.Phoned(forPhone);
            }

            _time.Advance(TimeSpan.FromMinutes(1));
        }

        return sent;
    }

    [Fact]
    public void It_goes_there_once_after_the_third_reminder() => Run(400, [Thing("lamp")]).ShouldBe([(100, "lamp")]);

    /// <summary>A prompt's card goes to VS Code, and the Yard's row says since when it waits by another hook's time.</summary>
    [Fact]
    public void The_same_prompt_told_by_the_Yard_a_moment_apart_does_not_go_again()
    {
        _time.Advance(TimeSpan.FromMinutes(1));
        var card = Thing("lamp") with { OnCard = true };
        Run(20, [card], lockedAt: card.Since).ShouldBe([(10, "lamp")]);

        Run(400, [card with { Since = card.Since - TimeSpan.FromMilliseconds(300), OnCard = false }], lockedAt: card.Since - TimeSpan.FromMinutes(1)).ShouldBeEmpty();
        Run(20, [card with { Since = _time.GetUtcNow(), OnCard = false }], lockedAt: card.Since).ShouldBe([(10, "lamp")], "it asks something else");
    }

    [Fact]
    public void A_reminder_taken_back_is_due_again_though_its_thing_was_seen_anew_a_moment_apart()
    {
        var card = Thing("lamp") with { OnCard = true };
        _reminders.See([card]);
        _time.Advance(Reminders.First);
        _reminders.Told(_reminders.Due(_ => true));
        _reminders.See([]);
        var row = card with { Since = card.Since + TimeSpan.FromMilliseconds(300) };
        _reminders.See([row]);

        _reminders.TakeBack();

        _reminders.Due(_ => true).ShouldBe([row]);
    }

    [Fact]
    public void One_message_names_all_that_waits_and_none_of_it_goes_again()
    {
        var lamp = Thing("lamp");
        Run(60, [lamp]).ShouldBeEmpty();

        Run(400, [lamp, Thing("boats")]).ShouldBe([(39, "lamp+boats")]);
    }

    [Fact]
    public void While_the_PC_is_locked_it_is_what_came_up_since_after_ten_minutes()
    {
        var before = Thing("before");
        Run(5, [before]).ShouldBeEmpty();
        var locked = _time.GetUtcNow();
        Run(240, [before], locked).ShouldBeEmpty("the user knew of it as they left");

        Run(240, [before, Thing("since")], locked).ShouldBe([(10, "before+since")]);
    }

    [Fact]
    public void What_is_snoozed_or_in_hand_or_may_not_be_told_does_not_go()
    {
        var locked = _time.GetUtcNow();
        WaitingThing[] waiting = [Thing("lamp"), Thing("boats"), Thing("docs")];
        _reminders.See(waiting);
        _time.Advance(Reminders.First);
        _reminders.ForPhone(t => t.SessionId != "docs", locked).Select(t => t.SessionId).ShouldBe(["lamp", "boats"]);
        _reminders.ForPhone(_ => false, locked).ShouldBeEmpty();

        _reminders.OnIt("lamp");
        _reminders.Snooze("boats", TimeSpan.FromHours(3));
        _reminders.ForPhone(_ => true, locked).Select(t => t.SessionId).ShouldBe(["docs"]);

        _reminders.Snooze(null, TimeSpan.FromHours(1));
        _reminders.ForPhone(_ => true, locked).ShouldBeEmpty();
    }

    /// <summary>Its chat's window is closed and opened again, or its row hidden and shown.</summary>
    [Fact]
    public void One_that_is_gone_for_a_moment_does_not_go_again()
    {
        var lamp = Thing("lamp");
        Run(20, [lamp], lamp.Since).ShouldBe([(10, "lamp")]);
        Run(1, [], lamp.Since);

        Run(240, [lamp], lamp.Since).ShouldBeEmpty();
    }

    [Fact]
    public async Task Since_when_the_user_is_away_is_known_after_a_restart()
    {
        var away = _time.GetUtcNow();
        _reminders.AwaySince = away;
        await _file.FlushAsync();
        _time.Advance(TimeSpan.FromHours(1));

        _reminders = new Reminders(_time, _file);
        _reminders.AwaySince.ShouldBe(away);
        _reminders.AwaySince = null;
        await _file.FlushAsync();
        new Reminders(_time, _file).AwaySince.ShouldBeNull();
    }

    [Fact]
    public async Task A_restart_and_a_reminder_nobody_heard_do_not_send_it_again()
    {
        var lamp = Thing("lamp");
        Run(39, [lamp]).ShouldBeEmpty();
        var locked = lamp.Since;
        _reminders.See([lamp]);
        _reminders.Told(_reminders.Due(_ => true));
        _reminders.Phoned(_reminders.ForPhone(_ => true, locked));
        _reminders.TakeBack();
        _reminders.ForPhone(_ => true, locked).ShouldBeEmpty();

        await _file.FlushAsync();
        _reminders = new Reminders(_time, _file);
        _reminders.See([lamp]);
        _time.Advance(Reminders.First);
        _reminders.ForPhone(_ => true, locked).ShouldBeEmpty();
    }
}
