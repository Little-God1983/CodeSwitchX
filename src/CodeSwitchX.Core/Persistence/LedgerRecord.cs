using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>A <see cref="ChatLedgerEntry"/> as stored (#486): one row per chat, its latest turn.</summary>
public sealed class LedgerRecord
{
    /// <summary>The most of each text that is stored; the entry's own are shorter, but for a teller that ran on.</summary>
    public const int MaxTextLength = 400;

    public string SessionId { get; set; } = string.Empty;
    public Guid? WorkspaceId { get; set; }
    public LedgerKind Kind { get; set; }
    public DateTimeOffset At { get; set; }
    public string? Asked { get; set; }
    public string? Outcome { get; set; }
    public string? Ask { get; set; }
    public string? Subject { get; set; }

    public static LedgerRecord FromEntry(ChatLedgerEntry entry) => new()
    {
        SessionId = entry.SessionId,
        WorkspaceId = entry.WorkspaceId,
        Kind = entry.Kind,
        At = entry.At,
        Asked = Fitting(entry.Asked),
        Outcome = Fitting(entry.Outcome),
        Ask = Fitting(entry.Ask),
        Subject = Fitting(entry.Subject),
    };

    public ChatLedgerEntry ToEntry() => new(SessionId, WorkspaceId, Kind, At, Asked, Outcome, Ask) { Subject = Subject };

    private static string? Fitting(string? text) => text is null ? null : TextCut.Cut(text, MaxTextLength);
}
