namespace CodeSwitchX.Chats;

/// <summary>One thing in a conversation as it is shown (#516). An item given again with the same <paramref name="Id"/> takes the place of the one before.</summary>
/// <param name="Id">The step's own id, or the line's with the block's place in it.</param>
public abstract record ChatItem(string Id, DateTimeOffset? At);

/// <summary>What the chat was told: by the user, or by another chat.</summary>
/// <param name="Text">Its words; "" for pictures alone.</param>
/// <param name="SenderSocket">The messaging socket of the chat it came from; null for the user's own, and for a message that names none.</param>
/// <param name="FromChat">Another Claude session sent it: it is not the user's word.</param>
public sealed record PromptItem(string Id, DateTimeOffset? At, string Text, int Pictures, string? SenderSocket, bool FromChat) : ChatItem(Id, At);

/// <summary>What Claude said, in Markdown.</summary>
public sealed record AnswerItem(string Id, DateTimeOffset? At, string Markdown) : ChatItem(Id, At);

public enum StepState
{
    Running,
    Done,
    Failed,
}

/// <summary>A step Claude took with a tool.</summary>
/// <param name="About">What it is about, on one line; "" when its input says nothing.</param>
/// <param name="Result">What came of it, its end when it is long; null while it runs.</param>
public sealed record StepItem(string Id, DateTimeOffset? At, string Tool, string About, StepState State, string? Result) : ChatItem(Id, At);

/// <summary>A file Claude changed.</summary>
/// <param name="Problem">Why it was not changed; null when it was, or is being.</param>
public sealed record ChangeItem(string Id, DateTimeOffset? At, string File, IReadOnlyList<DiffHunk> Hunks, StepState State, string? Problem) : ChatItem(Id, At)
{
    public int Added => Count('+');

    public int Removed => Count('-');

    private int Count(char mark) => Hunks.Sum(h => h.Lines.Count(l => l.StartsWith(mark)));
}

/// <param name="Lines">Each begins with ' ', '+' or '-'.</param>
public sealed record DiffHunk(int OldStart, int NewStart, IReadOnlyList<string> Lines);

/// <summary>What Claude asked the user.</summary>
/// <param name="Answered">It is over: answered, or turned away without an answer.</param>
public sealed record AskItem(string Id, DateTimeOffset? At, IReadOnlyList<AskedQuestion> Questions, bool Answered) : ChatItem(Id, At);

public sealed record AskedQuestion(string Header, string Text, IReadOnlyList<string> Options, string? Answer);

public enum NoteKind
{
    /// <summary>The conversation was compacted.</summary>
    Compacted,

    /// <summary>The user stopped the turn.</summary>
    Interrupted,

    /// <summary>A background job or sub-agent of the chat ended.</summary>
    JobEnded,
}

/// <summary>Something that happened in the chat that nobody said.</summary>
public sealed record NoteItem(string Id, DateTimeOffset? At, NoteKind Kind, string Text) : ChatItem(Id, At);
