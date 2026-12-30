using System.IO;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: when Raven comes back to what waits.</summary>
public sealed class RemindersTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "csx-remind-" + Guid.NewGuid().ToString("N"));

    private RemindersFile? _file;

    private RemindersFile NewFile() => _file = new RemindersFile(Path.Combine(_folder, "reminders.json"));

    public async ValueTask DisposeAsync()
    {
        await (_file?.FlushAsync() ?? Task.CompletedTask);
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private WaitingThing Thing(string chat, DateTimeOffset? since = null, bool onCard = false) =>
        new(chat, since ?? _time.GetUtcNow(), null, "Harbor", chat, WaitingFor.Answer, onCard);

    /// <summary>The minutes at which a reminder comes, looked at every minute and told at once, with what it names.</summary>
    private List<(int Minute, string Named)> Run(Reminders reminders, int minutes, Func<int, IReadOnlyList<WaitingThing>> waiting, Func<WaitingThing, bool>? may = null)
    {
        List<(int, string)> told = [];
        for (var minute = 0; minute <= minutes; minute++)
        {
            reminders.See(waiting(minute));
            if (reminders.Due(may ?? (_ => true)) is { Count: > 0 } due)
            {
                told.Add((minute, string.Join("+", due.Select(d => d.SessionId))));
                reminders.Told(due);
            }

            _time.Advance(TimeSpan.FromMinutes(1));
        }

        return told;
    }

    [Fact]
    public void It_comes_after_ten_minutes_then_after_thirty_then_once_an_hour()
    {
        var lamp = Thing("lamp");

        Run(new Reminders(_time), 230, _ => [lamp]).Select(t => t.Minute).ShouldBe([10, 40, 100, 160, 220]);
    }

    [Fact]
    public void One_reminder_names_all_that_waits_and_there_are_never_two_within_ten_minutes()
    {
        var lamp = Thing("lamp");
        var boats = Thing("boats", _time.GetUtcNow().AddMinutes(5));

        var told = Run(new Reminders(_time), 60, minute => minute < 5 ? [lamp] : [boats, lamp]);

        told[0].ShouldBe((10, "lamp+boats"));
        told.Zip(told.Skip(1), (a, b) => b.Minute - a.Minute).ShouldAllBe(gap => gap >= 10);
    }

    [Fact]
    public void What_was_answered_is_no_longer_named_and_a_new_turn_is_a_new_thing()
    {
        var lamp = Thing("lamp");
        var again = Thing("lamp", _time.GetUtcNow().AddMinutes(20));

        Run(new Reminders(_time), 35, minute => minute < 12 ? [lamp] : minute < 20 ? [] : [again]).ShouldBe([(10, "lamp"), (30, "lamp")]);
    }

    [Fact]
    public void What_may_not_be_told_now_stays_due_and_is_told_ten_minutes_after_the_last_reminder_at_the_earliest()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats"));
        var start = _time.GetUtcNow();

        var told = Run(new Reminders(_time), 25, _ => [lamp, boats], t => t.SessionId != "boats" || _time.GetUtcNow() - start >= TimeSpan.FromMinutes(12));

        told.ShouldBe([(10, "lamp"), (20, "lamp+boats")]);
    }

    [Fact]
    public void A_snooze_of_one_thing_leaves_the_others_and_ends_with_a_reminder()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats"));
        var reminders = new Reminders(_time);
        reminders.See([lamp, boats]);

        reminders.Snooze("lamp", TimeSpan.FromMinutes(60)).ShouldBeTrue();
        reminders.Snooze("nothing", TimeSpan.FromMinutes(60)).ShouldBeFalse();

        Run(reminders, 65, _ => [lamp, boats]).ShouldBe([(10, "boats"), (40, "boats"), (60, "lamp+boats")]);
    }

    [Fact]
    public void With_everything_snoozed_nothing_comes_until_it_is_over_new_or_old()
    {
        var lamp = Thing("lamp");
        var boats = Thing("boats", _time.GetUtcNow().AddMinutes(20));
        var reminders = new Reminders(_time);
        reminders.See([lamp]);

        reminders.Snooze(null, Reminders.Snoozed);
        reminders.IsSnoozed.ShouldBeTrue();

        Run(reminders, 61, minute => minute < 20 ? [lamp] : [lamp, boats]).ShouldBe([(60, "lamp+boats")]);
        reminders.IsSnoozed.ShouldBeFalse();
    }

    [Fact]
    public void What_the_user_is_on_is_left_alone_until_its_chat_has_had_another_turn()
    {
        var lamp = Thing("lamp");
        var again = Thing("lamp", _time.GetUtcNow().AddMinutes(100));
        var reminders = new Reminders(_time);
        Run(reminders, 10, _ => [lamp]).Count.ShouldBe(1);

        reminders.OnIt(null).ShouldHaveSingleItem().SessionId.ShouldBe("lamp"); // that of the last reminder

        Run(reminders, 120, minute => minute < 90 ? [lamp] : [again]).ShouldBe([(100, "lamp")]);
    }

    [Fact]
    public void Reminders_go_on_when_the_user_takes_a_snooze_back()
    {
        var lamp = Thing("lamp");
        var reminders = new Reminders(_time);
        reminders.See([lamp]);
        reminders.Snooze(null, TimeSpan.FromHours(5));

        reminders.Resume(null);

        Run(reminders, 15, _ => [lamp]).ShouldBe([(10, "lamp")]);
    }

    [Fact]
    public void As_the_user_is_back_all_that_waits_comes_at_once_and_counts_as_the_first_time()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats"));
        var reminders = new Reminders(_time);
        Run(reminders, 45, _ => [lamp, boats]).Count.ShouldBe(2);
        reminders.OnIt("boats");

        reminders.Back();

        reminders.Step([lamp]).ShouldBe(0);
        Run(reminders, 45, _ => [lamp, boats]).ShouldBe([(0, "lamp"), (10, "lamp"), (40, "lamp")]);
    }

    [Fact]
    public void A_clock_that_jumps_brings_one_reminder()
    {
        var lamp = Thing("lamp");
        var reminders = new Reminders(_time);
        reminders.See([lamp]);
        _time.Advance(TimeSpan.FromHours(9)); // the PC slept

        Run(reminders, 20, _ => [lamp]).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_restart_keeps_the_snooze_and_brings_up_nothing_old_it_did_not_have()
    {
        var file = NewFile();
        var (lamp, boats, old) = (Thing("lamp"), Thing("boats"), Thing("old"));
        var card = Thing("card", onCard: true);
        var before = new Reminders(_time, file);
        before.See([lamp, boats]);
        before.Snooze("lamp", TimeSpan.FromMinutes(60));
        await file.FlushAsync();
        _time.Advance(TimeSpan.FromMinutes(5));

        Run(new Reminders(_time, NewFile()), 56, _ => [lamp, boats, old, card])
            .ShouldBe([(10, "boats+card"), (40, "boats+card"), (55, "lamp+boats+card")]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"SnoozedUntil":null,"Things":null}""")]
    [InlineData("""{"Things":[null]}""")]
    public void A_broken_file_is_none(string text)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "reminders.json"), text);
        var lamp = Thing("lamp");

        Run(new Reminders(_time, NewFile()), 12, _ => [lamp]).ShouldBe([(10, "lamp")]);
    }
}
