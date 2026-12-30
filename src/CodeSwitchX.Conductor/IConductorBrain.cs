namespace CodeSwitchX.Conductor;

/// <summary>
/// What answers the user behind the Raven panel. Provider-neutral: <see cref="ClaudeCliBrain"/> runs Claude Code, and a
/// later brain on <c>Microsoft.Extensions.AI</c>'s <c>IChatClient</c> (LM Studio, a local runner) would load the same MCP
/// tools as <c>AIFunction</c>s and report the same events. One conversation, one turn at a time: a turn asked for while
/// another runs waits for it.
/// </summary>
public interface IConductorBrain : IAsyncDisposable
{
    /// <summary>
    /// Asks one turn and streams what the brain does in it: its reply in pieces, the tools it calls. The sequence ends
    /// with the turn; one that could not be answered ends with a <see cref="BrainFailed"/>. Never throws but for
    /// cancellation.
    /// </summary>
    IAsyncEnumerable<BrainEvent> AskAsync(string text, CancellationToken ct);

    /// <summary>
    /// Asks one turn with a report of the app's, on what came of something the brain handed out (#489), and streams it as
    /// <see cref="AskAsync"/> does a question's. No word of the user's started it, so the app lets fewer of the brain's tools act in it.
    /// </summary>
    /// <remarks>A method of its own, not a mark on a question: a brain wrapped in another cannot lose it on the way, and be let act as if asked.</remarks>
    IAsyncEnumerable<BrainEvent> ReportAsync(string report, CancellationToken ct);

    /// <summary>
    /// Whether the next question begins a new conversation, so that the caller can put in front of it what was said before. One that has grown past what is kept is given up by this
    /// call. Never throws.
    /// </summary>
    bool BeginsAnew();

    /// <summary>Gets ready for a turn that is about to come (the user started talking), so its answer does not wait for a start. Never throws.</summary>
    void WarmUp();

    /// <summary>The turn a warm-up was for will not come: whatever it started is stopped. Never throws.</summary>
    void Rest();
}

/// <summary>Something the brain did during a turn.</summary>
public abstract record BrainEvent;

/// <summary>
/// The question, or the report, has gone in: the brain has it now, in its conversation, whatever becomes of the turn. Comes before any
/// other event of the turn's but its notices; a turn that ends before it never took the question.
/// </summary>
public sealed record BrainQuestionSent : BrainEvent;

/// <summary>The next piece of the reply.</summary>
public sealed record BrainText(string Delta) : BrainEvent;

/// <summary>
/// The reply is over: the brain stopped talking, and its turn ends without saying more (#292). The turn's end may still
/// take a while (Claude Code's own bookkeeping); what the reply said is all there is to say.
/// </summary>
public sealed record BrainTextEnded : BrainEvent;

/// <summary>The brain called a tool.</summary>
/// <param name="Tool">The tool's own name (<c>list_chats</c>), without the prefix a provider adds.</param>
/// <param name="Input">Its arguments as compact JSON; <c>{}</c> for none.</param>
public sealed record BrainToolCall(string Id, string Tool, string Input) : BrainEvent;

/// <summary>A tool call came back.</summary>
public sealed record BrainToolResult(string Id, bool Failed) : BrainEvent;

/// <summary>Something the user should know about the brain itself: it was restarted, it cannot see the Yard.</summary>
public sealed record BrainNotice(string Text, bool Warning) : BrainEvent;

/// <summary>
/// A chat's message Claude Code folded into the answer (#197), noted in its place: the chat's words, never a line of the
/// brain's; the answer after it may speak to it too.
/// </summary>
public sealed record BrainChatMessage(string Text) : BrainEvent;

/// <summary>The turn ended without an answer, and why, in words for the user.</summary>
public sealed record BrainFailed(string Reason) : BrainEvent;
