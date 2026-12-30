using System.IO;
using System.Text;
using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What the user and Raven said to each other (#536): the last of it for a conversation of the brain's that begins anew, kept in a file over a restart, and all of it until it was noted. Once the
/// talk has paused for <see cref="Pause"/>, a small model without tools (<see cref="BrainRole.TalkNoter"/>) says what the user decided in it and left open, for the record of the day. The brain
/// that acts writes nothing there.
/// </summary>
/// <remarks>Thread-safe. Nothing here throws: only a note is lost with it.</remarks>
public sealed class RavenTalk : IDisposable
{
    /// <summary>The key of the noter among the brains.</summary>
    public const string BrainKey = "talk-noter";

    /// <summary>How long nothing is said before the talk is noted: as long as the brain keeps its conversation.</summary>
    internal static readonly TimeSpan Pause = ClaudeCliBrain.QuietReset;

    /// <summary>How many exchanges a new conversation of the brain's begins with.</summary>
    internal const int MostRecent = 10;

    /// <summary>The most characters of one side of an exchange: a spoken request whole, and an answer as long as Raven gives one.</summary>
    internal const int MostOfASide = 2000;

    /// <summary>The most characters the noter is asked about at once: a day's talk without a pause goes to it in parts.</summary>
    private const int MostAtOnce = 30_000;

    /// <summary>The most exchanges kept for a noter that fails again and again, as while the plan's limit is reached.</summary>
    private const int MostKept = 500;

    /// <summary>The most lines that are taken of one answer, and the most characters of one.</summary>
    private const int MostLines = 6, MostOfALine = 300;

    private static readonly TimeSpan NoterLimit = TimeSpan.FromMinutes(2);

    private readonly string? _file;
    private readonly IConductorBrain? _noter;
    private readonly IDayRecord? _day;
    private readonly TimeProvider _time;
    private readonly ILogger<RavenTalk> _logger;
    private readonly ITimer _quiet;

    /// <summary>Cancelled when the app closes. Not disposed: the noting under way may still ask for its token.</summary>
    private readonly CancellationTokenSource _stop = new();

    private readonly Lock _lock = new();

    /// <summary>The last ones, and those before them that are not noted yet; the oldest first. Under the lock.</summary>
    private readonly List<TalkExchange> _exchanges = [];

    /// <summary>Counts the changes, and which of them the file has. Under the lock.</summary>
    private int _changes, _written;

    /// <summary>Reading the file and every writing of it, one after the other. Under the lock.</summary>
    private Task _filing;

    /// <summary>The noting that runs, or the last one. Under the lock.</summary>
    private Task _noting = Task.CompletedTask;

    /// <param name="file">Null keeps nothing over a restart.</param>
    /// <param name="noter">Null, as without a <paramref name="day"/>: nothing is noted.</param>
    public RavenTalk(string? file, IConductorBrain? noter, IDayRecord? day, TimeProvider time, ILogger<RavenTalk> logger)
    {
        (_file, _noter, _day, _time, _logger) = (file, noter, day, time, logger);
        _quiet = time.CreateTimer(_ => OnQuiet(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _filing = file is null ? Task.CompletedTask : Task.Run(() => Load(file));
    }

    /// <summary>What was said last, the oldest first.</summary>
    public IReadOnlyList<TalkExchange> Recent
    {
        get
        {
            lock (_lock)
            {
                return [.. _exchanges.TakeLast(MostRecent)];
            }
        }
    }

    /// <param name="user">Null for what Raven said to a report, which no word of the user's came before.</param>
    /// <param name="raven">"" for words nothing was answered to: the user said them.</param>
    public void Add(string? user, string raven)
    {
        lock (_lock)
        {
            _exchanges.Add(new TalkExchange(_time.GetUtcNow(), user, raven));
            Changed();
        }

        Wait();
    }

    /// <summary>Completes once what was said is in the file, or could not be written: the app waits for that as it closes, and not for the model. Never faults.</summary>
    public Task SaveAsync()
    {
        lock (_lock)
        {
            return _filing;
        }
    }

    /// <summary>Completes once nothing is under way any more, the noting either. Never faults.</summary>
    public async Task FlushAsync()
    {
        await SaveAsync().ConfigureAwait(false);
        Task noting;
        lock (_lock)
        {
            noting = _noting;
        }

        await noting.ConfigureAwait(false);
        await SaveAsync().ConfigureAwait(false);
    }

    /// <summary>The pause is waited for from now on.</summary>
    private void Wait()
    {
        if (_noter is not null && _day is not null && !_stop.IsCancellationRequested)
        {
            _quiet.Change(Pause, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnQuiet()
    {
        lock (_lock)
        {
            if (_noting.IsCompleted && _noter is { } noter && _day is { } day)
            {
                _noting = NoteAsync(noter, day, [.. _exchanges.Where(e => !e.IsNoted)]);
            }
        }
    }

    /// <summary>Has the exchanges noted, in parts where they are many. What fails is tried again after the next pause. Never faults.</summary>
    private async Task NoteAsync(IConductorBrain noter, IDayRecord day, List<TalkExchange> open)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // off the timer, and out of the lock
        while (open.Count > 0 && !_stop.IsCancellationRequested)
        {
            // Of one day only: its lines get the time of the last word in it, and what was decided last night is no decision of this morning.
            List<TalkExchange> part = [];
            var its = DayOf(open[0]);
            for (var room = MostAtOnce; part.Count < open.Count && (part.Count == 0 || (room >= Said(open[part.Count]).Length && DayOf(open[part.Count]) == its)); part.Add(open[part.Count]))
            {
                room -= Said(open[part.Count]).Length;
            }

            open.RemoveRange(0, part.Count);
            if (part.Exists(e => e.User is not null)) // what Raven told of finished work is in the record already
            {
                if (await AskAsync(noter, part).ConfigureAwait(false) is not { } answer)
                {
                    Wait();
                    return;
                }

                foreach (var line in LinesOf(answer, part[^1].At))
                {
                    day.Add(line);
                }

                await day.FlushAsync().ConfigureAwait(false); // first saved, then marked as noted: else a crash between the two loses it
            }

            lock (_lock)
            {
                for (var i = 0; i < _exchanges.Count; i++)
                {
                    if (part.Exists(e => ReferenceEquals(e, _exchanges[i])))
                    {
                        _exchanges[i] = _exchanges[i] with { IsNoted = true };
                    }
                }

                Changed();
            }
        }
    }

    private DateOnly DayOf(TalkExchange exchange) => WorkDay.Of(exchange.At, _time.LocalTimeZone);

    /// <summary>What the noter says of a part of the talk; null when it failed.</summary>
    private async Task<string?> AskAsync(IConductorBrain noter, List<TalkExchange> part)
    {
        var answer = new StringBuilder();
        using var limit = new CancellationTokenSource(NoterLimit, _time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, limit.Token);
        try
        {
            await foreach (var e in noter.AskAsync($"The talk, oldest first:\n{string.Concat(part.Select(Said))}", both.Token).ConfigureAwait(false))
            {
                switch (e)
                {
                    case BrainText { Delta: var piece }:
                        answer.Append(piece);
                        break;
                    case BrainFailed or BrainNotice { Warning: true }:
                        _logger.LogWarning("The talk could not be noted: {What}", e);
                        return null;
                }
            }

            return answer.ToString();
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            return null; // the app closes: it is noted after the next start
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The talk could not be noted");
            return null;
        }
    }

    private static string Said(TalkExchange exchange) =>
        (exchange.User is { } user ? $"User: {Side(user)}\n" : "") + (exchange.Raven.Length > 0 ? $"Raven: {Side(exchange.Raven)}\n" : "");

    private static string Side(string said) => TextCut.CutAtWord(TextCut.OneLine(said), MostOfASide);

    /// <summary>"decided | Harbor | The banner stays green.": the lines of that form, and nothing else the model may have said.</summary>
    /// <param name="at">When the talk was: a note of it that is made after four in the morning is of the day before.</param>
    private static IEnumerable<DayLine> LinesOf(string answer, DateTimeOffset at) => answer.Split('\n').Select(l => l.TrimStart(' ', '-', '*', '\t').Split('|', 3, StringSplitOptions.TrimEntries))
        .Select(p => p is [var kind, var project, { Length: > 0 } text] && KindOf(kind) is { } of
            ? new DayLine(at, of, WorkspaceId: null, TextCut.CutAtWord(TextCut.OneLine(project), 80), SessionId: null, TextCut.CutAtWord(TextCut.OneLine(text), MostOfALine)) : null)
        .OfType<DayLine>().Take(MostLines);

    private static DayLineKind? KindOf(string word) => word.ToLowerInvariant() switch { "decided" => DayLineKind.Decided, "open" => DayLineKind.Open, _ => null };

    /// <summary>What is not needed any more goes, and the file is written. Under the lock.</summary>
    private void Changed()
    {
        var noted = _noter is not null && _day is not null;
        while (_exchanges.Count > MostRecent && (!noted || _exchanges[0].IsNoted || _exchanges.Count > MostKept))
        {
            _exchanges.RemoveAt(0);
        }

        _changes++;
        if (_file is { } file)
        {
            _filing = AfterAsync(_filing, () => Write(file));
        }
    }

    private static async Task AfterAsync(Task before, Action then)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        then();
    }

    /// <summary>What was said before the start goes in front of what was said since. Never faults.</summary>
    private void Load(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return;
            }

            var saved = (JsonSerializer.Deserialize<List<TalkExchange?>>(File.ReadAllText(file)) ?? []).OfType<TalkExchange>().Where(e => e.Raven is not null).ToList();
            lock (_lock)
            {
                _exchanges.InsertRange(0, saved);
            }

            if (saved.Exists(e => !e.IsNoted))
            {
                Wait();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The talk before could not be read from {File}: Raven begins a new one", file);
        }
    }

    private void Write(string file)
    {
        List<TalkExchange> said;
        int change;
        lock (_lock)
        {
            if (_written == _changes)
            {
                return; // one before this has written it too
            }

            (said, change) = ([.. _exchanges], _changes);
        }

        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(said), ".tmp");
            lock (_lock)
            {
                _written = change;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The talk could not be saved to {File}: until it can be, a restart of the app loses it", file);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _quiet.Dispose();
    }
}

/// <summary>The user's words, null where Raven spoke to a report, and what Raven said to them.</summary>
/// <param name="IsNoted">What was decided in it is in the record of the day.</param>
public sealed record TalkExchange(DateTimeOffset At, string? User, string Raven, bool IsNoted = false);
