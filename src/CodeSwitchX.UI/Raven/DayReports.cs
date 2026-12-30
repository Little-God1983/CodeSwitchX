using System.Text.RegularExpressions;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// Writes a report of every day that is over, of what the record has of it, and of every week that is, of its days' reports (#537): by itself and silently, with a small model without tools
/// (<see cref="BrainRole.Reporter"/>). What could not be written then, as the app was closed or the plan's limit reached, is written as soon as it can be, the last day first.
/// </summary>
/// <remarks>Thread-safe. Nothing here throws: only a report is missing with it.</remarks>
public sealed partial class DayReports : IDayReports, IDisposable
{
    /// <summary>The key of the writer among the brains.</summary>
    public const string BrainKey = "report-writer";

    /// <summary>How long after the start, and how often from then on, it looks for what is missing; and how long it leaves the model alone after a failure.</summary>
    internal static readonly TimeSpan FirstRound = TimeSpan.FromMinutes(1), Period = TimeSpan.FromMinutes(10), AfterFailure = TimeSpan.FromHours(1);

    /// <summary>The most characters of a day's record the writer is given: more than three busy days have.</summary>
    private const int MostOfADay = 40_000;

    /// <summary>The most of one line there, the most parts of a report, and the most characters of one place in it.</summary>
    private const int MostOfALine = 400, MostParts = 12, MostDone = 600, MostElse = 400;

    /// <summary>A small model answers out of the form now and then: only what has no report in it as often as this has nothing to tell.</summary>
    private const int MostEmpty = 3;

    private readonly IDayReportStore _store;
    private readonly IDayRecord _record;
    private readonly IConductorBrain _writer;
    private readonly RavenTalk? _talk;
    private readonly TimeProvider _time;
    private readonly ILogger<DayReports> _logger;
    private readonly ITimer _timer;

    /// <summary>Cancelled when the app closes. Not disposed: what is under way may still ask for its token.</summary>
    private readonly CancellationTokenSource _stop = new();

    private readonly Lock _lock = new();

    /// <summary>With the weeks that were deleted, which have no part. Under the lock.</summary>
    private readonly List<DayReport> _reports = [];

    /// <summary>The round that looks for what is missing, or the last one; and what is done with the database one after the other, the last of it. Under the lock.</summary>
    private Task _round = Task.CompletedTask, _saving;

    /// <summary>What was there before is known: until then nothing is written, which would write over it. Under the lock.</summary>
    private bool _isLoaded;

    /// <summary>Counts the deletions: a report that was begun before one may have what was deleted. Under the lock.</summary>
    private int _deletions;

    /// <summary>How often the model said nothing of one in the form, by how many lines there were: after <see cref="MostEmpty"/> times it is not asked again in this run. And how often it failed at one. Under the lock.</summary>
    private readonly Dictionary<(ReportSpan Span, DateOnly First, int Lines), int> _empty = [];
    private readonly Dictionary<(ReportSpan Span, DateOnly First), int> _failures = [];

    /// <summary>The model failed: nothing before then. Under the lock.</summary>
    private DateTimeOffset _notBefore;

    /// <param name="talk">Null where there is none: a day that is deleted is forgotten there too.</param>
    public DayReports(IDayReportStore store, IDayRecord record, IConductorBrain writer, RavenTalk? talk, TimeProvider time, ILogger<DayReports> logger)
    {
        (_store, _record, _writer, _talk, _time, _logger) = (store, record, writer, talk, time, logger);
        _saving = Task.Run(LoadAsync); // not on the thread the app starts on: SQLite reads on its caller's
        _timer = time.CreateTimer(_ => Look(), null, FirstRound, Period);
    }

    public event Action? Changed;

    public bool IsUnread { get; private set; }

    public IReadOnlyList<DayReport> All
    {
        get
        {
            lock (_lock)
            {
                return [.. _reports.Where(r => r.Parts.Count > 0).OrderBy(r => r.First).ThenByDescending(r => r.Span)];
            }
        }
    }

