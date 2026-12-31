namespace CodeSwitchX.Core.Yard;

/// <summary>
/// Something Raven's brain wants done on the user's word (#535): nothing of it happens before the app has read it back and heard their yes, unless they have the app send at once.
/// What is done then is this, word for word.
/// </summary>
/// <param name="NeedsYes">It takes the yes in the short form too: it changes something on GitHub, or the user has not ordered it themselves.</param>
public abstract record RavenOrder(bool NeedsYes)
{
    /// <summary>The most steps a request of the user's takes without a word of theirs in between, the one they asked for first included.</summary>
    public const int MostSteps = 3;

    /// <summary>
    /// How a job for a GitHub issue begins, by which the app knows it (#507): a chat that is given nothing else is kept for the next one. Those that change something begin so too, as the brains'
    /// prompts have them.
    /// </summary>
    public const string IssueJob = "Run gh issue";
}

/// <summary>A message to a chat, whether it runs in CodeSwitchX or is open in a VS Code tab.</summary>
/// <param name="Then">What it is told once that is done, one after the other.</param>
/// <param name="IsLookUp">The app worded it itself, and it changes nothing: it takes no yes at all.</param>
public sealed record MessageOrder(YardChat Chat, string Message, IReadOnlyList<string> Then, bool NeedsYes = false, bool IsLookUp = false) : RavenOrder(NeedsYes)
{
    /// <summary>What the chat's work is about, by which it is named as it is said; null when that is not known, and its title stands in.</summary>
    public string? About { get; init; }
}

/// <summary>A new chat with its task: after a no there is no empty chat left.</summary>
/// <param name="Folder">Null for the workspace's first.</param>
/// <param name="Then">As for <see cref="MessageOrder"/>.</param>
/// <param name="IsLookUp">As for <see cref="MessageOrder"/>.</param>
public sealed record NewChatOrder(YardWorkspace Workspace, YardFolder? Folder, string? Model, string? Effort, string Message, IReadOnlyList<string> Then, bool NeedsYes = false,
    bool IsLookUp = false) : RavenOrder(NeedsYes);

/// <summary>An answer to the question a chat waits on, in the user's own words: none of its options.</summary>
/// <param name="Asks">What it asks, as Raven says it.</param>
public sealed record AnswerOrder(YardChat Chat, string AskId, string Asks, IReadOnlyList<string> Answers) : RavenOrder(NeedsYes: false)
{
    /// <summary>As <see cref="MessageOrder.About"/>.</summary>
    public string? About { get; init; }
}

/// <summary>A chat all of whose work is merged is closed (#539): the app offered it, so it takes a yes always.</summary>
/// <param name="DoneAt">When the turn ended after which it was found done: with a later one it is not.</param>
public sealed record CloseChatOrder(YardChat Chat, DateTimeOffset DoneAt) : RavenOrder(NeedsYes: true)
{
    /// <summary>As <see cref="MessageOrder.About"/>.</summary>
    public string? About { get; init; }
}

/// <summary>"Ask before sending" is turned off: a lock is taken away, so that takes a yes of its own.</summary>
public sealed record StopAskingOrder() : RavenOrder(NeedsYes: true);
