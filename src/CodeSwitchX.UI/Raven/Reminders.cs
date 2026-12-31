using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.UI.Raven;

/// <summary>What a piece of work waits for the user with.</summary>
internal enum WaitingFor
{
    Answer,
    Permission,

    /// <summary>It failed, and nothing has gone on in it since.</summary>
    Failed,
}

/// <summary>A piece of work that waits for the user (#538): one for a chat, however much it asks.</summary>
/// <param name="Since">When it began to wait. With another one it is another thing: its chat has had another turn, or asks something else.</param>
/// <param name="Work">What it is about, as Raven names it ("the lamp that flickers").</param>
/// <param name="OnCard">It stands on a card in the talk.</param>
internal sealed record WaitingThing(string SessionId, DateTimeOffset Since, Guid? Project, string ProjectName, string Work, WaitingFor For, bool OnCard = false);

/// <summary>Where the reminders of a thing stand, as it is saved.</summary>
/// <param name="Times">How often it was reminded of.</param>
/// <param name="OnIt">The user has it in hand: no more of it until its chat has had another turn.</param>
/// <param name="Anyway">It is reminded of though everything is snoozed: the user asked for this one again.</param>
/// <param name="Phoned">The phone was told of it (#540), which it is once.</param>
internal sealed record ReminderRecord(string SessionId, DateTimeOffset Since, int Times, DateTimeOffset Due, DateTimeOffset? SnoozedUntil = null, bool OnIt = false, bool Anyway = false,
    bool Phoned = false);

/// <param name="SnoozedUntil">Everything is.</param>
/// <param name="AwaySince">Since when the user is not at the PC; null while they are (#540).</param>
internal sealed record RemindersState(DateTimeOffset? SnoozedUntil, IReadOnlyList<ReminderRecord> Things, DateTimeOffset? AwaySince = null);

/// <summary>
/// When Raven comes back to what waits for the user (#538): ten minutes after it was first told, again after thirty, then once an hour. When one thing is due, all that waits is named, and the
/// clocks of all of it move on: there are never two reminders within ten minutes. It only keeps the time; the panel says what waits, and tells it. Not thread-safe: the UI thread's.
/// </summary>
internal sealed class Reminders
{
    /// <summary>From when a thing is first told to the first reminder of it; and the least there is between two reminders.</summary>
    internal static readonly TimeSpan First = TimeSpan.FromMinutes(10);

    internal static readonly TimeSpan Second = TimeSpan.FromMinutes(30);

    internal static readonly TimeSpan Hourly = TimeSpan.FromHours(1);

    /// <summary>With which reminder of a thing the phone is told of it (#540).</summary>
    internal const int PhoneFrom = 3;

    /// <summary>How long a snooze is when no time is said.</summary>
    internal static readonly TimeSpan Snoozed = TimeSpan.FromHours(1);

    /// <summary>How long what was waiting before a restart is kept in the file when it is not seen again.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(7);

    private readonly TimeProvider _time;
    private readonly RemindersFile? _file;
    private readonly DateTimeOffset _began;
    private readonly List<(WaitingThing Thing, ReminderRecord At)> _things = [];

    /// <summary>What was waiting as the app was last closed, until it is seen again.</summary>
    private readonly List<ReminderRecord> _before;

    private DateTimeOffset? _snoozedUntil;
    private DateTimeOffset? _awaySince;
    private DateTimeOffset? _last;
    private bool _back;
    private IReadOnlyList<string> _named = [];

    /// <summary>How things stood before the last reminder (<see cref="TakeBack"/>).</summary>
    private (List<ReminderRecord> Things, DateTimeOffset? Last, bool Back)? _beforeTold;

    /// <param name="file">What was waiting before the app was closed, and where it stands is kept; null to keep nothing.</param>
    public Reminders(TimeProvider time, RemindersFile? file = null)
    {
        _time = time;
        _file = file;
        _began = time.GetUtcNow();
        var saved = file?.Load() ?? new RemindersState(null, []);
        (_snoozedUntil, _awaySince) = (saved.SnoozedUntil, saved.AwaySince);
        _before = [.. saved.Things];
    }

    /// <summary>Everything is snoozed now: what is merely asked at the end of a turn waits it out too.</summary>
    public bool IsSnoozed => _snoozedUntil > _time.GetUtcNow();

    /// <summary>Since when the user is away, while the PC is locked; null while they are there. It outlives a restart of the app: a build may restart it behind the lock (#540).</summary>
    public DateTimeOffset? AwaySince
    {
        get => _awaySince;
        set
        {
            if (_awaySince != value)
            {
                _awaySince = value;
                Save();
            }
        }
    }

    /// <summary>Whether the user is still to be reminded of the thing: not once they are on it, or want to hear no more of it for now.</summary>
    public bool Follows(WaitingThing thing) => _things.Exists(t => IsSame(thing, t.At) && !IsQuiet(t.At, _time.GetUtcNow()) && (!IsSnoozed || t.At.Anyway));

