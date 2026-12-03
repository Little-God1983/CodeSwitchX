namespace CodeSwitchX.Core.Sessions;

/// <summary>What Claude Code itself says a chat open in a VS Code tab does right now.</summary>
public enum ChatTabStatus
{
    /// <summary>No turn runs: the chat sits at its input prompt.</summary>
    Idle,

    /// <summary>A turn runs, also while nothing is written for minutes: a long command, a long thought.</summary>
    Busy,

    /// <summary>A prompt or question is open in the tab.</summary>
    Waiting,
}

/// <summary>Tells what the chats open in VS Code tabs do, for when no hook of a chat has told (#456).</summary>
public interface IChatTabs
{
    /// <summary>The chat's status now; null when it is not open in a tab, or that cannot be told. Any thread; never throws.</summary>
    ChatTabStatus? StatusOf(string sessionId);
}
