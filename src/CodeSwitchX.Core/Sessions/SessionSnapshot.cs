namespace CodeSwitchX.Core.Sessions;

public sealed record SessionSnapshot
{
    public required string SessionId { get; init; }
    public Guid? WorkspaceId { get; init; }
    public string? Title { get; init; }
    public bool TitleLocked { get; init; }
    public required SessionState State { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset LastEventAt { get; init; }

    /// <summary>
    /// When the chat was last used (#278): its latest prompt, tool use, or ask that has it wait for the user, as told by its
    /// own hook events. What groups its window in the Yard, live and after a restart alike. Null while no use was seen;
    /// chats stored before #278 were given theirs by the hook events kept. Persisted.
    /// </summary>
    public DateTimeOffset? LastUseAt { get; init; }
    public required DateTimeOffset StateSince { get; init; }

    /// <summary>
    /// When the chat last sent Claude a request, as told by its transcript (#331): what its prompt cache counts its hour from.
    /// Null while none was seen. Persisted.
    /// </summary>
    public DateTimeOffset? LastRequestAt { get; init; }

    /// <summary>
    /// When the chat last sent a request that was a use of it (#487), so none of a keep-alive ping (#386), as the lines of its transcript
    /// told when they were first read. A turn no hook told of is known by it alone, after a restart too: one taken while the app was
    /// closed, or one that a background command's end or a Monitor event began, which the chat only replies to. Null while none was
    /// read, and in a chat stored before #499 until its next. Persisted.
    /// </summary>
    /// <remarks>
    /// <see cref="LastRequestAt"/> cannot stand for it: the cache counts from a ping's request too, and nothing says of that time whose
    /// it was. That a turn is a ping's (<see cref="KeepAliveTurn"/>) is not persisted, and that has a price: when the app closes in the
    /// seconds of a ping's turn, before that request's lines are read, the next start takes them for a use, once. The chat is then told
    /// as one used since, with what its last turn came to not known, until its next turn ends.
    /// </remarks>
    public DateTimeOffset? LastUseRequestAt { get; init; }

    /// <summary>
    /// The background jobs the chat has open (#332): started by its main agent, with no end seen yet. Any of them keeps it
    /// Working through the end of its turn, with no limit: only their ends, the chat's end, its process going or a new process
    /// takes them away. Persisted.
    /// </summary>
    public IReadOnlyList<string> OpenJobs { get; init; } = [];

    /// <summary>
    /// When the turn of a chat held by <see cref="OpenJobs"/> ended: it sits at its input prompt, with no step for a stop to
    /// take. Null while a turn runs. Persisted.
    /// </summary>
    public DateTimeOffset? TurnOverAt { get; init; }

    /// <summary>
    /// When the last job of a chat whose turn was over ended, while the turn Claude Code starts on that end may still come.
    /// Persisted (#395): a restart while a background agent's prompt holds the chat Waiting must not lose the wait.
    /// </summary>
    public DateTimeOffset? JobsEndedAt { get; init; }

    /// <summary>
    /// While the chat waits, the agents whose prompt it waits for (#401): one per line, ordered, each as its agent_id (the
    /// main agent as <c>main</c>), a space, and when it began to wait in UTC ticks; null when it does not wait or nobody was
    /// told apart. Persisted, so after a restart only those agents' steps end the Waiting. A string, so the snapshot compares
    /// by value.
    /// </summary>
    public string? WaitingAgents { get; init; }

    /// <summary>While the chat waits on a background agent's prompt, whether the main turn ended meanwhile (#401). Persisted.</summary>
    public bool WaitingTurnEnded { get; init; }

    /// <summary>
    /// Restored Working with a tool running and its process alive: no hook speaks during a long foreground command, so the
    /// quiet does not say it is over. Until the transcript says so. Not persisted.
    /// </summary>
    public bool RestoredWorking { get; init; }
    public string? Cwd { get; init; }
    public string? TranscriptPath { get; init; }
    public string? Model { get; init; }
    public string? LastToolName { get; init; }
    public string? LastNotification { get; init; }

    /// <summary>True while every fact came from transcript inference and no hook event was ever seen.</summary>
    public bool Inferred { get; init; }

    /// <summary>True once a hook event arrived in this process; not persisted, so restored sessions follow inference until hooks speak again.</summary>
    public bool HookSeen { get; init; }

    /// <summary>Transcript ends with a tool call awaiting its result; drives the inferred Working-to-Waiting decay. Persisted: with it, a foreground command stays Working through a restart.</summary>
    public bool AwaitingToolResult { get; init; }

    /// <summary>
    /// The last turn ended on an API error (usage limit, overload, prompt too long: Claude Code's StopFailure) rather than
    /// with its work done; the state is Idle all the same. Until the next prompt or turn end. Not persisted.
    /// </summary>
    public bool TurnFailed { get; init; }

    /// <summary>
    /// When the chat's current turn began: its latest prompt (#306). A chat that waited on the user and works again goes on
    /// with the same turn. Null while no prompt was seen in this process. Not persisted.
    /// </summary>
    public DateTimeOffset? TurnStartedAt { get; init; }

    /// <summary>
    /// The chat's current turn, or its last one, began with a keep-alive ping (#386: <see cref="KeepAlive"/>), not with a
    /// prompt of the user's: its end is no news, and the chat is idle since the user left it. Until the next prompt, or
    /// until the turn is over with a background job open. Not persisted.
    /// </summary>
    public bool KeepAliveTurn { get; init; }

    /// <summary>Engine-wide monotonic counter stamped on every published change so consumers can drop stale snapshots. Not persisted.</summary>
    public long Version { get; init; }
    public int? ClaudePid { get; init; }

    /// <summary>
    /// The folders of the VS Code window the chat runs in (<see cref="Workspaces.IIdeWindows"/>), null when it runs in none
    /// or was never looked up. Persisted: the window still tells the chat's tile once its claude is gone.
    /// </summary>
    public IReadOnlyList<string>? WindowFolders { get; init; }
    public TokenUsage LatestContext { get; init; }

    /// <summary>
    /// Whether anything was ever said in this session: a prompt gives it a title, a reply leaves token usage, a tool use
    /// names its tool. Claude Code starts and quits without a prompt whenever a VS Code window loads, and such a session
    /// has none of these. All three are persisted, so a real chat restored after a restart still counts.
    /// </summary>
    public bool HeldConversation => Title is not null || LatestContext != TokenUsage.Zero || LastToolName is not null;

    /// <summary>
    /// Whether the session is a chat the Yard shows and counts: once it held a conversation, or while it works or waits for
    /// the user. A session that only sits there (Starting, Idle, Stale) or is over without ever having held one is no chat
    /// yet: Claude Code starts one each time a VS Code window loads, and quits it again seconds or a minute later without a
    /// prompt. A prompt makes it Working at once, so a chat typed into a fresh panel shows before its reply.
    /// </summary>
    public bool ShowsAsChat => HeldConversation || State is SessionState.Working or SessionState.Waiting;
}
