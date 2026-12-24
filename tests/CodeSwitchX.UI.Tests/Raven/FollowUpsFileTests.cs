using System.Collections;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#503: what Raven follows, in the file that outlives a restart of the app. What is made of it there: <see cref="MissionsTests"/>.</summary>
public sealed class FollowUpsFileTests : IDisposable
{
    private static readonly Guid Harbor = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Noted = new(2026, 12, 23, 14, 3, 5, 120, TimeSpan.FromHours(1));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "csx-follow-ups-" + Guid.NewGuid().ToString("N"));
    private readonly ListLogger<FollowUpsFile> _log = new();
    private readonly FollowUpsFile _file;

    public FollowUpsFileTests() => _file = new FollowUpsFile(InFile, _log);

    private string InFile => Path.Combine(_root, "raven", "follow-ups.json");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>A task given to the docs chat, asked for in Harbor's Raven chat.</summary>
    private static FollowUpRecord Record(string task = "publish the pages", FollowUpRecord? replaced = null, ChatLedgerEntry? letGo = null) =>
        new("t1", "docs", Harbor, "Docs pass", "Harbor", AskedIn: Harbor, WrittenIn: Harbor, ["have the docs published"], task, Noted, Step: 1, Aloud: true, OnlyWritten: false,
            WasWorking: true, letGo, replaced);

    /// <summary>What the next start of the app finds.</summary>
    private IReadOnlyList<FollowUpRecord> Next() => new FollowUpsFile(InFile, _log).Load();

    [Fact]
    public async Task What_is_saved_is_what_the_next_start_finds()
    {
        var letGo = new ChatLedgerEntry("docs", Harbor, LedgerKind.Failed, Noted.AddMinutes(4), "mend the header", "the upload stopped", "it asks for \"the\" key");
        var first = Record("write the pages") with { CallId = "t0", UserLines = ["schreib die Übersicht", "die \"neue\""] };
        IReadOnlyList<FollowUpRecord> followed =
        [
            Record(replaced: Record("and check them", replaced: first) with { UserLines = ["check them", "ja"], Answers = [null, "Soll ich \"alle\" prüfen?"] }, letGo: letGo),
            new(null, "render", Guid.NewGuid(), "Render [2]", "Quay", AskedIn: null, WrittenIn: Harbor, ["tell me when it is done"], Sent: null, Noted.AddHours(1), Step: 3, Aloud: false,
                OnlyWritten: true, WasWorking: false, LetGo: null, Replaced: null),
        ];

        _file.Save(followed);
        await _file.FlushAsync();

        var found = Next();
        found.Select(AsText).ShouldBe(followed.Select(AsText));
        found[0].LetGo.ShouldBe(letGo);
        found[0].Replaced!.Replaced!.UserLines.ShouldBe(["schreib die Übersicht", "die \"neue\""]);
        _log.Entries.ShouldBeEmpty();
    }

    /// <summary>All of it, with what it took the place of: a record by itself compares its lines by the list they are in.</summary>
    private static string AsText(FollowUpRecord record) => $"{record with { UserLines = null!, Replaced = null, Answers = null }} {string.Join('|', record.UserLines)}"
        + (record.Answers is { } answers ? $" in answer to {string.Join('|', answers.Select(a => a ?? "nothing"))}" : "")
        + (record.Replaced is { } replaced ? $" in place of {AsText(replaced)}" : "");

    private const string LinksThen = "Shall I have the link check run when that is done?";

    /// <summary>What the next start follows of it: the user's lines, and what they answer.</summary>
    private static IReadOnlyList<UserLine> Followed(FollowUpRecord record)
    {
        var harbor = RavenChat.Of(Harbor, 2, "Harbor");
        var missions = new Missions(new FakeTimeProvider(Noted.AddMinutes(1)));
        return missions.Restore([record], _ => harbor, _ => new FakeBrain()).ShouldHaveSingleItem().UserLines;
    }

    /// <summary>"Yes, please." is followed again with what it is a yes to (#511): it is after a restart that the brain knows nothing of that.</summary>
    [Fact]
    public async Task What_the_user_answered_is_followed_again_with_what_Raven_had_asked()
    {
        UserLine[] lines = [new("publish them"), new("Yes, please.", LinksThen)];
        var mission = new Missions.Mission("t1", "docs", Harbor, "Docs pass", "Harbor", new FakeBrain(), RavenChat.Of(Harbor, 2, "Harbor"), lines, "publish the pages", Noted, Step: 1,
            Aloud: true, WasWorking: false);
        _file.Save([mission.ToRecord()]);
        await _file.FlushAsync();

        var found = Next().ShouldHaveSingleItem();

        found.Answers.ShouldBe([null, LinksThen]);
        Followed(found).ShouldBe(lines);
        (mission with { UserLines = UserLineTests.Said("publish them", "the docs one") }).ToRecord().Answers.ShouldBeNull("no line answers anything");
    }

    /// <summary>As the version before wrote it: a stable build is updated with something followed.</summary>
    [Fact]
    public void A_file_that_knows_of_no_questions_is_read_as_it_is()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InFile)!);
        File.WriteAllText(InFile, $$"""
            [{"CallId":"t1","SessionId":"docs","WorkspaceId":"{{Harbor}}","Title":"Docs pass","Workspace":"Harbor","AskedIn":"{{Harbor}}","WrittenIn":null,
              "UserLines":["publish them","Yes, please."],"Sent":"publish the pages","NotedAt":"2026-12-23T14:03:05.12+01:00","Step":1,"Aloud":true,"OnlyWritten":false,"WasWorking":true,
              "LetGo":null,"Replaced":null}]
            """);

        var found = Next().ShouldHaveSingleItem();

        found.Answers.ShouldBeNull();
        Followed(found).ShouldBe(UserLineTests.Said("publish them", "Yes, please."));
        _log.Entries.ShouldBeEmpty();
    }

    /// <summary>Changed by hand: which question is of which line is not known then, and a wrong one would have the user say yes to what they never did.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Questions_that_do_not_fit_the_lines_are_left_out_and_the_lines_are_not(int questions)
    {
        _file.Save([Record() with { UserLines = ["publish them", "Yes, please."], Answers = [.. Enumerable.Repeat(LinksThen, questions)] }]);
        await _file.FlushAsync();

        Followed(Next().ShouldHaveSingleItem()).ShouldBe(UserLineTests.Said("publish them", "Yes, please."));
    }

    [Fact]
    public async Task With_nothing_followed_any_more_the_next_start_finds_nothing()
    {
        _file.Save([Record()]);
        _file.Save([]);
        await _file.FlushAsync();

        File.Exists(InFile).ShouldBeTrue();
        Next().ShouldBeEmpty();
    }

    [Fact]
    public void Before_anything_was_followed_there_is_no_file_and_nothing_to_say()
    {
        _file.Load().ShouldBeEmpty();

        Directory.Exists(_root).ShouldBeFalse();
        _log.Entries.ShouldBeEmpty();
        _file.FlushAsync().IsCompleted.ShouldBeTrue();
    }

    [Theory]
    [InlineData("""[{"SessionId":"docs","Title":""")]
    [InlineData("""[{"SessionId":7}]""")]
    [InlineData("""{"docs":"publish the pages"}""")]
    [InlineData("")]
    public async Task From_a_damaged_file_nothing_is_followed_and_the_log_says_so(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InFile)!);
        File.WriteAllText(InFile, text);

        _file.Load().ShouldBeEmpty();

        var said = _log.Entries.ShouldHaveSingleItem();
        (said.Level, said.Message).ShouldBe((LogLevel.Warning, $"What Raven followed before could not be read from {InFile}: it follows none of it any more"));
        _file.Save([Record()]);
        await _file.FlushAsync();
        Next().ShouldHaveSingleItem().Sent.ShouldBe("publish the pages", "it is written over with what is followed now");
    }

    /// <summary>One another program holds cannot be read either: the app starts without what is in it.</summary>
    [Fact]
    public async Task From_a_file_that_is_held_nothing_is_followed_and_the_log_says_so()
    {
        _file.Save([Record()]);
        await _file.FlushAsync();
        using (new FileStream(InFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Next().ShouldBeEmpty();
        }

        _log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        Next().ShouldHaveSingleItem();
    }

    /// <summary>A file changed by hand may lack anything. Without its chat, or what the user said for it, nothing can be followed; the rest of the file still is.</summary>
    [Fact]
    public async Task One_that_lacks_what_it_is_followed_by_is_left_out_and_the_others_are_not()
    {
        _file.Save([Record(), Record() with { SessionId = null! }, Record() with { UserLines = [] }, Record() with { UserLines = ["a", null!] }, Record() with { Title = null! },
            Record(replaced: Record() with { Workspace = null! }), null!, Record("and check the links")]);
        await _file.FlushAsync();

        Next().Select(r => r.Sent).ShouldBe(["publish the pages", "and check the links"]);
    }

    /// <summary>
    /// The UI thread saves with every change and waits for no disk, however slow it is. What is saved as the writer is at a write is written after that one: with nobody to take it up, it
    /// waited for the next change, and the app closed before one. Of several only the last is, as each has all that is followed. Who waits for the file is told once that is written.
    /// </summary>
    [Fact]
    public async Task Saving_waits_for_no_write_and_the_latest_is_written_after_it()
    {
        using var first = new SlowToWrite(Record("one"));
        using var passedOver = new SlowToWrite(Record("two"));
        _file.Save(first);
        await first.Begun.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        _file.Save(passedOver);
        _file.Save([Record("three")]);
        var written = _file.FlushAsync();
        written.IsCompleted.ShouldBeFalse("the writer is still at the first");
        first.GoOn();
        await written.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Next().ShouldHaveSingleItem().Sent.ShouldBe("three");
        passedOver.Begun.IsCompleted.ShouldBeFalse("what came after it has all of it");
        _file.FlushAsync().IsCompleted.ShouldBeTrue("nothing is left to write");
        _log.Entries.ShouldBeEmpty();
    }

    /// <summary>What is followed, and the writer that takes it up stands still at it until it may go on, as at a slow disk. By no clock: a busy machine makes no difference.</summary>
    private sealed class SlowToWrite(params FollowUpRecord[] records) : IReadOnlyList<FollowUpRecord>, IDisposable
    {
        private readonly TaskCompletionSource _begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _goesOn = new();

        /// <summary>The writer is at it.</summary>
        public Task Begun => _begun.Task;

        public int Count => records.Length;

        public FollowUpRecord this[int index] => records[index];

        public void GoOn() => _goesOn.Set();

        public IEnumerator<FollowUpRecord> GetEnumerator()
        {
            _begun.TrySetResult();
            _goesOn.Wait(TimeSpan.FromSeconds(60));
            return records.AsEnumerable().GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Dispose() => _goesOn.Dispose();
    }

    /// <summary>Nothing of it reaches whoever saves or waits; it is tried again as it changes.</summary>
    [Fact]
    public async Task A_file_that_cannot_be_written_is_said_in_the_log_and_tried_again_with_the_next_change()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "raven"), "a file where the folder is to be");

        _file.Save([Record()]);
        await _file.FlushAsync();
        _log.Entries.Select(e => e.Message).ShouldAllBe(m => m.StartsWith($"What Raven follows could not be saved to {InFile}: "));
        _log.Entries.ShouldNotBeEmpty();
        File.Delete(Path.Combine(_root, "raven"));
        _file.Save([Record("and check the links")]);
        await _file.FlushAsync();

        Next().ShouldHaveSingleItem().Sent.ShouldBe("and check the links");
    }

    /// <summary>
    /// The last change of the day could not be written, as another program held the file: what was reported is still in it. The app closes hours later, and tries once more; without that,
    /// the next start had it followed and told again.
    /// </summary>
    [Fact]
    public async Task What_could_not_be_written_is_tried_again_as_the_app_closes()
    {
        _file.Save([Record()]);
        await _file.FlushAsync();
        using (new FileStream(InFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _file.Save([]);
            await _file.FlushAsync(); // it gives up on it after half a second
            Next().ShouldHaveSingleItem();
        }

        _log.Entries.ShouldNotBeEmpty();
        await _file.FlushAsync();

        Next().ShouldBeEmpty();
        _file.FlushAsync().IsCompleted.ShouldBeTrue("nothing is left to write");
    }

    /// <summary>A write fails, and something newer was saved as the writer was at it: that is what is kept, and not what the write had. The older one has more that is followed than there is.</summary>
    [Fact]
    public async Task What_was_saved_during_a_write_that_fails_is_what_is_kept()
    {
        _file.Save([Record("one")]);
        await _file.FlushAsync();
        using var older = new SlowToWrite(Record("two"));
        using (new FileStream(InFile, FileMode.Open, FileAccess.Read, FileShare.Read)) // no write gets through while it is held
        {
            _file.Save(older);
            await older.Begun.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            _file.Save([Record("three")]);
            older.GoOn();
            await _file.FlushAsync();
        }

        _log.Entries.Count.ShouldBe(2, "each of the two was tried");
        await _file.FlushAsync();

        Next().ShouldHaveSingleItem().Sent.ShouldBe("three");
    }

    /// <summary>Each thing the user has a chat do while it is at one turn takes the place of the one before, which is kept inside it (<see cref="Missions.Note"/>).</summary>
    [Fact]
    public async Task One_that_took_the_place_of_very_many_is_saved_too()
    {
        var followed = Enumerable.Range(1, 200).Aggregate(Record("0"), (before, n) => Record($"{n}", replaced: before));

        _file.Save([followed]);
        await _file.FlushAsync();

        _log.Entries.ShouldBeEmpty();
        var depth = 0;
        for (var at = Next().ShouldHaveSingleItem(); at.Replaced is { } replaced; at = replaced)
        {
            depth++;
        }

        depth.ShouldBe(200);
    }
}