    public async Task<bool> DeleteAsync(ReportSpan span, DateOnly first)
    {
        var isDay = span == ReportSpan.Day;
        var monday = WorkDay.WeekOf(first);
        // A week keeps a mark in its place, as its days' reports are there still and it would be written of them again. A day has none: its record goes with it, and is not filled again.
        var mark = new DayReport(ReportSpan.Week, monday, [], 0, _time.GetUtcNow());
        Task<bool> deleting, ofRecord;
        lock (_lock)
        {
            _deletions++;
            ofRecord = isDay ? _record.DeleteDayAsync(first) : Task.FromResult(true); // with the count: a round that begins now finds nothing of it any more
            if (isDay)
            {
                _reports.RemoveAll(r => r.Parts.Count > 0 && (r.Span == ReportSpan.Day ? r.First == first : r.First == monday));
                _talk?.Forget(first);
                deleting = InTurnAsync(_saving, async () =>
                {
                    await _store.DeleteAsync(ReportSpan.Day, first, _stop.Token).ConfigureAwait(false);
                    if (!IsDeletedWeek(monday))
                    {
                        await _store.DeleteAsync(ReportSpan.Week, monday, _stop.Token).ConfigureAwait(false);
                    }
                }, "A report could not be deleted: it is back after a restart of the app");
            }
            else
            {
                Put(mark);
                deleting = InTurnAsync(_saving, () => _store.SaveAsync(mark, _stop.Token), "A report could not be deleted: it is back after a restart of the app");
            }

            _saving = deleting;
        }

        Changed?.Invoke();
        var isGone = await deleting.ConfigureAwait(false) & await ofRecord.ConfigureAwait(false);
        lock (_lock)
        {
            if (isDay && !_stop.IsCancellationRequested)
            {
                _timer.Change(FirstRound, Period); // for its week
            }
        }

        return isGone;

        bool IsDeletedWeek(DateOnly week)
        {
            lock (_lock)
            {
                return _reports.Exists(r => r.Span == ReportSpan.Week && r.First == week && r.Parts.Count == 0);
            }
        }
    }

    /// <summary>Completes once what was written or deleted before is in the database, or has failed to be: the app waits for it as it closes, and not for a report. Never faults.</summary>
    public Task SavedAsync()
    {
        lock (_lock)
        {
            return _saving;
        }
    }

    /// <summary>Completes once nothing is under way any more. Never faults.</summary>
    public async Task FlushAsync()
    {
        while (true)
        {
            Task round, saving;
            lock (_lock)
            {
                (round, saving) = (_round, _saving);
            }

            await round.ConfigureAwait(false);
            await saving.ConfigureAwait(false);
            lock (_lock)
            {
                if (_round == round && _saving == saving)
                {
                    return;
                }
            }
        }
    }

    private void Look()
    {
        lock (_lock)
        {
            if (_isLoaded && _round.IsCompleted && !_stop.IsCancellationRequested && _time.GetUtcNow() >= _notBefore)
            {
                _round = WriteAsync();
            }
        }
    }

    /// <summary>Writes all that is missing, one after the other. Never faults.</summary>
    private async Task WriteAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // off the timer, and out of the lock
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                int deletions;
                lock (_lock)
                {
                    deletions = _deletions;
                }

                if (Missing() is not var (span, first, lines, given))
                {
                    return;
                }

