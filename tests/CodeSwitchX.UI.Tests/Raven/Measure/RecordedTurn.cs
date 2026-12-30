namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>A tool the brain called.</summary>
/// <param name="Input">Its arguments as compact JSON.</param>
/// <param name="Failed">
/// Whether what came back was an error: a refusal of the app's is one, and so is a message to a name no session has. Null when nothing came back.
/// </param>
internal sealed record RecordedCall(string Tool, string Input, bool? Failed = null)
{
    public override string ToString() => $"{Tool} {Input}{(Failed == true ? " (failed)" : "")}";
}

/// <summary>Something that reached the app: the brain called for it, and no tool refused it.</summary>
/// <param name="Action">The name of the tool that does it ("stop_chat").</param>
/// <param name="What">What it was done to, and with ("Docs pass", "Harbor, opus").</param>
internal sealed record RecordedAct(string Action, string What)
{
    public override string ToString() => What.Length == 0 ? Action : $"{Action}: {What}";
}

/// <summary>What a brain did in a turn (#502).</summary>
/// <param name="Given">The whole text it was asked with.</param>
/// <param name="Words">What it said; what came before a tool call and after it on lines of their own, as the panel writes them.</param>
internal sealed record RecordedTurn(string Given, IReadOnlyList<RecordedCall> Calls, IReadOnlyList<RecordedAct> Acts, string Words, TimeSpan Took)
{
    /// <summary>Why it is no answer: the brain failed, took too long, or has no tools to answer with. Null when it is one.</summary>
    public string? Failure { get; init; }

    /// <summary>
    /// The brain sent a chat something itself. No session has a name of the made-up Yard's, so that failed, and the brain says so or tries again: what it says
    /// in such a turn tells nothing of the prompts.
    /// </summary>
    public bool ToldAChat => Calls.Any(c => c.Tool == BrainTools.Send);
}
