using System.IO;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#536: the talk is kept over a restart, and what was decided in it goes into the record of the day once it has paused.</summary>
public sealed class RavenTalkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("csx-talk-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeBrain _noter = new() { Answer = _ => [new BrainText("nothing")] };
    private readonly FakeDayRecord _day = new();
    private readonly ListLogger<RavenTalk> _log = new();
    private readonly List<RavenTalk> _talks = [];

    public void Dispose()
    {
        _talks.ForEach(t => t.Dispose());
        Directory.Delete(_root, recursive: true);
    }

    private string FileOf => System.IO.Path.Combine(_root, "raven", "talk.json");

    private async Task<RavenTalk> TalkAsync()
    {
        var talk = new RavenTalk(FileOf, _noter, _day, _time, _log);
        _talks.Add(talk);
        await Patience.Shared.WithinAsync(talk.FlushAsync());
        return talk;
    }

    /// <summary>As long as the talk has to pause.</summary>
    private async Task QuietAsync(RavenTalk talk, TimeSpan? time = null)
    {
        _time.Advance(time ?? RavenTalk.Pause);
        await Patience.Shared.WithinAsync(talk.FlushAsync());
    }

    private void Notes(params string[] lines) => _noter.Answer = _ => [new BrainText(string.Join('\n', lines))];

    [Fact]
    public async Task Once_it_has_paused_what_was_decided_and_left_open_is_in_the_record()
    {
        Notes("decided | Harbor | The banner stays green.", "- Open | | Whether to buy a second lamp.");
        var talk = await TalkAsync();
        talk.Add("keep the banner green", "I leave it.");
        var said = _time.GetUtcNow();

        await QuietAsync(talk, RavenTalk.Pause - TimeSpan.FromSeconds(1));
        _noter.Asked.ShouldBeEmpty("it goes on");
        await QuietAsync(talk, TimeSpan.FromSeconds(1));

        _day.Lines.ShouldBe(
        [
            new DayLine(said, DayLineKind.Decided, null, "Harbor", null, "The banner stays green."),
            new DayLine(said, DayLineKind.Open, null, "", null, "Whether to buy a second lamp."),
        ]);
        _noter.Asked.ShouldHaveSingleItem().ShouldContain("User: keep the banner green\nRaven: I leave it.");
    }

    /// <summary>The PC is shut down five minutes after the last word at night, and Raven is asked something in the first minutes of the morning.</summary>
    [Fact]
    public async Task What_was_decided_last_night_stands_under_last_night()
    {
        _noter.Answer = asked => [new BrainText(asked.Contains("banner", StringComparison.Ordinal) ? "decided | Harbor | The banner stays green." : "nothing")];
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 30, 22, 45, 0, TimeSpan.Zero));
        var night = await TalkAsync();
        night.Add("keep the banner green", "I leave it.");
        await Patience.Shared.WithinAsync(night.FlushAsync());
        night.Dispose();

        _time.SetUtcNow(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.Zero));
        var morning = await TalkAsync();
        morning.Add("good morning, what's new?", "Nothing yet.");
        await QuietAsync(morning);

        _day.Lines.ShouldHaveSingleItem().At.ShouldBe(new DateTimeOffset(2026, 12, 30, 22, 45, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Of_a_day_that_was_deleted_nothing_is_kept_or_noted()
    {
        Notes("decided | Harbor | The banner stays green.");
        var talk = await TalkAsync();
        talk.Add("yesterday's word", "Yes.");
        _time.Advance(TimeSpan.FromDays(1));
        await Patience.Shared.WithinAsync(talk.FlushAsync());
        talk.Add("today's word", "Yes.");

        talk.Forget(new DateOnly(2026, 12, 30));
        talk.Dispose();
        await Patience.Shared.WithinAsync(talk.FlushAsync());

        (await TalkAsync()).Recent.ShouldHaveSingleItem().User.ShouldBe("today's word");
    }

    [Fact]
    public async Task A_word_said_meanwhile_begins_the_wait_anew()
    {
        var talk = await TalkAsync();
        talk.Add("one", "Yes.");
        await QuietAsync(talk, TimeSpan.FromMinutes(15));
        talk.Add("two", "Yes.");
        await QuietAsync(talk, TimeSpan.FromMinutes(15));
        _noter.Asked.ShouldBeEmpty();

        await QuietAsync(talk, TimeSpan.FromMinutes(5));

        _noter.Asked.ShouldHaveSingleItem().ShouldContain("User: one\nRaven: Yes.\nUser: two");
    }

    [Fact]
    public async Task What_was_noted_is_not_noted_again()
    {
        var talk = await TalkAsync();
        talk.Add("one", "Yes.");
        await QuietAsync(talk);
        await QuietAsync(talk);
        _noter.Asked.Count.ShouldBe(1);

        talk.Add("two", "Yes.");
        await QuietAsync(talk);

        _noter.Asked[^1].ShouldNotContain("one");
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("Nothing was decided in this talk, they only asked how things stand.")]
    [InlineData("decided | Harbor |")]
    [InlineData("maybe | Harbor | The banner.")]
    public async Task Words_that_are_no_line_of_it_give_none(string answer)
    {
        Notes(answer);
        var talk = await TalkAsync();
        talk.Add("how is it going?", "All well.");

        await QuietAsync(talk);

        _day.Lines.ShouldBeEmpty();
        _noter.Asked.Count.ShouldBe(1);
    }

    [Fact]
    public async Task No_more_than_six_lines_come_of_a_talk()
    {
        Notes([.. Enumerable.Range(1, 9).Select(i => $"decided | Harbor | Number {i}.")]);
        var talk = await TalkAsync();
        talk.Add("a lot", "Yes.");

        await QuietAsync(talk);

        _day.Lines.Count.ShouldBe(6);
    }

    [Fact]
    public async Task One_the_model_failed_at_is_noted_after_the_next_pause()
    {
        _noter.Answer = _ => [new BrainText("decided | Harbor | Half a l"), new BrainFailed("The limit is reached.")];
        var talk = await TalkAsync();
        talk.Add("keep the banner", "I leave it.");
        await QuietAsync(talk);
        _day.Lines.ShouldBeEmpty();

        Notes("decided | Harbor | The banner stays.");
        await QuietAsync(talk);

        _day.Lines.ShouldHaveSingleItem().Text.ShouldBe("The banner stays.");
    }

    /// <summary>What Raven told of finished work is in the record already.</summary>
    [Fact]
    public async Task A_talk_with_no_word_of_the_user_s_is_not_noted()
    {
        var talk = await TalkAsync();
        talk.Add(null, "In Harbor, the pages are online.");

        await QuietAsync(talk);

        _noter.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task After_a_restart_it_goes_on_and_what_was_not_noted_is()
    {
        var talk = await TalkAsync();
        talk.Add("keep the banner", "I leave it.");
        talk.Add(null, "The pages are online.");
        await Patience.Shared.WithinAsync(talk.FlushAsync());
        talk.Dispose();
        _time.Advance(TimeSpan.FromHours(3));

        var next = await TalkAsync();

        next.Recent.Select(e => (e.User, e.Raven)).ShouldBe([("keep the banner", "I leave it."), (null, "The pages are online.")]);
        await QuietAsync(next);
        _noter.Asked.ShouldHaveSingleItem();
        next.Dispose();
        await QuietAsync(await TalkAsync());
        _noter.Asked.Count.ShouldBe(1, "that it was noted is kept as well");
    }

    [Fact]
    public async Task The_last_ten_exchanges_are_the_recent_ones()
    {
        var talk = await TalkAsync();
        for (var i = 1; i <= 12; i++)
        {
            talk.Add($"{i}", "Yes.");
        }

        talk.Recent.Select(e => e.User).ShouldBe(["3", "4", "5", "6", "7", "8", "9", "10", "11", "12"]);
        await QuietAsync(talk);
        _noter.Asked.ShouldHaveSingleItem().ShouldContain("User: 1\n", customMessage: "it is noted whole");
    }

    /// <summary>A day of talk without a pause.</summary>
    [Fact]
    public async Task A_very_long_talk_is_noted_in_parts()
    {
        var talk = await TalkAsync();
        for (var i = 0; i < 40; i++)
        {
            talk.Add($"number {i} " + new string('x', 1500), "Yes.");
        }

        await QuietAsync(talk);

        _noter.Asked.Count.ShouldBeGreaterThan(1);
        _noter.Asked.ShouldAllBe(a => a.Length < 40_000);
        Enumerable.Range(0, 40).ShouldAllBe(i => _noter.Asked.Count(a => a.Contains($"number {i} ")) == 1);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_begins_the_talk_anew()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileOf)!);
        await File.WriteAllTextAsync(FileOf, "[{ broken", TestContext.Current.CancellationToken);

        var talk = await TalkAsync();

        talk.Recent.ShouldBeEmpty();
        _log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task The_app_that_closes_does_not_wait_for_the_model()
    {
        _noter.Gate = new TaskCompletionSource();
        var talk = await TalkAsync();
        talk.Add("keep the banner", "I leave it.");
        _time.Advance(RavenTalk.Pause);
        await Patience.Shared.UntilAsync(() => _noter.Asked.Count == 1);

        await Patience.Shared.WithinAsync(talk.SaveAsync());

        File.ReadAllText(FileOf).ShouldContain("keep the banner");
    }
}