                var answer = await OneAnswer.OfAsync(_writer, given, "A report could not be written", _time, _logger, _stop.Token).ConfigureAwait(false);
                if (answer is null || PartsOf(answer) is not { Count: > 0 } parts)
                {
                    if (answer is not null && !_stop.IsCancellationRequested)
                    {
                        lock (_lock)
                        {
                            _empty[(span, first, lines)] = _empty.GetValueOrDefault((span, first, lines)) + 1;
                            _failures[(span, first)] = _failures.GetValueOrDefault((span, first)) + 1; // the others come first
                        }

                        _logger.LogWarning("No report was in the answer to the {Span} of {First}: {Answer}", span, first, TextCut.CutAtWord(TextCut.OneLine(answer), 200));
                        continue; // the model is there: no hour's rest, and at most MostEmpty times. A PC that is off at night would never get through them otherwise, and the week waits for its days
                    }

                    lock (_lock)
                    {
                        _failures[(span, first)] = _failures.GetValueOrDefault((span, first)) + 1; // the others come first the next time
                        _notBefore = _time.GetUtcNow() + AfterFailure;
                    }

                    return;
                }

                DayReport report;
                lock (_lock)
                {
                    if (deletions != _deletions)
                    {
                        continue;
                    }

                    // Never before its days, which a clock that was ahead may have dated: it would be written over and over.
                    var written = _reports.Where(r => span == ReportSpan.Week && r.Span == ReportSpan.Day && WorkDay.WeekOf(r.First) == first).Select(r => r.WrittenAt).Append(_time.GetUtcNow()).Max();
                    report = new DayReport(span, first, parts, span == ReportSpan.Week ? 0 : lines, written);

                    Put(report);
                    _saving = InTurnAsync(_saving, () => _store.SaveAsync(report, _stop.Token), "A report could not be saved: it is written again after a restart of the app");
                }

