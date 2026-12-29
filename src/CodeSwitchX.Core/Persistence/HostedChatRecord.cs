namespace CodeSwitchX.Core.Persistence;

/// <summary>A chat that runs in CodeSwitchX, as the app keeps it (#530): it is on the list until the user closes it, whether its Claude Code runs or not.</summary>
public sealed class HostedChatRecord
{
    public string SessionId { get; set; } = string.Empty;
    public Guid WorkspaceId { get; set; }

    /// <summary>Where its Claude Code runs: Claude Code finds a conversation by the folder it began in.</summary>
    public string Folder { get; set; } = string.Empty;

    /// <summary>The project's other folders, which it may read and change, as a JSON array; null for none.</summary>
    public string? OtherFolders { get; set; }

    /// <summary>Null for the user's own.</summary>
    public string? Model { get; set; }

    /// <summary>Null for the user's own.</summary>
    public string? Effort { get; set; }
    public DateTimeOffset AddedAt { get; set; }

    /// <summary>It is no chat of VS Code's taken over: VS Code never lists it.</summary>
    public bool BeganHere { get; set; }

    /// <summary>What the user wrote and has not sent.</summary>
    public string? Draft { get; set; }
}