    /// <summary>What waits now. What is no longer among it is done with; what is new was told just now.</summary>
    public void See(IReadOnlyList<WaitingThing> waiting)
    {
        var now = _time.GetUtcNow();
        // Its window closed and opened again it may be the same question still: that the user is on it, or wants to hear no more of it for now, holds; and that the phone was told.
        _before.AddRange(_things.Where(t => (IsQuiet(t.At, now) || t.At.Phoned) && !waiting.Any(w => IsSame(w, t.At))).Select(t => t.At));
        var changed = _things.RemoveAll(t => !waiting.Any(w => IsSame(w, t.At))) > 0;
        foreach (var thing in waiting)
        {
            if (_things.FindIndex(t => IsSame(thing, t.At)) is var known and >= 0)
            {
                _things[known] = (thing, _things[known].At); // it may be named otherwise by now
                continue;
            }

            var before = _before.Find(b => IsSame(thing, b));
            if (before is null && thing.Since < _began && !thing.OnCard)
            {
                continue; // from before the start of the app, and not reminded of then: every old question on the Yard would come up
            }

            var due = Later(now + First, before is null ? _snoozedUntil : before.Due);
            _things.Add((thing, before is null ? new ReminderRecord(thing.SessionId, thing.Since, 0, due) : before with { Due = due }));
            _before.Remove(before!);
            changed = true;
        }

        if (changed)
        {
            Save();
        }
    }

    /// <summary>What a reminder is to name now, the longest waiting first; none when none is due.</summary>
    /// <param name="may">Whether a thing may be told now: not one of a muted project, or of the one on screen. It stays due.</param>
    public IReadOnlyList<WaitingThing> Due(Func<WaitingThing, bool> may)
    {
        var now = _time.GetUtcNow();
        if (!_back && _last is { } last && now - last < First && now >= last)
        {
            return [];
        }

        var open = _things.FindAll(t => !IsQuiet(t.At, now) && (!IsSnoozed || t.At.Anyway) && (!_back || t.At.Due <= now) && may(t.Thing));
        return open.Exists(t => t.At.Due <= now) ? [.. open.OrderBy(t => t.Thing.Since).Select(t => t.Thing)] : [];
    }

    /// <summary>How often the one of these that was named most often was: by it a reminder is worded. 0 for what waits as the user is back.</summary>
    public int Step(IReadOnlyList<WaitingThing> named) =>
        _back ? 0 : _things.Where(t => named.Contains(t.Thing)).Select(t => t.At.Times + 1).DefaultIfEmpty(1).Max();

    /// <summary>The user was told of these: their clocks move on.</summary>
    public void Told(IReadOnlyList<WaitingThing> named)
    {
        var now = _time.GetUtcNow();
        _beforeTold = ([.. _things.Select(t => t.At)], _last, _back);
        Change(t => named.Contains(t.Thing), at => (_back ? 0 : at.Times + 1) is var times ? at with { Times = times, Due = now + Gap(times) } : at);
        _named = [.. named.Select(n => n.SessionId)];
        (_last, _back) = (now, false);
        Save();
    }

    /// <summary>What the phone is to be told of now (#540), the longest waiting first; none when there is nothing new for it.</summary>
    /// <param name="may">As for <see cref="Due"/>.</param>
    /// <param name="awaySince">Since when the user is away; null while the PC is not locked.</param>
    public IReadOnlyList<WaitingThing> ForPhone(Func<WaitingThing, bool> may, DateTimeOffset? awaySince)
    {
        var now = _time.GetUtcNow();
        var open = _things.FindAll(t => !IsQuiet(t.At, now) && (!IsSnoozed || t.At.Anyway) && may(t.Thing));
        return open.Exists(IsDue) ? [.. open.OrderBy(t => t.Thing.Since).Select(t => t.Thing)] : [];

        // Where much comes up, each reminder names all of it, and three are soon over: the time counts too.
        // What waited before that the user knew of as they left. Behind it nothing is said, so there it goes by the time and not by the reminders.
        bool IsDue((WaitingThing Thing, ReminderRecord At) t) =>
            !t.At.Phoned && (awaySince is { } away ? t.Thing.Since >= away && now - t.Thing.Since >= First : t.At.Times >= PhoneFrom && now - t.Thing.Since >= First + Second + Hourly);
    }

    /// <summary>The phone was told of these.</summary>
    public void Phoned(IReadOnlyList<WaitingThing> told)
    {
        if (Change(t => told.Any(w => IsSame(w, t.At)), at => at with { Phoned = true })) // one answered while its message was on its way is gone
        {
            Save();
        }
    }