                Changed?.Invoke();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Writing the reports broke off");
        }
    }

    /// <summary>What is to be written next and what the writer is told for it: the last day first, and a week once its days are done. Null for nothing.</summary>
    private (ReportSpan Span, DateOnly First, int Lines, string Given)? Missing()
    {
        if (_record.IsUnread)
        {
            return null; // which days were deleted is not known then, and of the others only what the ledger tells
        }

        var zone = _time.LocalTimeZone;
        var today = WorkDay.Of(_time.GetUtcNow(), zone);
        var record = _record.Lines;
        List<DayReport> written;
        HashSet<(ReportSpan, DateOnly, int)> empty;
        Dictionary<(ReportSpan, DateOnly), int> failures;
        lock (_lock)
        {
            (written, empty, failures) = ([.. _reports], [.. _empty.Where(e => e.Value >= MostEmpty).Select(e => e.Key)], new(_failures));
        }

        // More lines than it was written of: one came late, as what was decided in the talk just before the day's end.
        var days = record.GroupBy(l => WorkDay.Of(l.At, zone)).Where(d => d.Key < today && !(written.Find(r => r.Span == ReportSpan.Day && r.First == d.Key)?.Lines >= d.Count())
            && !empty.Contains((ReportSpan.Day, d.Key, d.Count()))).ToList();
        var weeks = written.Where(r => r.Span == ReportSpan.Day).GroupBy(r => WorkDay.WeekOf(r.First))
            .Where(w => w.Key.AddDays(6) < today && IsMissing(w) && !empty.Contains((ReportSpan.Week, w.Key, w.Sum(d => d.Lines))) && !days.Exists(d => WorkDay.WeekOf(d.Key) == w.Key));
        var day = days.OrderBy(d => failures.GetValueOrDefault((ReportSpan.Day, d.Key))).ThenByDescending(d => d.Key).FirstOrDefault();
        var week = weeks.OrderBy(w => failures.GetValueOrDefault((ReportSpan.Week, w.Key))).ThenByDescending(w => w.Key).FirstOrDefault();
        if (day is not null && (week is null || failures.GetValueOrDefault((ReportSpan.Day, day.Key)) <= failures.GetValueOrDefault((ReportSpan.Week, week.Key))))
        {
            return (ReportSpan.Day, day.Key, day.Count(), $"The record of {DayWords.DayOf(day.Key)}, oldest first:\n{Last([.. day.Select(l => DayWords.Line(l, zone, MostOfALine).Replace('|', '/') + "\n")])}");
        }

        return week is null ? null : (ReportSpan.Week, week.Key, week.Sum(d => d.Lines), // known by them where the model says nothing of it
            $"The reports of the days of the week from {DayWords.DayOf(week.Key)} to {DayWords.DayOf(week.Key.AddDays(6))}:\n"
            + string.Concat(week.OrderBy(d => d.First).Select(d => $"{DayWords.DayOf(d.First)}:\n{string.Concat(d.Parts.Select(LineOf))}")));

        bool IsMissing(IGrouping<DateOnly, DayReport> days) =>
            written.Find(r => r.Span == ReportSpan.Week && r.First == days.Key) is not { } its || (its.Parts.Count > 0 && days.Any(d => d.WrittenAt > its.WrittenAt));

        static string LineOf(ReportPart p) => $"{p.Project} | {p.Done} | {p.Decided} | {p.Open}\n";

        static string Last(List<string> lines)
        {
            var (first, room) = (lines.Count, MostOfADay);
            while (first > 0 && (room -= lines[first - 1].Length) >= 0)
            {
                first--;
            }

            return (first == 0 ? "" : $"({first} earlier {(first == 1 ? "line has" : "lines have")} no room here.)\n") + string.Concat(lines.Skip(first));
        }
    }

    /// <summary>The lines "Harbor | what got done | decided | open" of an answer, and nothing else the model may have said, not a table's head either.</summary>
    private static List<ReportPart> PartsOf(string answer) =>
    [
        .. answer.Split('\n').Select(l => l.Trim().TrimStart('-', '*').Trim().Trim('|').Split('|', 4, StringSplitOptions.TrimEntries))
            .Where(p => p.Length >= 2 && p[0].Length > 0 && p[0].Trim('*', '`', ' ', ':').ToLowerInvariant() is not ("project" or "project name") && p[0].Trim('-', ':', ' ').Length > 0)
            .Select(p => new ReportPart(TextCut.CutAtWord(TextCut.OneLine(Numbered().Replace(p[0], "").Trim('*', '`', ' ')), 80), Said(p[1], MostDone), Said(p.ElementAtOrDefault(2), MostElse), Said(p.ElementAtOrDefault(3), MostElse)))
            .Where(p => (p.Done + p.Decided + p.Open).Length > 0).Take(MostParts),
    ];

    /// <summary>"1. " in front of a line.</summary>
    [GeneratedRegex(@"^\d+[.)]\s+")]
    private static partial Regex Numbered();

    private static string Said(string? place, int most) =>
        place?.Trim('.', ' ', '-', '–', '—').ToLowerInvariant() is null or "" or "none" or "nothing" or "n/a" ? "" : TextCut.CutAtWord(TextCut.OneLine(place).Replace('|', '/'), most);

    /// <summary>In the place of the one of the same day or week. Under the lock.</summary>
    private void Put(DayReport report)
    {
        _reports.RemoveAll(r => r.Span == report.Span && r.First == report.First);
        _reports.Add(report);
    }

    /// <summary>What is there from before. Never faults.</summary>
    private async Task LoadAsync()
    {
        try
        {
            await _store.PruneDaysAsync(WorkDay.Of(_time.GetUtcNow(), _time.LocalTimeZone).AddYears(-1), _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_stop.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "The reports of more than a year ago could not be deleted: they are at the next start");
            }
        }

        try
        {
            var saved = await _store.LoadAsync(_stop.Token).ConfigureAwait(false);
            lock (_lock)
            {
                _reports.AddRange(saved);
                _isLoaded = true;
            }

            Changed?.Invoke();
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // The app closes.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the reports failed: none is shown or written until the next start");
            IsUnread = true;
            Changed?.Invoke();
        }
    }

    /// <summary>Does something with the database after what is under way there. Never faults.</summary>
    private async Task<bool> InTurnAsync(Task before, Func<Task> what, string otherwise)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await what().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (!_stop.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "{Otherwise}", otherwise);
            }

            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer.Dispose();
    }
}
