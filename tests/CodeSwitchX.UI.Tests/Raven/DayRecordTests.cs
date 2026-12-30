using System.IO;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#536: what gets into the record of the day, and that it is kept.</summary>
public sealed class DayRecordTests : IDisposable
{
    private static readonly Guid Harbor = Guid.NewGuid();

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly IChatLedger _ledger = Substitute.For<IChatLedger>();
    private readonly ChatAsks _asks;
    private readonly FakeDayStore _store = new();
    private readonly ListLogger<DayRecord> _log = new();
    private readonly List<DayRecord> _records = [];
    private readonly Dictionary<string, SessionSnapshot> _chats = [];

    public DayRecordTests()
    {
        _asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        _chats["docs"] = ChatNewsTests.Chat("docs", SessionState.Idle, _time.GetUtcNow()) with { WorkspaceId = Harbor, Title = "Docs pass" };
    }

    public void Dispose()
    {
        _records.ForEach(r => r.Dispose());
        _asks.Dispose();
    }

    private DayRecord Record()
    {
        var record = new DayRecord(_ledger, _asks, _store, _chats.GetValueOrDefault, _ => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string> { [Harbor] = "Harbor" }), _time, _log);
        _records.Add(record);
        return record;
    }

    private ChatLedgerEntry Entry(LedgerKind kind = LedgerKind.Finished, string? asked = "publish them", string? outcome = "the pages are online", string? ask = null) =>
        new("docs", Harbor, kind, _time.GetUtcNow(), asked, outcome, ask) { Subject = "the pages about the upload" };

    private void Tells(ChatLedgerEntry entry) => _ledger.Changed += Raise.Event<Action<ChatLedgerEntry>>(entry);

    [Fact]
    public async Task A_turn_that_is_over_is_a_line()
    {
        var record = Record();

        Tells(Entry(ask: "it asks whether to merge"));
        await record.FlushAsync();

        var line = record.Lines.ShouldHaveSingleItem();
        line.ShouldBe(new DayLine(_time.GetUtcNow(), DayLineKind.Turn, Harbor, "Harbor", "docs", "the pages are online; it asks whether to merge") { About = "the pages about the upload", Asked = "publish them" });
        _store.Saved.ShouldBe([line]);
    }

    /// <summary>The ledger tells what it has saved at every start.</summary>
    [Fact]
    public async Task The_same_turn_told_again_is_no_second_line()
    {
        var record = Record();
        var entry = Entry();

        Tells(entry);
        Tells(entry);
        await record.FlushAsync();
        record.Dispose();
        var next = Record();
        Tells(entry);
        await next.FlushAsync();

        next.Lines.Count.ShouldBe(1);
        _store.Saved.Count.ShouldBe(1);
    }

    /// <summary>#537. The ledger tells the chat's last turn again at the next start: it does not bring the day back.</summary>
    [Fact]
    public async Task A_day_the_user_deleted_is_gone_and_stays_gone()
    {
        var record = Record();
        var entry = Entry();
        Tells(entry);
        _time.Advance(TimeSpan.FromDays(1));
        Tells(Entry(outcome: "the next day's"));
        await record.FlushAsync();

        (await record.DeleteDayAsync(new DateOnly(2026, 12, 30))).ShouldBeTrue();
        Tells(entry);
        await record.FlushAsync();
        record.Lines.ShouldHaveSingleItem().Text.ShouldBe("the next day's");

        record.Dispose();
        var next = Record();
        Tells(entry);
        await next.FlushAsync();
        next.Lines.ShouldHaveSingleItem().Text.ShouldBe("the next day's");
    }

    [Fact]
    public async Task One_that_could_not_be_deleted_from_the_database_says_so()
    {
        var record = Record();
        Tells(Entry());
        await record.FlushAsync();
        _store.Failure = new IOException("locked");

        (await record.DeleteDayAsync(new DateOnly(2026, 12, 30))).ShouldBeFalse();

        record.Lines.ShouldBeEmpty();
        _log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }

    /// <summary>The ledger is made, and has told what it saved, before the record is: as at the first start with one.</summary>
    [Fact]
    public async Task What_the_ledger_has_already_is_taken_in_and_nothing_older_than_is_kept()
    {
        _ledger.Entries.Returns([Entry(), Entry(outcome: "long ago") with { SessionId = "old", At = _time.GetUtcNow().AddDays(-31) }]);

        var record = Record();
        await record.FlushAsync();

        record.Lines.ShouldHaveSingleItem().Text.ShouldBe("the pages are online");
        _store.Saved.Count.ShouldBe(1);
    }

    /// <summary>It is read again at the next start, and has the turns the ledger told meanwhile twice by then.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_start_that_could_not_read_it_no_turn_stands_there_twice(bool pruning)
    {
        var entry = Entry();
        var before = Record();
        Tells(entry);
        await before.FlushAsync();
        before.Dispose();
        (_store.PruneFailure, _store.LoadFailure) = (pruning ? new IOException("locked") : null, pruning ? null : new IOException("locked"));
        var unread = Record();
        Tells(entry);
        await unread.FlushAsync();
        unread.IsUnread.ShouldBe(!pruning);
        unread.Dispose();
        (_store.PruneFailure, _store.LoadFailure) = (null, null);

        var next = Record();
        await next.FlushAsync();

        next.Lines.Count.ShouldBe(1);
        next.IsUnread.ShouldBeFalse();
    }

    [Fact]
    public async Task A_turn_the_ledger_has_no_entry_for_is_a_line_with_what_it_was_asked()
    {
        var record = Record();

        _ledger.Passed += Raise.Event<Action<ChatLedgerEntry>>(Entry(outcome: null));
        await record.FlushAsync();

        var line = record.Lines.ShouldHaveSingleItem();
        (line.Asked, line.Text).ShouldBe(("publish them", ""));
    }

    /// <summary>The panel adds what was sent on the UI thread, and SQLite answers on its caller's.</summary>
    [Fact]
    public async Task Whoever_adds_a_line_does_not_wait_for_the_database()
    {
        var record = Record();
        await record.FlushAsync();
        using var writes = new ManualResetEventSlim();
        _store.OnAdd = () => writes.Wait(Patience.Gate);

        var adding = Task.Run(() => record.Add(new DayLine(_time.GetUtcNow(), DayLineKind.Sent, null, "Harbor", "docs", "Go.")), TestContext.Current.CancellationToken);
        await Patience.Shared.WithinAsync(adding);
        record.Lines.Count.ShouldBeLessThanOrEqualTo(1); // read without a wait too
        var isSaved = _store.Saved.Count > 0;
        writes.Set();
        await record.FlushAsync();

        isSaved.ShouldBeFalse();
        _store.Saved.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_turn_that_failed_or_was_stopped_says_so()
    {
        var record = Record();
        Tells(Entry(LedgerKind.Failed, outcome: null));
        _time.Advance(TimeSpan.FromMinutes(1));
        Tells(Entry(LedgerKind.Stopped, outcome: null));
        _time.Advance(TimeSpan.FromMinutes(1));
        Tells(Entry(LedgerKind.Failed, outcome: "the upload broke off"));

        await record.FlushAsync();

        record.Lines.Select(l => l.Text).ShouldBe(["it failed", "it was stopped", "it failed: the upload broke off"]);
    }

    [Fact]
    public async Task One_with_no_words_at_all_is_none()
    {
        var record = Record();

        Tells(Entry(asked: null, outcome: null));
        await record.FlushAsync();

        record.Lines.ShouldBeEmpty();
    }

    [Fact]
    public async Task What_the_user_answered_here_is_a_line_and_what_they_did_not_is_none()
    {
        var record = Record();
        _ = _asks.HoldAsync(Asks("q1", "Which format?"), CancellationToken.None);
        _ = _asks.HoldAsync(Asks("q2", "Which colour?"), CancellationToken.None);

        _asks.Answer("q1", ["Markdown"]).ShouldBeTrue();
        _asks.ToVsCode("q2");
        await record.FlushAsync();

        record.Lines.ShouldHaveSingleItem().ShouldBe(new DayLine(_time.GetUtcNow(), DayLineKind.Answered, Harbor, "Harbor", "docs", "Markdown") { About = "Docs pass", Asked = "Which format?" });
    }

    [Theory]
    [InlineData(true, null, "allow")]
    [InlineData(false, "Run the tests first.", "deny: Run the tests first.")]
    public async Task So_is_what_they_said_to_a_permission_prompt(bool allow, string? message, string text)
    {
        var record = Record();
        _ = _asks.HoldAsync(Asks("p1") with { Permission = new ChatPermission("Bash", "run a command", "git push", null) }, CancellationToken.None);

        _asks.Permit("p1", allow, message).ShouldBeTrue();
        await record.FlushAsync();

        var line = record.Lines.ShouldHaveSingleItem();
        (line.Text, line.Asked).ShouldBe((text, "permission to run a command: git push"));
    }

    private ChatAsk Asks(string id, params string[] questions) => new(id, new HookEvent { SessionId = "docs", EventName = "PreToolUse", At = _time.GetUtcNow() },
        [.. questions.Select(q => new ChatQuestion(q, null, [], MultiSelect: false))]);

    [Fact]
    public async Task What_is_older_than_thirty_days_goes_at_the_start()
    {
        _store.Stored.Add(new DayLine(_time.GetUtcNow().AddDays(-31), DayLineKind.Sent, Harbor, "Harbor", "docs", "Old."));
        _store.Stored.Add(new DayLine(_time.GetUtcNow().AddDays(-29), DayLineKind.Sent, Harbor, "Harbor", "docs", "Newer."));

        var record = Record();
        await record.FlushAsync();

        record.Lines.ShouldHaveSingleItem().Text.ShouldBe("Newer.");
        _store.Pruned.ShouldBe(_time.GetUtcNow() - DayRecord.KeptFor);
    }

    /// <summary>The app may run for weeks.</summary>
    [Fact]
    public async Task What_grows_old_while_the_app_runs_is_not_told_any_more()
    {
        var record = Record();
        record.Add(new DayLine(_time.GetUtcNow(), DayLineKind.Sent, Harbor, "Harbor", "docs", "Go."));
        await record.FlushAsync();

        _time.Advance(TimeSpan.FromDays(31));

        record.Lines.ShouldBeEmpty();
    }

    [Fact]
    public async Task Lines_stand_in_the_order_of_their_times()
    {
        var record = Record();
        DayLine At(int minute) => new(_time.GetUtcNow().AddMinutes(minute), DayLineKind.Decided, null, "", null, $"{minute}");
        record.Add(At(5));
        record.Add(At(1)); // a talk is noted later than what was done meanwhile
        await record.FlushAsync();

        record.Lines.Select(l => l.Text).ShouldBe(["1", "5"]);
    }

    [Fact]
    public async Task A_database_that_fails_leaves_the_record_of_this_run()
    {
        _store.Failure = new InvalidOperationException("disk full");
        var record = Record();

        Tells(Entry());
        await record.FlushAsync();

        record.Lines.Count.ShouldBe(1);
        _log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }
}

