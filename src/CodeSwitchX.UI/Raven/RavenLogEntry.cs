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

    /// <summary>What Raven is about to send, with Send and Don't, open until it is answered (#535).</summary>
    Send,
}

/// <summary>One line of the panel's log. The text is observable so a progress line can update in place.</summary>
public sealed partial class RavenLogEntry(RavenLogKind kind, string text, DateTimeOffset at) : ObservableObject
{
    public RavenLogKind Kind { get; } = kind;

    public DateTimeOffset At { get; } = at;

    /// <summary>The project it is about; the Yard for what is about none in particular, as Raven's answers may be about any.</summary>
    public RavenChat Chat { get; set; } = null!;

    /// <summary>"3 Atlas": the project, as the log shows it above what stands for one alone (news, a card, a report); null for the Yard's.</summary>
    public string? ProjectLabel => Chat is { WorkspaceId: not null } project ? project.Label : null;

    [ObservableProperty]
    private string _text = text;

    /// <summary>An action card's arguments ("needs_me"); null for none and for every other kind.</summary>
    [ObservableProperty]
    private string? _detail;

    /// <summary>A digest card's lines; null for every other kind.</summary>
    public IReadOnlyList<ChatNewsLine>? Lines { get; set; }

    /// <summary>A question or permission card's ask; null for every other kind.</summary>
    public ChatAskCard? Ask { get; set; }

    /// <summary>What a <see cref="RavenLogKind.Send"/> card has sent; null for every other kind.</summary>
    public OrderCard? Order { get; init; }

    /// <summary>Raven's line is said aloud as it is written.</summary>
    public bool Said { get; set; }

    /// <summary>Said while Raven was muted: an answer to words said aloud (#242), so heard though Raven is muted.</summary>
    public bool SaidMuted { get; set; }

    /// <summary>For what a chat wrote and Raven read out (#517), what a brain hears of it: that it was, and none of its words. Null for every other entry.</summary>
    public string? ForBrains { get; init; }

    /// <summary>A news card's lines said aloud and heard to their end, or told by <c>whats_new</c>; none for any other entry (UI thread).</summary>
    private HashSet<ChatNewsLine>? _heard;

    /// <summary>The news line was said aloud and heard to its end: it is not told again (#179).</summary>
    public bool WasHeard(ChatNewsLine line) => _heard?.Contains(line) == true;

    /// <summary>All of it was said aloud and heard to its end, or its project was opened since: it is not told again.</summary>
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
