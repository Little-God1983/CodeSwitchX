using System.Text;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Transcripts;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The chat ledger (#486), made as the turns end: the teller is asked once what came of a turn, for every chat the Yard shows, also in
/// windows the user is not looking at, so the entry is there before anyone tells of the chat. Kept in memory and saved. Thread-safe:
/// the bus raises changes on any thread, the panel asks from the UI thread.
/// </summary>
/// <remarks>
/// One question to the teller at a time, which takes no more anyway; the turns that end close together share it. A turn the teller
/// has no words for (it failed, or Raven stopped the turn), or that has none itself (its reply is a table alone), gets its entry all the same, without an outcome.
/// </remarks>
public sealed class ChatLedger : IChatLedger, IDisposable
{
    /// <summary>
    /// The key of the ledger's teller among the app's brains: one of its own, as the news teller still words remarks and long
    /// commands, and neither is to wait for the other.
    /// </summary>
    public const string BrainKey = "raven-ledger";

    /// <summary>Turns that end within this share a question: a usage limit ends several chats' at once.</summary>
    internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    /// <summary>The most turns in one question.</summary>
    internal const int MostPerQuestion = 5;

    /// <summary>
    /// How often a transcript that has no reply of the turn yet is read, <see cref="ReadAgainAfter"/> apart; after the last read only a
    /// reply since the chat's last prompt is taken, and a turn with none has no words.
    /// </summary>
    internal const int Reads = 4;

    internal static readonly TimeSpan ReadAgainAfter = TimeSpan.FromMilliseconds(500);

    /// <summary>How long the teller may take for a question: a turn it has not answered by then has no outcome.</summary>
    internal static readonly TimeSpan TellerLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long an entry is stored.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>
    /// The most characters an entry has of what came of the turn, and of what it asks: as many as the store keeps, so an entry reads the same
    /// before a restart of the app and after it.
    /// </summary>
    internal const int MostSaid = LedgerRecord.MaxTextLength;

    /// <summary>The most characters of what the turn was asked.</summary>
    internal const int MostAsked = 200;

    private readonly IConductorBrain _teller;
    private readonly IChatLedgerStore _store;
    private readonly TimeProvider _time;
    private readonly Func<string?, LastTurn?> _lastTurn;
    private readonly Func<string, bool> _stoppedOnPurpose;
    private readonly Func<string, bool> _fromRaven;
    private readonly Func<string, SessionSnapshot?> _sessionOf;
    private readonly IRavenNotes? _notes;
    private readonly ILogger<ChatLedger> _logger;
    private readonly IDisposable _subscription;

    /// <summary>Cancelled when the app closes. Not disposed: it has no timer, and the work under way may still ask for its token.</summary>
    private readonly CancellationTokenSource _stop = new();

    /// <summary>A turn is noted with the engine's lock held around this one: nothing is called under it.</summary>
    private readonly Lock _lock = new();

    /// <summary>Each chat's entry. Under <see cref="_lock"/>, as everything below.</summary>
    private readonly Dictionary<string, ChatLedgerEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>Each chat's latest turn whose entry is still to be made, or being made.</summary>
    private readonly Dictionary<string, Job> _pending = new(StringComparer.Ordinal);

    /// <summary>The turns not taken up yet, in the order they ended.</summary>
    private readonly List<Job> _jobs = [];

    /// <summary><see cref="WorkAsync"/> runs.</summary>
    private bool _working;

    private bool _disposed;

    /// <param name="teller">A teller of the ledger's own (<see cref="BrainRole.Teller"/>, <see cref="BrainKey"/>).</param>
    /// <param name="lastTurn">A chat's last turn from its transcript path (<see cref="TranscriptLastReply.ReadTurn"/>); called on a pool thread.</param>
    /// <param name="stoppedOnPurpose">Whether the chat's turn was just stopped by Raven (<c>TurnStops.StoppedLately</c>): its last words are mid-work.</param>
    /// <param name="fromRaven">
    /// Whether the session that asked a turn (<see cref="LastTurn.AskedBy"/>) was one of Raven's brains (<c>RavenMessages.FromRaven</c>); none
    /// was, without it. Called on a pool thread.
    /// </param>
    /// <param name="notes">
    /// What the user told Raven to remember (#490): those for everything go along with each question to the teller, whose words the news is told in (#498).
    /// None does, without it.
    /// </param>
    /// <param name="sessionOf">
    /// The engine's snapshot of a chat (<see cref="SessionEngine.Get"/>), for one that is to be caught up with (<see cref="CatchUpAsync"/>, #503); none is known, without it.
    /// </param>
    public ChatLedger(IEventBus bus, IConductorBrain teller, IChatLedgerStore store, TimeProvider time, Func<string?, LastTurn?> lastTurn,
        Func<string, bool> stoppedOnPurpose, ILogger<ChatLedger> logger, Func<string, bool>? fromRaven = null, IRavenNotes? notes = null,
        Func<string, SessionSnapshot?>? sessionOf = null)
    {
        _teller = teller;
        _store = store;
        _time = time;
        _lastTurn = lastTurn;
        _stoppedOnPurpose = stoppedOnPurpose;
        _fromRaven = fromRaven ?? (_ => false);
        _sessionOf = sessionOf ?? (_ => null);
        _notes = notes;
        _logger = logger;
        _subscription = bus.Subscribe<SessionChanged>(Note);
        _ = Task.Run(LoadAsync); // not on the thread the app starts on: SQLite reads on its caller's
    }

    public event Action<ChatLedgerEntry>? Changed;

    public event Action<ChatLedgerEntry>? Passed;

    public ChatLedgerEntry? Of(string sessionId)
    {
        lock (_lock)
        {
            return _entries.GetValueOrDefault(sessionId);
        }
    }

    public IReadOnlyList<ChatLedgerEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries.Values.OrderByDescending(e => e.At)];
            }
        }
    }

    public IReadOnlyList<ChatLedgerEntry> InTheMaking
    {
        get
        {
            lock (_lock)
            {
                // One whose entry is there already only waits for it to be saved.
                return [.. _pending.Values.Where(j => _entries.GetValueOrDefault(j.Chat.SessionId)?.At != j.At)
                    .Select(j => new ChatLedgerEntry(j.Chat.SessionId, j.Chat.WorkspaceId, j.Kind, j.At, null, null, null))];
            }
        }
    }

    public Task<ChatLedgerEntry?> EntryAsync(string sessionId, DateTimeOffset turnEndedAt, CancellationToken ct)
    {
        Task<ChatLedgerEntry?> made;
        lock (_lock)
        {
            if (_entries.TryGetValue(sessionId, out var entry) && entry.At == turnEndedAt)
            {
                return Task.FromResult<ChatLedgerEntry?>(entry);
            }

            if (!_pending.TryGetValue(sessionId, out var job) || job.At != turnEndedAt)
            {
                return Task.FromResult<ChatLedgerEntry?>(null); // a later turn took its place, or the ledger noted none then
            }

            made = job.Done.Task;
        }

        return made.WaitAsync(ct); // whoever stops waiting stops only that: the entry is made all the same
    }

    /// <summary>
    /// The turn is read here and not by the worker: whether there is one to make an entry of is only known then. Made it is by the worker, behind the turns that end meanwhile, so
    /// the teller is still asked one question at a time.
    /// </summary>
    public async Task<CaughtUp> CatchUpAsync(string sessionId, DateTimeOffset after, CancellationToken ct)
    {
        if (EndedAfter(sessionId, after) is { } known)
        {
            return await OnceMadeAsync(known, ct).ConfigureAwait(false);
        }

        if (_sessionOf(sessionId) is not { WorkspaceId: not null, ShowsAsChat: true } chat)
        {
            return default;
        }

        if (IsInTurn(chat))
        {
            return new CaughtUp(null, NotYet: true);
        }

        LastTurn? turn;
        try
        {
            turn = await Task.Run(() => _lastTurn(chat.TranscriptPath), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading the last turn of chat {Id} failed", sessionId);
            return new CaughtUp(null, NotYet: true); // another program holds it: it may be read the next time
        }

        // A hook may have spoken as that was read, the chat's first since the app was started: the chat has ended a turn then, or is in one after all, whatever was read.
        if (EndedAfter(sessionId, after) is { } meanwhile)
        {
            return await OnceMadeAsync(meanwhile, ct).ConfigureAwait(false);
        }

        if (IsInTurn(_sessionOf(sessionId)))
        {
            return new CaughtUp(null, NotYet: true);
        }

        if (turn?.At is not { } at || at <= after)
        {
            return default;
        }

        // Not when a hook tells of a turn's end this very moment: that is the chat's last one then.
        if (Begin(new Job(chat, LedgerKind.Unseen, at, Task.FromResult<LastTurn?>(turn)), unless: () => EndedAfter(sessionId, after) is not null))
        {
            _logger.LogInformation("The chat ledger catches up with chat {Id}, whose last words are {Minutes:0} minutes old", sessionId, (_time.GetUtcNow() - at).TotalMinutes);
        }

        return EndedAfter(sessionId, after) is { } made ? await OnceMadeAsync(made, ct).ConfigureAwait(false) : new CaughtUp(null, NotYet: true); // with none, the app closes
    }

    /// <summary>The chat's turn is not over: a hook will tell of its end.</summary>
    private static bool IsInTurn(SessionSnapshot? chat) => chat?.State is SessionState.Working or SessionState.Waiting or SessionState.Starting;

    /// <summary>The entry of the chat's last turn that ended after that, which is there or in the making; null for none.</summary>
    private Task<ChatLedgerEntry?>? EndedAfter(string sessionId, DateTimeOffset after)
    {
        lock (_lock)
        {
            return _pending.TryGetValue(sessionId, out var job) && job.At > after ? job.Done.Task
                : _entries.TryGetValue(sessionId, out var entry) && entry.At > after ? Task.FromResult<ChatLedgerEntry?>(entry) : null;
        }
    }

    /// <summary>What <see cref="CatchUpAsync"/> comes back with once the entry is made. A turn whose place a later one took gets none, and that one's is not known yet.</summary>
    private static async Task<CaughtUp> OnceMadeAsync(Task<ChatLedgerEntry?> making, CancellationToken ct) =>
        await making.WaitAsync(ct).ConfigureAwait(false) is { } entry ? new CaughtUp(entry) : new CaughtUp(null, NotYet: true);

    /// <summary>The entries saved before, without those kept long enough. Never faults: a ledger that cannot be read begins empty.</summary>
    private async Task LoadAsync()
    {
        try
        {
            await _store.PruneAsync(_time.GetUtcNow() - KeptFor, _stop.Token).ConfigureAwait(false);
            foreach (var entry in await _store.LoadAsync(_stop.Token).ConfigureAwait(false))
            {
                lock (_lock)
                {
                    if (_entries.TryGetValue(entry.SessionId, out var known) && known.At >= entry.At)
                    {
                        continue; // made while this was read
                    }

                    _entries[entry.SessionId] = entry;
                }

                Raise(entry);
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // The app closes.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the chat ledger failed: what the chats did before is not known");
        }
    }

    /// <summary>
    /// How the change ended a turn of the user's; null when it ended none. A rule of its own, not the news' (<see cref="ChatNews"/>), which is
    /// what the user should hear of: a chat whose claude goes while it sits idle and a keep-alive ping that failed (#386) are news, but no
    /// turn, and an entry of them would take the place of the last turn's and call it failed. A turn that ends while the chat waits (a
    /// permission denied, then its answer; Esc at the prompt) is no news, but it is the chat's last one. An end counts only for a chat a
    /// hook has spoken for in this run, as on the tile: that any other is idle is what the app's start made of it, or ten quiet seconds in
    /// the middle of its turn. Nor for one on no workspace: it is on no tile and its news is told nowhere, and Raven's own conversations
    /// are such chats.
    /// </summary>
    private static LedgerKind? EndOf(SessionChanged change)
    {
        var chat = change.Current;
        if (change.Previous?.State is not (SessionState.Working or SessionState.Waiting) || chat.State is not (SessionState.Idle or SessionState.Errored)
            || !chat.HookSeen || chat.KeepAliveTurn || !chat.ShowsAsChat || chat.WorkspaceId is null)
        {
            return null;
        }

        return chat.State == SessionState.Errored || chat.TurnFailed ? LedgerKind.Failed : LedgerKind.Finished;
    }

    /// <summary>
    /// Notes a turn that ended (<see cref="EndOf"/>). Runs while the engine holds its lock: it starts the read of the turn's words and the
    /// worker, and waits for neither.
    /// </summary>
    private void Note(SessionChanged change)
    {
        if (EndOf(change) is not { } ended)
        {
            return;
        }

        // Both now: the chat's next turn takes the mark back, and writes into the same transcript.
        Begin(new Job(change.Current, _stoppedOnPurpose(change.Current.SessionId) ? LedgerKind.Stopped : ended, change.Current.StateSince, ReadAsync(change)));
    }

    /// <summary>The turn's entry is to be made, in the place of one of the chat's that is not made yet: the worker takes it up once the teller is free.</summary>
    /// <param name="unless">Asked in the same breath: when it says yes there is nothing to make any more. Null for a turn whose entry is made in any case.</param>
    /// <returns>Whether it is to be made: not once the app closes either.</returns>
    private bool Begin(Job job, Func<bool>? unless = null)
    {
        lock (_lock)
        {
            if (_disposed || unless?.Invoke() == true)
            {
                return false;
            }

            _pending[job.Chat.SessionId] = job;
            _jobs.Add(job);
            if (_working)
            {
                return true;
            }

            _working = true;
        }

        _ = WorkAsync(); // up to its first wait, it runs here
        return true;
    }

    /// <summary>Makes the entries of the turns noted, one question's after the other's, until none is left. Never faults.</summary>
    private async Task WorkAsync()
    {
        while (true)
        {
            List<Job> jobs = [];
            try
            {
                await Task.Delay(Settle, _time, _stop.Token).ConfigureAwait(false);
                jobs = Take();
                await MakeAsync(jobs).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return; // the app closes
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Making {Count} entries of the chat ledger failed", jobs.Count);
            }
            finally
            {
                foreach (var job in jobs)
                {
                    End(job, null); // one whose entry was made has ended with it
                }
            }

            lock (_lock)
            {
                if (_jobs.Count == 0)
                {
                    _working = false;
                    break;
                }
            }
        }

        _teller.Rest();
    }

    /// <summary>
    /// The turns for the next question, the oldest first. One whose chat has ended a later turn since gets no entry: a chat has one, its
    /// latest turn's.
    /// </summary>
    private List<Job> Take()
    {
        lock (_lock)
        {
            foreach (var old in _jobs.Where(j => _pending.GetValueOrDefault(j.Chat.SessionId) != j).ToList())
            {
                _jobs.Remove(old);
                old.Done.TrySetResult(null);
                _ = PassAsync(old);
            }

            var taken = _jobs.Take(MostPerQuestion).ToList();
            _jobs.RemoveRange(0, taken.Count);
            return taken;
        }
    }

    /// <summary>The app closes: tells of the turns that are in the making still, as nothing makes their entries after this. Completes once they are told; never faults.</summary>
    public Task TellOpenAsync()
    {
        List<Job> open;
        lock (_lock)
        {
            open = [.. _pending.Values.Union(_jobs).Where(j => _entries.GetValueOrDefault(j.Chat.SessionId)?.At != j.At)];
        }

        return Task.WhenAll(open.Select(PassAsync));
    }

    /// <summary>Tells of a turn that gets no entry with what it was asked (#536). Never faults.</summary>
    private async Task PassAsync(Job job)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // out of the lock
        try
        {
            if (Plain(AskedFor(await job.Turn.ConfigureAwait(false)), MostAsked) is { } asked)
            {
                Passed?.Invoke(new ChatLedgerEntry(job.Chat.SessionId, job.Chat.WorkspaceId, job.Kind, job.At, asked, Outcome: null, Ask: null) { Subject = Of(job.Chat.SessionId)?.Subject });
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // The app closes.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Telling of a turn of chat {Id} without an entry failed", job.Chat.SessionId);
        }
    }

    /// <summary>
    /// Has the teller say what came of the turns once they are read, keeps their entries, and gives them to whoever waits for the turns:
    /// all at once, so a telling of several of the chats does not stop between them for a save.
    /// </summary>
    private async Task MakeAsync(List<Job> jobs)
    {
        var turns = await Task.WhenAll(jobs.Select(j => j.Turn)).ConfigureAwait(false);
        var worded = Enumerable.Range(0, jobs.Count).Where(i => jobs[i].Kind != LedgerKind.Stopped && turns[i] is { HasWords: true }).ToList();
        // One nobody saw end is asked about as finished: what its last words come to is the teller's to say, and that its end was not seen is said by whoever tells of the entry.
        var said = worded.Count == 0 ? []
            : await AskAsync([.. worded.Select(i => (jobs[i].Kind == LedgerKind.Failed ? "failed" : "finished", turns[i]!))],
                [.. worded.Select(i => Of(jobs[i].Chat.SessionId)?.Subject)]).ConfigureAwait(false);
        var made = new List<(Job Job, ChatLedgerEntry Entry)>();
        for (var i = 0; i < jobs.Count; i++)
        {
            var (outcome, ask, subject) = worded.IndexOf(i) is var at and >= 0 ? said[at] : default;
            var entry = new ChatLedgerEntry(jobs[i].Chat.SessionId, jobs[i].Chat.WorkspaceId, jobs[i].Kind, jobs[i].At,
                Plain(AskedFor(turns[i]), MostAsked), Plain(outcome, MostSaid), Plain(ask, MostSaid))
            {
                Subject = Plain(subject, MostSaid) ?? Of(jobs[i].Chat.SessionId)?.Subject, // not said anew, it is about the same
                Interrupted = turns[i]?.Interrupted == true,
            };
            if (await KeepAsync(entry).ConfigureAwait(false))
            {
                made.Add((jobs[i], entry));
            }
        }

        foreach (var (job, entry) in made)
        {
            End(job, entry);
            Raise(entry);
        }
    }

    /// <summary>
    /// What the user had the turn do: their own words, or the task Raven handed over for them. Null for a message from another chat (#487): an
    /// entry goes to the brains that act, where what a chat was asked stands as the user's wish.
    /// </summary>
    private string? AskedFor(LastTurn? turn) => turn is { AskedBy: { } sender } && !_fromRaven(sender) ? null : turn?.Asked;

    /// <summary>
    /// What was said in the turn that ended, from the chat's transcript, read off the caller's thread; null when there is nothing, or it
    /// could not be read. Begun as the turn ends, not when the teller is free for it: once the user answers, the chat's next turn writes
    /// into the same file, and a last reply written after this turn's end is that turn's, so nothing is known of this one then. A
    /// transcript with no reply since the turn began is read again a few times: Claude Code may still be writing it, and the last reply it
    /// has, if any, is of the turn before; one that is still from before the chat's last prompt after the last read gives nothing, as
    /// the turn said nothing of its own. Never faults; cancelled as the app closes.
    /// </summary>
    private async Task<LastTurn?> ReadAsync(SessionChanged change)
    {
        var chat = change.Current;
        var began = BeganAt(change);
        for (var read = 1; ; read++)
        {
            LastTurn? turn = null;
            try
            {
                turn = await Task.Run(() => _lastTurn(chat.TranscriptPath), _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Reading the last turn of chat {Id} failed", chat.SessionId);
            }

            if (turn?.At > chat.StateSince)
            {
                return null;
            }

            var behind = began is not null && (turn is null || turn.At < began);
            if (!behind)
            {
                return turn;
            }

            if (read == Reads)
            {
                // Nothing newer came. A reply from before the chat's last prompt is the turn before's: this turn wrote none of
                // its own (Esc at a prompt, a stop before its first word), and told as its outcome it would be false. One since
                // that prompt is this turn's own, said before a background job that then ended with no reaction to it: the job's
                // end only made it look behind. With no prompt seen in this run, what is there is taken.
                return chat.TurnStartedAt is null || turn?.At >= chat.TurnStartedAt ? turn : null;
            }

            await Task.Delay(ReadAgainAfter, _time, _stop.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// When the turn that ended began: at the chat's last prompt or, when that was later, at the end of the background job it reacts to:
    /// Claude Code starts such a turn with no prompt. Null when neither was seen. The snapshot before has the job's end: the engine keeps
    /// it only while the chat waits for that reaction, until the reaction takes a step or its request is read, and no longer once the turn is
    /// over. A reaction that took a step therefore counts from the chat's last prompt.
    /// </summary>
    private static DateTimeOffset? BeganAt(SessionChanged change)
    {
        var asked = change.Current.TurnStartedAt;
        return change.Previous?.JobsEndedAt is { } jobEnded && (asked is null || jobEnded > asked) ? jobEnded : asked;
    }

    /// <summary>
    /// What the teller says came of each turn, and what it asks of the user, in their order; neither for one it gave no line, as when it
    /// failed or ran out of time. Its lines go to the turns by number, or, when it numbered none, in order, as the news's do (#303).
    /// </summary>
    private async Task<(string? Outcome, string? Ask, string? Subject)[]> AskAsync(IReadOnlyList<(string What, LastTurn Turn)> turns, IReadOnlyList<string?> subjects)
    {
        await RefreshNotesAsync().ConfigureAwait(false);
        var asked = _time.GetTimestamp();
        var reply = new StringBuilder();
        var cut = false;
        using var limit = new CancellationTokenSource(TellerLimit, _time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, limit.Token);
        try
        {
            var question = RavenPanelViewModel.StandingWishes(_notes?.For(null, []) ?? []) + RavenPanelViewModel.SummaryPrompt("Turns ended", turns, subjects);
            await foreach (var e in _teller.AskAsync(question, both.Token).ConfigureAwait(false))
            {
                switch (e)
                {
                    case BrainText { Delta: var piece }:
                        reply.Append(piece);
                        break;
                    case BrainNotice or BrainFailed:
                        _logger.LogWarning("The chat ledger's teller: {What}", e);
                        cut |= e is BrainFailed or BrainNotice { Warning: true };
                        break;
                }
            }
        }
        catch (Exception ex) when (!_stop.IsCancellationRequested)
        {
            cut = true;
            if (limit.IsCancellationRequested)
            {
                _logger.LogWarning("The chat ledger's teller took longer than {Seconds:0} seconds and was given up", TellerLimit.TotalSeconds);
            }
            else
            {
                _logger.LogWarning(ex, "The chat ledger's teller failed");
            }
        }

        var said = new (string? Outcome, string? Ask, string? Subject)[turns.Count];
        var loose = new List<(string? Outcome, string? Ask, string? Subject)>(); // the lines with no number: theirs in order only if none had one
        var numbered = false;
        var lines = reply.ToString().Split('\n');
        foreach (var line in cut ? lines[..^1] : lines) // the last line, when a failure cut it off, may be half a headline
        {
            var (number, outcome, ask, subject) = RavenPanelViewModel.SummedWithSubject(line);
            var empty = outcome.Length + ask.Length == 0;
            if (number is { } n && n >= 1 && n <= said.Length)
            {
                numbered = true;
                if (!empty && said[n - 1].Outcome is null)
                {
                    said[n - 1] = (outcome, ask, subject);
                }
            }
            else if (number is null && !empty)
            {
                loose.Add((outcome, ask, subject));
            }
        }

        if (!numbered)
        {
            loose.Take(said.Length).ToList().CopyTo(said);
        }

        _logger.LogInformation("The chat ledger's teller worded {Said} of {Count} turns in {Ms:0} ms", said.Count(s => s.Outcome is not null), turns.Count,
            _time.GetElapsedTime(asked).TotalMilliseconds);
        return said;
    }

    /// <summary>
    /// The notes are as their file has them now, before a question to the teller goes with them (#498), as the panel has it before one of the user's: after a
    /// start of the app nothing has read them until the user asks Raven something, and the file may be changed by hand. Read on a pool thread, and waited
    /// for no longer than there. Never faults: while they cannot be read the question goes with those last read, and the notes say why in the log.
    /// </summary>
    private Task RefreshNotesAsync() => _notes is { } notes
        ? Task.WhenAny(Task.Run(notes.Refresh), Task.Delay(RavenPanelViewModel.NotesWait, _time, _stop.Token)) : Task.CompletedTask;

    /// <summary>
    /// The text on one line, with no square bracket: the entries go into a bracketed block of what a brain is told, which a chat's words must
    /// not be able to close. And no longer than <paramref name="most"/>, whatever the teller wrote. Null for nothing.
    /// </summary>
    private static string? Plain(string? text, int most) =>
        TextCut.OneLine(text) is { Length: > 0 } line ? TextCut.CutAtWord(line.Replace('[', '(').Replace(']', ')'), most) : null;

    /// <summary>
    /// The entry is its chat's now, and saved; one that cannot be saved is kept until the app closes. False when the chat has the entry
    /// of a later turn already: this one is dropped, and its turn has none.
    /// </summary>
    private async Task<bool> KeepAsync(ChatLedgerEntry entry)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(entry.SessionId, out var known) && known.At > entry.At)
            {
                return false;
            }

            _entries[entry.SessionId] = entry;
        }

        try
        {
            await _store.SaveAsync(entry, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!_stop.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Saving the ledger entry of chat {Id} failed; it is kept until the app closes", entry.SessionId);
        }

        return true;
    }

    /// <summary>The turn has its entry, or gets none: whoever waits for it goes on.</summary>
    private void End(Job job, ChatLedgerEntry? entry)
    {
        lock (_lock)
        {
            if (_pending.GetValueOrDefault(job.Chat.SessionId) == job)
            {
                _pending.Remove(job.Chat.SessionId);
            }
        }

        job.Done.TrySetResult(entry);
    }

    /// <summary>Raises <see cref="Changed"/>, outside the lock; a listener that fails does not cost the entries after it.</summary>
    private void Raise(ChatLedgerEntry entry)
    {
        try
        {
            Changed?.Invoke(entry);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing the ledger entry of chat {Id} failed", entry.SessionId);
        }
    }

    public void Dispose()
    {
        _subscription.Dispose();
        List<Job> open;
        lock (_lock)
        {
            _disposed = true;
            open = [.. _pending.Values, .. _jobs];
            _pending.Clear();
            _jobs.Clear();
        }

        _stop.Cancel();
        foreach (var job in open)
        {
            job.Done.TrySetResult(null);
        }
    }

    /// <summary>A turn that ended, until its entry is made. It is known by when it ended, as the news of it is.</summary>
    /// <param name="at">When its chat came to rest; of one that was caught up with, when its last words were written.</param>
    private sealed class Job(SessionSnapshot chat, LedgerKind kind, DateTimeOffset at, Task<LastTurn?> turn)
    {
        public SessionSnapshot Chat { get; } = chat;

        public LedgerKind Kind { get; } = kind;

        /// <summary>What was said in it (<see cref="ReadAsync"/>): read since it ended, however long it waits here for the teller.</summary>
        public Task<LastTurn?> Turn { get; } = turn;

        public DateTimeOffset At { get; } = at;

        /// <summary>The entry, null for a turn that gets none. What waits for it goes on elsewhere: it may be set under a lock.</summary>
        public TaskCompletionSource<ChatLedgerEntry?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
