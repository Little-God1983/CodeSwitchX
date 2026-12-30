using System.Globalization;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The record of the days (#536): every turn that ended, as the chat ledger has it, every question and prompt the user answered here, and what others add: what Raven sent
/// (<see cref="RavenPanelViewModel"/>), and what was decided in the talk (<see cref="RavenTalk"/>). The brain that acts writes nothing into it. Kept in memory and saved, for <see cref="KeptFor"/>.
/// </summary>
/// <remarks>One line after the other, in the background: nobody waits for the database. Nothing here throws, as only a line is lost with it.</remarks>
public sealed class DayRecord : IDayRecord, IDisposable
{
    /// <summary>How long a line is kept.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    private readonly IChatLedger _ledger;
    private readonly ChatAsks _asks;
    private readonly IDayRecordStore _store;
    private readonly Func<string, SessionSnapshot?> _sessionOf;
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<Guid, string>>> _projects;
    private readonly TimeProvider _time;
    private readonly ILogger<DayRecord> _logger;

    /// <summary>Cancelled when the app closes. Not disposed: it has no timer, and the work under way may still ask for its token.</summary>
    private readonly CancellationTokenSource _stop = new();

    private readonly Lock _lock = new();

    /// <summary>In the order of their times. Under the lock.</summary>
    private readonly List<DayLine> _lines = [];

    /// <summary>The days the user deleted. Under the lock.</summary>
    private readonly HashSet<DateOnly> _deleted = [];

    /// <summary>From when to when they were where they were deleted: the PC may be in another time zone since. Under the lock.</summary>
    private readonly List<(DateTimeOffset From, DateTimeOffset To)> _gone = [];

    /// <summary>What is done one after the other, the last of it. Under the lock.</summary>
    private Task _work;

    /// <summary>The projects by their ids, as they were read last. The work's alone.</summary>
    private IReadOnlyDictionary<Guid, string> _names = new Dictionary<Guid, string>();

    /// <param name="sessionOf">The engine's snapshot of a chat: what a question that was answered is about.</param>
    /// <param name="projects">The names of the projects by their ids.</param>
    public DayRecord(IChatLedger ledger, ChatAsks asks, IDayRecordStore store, Func<string, SessionSnapshot?> sessionOf,
        Func<CancellationToken, Task<IReadOnlyDictionary<Guid, string>>> projects, TimeProvider time, ILogger<DayRecord> logger)
    {
        _ledger = ledger;
        _asks = asks;
        _store = store;
        _sessionOf = sessionOf;
        _projects = projects;
        _time = time;
        _logger = logger;
        _work = Task.Run(LoadAsync); // not on the thread the app starts on: SQLite reads on its caller's
        _ledger.Changed += OnTurnEnded;
        _asks.Closed += OnAnswered;
        _ledger.Passed += OnTurnEnded;
        foreach (var entry in _ledger.Entries)
        {
            OnTurnEnded(entry); // told before anybody here listened: at the first start with a record, or one whose line was lost
        }
    }

    public IReadOnlyList<DayLine> Lines
    {
        get
        {
            var since = _time.GetUtcNow() - KeptFor;
            lock (_lock)
            {
                return [.. _lines.SkipWhile(l => l.At < since)];
            }
        }
    }

    public bool IsUnread { get; private set; }

    public void Add(DayLine line)
    {
        lock (_lock)
        {
            _work = AfterAsync(_work);
        }

        async Task AfterAsync(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // SQLite answers on its caller's thread, and this may be the UI's
            await KeepAsync(line).ConfigureAwait(false);
        }
    }

    public Task<bool> DeleteDayAsync(DateOnly day)
    {
        var zone = _time.LocalTimeZone;
        var (from, to) = (WorkDay.Start(day, zone).ToUniversalTime(), WorkDay.Start(day.AddDays(1), zone).ToUniversalTime());
        lock (_lock)
        {
            _deleted.Add(day);
            _gone.Add((from, to));
            _lines.RemoveAll(l => l.At >= from && l.At < to);
            var deleting = DeleteAsync(_work);
            _work = deleting;
            return deleting;
        }

        async Task<bool> DeleteAsync(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            try
            {
                lock (_lock)
                {
                    _lines.RemoveAll(l => l.At >= from && l.At < to); // read from the database meanwhile
                }

                await _store.DeleteAsync(from, to, _stop.Token).ConfigureAwait(false);
                // At its very end: kept for as long as the ledger may tell any turn of it. The day itself in words: the PC may be in another time zone when it is read.
                await _store.AddAsync(new DayLine(to.AddTicks(-1), DayLineKind.Deleted, null, "", null, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), _stop.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                if (!_stop.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "The record of {Day} could not be deleted: it is back after a restart of the app", day);
                }

                return false;
            }
        }
    }

    /// <summary>Completes once all that was added before is in the record, and saved or known to be unsaved. Never faults.</summary>

    public Task FlushAsync()
    {
        lock (_lock)
        {
            return _work;
        }
    }

    private void OnTurnEnded(ChatLedgerEntry entry)
    {
        if ((entry.Said is null && entry.Asked is null) || entry.At < _time.GetUtcNow() - KeptFor)
        {
            return;
        }

        var how = entry.Kind switch { LedgerKind.Failed => "it failed", LedgerKind.Stopped => "it was stopped", _ when entry.Interrupted => "the user stopped it", _ => "" };
        Add(new DayLine(entry.At, DayLineKind.Turn, entry.WorkspaceId, "", entry.SessionId, how.Length > 0 && entry.Said is { } said ? $"{how}: {said}" : entry.Said ?? how)
        {
            About = entry.Subject ?? TitleOf(entry.SessionId), Asked = entry.Asked,
        });
    }

    private void OnAnswered(ChatAskClosed closed)
    {
        if (closed.Outcome != ChatAskOutcome.Answered)
        {
            return;
        }

        var ask = closed.Ask;
        var (asked, answer) = closed.Permit is { } permit
            ? (ask.Describe(), (permit.Allow ? permit.Always is null ? "allow" : "always allow" : "deny") + (permit.Message is { Length: > 0 } message ? $": {message}" : ""))
            : (string.Join(" ", ask.Questions.Select(q => q.Text)), string.Join("; ", closed.Answers ?? []));
        Add(new DayLine(_time.GetUtcNow(), DayLineKind.Answered, _sessionOf(ask.SessionId)?.WorkspaceId, "", ask.SessionId, answer)
        {
            About = _ledger.Of(ask.SessionId)?.Subject ?? TitleOf(ask.SessionId), Asked = asked,
        });
    }

    private string? TitleOf(string sessionId) => _sessionOf(sessionId)?.Title;

    /// <summary>The lines of the last thirty days. Never faults: a record that cannot be read begins empty.</summary>
    private async Task LoadAsync()
    {
        try
        {
            await _store.PruneAsync(_time.GetUtcNow() - KeptFor, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_stop.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Old lines of the record of the days could not be deleted: they are at the next start");
            }
        }

        try
        {
            var saved = await _store.LoadAsync(_stop.Token).ConfigureAwait(false);
            var worded = saved.Where(l => l.Kind == DayLineKind.Turn && l.Text.Length > 0).Select(l => (l.SessionId, l.At)).ToHashSet();
            lock (_lock)
            {
                _deleted.UnionWith(saved.Where(l => l.Kind == DayLineKind.Deleted)
                    .Select(l => DateOnly.TryParseExact(l.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : WorkDay.Of(l.At, _time.LocalTimeZone)));
                _gone.AddRange(saved.Where(l => l.Kind == DayLineKind.Deleted).Select(l => (l.At.AddTicks(1).AddDays(-1), l.At.AddTicks(1))));
                // A turn the ledger told in a run that could not read the record stands there twice, and one told as the app closed may stand there
                // without what came of it and with it; one of a deleted day may have been told in such a run too.
                _lines.AddRange(saved.Where(l => l.Kind != DayLineKind.Deleted && !IsDeleted(l.At))
                    .Where(l => l.Kind != DayLineKind.Turn || l.Text.Length > 0 || !worded.Contains((l.SessionId, l.At)))
                    .DistinctBy(l => l.Kind == DayLineKind.Turn ? (object)(l.SessionId, l.At) : l, EqualityComparer<object>.Default));
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // The app closes.
        }
        catch (Exception ex)
        {
            IsUnread = true;
            _logger.LogWarning(ex, "Reading the record of the days failed: what was done before is not known");
        }
    }

    /// <summary>Under the lock.</summary>
    private bool IsDeleted(DateTimeOffset at) => _deleted.Contains(WorkDay.Of(at, _time.LocalTimeZone)) || _gone.Exists(g => at >= g.From && at < g.To);

    /// <summary>Takes the line in and saves it. Never faults.</summary>
    private async Task KeepAsync(DayLine line)
    {
        try
        {
            if (line is { Project: "", WorkspaceId: { } id })
            {
                line = line with { Project = await NameOfAsync(id).ConfigureAwait(false) };
            }

            lock (_lock)
            {
                if (IsDeleted(line.At))
                {
                    return;
                }

                // The ledger tells a turn it has saved again at every start of the app.
                var known = line.Kind == DayLineKind.Turn ? _lines.FindIndex(l => l.Kind == DayLineKind.Turn && l.SessionId == line.SessionId && l.At == line.At) : -1;
                if (known >= 0 && (_lines[known].Text.Length > 0 || line.Text.Length == 0))
                {
                    return;
                }

                if (known >= 0)
                {
                    _lines.RemoveAt(known);
                }

                _lines.Insert(_lines.FindLastIndex(l => l.At <= line.At) + 1, line);
            }

            await _store.AddAsync(line, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // The app closes.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A line of the record of the day could not be saved: a restart of the app loses it");
        }
    }

    /// <summary>The project's name; "" when it is not known.</summary>
    private async Task<string> NameOfAsync(Guid id)
    {
        if (!_names.ContainsKey(id))
        {
            try
            {
                _names = await _projects(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The projects could not be read for the record of the day");
            }
        }

        return _names.GetValueOrDefault(id, "");
    }

    public void Dispose()
    {
        _ledger.Changed -= OnTurnEnded;
        _ledger.Passed -= OnTurnEnded;
        _asks.Closed -= OnAnswered;
        _stop.Cancel();
    }
}
