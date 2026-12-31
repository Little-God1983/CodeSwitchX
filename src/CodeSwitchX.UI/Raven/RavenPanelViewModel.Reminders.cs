using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using LittleGod.Speech.Speaking;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>Raven comes back to what waits for the user (<see cref="Reminders"/>, #538), and is quiet while the PC is locked.</summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>How often the panel looks what waits.</summary>
    internal static readonly TimeSpan RemindersLookEvery = TimeSpan.FromSeconds(15);

    /// <summary>How long after the PC was unlocked Raven tells what waits.</summary>
    internal static readonly TimeSpan BackAfter = TimeSpan.FromSeconds(10);

    /// <summary>Null when nothing is reminded of: without a file for where the reminders stand.</summary>
    private readonly Reminders? _reminders;

    private readonly ITimer? _remindersLook;

    /// <summary>What is due to be reminded of, as it was looked at last; looked at again as it is told.</summary>
    private IReadOnlyList<WaitingThing> _remindOf = [];

    /// <summary>The reminder in the talk: the next one takes its place.</summary>
    private RavenLogEntry? _reminded;

    /// <summary>The PC is locked, or was until a moment ago: nothing is said or sounded by itself.</summary>
    private bool _isAway;

    private bool _isLocked;

    private readonly IPcLock? _pcLock;

    /// <summary>How often the PC was locked: what began before one was cut off by it.</summary>
    private int _locks;


    /// <summary>Since when the user is away, or was until what waits is told to them: what came up after it nobody has heard of.</summary>
    private DateTimeOffset _awayAt;

    private bool _isLooking;

    /// <summary>What waits is told as the user is back: before the cards that came meanwhile, as it names them all.</summary>
    private bool _backDue;

    private ITimer? _backTimer;

    /// <summary>The chat whose card is read in place of naming what waits, and from when: until then nobody has heard of it.</summary>
    private (string SessionId, DateTimeOffset From)? _cardAsBack;

    /// <summary>What waited as the user came back was not told yet. A card that is not heard within a minute will not be: it was answered, or Raven muted.</summary>
    private bool IsBackUntold => _backDue || _backMissed || (_cardAsBack is { } card && !_heardSince.Contains(card.SessionId) && _time.GetUtcNow() - card.From < TimeSpan.FromMinutes(1));

    /// <summary>What was named as the user was back, and when: its news of before that is only written.</summary>
    private (DateTimeOffset At, string[] Chats) _toldAsBack = (default, []);

    /// <summary>The user is back, and the Yard could not be read: at the next look.</summary>
    private bool _backMissed;

    /// <summary>The chats whose card was read, or whose report told, since the PC was unlocked.</summary>
    private readonly HashSet<string> _heardSince = new(StringComparer.Ordinal);

    private void HeardOf(string sessionId)
    {
        _heardSince.Add(sessionId);
        _reminders?.Heard(sessionId);
    }

    private bool WasToldAsBack(ChatNewsLine line) => line.At <= _toldAsBack.At && _toldAsBack.Chats.Contains(line.SessionId);

    /// <summary>Raven reminds the user of what waits ("Remind me of what waits" in Settings).</summary>
    public bool Reminds
    {
        get;
        set
        {
            field = value;
            if (!value)
            {
                TakeSignAway();
            }
        }
    } = true;

    /// <summary>The app's own window is the active one: the project it shows is in front of the user.</summary>
    public bool IsWindowActive { get; set; }

    internal bool HasReminder => _remindOf.Count > 0 && Reminds && !IsMuted;

    /// <summary>Windows was locked or unlocked (UI thread).</summary>
    internal void SetLocked(bool locked)
    {
        if (_isLocked == locked)
        {
            return;
        }

        _isLocked = locked;
        _backTimer?.Dispose();
        _backTimer = null;
        if (locked)
        {
            // Locked again before what waits was told, it is still the first lock's. A PC that locks by itself was left before that (#540).
            IsAwaySince(_isAway || IsBackUntold ? _awayAt : _time.GetUtcNow() - (_pcLock?.Untouched ?? TimeSpan.Zero));
            TakeSignAway(); // it would stand on the lock screen

            _isAway = true;
            _locks++;
            _heardSince.Clear();
            DropWhatWasAsked();
            if (!_isReporting) // a report is written to its end, and said later as a whole
            {
                _digest?.Cancel(); // what Raven tells by itself stops; what of it was not begun with is told later
            }

            HushVoice(); // an answer still in the making too: it is written

            return;
        }

        _backTimer = _time.CreateTimer(_ => _dispatcher.Post(() => _ = IsBackAsync()), null, BackAfter, Timeout.InfiniteTimeSpan);
    }

    private void IsAwaySince(DateTimeOffset at)
    {
        _awayAt = at;
        if (_reminders is not null)
        {
            _reminders.AwaySince = at;
        }
    }

    /// <summary>
    /// Who asked for something, or was asked for a yes, has gone, and whoever is there now need not be the user. An answer of a chat's that was to be read out is only written. What was not
    /// read back to its end yet lets go of its yes by itself, as the voice is hushed.
    /// </summary>
    private void DropWhatWasAsked()
    {
        if (_requested is { ShownIn.IsMuted: true } muted)
        {
            _untold.Remove(muted); // it was to be read only as they asked for it
        }

        _requested = null;
        _offerToClose = null;
        DropNext();
        if (_asks?.Proposed is { } proposal && _asks.IsHeard(proposal))
        {
            _asks.Cancel(proposal);
        }

        if (_orders is { Standing: { } card, IsHeard: true })
        {
            LetGo(card);
        }
    }

    /// <summary>Every word of Raven's begins here: while the PC is locked it is only written.</summary>
    private ISpokenReply BeginReply(ReplyOptions options)
    {
        _heardAsking = null; // what was offered before it is not what a yes after it is for (#552)
        return _lastReply = _voice.Begin(options: _isLocked ? options with { Silent = true } : options);
    }

    /// <summary>The reply that was begun last (UI thread).</summary>
    private ISpokenReply? _lastReply;

    private async Task IsBackAsync()
    {
        if (_isLocked)
        {
            return;
        }

        if (_reminders is not null && Reminds)
        {
            await LookWhatWaitsAsync(back: true);
        }

        if (!_isLocked)
        {
            _isAway = false;
            if (_reminders is not null)
            {
                _reminders.AwaySince = null;
            }

            ScheduleNews(); // what came while the PC was locked, too
        }
    }

    /// <summary>Looks what waits, and whether to remind of it. Never faults.</summary>
    private async Task LookWhatWaitsAsync(bool back = false)
    {
        if (_isLooking)
        {
            _backMissed |= back; // told at the next look. Only on a stalled UI thread: a look is over long before the user counts as back
            return;
        }

        if (_reminders is null || (_isAway && !back && !(_isLocked && HasPhone)))
        {
            return;
        }

        _isLooking = true;
        if (_isLocked)
        {
            await LookBehindTheLockAsync();
            return;
        }

        back |= _backMissed;
        _backMissed = back;
        try
        {
            if (await WaitingNowAsync(back || _backDue) is { } waiting)
            {
                _backMissed = false;
                _reminders.See(waiting);
                if (back)
                {
                    _reminders.Back(_heardSince.Contains);
                    _backDue = true;
                }

                TakeSignAwayOnceOver(waiting);
                _remindOf = _reminders.Due(MayRemindOf);
                if (HasReminder)
                {
                    ScheduleNews();
                }
                else if (_backDue)
                {
                    BackIsOver();
                }

                _pendingReads.Add(TellPhoneAsync());
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Looking what waits for the user failed: it is looked at again in a moment");
        }
        finally
        {
            _isLooking = false;
        }
    }

    /// <summary>Behind the lock nothing is said and nothing shown: only the phone is told (#540). Never faults.</summary>
    private async Task LookBehindTheLockAsync()
    {
        try
        {
            if (await WaitingNowAsync(back: true) is { } waiting)
            {
                _reminders?.See(waiting);
                _pendingReads.Add(TellPhoneAsync());
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Looking what waits for the user behind the lock failed: it is looked at again in a moment");
        }
        finally
        {
            _isLooking = false;
        }
    }

    private void BackIsOver()
    {
        _backDue = false;
        _reminders?.BackIsOver();
    }

    /// <summary>
    /// What waits for the user now: the open cards, the chats that ended their turn on a question, and those that failed, one thing a chat. Null when the Yard cannot be read. A chat that waits
    /// with no card here is VS Code's to show, and one Raven keeps for GitHub issues is its own.
    /// </summary>
    /// <param name="back">The user is back at the PC: also the chats that began to wait while they were away, and whose card has gone to VS Code since. Nobody has heard of those.</param>
    private async Task<List<WaitingThing>?> WaitingNowAsync(bool back = false)
    {
        if (_ledger is not { } ledger || await ChatsNowAsync() is not { } chats)
        {
            return null;
        }

        var known = chats.ToDictionary(c => c.Id, StringComparer.Ordinal);
        string WorkOf(string id) => ledger.Of(id)?.Subject is { Length: > 0 } subject ? subject : known.TryGetValue(id, out var chat) ? Briefing.TitleOf(chat) : "";
        List<WaitingThing> waiting = [.. OpenCards().DistinctBy(c => c.Ask.SessionId).Select(c => new WaitingThing(c.Ask.SessionId, c.Ask.At, c.ShownIn?.WorkspaceId, c.ShownIn?.Name ?? "",
            WorkOf(c.Ask.SessionId), c.Permission is null ? WaitingFor.Answer : WaitingFor.Permission, OnCard: true))];
        var chatsLeft = chats.Where(c => !c.ForIssues && (c.State != SessionState.Ended || c.RunsHere) && !waiting.Exists(w => w.SessionId == c.Id)).ToList();
        waiting.AddRange(Briefing.AskedAtTurnsEnd(chatsLeft, EntriesNow(ledger))
            .Select(a => new WaitingThing(a.Chat.Id, a.Entry.At, a.Chat.WorkspaceId, a.Chat.Workspace, WorkOf(a.Chat.Id), WaitingFor.Answer)));
        // A failed turn's chat is stale after half an hour: it is the same failure still, from when it was.
        // After a restart only the ledger knows of it.
        waiting.AddRange(chatsLeft.Where(c => Briefing.Failed(c) || c is { State: SessionState.Stale, TurnFailed: true, KeepAliveTurn: false }
                || (ledger.Of(c.Id) is { Kind: LedgerKind.Failed, Ask: null or "" } last && Briefing.ToldByLastTurn(c, last)))
            .Select(c => new WaitingThing(c.Id, ledger.Of(c.Id) is { Kind: LedgerKind.Failed } failed ? failed.At : c.StateSince, c.WorkspaceId, c.Workspace, WorkOf(c.Id), WaitingFor.Failed)));
        if (back)
        {
            waiting.AddRange(chatsLeft.Where(c => c.NeedsYou && c.StateSince >= _awayAt)
                .Select(c => new WaitingThing(c.Id, c.StateSince, c.WorkspaceId, c.Workspace, WorkOf(c.Id), WaitingFor.Answer)));
        }

        return waiting;
    }

    /// <summary>Not of a muted project, and not of the one in front of the user.</summary>
    private bool MayRemindOf(WaitingThing thing) => !ChatOf(thing.Project).IsMuted && !(IsWindowActive && thing.Project is not null && thing.Project == _onScreen);

    /// <summary>Names what waits, in the place of the reminder before (<see cref="ReminderWords"/>). Never faults.</summary>
    private async Task TellReminderAsync(Task previous, CancellationToken floor)
    {
        ISpokenReply? spoken = null;
        try
        {
            await previous;
            if (floor.IsCancellationRequested || _reminders is not { } reminders)
            {
                return; // the user talks: it stays due
            }

            if (await WaitingNowAsync(_backDue) is not { } waiting)
            {
                _remindOf = []; // the Yard cannot be read: the next look finds it again
                return;
            }

            if (floor.IsCancellationRequested)
            {
                return;
            }

            reminders.See(waiting); // answered meanwhile, it is not named
            var due = reminders.Due(MayRemindOf);
            _remindOf = [];
            if (!Reminds || IsMuted || due.Count == 0)
            {
                BackIsOver();
                return;
            }

            var (asBack, awayAt) = (_backDue, _awayAt);
            if (asBack)
            {
                _backDue = false;
                if (due is [{ OnCard: true } only] && _untold.Exists(c => c.Ask.SessionId == only.SessionId))
                {
                    reminders.BackIsTold(due); // its card is read next, which says more
                    _cardAsBack = (only.SessionId, _time.GetUtcNow());
                    return;
                }

                _toldAsBack = (_time.GetUtcNow(), [.. due.Select(d => d.SessionId)]);
                _untold.RemoveAll(c => c != _requested && due.Any(d => d.SessionId == c.Ask.SessionId)); // named here; "next question" has each read
            }

            _offerToClose = null; // that would be two in a row (#539)
            var step = reminders.Step(due);
            var text = ReminderWords.Of(due, step, _time.GetUtcNow());
            if (_reminded is { } before)
            {
                Drop(before);
            }

            NoLongerAsked();
            _voice.Expect();
            var sounded = false;
            spoken = BeginReply(new ReplyOptions { OnFirstAudio = _ => Volatile.Write(ref sounded, true) });
            _reminded = AddSaid(text, due is [var one] ? ChatOf(one.Project) : YardChat, spoken);
            spoken.Add(text);
            (_newsProject, _newsReply) = (due.DistinctBy(d => d.Project).Count() == 1 ? ChatOf(due[0].Project) : null, spoken); // its project muted, it stops
            _inMind = due is [var alone] ? alone.SessionId : null;
            reminders.Told(due);
            _pendingReads.Add(TellAgainUnheardAsync(spoken, () => Volatile.Read(ref sounded), asBack, awayAt, floor));
            Tell(ReminderWords.Fact(due));
            ShowSign(due, step, text);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reminding the user of what waits failed");
        }
        finally
        {
            spoken?.Complete();
            _telling = false;
            UpdateState();
        }
    }

    /// <summary>A report whose first sound the lock came before, to be said as the user is back.</summary>
    /// <param name="Aloud">What it is of was asked for aloud: it is said while muted too (#242).</param>
    /// <param name="Lines">What the user said for it, and what it asks them; null for nothing.</param>
    private sealed record CutReport(string SessionId, RavenChat Project, string Text, bool Aloud, IReadOnlyList<ExchangeLine> Lines, string? Asks);

    private readonly List<CutReport> _cutReports = [];

    /// <summary>The brain is writing a report.</summary>
    private bool _isReporting;

    /// <summary>The PC was locked before a sound of the report came: nobody has heard it, though its brain has told it.</summary>
    /// <param name="locks"><see cref="_locks"/> as it began.</param>
    private async Task KeepReportAsync(ISpokenReply spoken, CutReport report, int locks, Func<bool> hasSounded)
    {
        await spoken.Played.ConfigureAwait(false);
        await OnUiAsync(() =>
        {
            if (_locks != locks && !hasSounded())
            {
                if (ReferenceEquals(_questionStands, spoken))
                {
                    NoLongerAsked(); // nobody heard that either
                }

                _cutReports.Add(report);
                ScheduleNews();
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Says a report the lock cut off; it stands in the talk already. Never faults.</summary>
    private async Task SayCutReportAsync(Task previous, CutReport report, CancellationToken floor)
    {
        ISpokenReply? spoken = null;
        try
        {
            await previous;
            if (floor.IsCancellationRequested)
            {
                return; // the user talks: it is said after that
            }

            _cutReports.Remove(report);
            if (!MaySpeak(report.Aloud) || report.Project.IsMuted)
            {
                return;
            }

            NoLongerAsked();
            _voice.Expect(evenMuted: report.Aloud);
            var sounded = false;
            spoken = BeginReply(new ReplyOptions { EvenMuted = report.Aloud, OnFirstAudio = _ => Volatile.Write(ref sounded, true) });
            (_newsProject, _newsReply) = (report.Project, spoken); // its project muted, it stops
            spoken.Add(report.Text);
            HeardOf(report.SessionId);
            _followUpWaits.Add(KeepReportAsync(spoken, report, _locks, () => Volatile.Read(ref sounded)));
            spoken.Complete(); // so it is known whether anything is left out
            if (report.Asks is { } asks && _orders.Standing is null && (IsTalkShown || !spoken.IsCut))
            {
                StandsAsked(spoken, report.Lines, asks, report.Text);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Saying a report again after the lock failed");
        }
        finally
        {
            spoken?.Complete();
            _telling = false;
            UpdateState();
        }
    }

    /// <summary>A reminder the user talked over before a sound of it came was none: it is due again.</summary>
    private async Task TellAgainUnheardAsync(ISpokenReply spoken, Func<bool> hasSounded, bool asBack, DateTimeOffset awayAt, CancellationToken floor)
    {
        await spoken.Played.ConfigureAwait(false);
        await OnUiAsync(() =>
        {
            if (floor.IsCancellationRequested && !hasSounded())
            {
                _reminders?.TakeBack();
                if (asBack)
                {
                    (_backDue, _toldAsBack, _awayAt) = (true, (default, []), awayAt);
                    if (_isLocked)
                    {
                        IsAwaySince(awayAt);
                    }
                }
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// The user wants to hear no more of what waits for a while, of one chat or of everything, or has it in hand. What Raven says of it.
    /// </summary>
    /// <param name="chat">Null for everything; with <paramref name="time"/> null, for what the last reminder named.</param>
    /// <param name="time">Null when the user is on it: until the chat has had another turn. Zero to be reminded again.</param>
    internal async Task<string> SnoozeAsync(YardChat? chat, TimeSpan? time)
    {
        if (_reminders is not { } reminders || !Reminds)
        {
            return "The reminders are turned off (\"remind me of what waits\" in Settings): there is nothing to snooze.";
        }

        if (await WaitingNowAsync(back: chat is null && time is null) is { } waiting) // "I'm on it" may be for one named as they were back, which is VS Code's to show
        {
            reminders.See(waiting);
        }

        _remindOf = [];
        var of = chat is null ? "" : $" of {WorkNames.InSentence(Briefing.TitleOf(chat))} in {WorkNames.InSentence(chat.Workspace)}";
        if (time is not { } span)
        {
            return reminders.OnIt(chat?.Id) switch
            {
                [] => $"Nothing{of} waits that you would be reminded of.",
                [var one] => $"Fine, no more reminders of {WorkNames.InSentence(one.Work)} until something new comes of it.",
                var several => $"Fine, no more reminders of those {several.Count} until something new comes of them.",
            };
        }

        if (span <= TimeSpan.Zero)
        {
            return reminders.Resume(chat?.Id) || chat is null
                ? $"You are reminded{(of.Length > 0 ? of : " of what waits")} again."
                : $"Nothing{of} waits that you would be reminded of.";
        }

        return reminders.Snooze(chat?.Id, span)
            ? $"No reminders{of} for {ReminderWords.Exactly(span)}."
            : $"Nothing{of} waits that you would be reminded of.";
    }
}
