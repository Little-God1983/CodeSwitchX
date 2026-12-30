using System.Text;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>The one talk (#534): what was said lately, and what it was about.</summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>What was said (#536).</summary>
    private readonly RavenTalk _talk;

    /// <summary>Keeps an exchange for a conversation that begins anew. One nothing was answered to is kept too: the user said it.</summary>
    /// <param name="replied">What the brain itself said, and no tool's card.</param>
    private void KeepExchange(string? user, IReadOnlyList<RavenLogEntry> replied) => _talk.Add(user, string.Join(" ", replied.Select(e => e.Text)));

    /// <summary>The page with the reports (#537); null for none.</summary>
    public ReportsViewModel? Reports { get; }

    /// <summary>The reports of the days before today (#537), in front of a conversation that begins anew. "" for none.</summary>
    private string DaysBefore(DateTimeOffset now) => _reports is { } reports ? ReportWords.LastDays(reports.All, WorkDay.Of(now, _time.LocalTimeZone)) : "";

    /// <summary>What was done and decided today (#536), in front of a conversation that begins anew: the one before it had seen it happen. "" for nothing.</summary>
    private string Today(DateTimeOffset now) => _day is { } day ? DayWords.Today(day.Lines, now, _time.LocalTimeZone, day.IsUnread) : "";

    /// <summary>The last exchanges, in front of a conversation that begins anew: each on one line with no square bracket, so none can end the block. "" for none.</summary>
    private string TalkSoFar()
    {
        if (_talk.Recent is not { Count: > 0 } said)
        {
            return "";
        }

        // Of today it needs no saying; from another day, "it" may mean something else by now.
        var (now, zone) = (_time.GetUtcNow(), _time.LocalTimeZone);
        var when = WorkDay.When(said[^1].At, now, zone);
        var text = new StringBuilder("[You begin a new conversation here, and the user does not notice. What the two of you said last");
        text.Append(WorkDay.Of(said[^1].At, zone) == WorkDay.Of(now, zone) ? ", oldest first:" : $", {char.ToLowerInvariant(when[0])}{when[1..]}, oldest first:");
        foreach (var (_, user, raven, _) in said)
        {
            if (user is not null)
            {
                text.Append("\nUser: ").Append(Side(user));
            }

            if (raven.Length > 0)
            {
                text.Append("\nYou: ").Append(Side(raven));
            }
        }

        return text.Append("]\n").ToString();

        static string Side(string said) => TextCut.CutAtWord(TextCut.OneLine(said), RavenTalk.MostOfASide).Replace('[', '(').Replace(']', ')');
    }

    /// <summary>
    /// The user's words, or a tool of their question's turn, were about a project (#534), and maybe a chat of it: it comes first in what Raven is told, what finishes there is said
    /// for a while (<see cref="TalkLasts"/>), and Raven tells less of what it is about. UI thread.
    /// </summary>
    public void TalkedAbout(Guid? workspaceId, string? sessionId = null)
    {
        if (sessionId is not null || (workspaceId is not null && workspaceId != _talkedAbout?.Project))
        {
            _inMind = sessionId; // a project named without its work: "it" is none in particular
        }

        if (workspaceId is { } project)
        {
            _talkedAbout = (project, _time.GetUtcNow());
        }

        if (sessionId is not null)
        {
            _lastOn[sessionId] = _time.GetUtcNow();
        }
    }

    /// <summary>The project last talked about, and when. UI thread.</summary>
    private (Guid Project, DateTimeOffset At)? _talkedAbout;

    /// <summary>When the user last said something of a chat to Raven, by the chat. UI thread.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastOn = new(StringComparer.Ordinal);

    /// <summary>The chat whose work was spoken of last, by the user or in what the app read out: "it" means that. Null when it is none in particular. UI thread.</summary>
    private string? _inMind;

    /// <summary>How the work of a chat is named now, by how long ago the user was on it (<see cref="WorkNames"/>).</summary>
    /// <param name="entry">What the ledger has of the chat's last turn; null for nothing.</param>
    /// <param name="since">When the user may have been on it at the latest, where nothing better is known: after a restart, the end of the turn before.</param>
    /// <param name="alone">It is all that is told: else each is named, and none has the room for a reminder.</param>
    /// <param name="asked">What it was asked last, and when; null when that is not known.</param>
    private WorkName WorkOf(string sessionId, string projectName, string title, DateTimeOffset? askedAt, ChatLedgerEntry? entry, DateTimeOffset? since, bool alone, (string Words, DateTimeOffset? At)? asked)
    {
        DateTimeOffset? told = _lastOn.TryGetValue(sessionId, out var at) ? at : null;
        var lastOn = told is null || askedAt > told ? askedAt : told;
        return WorkNames.Of(projectName, entry?.Subject, title, alone ? lastOn ?? since : null, _time.GetUtcNow(), _inMind == sessionId, asked?.Words,
            asked?.At is { } then ? (then, _time.LocalTimeZone) : null);
    }

    /// <summary>The same for a line of news, which has room for what it was asked.</summary>
    private WorkName WorkOf(ChatNewsLine line, bool alone)
    {
        var entry = _ledger?.Of(line.SessionId);
        // The ledger has the turn before while the chat still is in this one, as where it stops on a prompt: what that was asked is done (#536).
        var isOfBefore = entry is null || entry.At < line.At;
        return WorkOf(line.SessionId, line.Workspace, line.Title, line.AskedAt, entry, isOfBefore ? entry?.At : null, alone,
            isOfBefore ? SentSince(line.SessionId, entry?.At) : entry?.Asked is { } asked ? (asked, line.AskedAt) : null);
    }

    /// <summary>What the chat was sent after a turn of it had ended, the last of it, by the record of the day (#536); null for nothing.</summary>
    private (string Words, DateTimeOffset? At)? SentSince(string sessionId, DateTimeOffset? ended) =>
        _day?.Lines.LastOrDefault(l => l.Kind == DayLineKind.Sent && l.SessionId == sessionId && (ended is null || l.At > ended)) is { } sent ? (sent.Text, sent.At) : null;

    /// <summary>For how long after the talk on a project what merely finishes there is said aloud (<see cref="SpeakNews"/>).</summary>
    internal static readonly TimeSpan TalkLasts = TimeSpan.FromMinutes(15);

    /// <summary>A project the user names in their words is talked about: the last one named, when there are several.</summary>
    private void NoteTalkedAboutIn(string text)
    {
        var named = Chats.Where(c => c.WorkspaceId is not null)
            .Select(c => (Chat: c, At: LastNamed(text, c.Name))).Where(c => c.At >= 0).ToList();
        if (named.Count > 0)
        {
            TalkedAbout(named.MaxBy(c => c.At).Chat.WorkspaceId);
        }
    }

    /// <summary>Where the words have the name last, as words of their own: "copier" names no "Pier". -1 for nowhere.</summary>
    private static int LastNamed(string text, string name)
    {
        for (var at = name.Length == 0 ? -1 : text.LastIndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0;
            at = at == 0 ? -1 : text.LastIndexOf(name, at + name.Length - 2, StringComparison.OrdinalIgnoreCase))
        {
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + name.Length == text.Length || !char.IsLetterOrDigit(text[at + name.Length])))
            {
                return at;
            }
        }

        return -1;
    }
}
