using System.Text;
using CodeSwitchX.Core;

namespace CodeSwitchX.UI.Raven;

/// <summary>The one talk (#534): what was said lately, and what it was about.</summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>How many exchanges a new conversation of the brain's begins with.</summary>
    internal const int MostExchanges = 10;

    /// <summary>The most characters of one side of an exchange: a spoken request whole, and an answer as long as Raven gives one.</summary>
    private const int MostOfASide = 2000;

    /// <summary>What was said last, word for word, the oldest first: the user's words, null for what Raven said to a report, and Raven's. UI thread.</summary>
    private readonly List<(string? User, string Raven)> _exchanges = [];

    /// <summary>Keeps an exchange for a conversation that begins anew. One nothing was answered to is kept too: the user said it.</summary>
    /// <param name="replied">What the brain itself said, and no tool's card.</param>
    private void KeepExchange(string? user, IReadOnlyList<RavenLogEntry> replied)
    {
        _exchanges.Add((user, string.Join(" ", replied.Select(e => e.Text))));
        if (_exchanges.Count > MostExchanges)
        {
            _exchanges.RemoveAt(0);
        }
    }

    /// <summary>The last exchanges, in front of a conversation that begins anew: each on one line with no square bracket, so none can end the block. "" for none.</summary>
    private string TalkSoFar()
    {
        if (_exchanges.Count == 0)
        {
            return "";
        }

        var text = new StringBuilder("[You begin a new conversation here, and the user does not notice. What the two of you said last, oldest first:");
        foreach (var (user, raven) in _exchanges)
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

        static string Side(string said) => TextCut.CutAtWord(TextCut.OneLine(said), MostOfASide).Replace('[', '(').Replace(']', ')');
    }

    /// <summary>
    /// The user's words, or a tool of their question's turn, were about a project (#534), and maybe a chat of it: it comes first in what Raven is told, what finishes there is said
    /// for a while (<see cref="TalkLasts"/>), and Raven tells less of what it is about. UI thread.
    /// </summary>
    public void TalkedAbout(Guid? workspaceId, string? sessionId = null)
    {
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

    /// <summary>For how long after the talk on a project what merely finishes there is said aloud (<see cref="SpeakNews"/>).</summary>
    internal static readonly TimeSpan TalkLasts = TimeSpan.FromMinutes(15);

    /// <summary>A project the user names in their words is talked about: the last one named, when there are several.</summary>
    private void NoteTalkedAboutIn(string text)
    {
        var named = Chats.Where(c => c.WorkspaceId is not null)
            .Select(c => (Chat: c, At: text.LastIndexOf(c.Name, StringComparison.OrdinalIgnoreCase))).Where(c => c.At >= 0).ToList();
        if (named.Count > 0)
        {
            TalkedAbout(named.MaxBy(c => c.At).Chat.WorkspaceId);
        }
    }
}
