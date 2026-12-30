using System.IO;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: one thing taken back from a snooze, two restarts in a row, and how long a snooze is said to be.</summary>
public sealed class RemindersAgainTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));

    private WaitingThing Thing(string chat, DateTimeOffset? since = null) => new(chat, since ?? _time.GetUtcNow(), null, "Harbor", chat, WaitingFor.Answer);

    private List<(int Minute, string Named)> Run(Reminders reminders, int minutes, params WaitingThing[] waiting)
    {
        List<(int, string)> told = [];
        for (var minute = 0; minute <= minutes; minute++)
        {
            reminders.See(waiting);
            if (reminders.Due(_ => true) is { Count: > 0 } due)
            {
                told.Add((minute, string.Join("+", due.Select(d => d.SessionId))));
                reminders.Told(due);
            }

            _time.Advance(TimeSpan.FromMinutes(1));
        }

        return told;
    }

    [Fact]
    public void Reminding_of_one_thing_again_leaves_the_rest_snoozed()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats"));
        var reminders = new Reminders(_time);
        reminders.See([lamp, boats]);
        reminders.Snooze(null, TimeSpan.FromHours(5));

        reminders.Resume("lamp");

        Run(reminders, 15, lamp, boats).ShouldBe([(10, "lamp")]);
    }

    [Fact]
    public void Reminding_of_one_thing_again_leaves_the_clocks_of_the_others()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats"));
        var reminders = new Reminders(_time);
        Run(reminders, 41, lamp, boats).Count.ShouldBe(2); // both are at the hourly step now
        reminders.Snooze("lamp", TimeSpan.FromHours(5));

        reminders.Resume("lamp");

        Run(reminders, 20, lamp, boats).ShouldNotBeEmpty(); // lamp is due in ten minutes, and names the other: that is the rule
        reminders.OnIt("lamp");
        reminders.Resume("nothing");
        Run(reminders, 15, lamp, boats).ShouldBeEmpty(); // and nothing of a chat that has none pulls the others up
    }

    [Fact]
    public async Task What_the_Yard_shows_a_moment_later_is_still_in_the_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), "csx-rv538-" + Guid.NewGuid().ToString("N"));
        RemindersFile NewFile() => new(Path.Combine(folder, "reminders.json"));
        try
        {
            var (lamp, boats) = (Thing("lamp"), Thing("boats"));
            var file = NewFile();
            var first = new Reminders(_time, file);
            first.See([lamp, boats]);
            await file.FlushAsync();
            _time.Advance(TimeSpan.FromMinutes(5));

            var again = NewFile();
            var second = new Reminders(_time, again);
            second.See([lamp]); // the Yard has not shown the boats yet as the app is closed again
            await again.FlushAsync();
            _time.Advance(TimeSpan.FromMinutes(1));

            var last = NewFile();
            var third = Run(new Reminders(_time, last), 12, lamp, boats);
            await last.FlushAsync();
            third.ShouldBe([(10, "lamp+boats")]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>What comes up later is of the snooze still.</summary>
    [Fact]
    public void Reminding_of_one_thing_again_leaves_what_comes_later_snoozed()
    {
        var (lamp, boats) = (Thing("lamp"), Thing("boats", _time.GetUtcNow().AddMinutes(1)));
        var reminders = new Reminders(_time);
        reminders.See([lamp]);
        reminders.Snooze(null, TimeSpan.FromHours(1));

        reminders.Resume("lamp").ShouldBeTrue();
        reminders.Resume("nothing").ShouldBeFalse();
        reminders.IsSnoozed.ShouldBeTrue();

        Run(reminders, 65, lamp, boats).ShouldBe([(10, "lamp"), (40, "lamp"), (60, "lamp+boats")]);
    }

    [Theory]
    [InlineData(1, "a minute")]
    [InlineData(12, "12 minutes")]
    [InlineData(60, "an hour")]
    [InlineData(75, "an hour and 15 minutes")]
    [InlineData(121, "2 hours and a minute")]
    [InlineData(150, "2 hours and 30 minutes")]
    [InlineData(24 * 60, "a day")]
    [InlineData((26 * 60) + 5, "a day, 2 hours and 5 minutes")]
    public void A_snooze_is_said_back_as_long_as_it_is(int minutes, string said) => ReminderWords.Exactly(TimeSpan.FromMinutes(minutes)).ShouldBe(said);
}
