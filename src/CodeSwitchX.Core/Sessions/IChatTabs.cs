namespace CodeSwitchX.Core.Sessions;

/// <summary>What Claude Code itself says a chat open in a VS Code tab does right now.</summary>
public enum ChatTabStatus
{
    /// <summary>No turn runs, and no background agent: the chat sits at its input prompt, though a background command may run.</summary>
    Idle,

    /// <summary>A turn runs, also while nothing is written for minutes (a long command, a long thought), or a background agent does.</summary>
    Busy,

    /// <summary>A prompt or question is open in the tab.</summary>
    Waiting,
}

/// <summary>What Claude Code's record of a chat's tab says.</summary>
/// <param name="Since">When Claude Code wrote that status; null when the record does not say.</param>
public sealed record ChatTab(ChatTabStatus Status, DateTimeOffset? Since);

/// <summary>Tells what the chats open in VS Code tabs do (#456, #458).</summary>
public interface IChatTabs
{
    /// <summary>The chat's tab now; null when it is not open in a tab, or that cannot be told. Any thread; never throws.</summary>
    ChatTab? TabOf(string sessionId);

    /// <summary>
    /// Whether the chat stays open when its Claude Code ends: one that runs in CodeSwitchX is on the app's own list (#530), and its process only comes
    /// and goes. Any thread; never throws.
    /// </summary>
    bool Keeps(string sessionId) => false;
}
