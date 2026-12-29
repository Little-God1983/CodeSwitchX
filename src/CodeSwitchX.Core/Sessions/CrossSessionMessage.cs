namespace CodeSwitchX.Core.Sessions;

/// <summary>
/// A message from another Claude session as the chat's prompt shows it: <c>SendMessage</c>'s envelope, after the line
/// Claude Code puts before it. It is how Raven hands a chat its task; to one that runs in CodeSwitchX the app sends it itself (#531), in a mark of its own.
/// </summary>
public static class CrossSessionMessage
{
    private const string EnvelopeOpen = "<cross-session-message ";
    private const string EnvelopeClose = "</cross-session-message>";
    private const string RavenOpen = "<raven-message>";
    private const string RavenStepOpen = "<raven-message step>";
    private const string RavenClose = "</raven-message>";

    /// <summary>What <see cref="SenderOf"/> has for a message the app sent for Raven: no socket is called so.</summary>
    public const string RavenSender = "raven in CodeSwitchX";
    private const string EnvelopePreamble = "Another Claude session sent a message:";
    private const string FromAttribute = " from=\"";

    /// <summary>What the sender's messaging socket is written with in <c>from</c>; Claude Code's records name it without.</summary>
    private const string SocketScheme = "uds:";

    /// <summary>
    /// What Raven tells a chat that runs in CodeSwitchX. Not in SendMessage's envelope: a chat takes the words in there for another Claude's, and these for the
    /// user's, whose they are.
    /// </summary>
    /// <param name="asked">False for a further step Raven takes from a report (#489): the user has not said it now, and another chat's words may have come into it.</param>
    public static string OfRaven(string text, bool asked = true) => $"{(asked ? RavenOpen : RavenStepOpen)}\n{text}\n{RavenClose}";

    /// <summary>Whether the prompt is <see cref="OfRaven"/> in a turn the user had not asked for.</summary>
    public static bool IsRavensStep(string? prompt) => prompt?.TrimStart().StartsWith(RavenStepOpen, StringComparison.Ordinal) == true;

    /// <summary>A prompt as people read it: without the mark, when it is <see cref="OfRaven"/>.</summary>
    public static string WordsOf(string prompt) => IsRavens(prompt) ? BodyOf(prompt)! : prompt;

    private static bool IsRavens(string body) => body.StartsWith(RavenOpen, StringComparison.Ordinal) || body.StartsWith(RavenStepOpen, StringComparison.Ordinal);

    /// <summary>
    /// The envelope, from its opening tag on; null for a prompt that does not open with one (after SendMessage's line
    /// before it): a prompt that quotes the tag, a bug report or a summary, is the user's own.
    /// </summary>
    internal static string? EnvelopeOf(string? prompt)
    {
        var body = prompt?.TrimStart() ?? "";
        if (IsRavens(body))
        {
            return body;
        }

        body = body.StartsWith(EnvelopePreamble, StringComparison.Ordinal) ? body[EnvelopePreamble.Length..].TrimStart() : body;
        return body.StartsWith(EnvelopeOpen, StringComparison.Ordinal) ? body : null;
    }

    /// <summary>
    /// The messaging socket of the session that sent the message, as its record in Claude Code's <c>sessions</c> folder
    /// names it (<c>\\.\pipe\LOCAL\cc-msg-…</c>), or <see cref="RavenSender"/>; null for a prompt that is no such message, or whose opening tag names none.
    /// </summary>
    public static string? SenderOf(string? prompt)
    {
        if (EnvelopeOf(prompt) is not { } envelope)
        {
            return null;
        }

        if (IsRavens(envelope))
        {
            return RavenSender;
        }

        var tagEnd = envelope.IndexOf('>');
        var tag = tagEnd < 0 ? envelope : envelope[..tagEnd];
        var start = tag.IndexOf(FromAttribute, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += FromAttribute.Length;
        var end = tag.IndexOf('"', start);
        if (end <= start)
        {
            return null;
        }

        var from = tag[start..end];
        return from.StartsWith(SocketScheme, StringComparison.Ordinal) ? from[SocketScheme.Length..] : from;
    }

    /// <summary>What the message says, without its envelope; null for a prompt that is no such message.</summary>
    public static string? BodyOf(string? prompt)
    {
        if (EnvelopeOf(prompt) is not { } envelope || envelope.IndexOf('>') is var tagEnd && tagEnd < 0)
        {
            return null;
        }

        // The last closing tag ends it: the message itself may name the tag.
        var end = envelope.LastIndexOf(IsRavens(envelope) ? RavenClose : EnvelopeClose, StringComparison.Ordinal);
        return (end > tagEnd ? envelope[(tagEnd + 1)..end] : envelope[(tagEnd + 1)..]).Trim();
    }
}