    /// <summary>The last reminder was not heard: it is due as before.</summary>
    public void TakeBack()
    {
        if (_beforeTold is { } before)
        {
            Change(t => before.Things.Exists(b => IsSame(b, t.At)), at => before.Things.Find(b => IsSame(b, at))! with { Phoned = at.Phoned });
            (_last, _back, _beforeTold) = (before.Last, before.Back, null);
            Save();
        }
    }

    /// <summary>The user is back at the PC: all that waits is told at once, as if for the first time.</summary>
    /// <param name="heard">Whether the user has heard of the chat's thing since: that was its first time.</param>
    public void Back(Func<string, bool>? heard = null)
    {
        var now = _time.GetUtcNow();
        Change(_ => true, at => at with { Times = 0, Due = heard?.Invoke(at.SessionId) == true ? now + First : now });
        _back = _things.Exists(t => t.At.Due <= now);
    }

    /// <summary>The user was told of the chat's thing otherwise, before what waits was.</summary>
    public void Heard(string sessionId) => Change(t => _back && t.Thing.SessionId == sessionId, at => at with { Due = _time.GetUtcNow() + First });

    /// <summary>Nothing of what waits is to be told as the user is back: what is told later goes by the rhythm.</summary>
    public void BackIsOver() => _back = false;

    /// <summary>What waits as the user is back was told otherwise, or there is nothing of it to tell.</summary>
    public void BackIsTold(IReadOnlyList<WaitingThing> told)
    {
        if (_back)
        {
            Told(told);
        }
    }

    /// <summary>No reminder of the chat's thing for a while, or of anything.</summary>
    /// <param name="sessionId">Null for everything, and what comes up meanwhile.</param>
    /// <returns>Whether there is such a thing.</returns>
    public bool Snooze(string? sessionId, TimeSpan time)
    {
        var until = _time.GetUtcNow() + time;
        if (sessionId is null)
        {
            _snoozedUntil = until;
            Change(_ => true, at => at with { Due = until, Anyway = false });
        }
        else if (!Change(t => t.Thing.SessionId == sessionId, at => at with { SnoozedUntil = until, Due = until, Anyway = until < _snoozedUntil }))
        {
            return false;
        }

        Save();
        return true;
    }

    /// <summary>The user has it in hand: no reminder of it until its chat has had another turn.</summary>
    /// <param name="sessionId">Null for what the last reminder named.</param>
    /// <returns>What it is of; none when nothing of it waits.</returns>
    public IReadOnlyList<WaitingThing> OnIt(string? sessionId)
    {
        bool Of((WaitingThing Thing, ReminderRecord At) t) => sessionId is null ? _named.Contains(t.Thing.SessionId) : t.Thing.SessionId == sessionId;
        if (Change(Of, at => at with { OnIt = true }))
        {
            Save();
        }

        return [.. _things.Where(Of).Select(t => t.Thing)];
    }

    /// <summary>The reminders go on, of one thing or of everything.</summary>
    /// <returns>Whether there is such a thing.</returns>
    public bool Resume(string? sessionId)
    {
        var soon = _time.GetUtcNow() + First;
        if (sessionId is null)
        {
            _snoozedUntil = null;
        }

        var any = Change(t => sessionId is null || t.Thing.SessionId == sessionId,
            at => at with { SnoozedUntil = null, OnIt = false, Anyway = IsSnoozed, Due = at.Due > soon ? soon : at.Due });
        Save();
        return any;
    }

    private bool Change(Func<(WaitingThing Thing, ReminderRecord At), bool> which, Func<ReminderRecord, ReminderRecord> to)
    {
        var any = false;
        for (var i = 0; i < _things.Count; i++)
        {
            if (which(_things[i]))
            {
                _things[i] = (_things[i].Thing, to(_things[i].At));
                any = true;
            }
        }

        return any;
    }

    private void Save() => _file?.Save(new RemindersState(_snoozedUntil, [.. _things.Select(t => t.At), .. _before.Where(b => b.Due > _time.GetUtcNow() - Kept)], _awaySince));

    private static TimeSpan Gap(int times) => times switch { 0 => First, 1 => Second, _ => Hourly };

    private static bool IsQuiet(ReminderRecord at, DateTimeOffset now) => at.OnIt || at.SnoozedUntil > now;

    /// <summary>A prompt's card and the Yard's row have the time from two hooks, a moment apart: its card gone to VS Code, it is the same prompt still.</summary>
    private static bool IsSame((string SessionId, DateTimeOffset Since) one, ReminderRecord at) => at.SessionId == one.SessionId && (at.Since - one.Since).Duration() <= ChatAsks.ExplainWindow;

    private static bool IsSame(WaitingThing thing, ReminderRecord at) => IsSame((thing.SessionId, thing.Since), at);

    private static bool IsSame(ReminderRecord one, ReminderRecord at) => IsSame((one.SessionId, one.Since), at);

    private static DateTimeOffset Later(DateTimeOffset one, DateTimeOffset? other) => other > one ? other.Value : one;
}
