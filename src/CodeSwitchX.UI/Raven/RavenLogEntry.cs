using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeSwitchX.UI.Raven;

public enum RavenLogKind
{
    You,
    Note,
    Warning,

    /// <summary>Raven's reply; its text grows as the reply streams in.</summary>
    Raven,

    /// <summary>A card for a tool Raven's brain called: what it looked at.</summary>
    Action,

    /// <summary>A digest card: what the chats did, a line per chat that opens that chat when clicked (#275).</summary>
    News,

    /// <summary>A chat's question, with its options to click, held until it is answered here or left to VS Code.</summary>
    Question,

    /// <summary>A chat's permission prompt, with Allow and Deny, held until it is answered here or in VS Code.</summary>
    Permission,
}

/// <summary>One line of the panel's log. The text is observable so a progress line can update in place.</summary>
public sealed partial class RavenLogEntry(RavenLogKind kind, string text, DateTimeOffset at) : ObservableObject
{
    public RavenLogKind Kind { get; } = kind;

    public DateTimeOffset At { get; } = at;

    /// <summary>The chat it is shown in; Activity shows it too, tagged with the chat's number.</summary>
    public RavenChat Chat { get; set; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivityLine))]
    private string _text = text;

    /// <summary>
    /// Its line in Activity, which shows every chat's entries without their buttons: "You: …", "Raven: …", what a chat
    /// asks, a digest's news. A card's outcome is shown below it.
    /// </summary>
    public string ActivityLine => Kind switch
    {
        RavenLogKind.You => "You: " + Text,
        RavenLogKind.Raven => "Raven: " + Text,
        RavenLogKind.Action => "Looked at " + Text + (Detail is { } detail ? $" ({detail})" : ""),
        RavenLogKind.News => string.Join("; ", Lines?.Select(l => l.Text) ?? []),
        RavenLogKind.Question or RavenLogKind.Permission when Ask is { } card => $"{card.Chat} asks: {card.Ask.Describe()}",
        _ => Text,
    };

    /// <summary>An action card's arguments ("needs_me"); null for none and for every other kind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivityLine))]
    private string? _detail;

    /// <summary>A digest card's lines; null for every other kind.</summary>
    public IReadOnlyList<ChatNewsLine>? Lines { get; set; }

    /// <summary>A question or permission card's ask; null for every other kind.</summary>
    public ChatAskCard? Ask { get; set; }

    /// <summary>
    /// Raven's line is said aloud as it is written. Collapsed, one said in the chat talked to is heard and not counted; one
    /// only written (muted, no voice ready, the user talking in Open mic) counts, as does one whose reply turned out not
    /// heard to its end (#178).
    /// </summary>
    public bool Said { get; set; }

    /// <summary>Said while Raven was muted: an answer to words said aloud (#242), so heard though Raven is muted.</summary>
    public bool SaidMuted { get; set; }

    /// <summary>For what a chat wrote and Raven read out (#517), what a brain hears of it: that it was, and none of its words. Null for every other entry.</summary>
    public string? ForBrains { get; init; }

    /// <summary>
    /// How many of its lines are in its chat's unread count (<see cref="RavenChat.Unread"/>): all that count when it comes
    /// unseen, fewer once a digest or a catch-up has said some of them (#179). A reply that grows is counted once.
    /// </summary>
    public int Unread { get; set; }

    /// <summary>It is in its chat's unread count.</summary>
    public bool IsUnread => Unread > 0;

    /// <summary>A news card's lines said aloud and heard to their end while collapsed; none for any other entry (UI thread).</summary>
    private HashSet<ChatNewsLine>? _heard;

    /// <summary>The news line was said aloud and heard to its end: it no longer counts, nor is it told again (#179).</summary>
    public bool WasHeard(ChatNewsLine line) => _heard?.Contains(line) == true;

    /// <summary>All of it was said aloud and heard to its end while collapsed (a warning in a catch-up): it is not told again.</summary>
    public bool IsHeard { get; private set; }

    /// <summary>Notes all of it heard.</summary>
    public void MarkHeard() => IsHeard = true;

    /// <summary>Notes the lines heard; returns how many of them were not heard before.</summary>
    public int MarkHeard(IEnumerable<ChatNewsLine> lines)
    {
        _heard ??= new HashSet<ChatNewsLine>(ReferenceEqualityComparer.Instance); // a line is the one in this card
        return lines.Count(_heard.Add);
    }

    /// <summary>An action card's tool call came back failed.</summary>
    [ObservableProperty]
    private bool _failed;
}
