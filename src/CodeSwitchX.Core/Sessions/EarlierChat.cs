namespace CodeSwitchX.Core.Sessions;

/// <summary>A conversation of a project, by what the app keeps of every chat (#548): it need not be on the Yard any more, nor on disk.</summary>
/// <param name="LastUsedAt">When the user last used it; when it was last heard of, where no use is known.</param>
public sealed record EarlierChat(string Id, string Title, Guid WorkspaceId, DateTimeOffset LastUsedAt, string TranscriptPath)
{
    /// <summary>Every word is in its title, in any order; no words fit every chat.</summary>
    public bool Fits(string? words) =>
        (words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(w => Title.Contains(w, StringComparison.CurrentCultureIgnoreCase));
}