/// <summary>A record store in memory.</summary>
internal sealed class FakeDayStore : IDayRecordStore
{
    /// <summary>What it holds, from before the start and since.</summary>
    public List<DayLine> Stored { get; } = [];

    public List<DayLine> Saved { get; } = [];

    public DateTimeOffset? Pruned { get; private set; }

    public Exception? Failure { get; set; }

    public Exception? LoadFailure { get; set; }

    /// <summary>What happens as a line is written, on the thread that writes it.</summary>
    public Action? OnAdd { get; set; }

    public Exception? PruneFailure { get; set; }

    public Task<IReadOnlyList<DayLine>> LoadAsync(CancellationToken ct = default) => (Failure ?? LoadFailure) is { } ex ? Task.FromException<IReadOnlyList<DayLine>>(ex) : Task.FromResult<IReadOnlyList<DayLine>>([.. Stored]);

    public Task AddAsync(DayLine line, CancellationToken ct = default)
    {
        if (Failure is { } ex)
        {
            return Task.FromException(ex);
        }

        OnAdd?.Invoke();
        Stored.Add(line);
        Saved.Add(line);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        Stored.RemoveAll(l => l.At >= from && l.At < to && l.Kind != DayLineKind.Deleted);
        return Failure is { } ex ? Task.FromException(ex) : Task.CompletedTask;
    }

    public Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default)
    {
        Pruned = olderThan;
        Stored.RemoveAll(l => l.At < olderThan);
        return (Failure ?? PruneFailure) is { } ex ? Task.FromException(ex) : Task.CompletedTask;
    }
}
