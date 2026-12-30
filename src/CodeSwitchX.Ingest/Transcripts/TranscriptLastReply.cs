using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Ingest.Transcripts;

/// <summary>
/// What a chat last said: the text of the last assistant message of the main chat (no subagent's) in its transcript,
/// read from the end of the file, so a long transcript costs no more than a short one. Not the "ok" it answered a keep-alive
/// ping with (#386). With the prompt it answers, it is the chat's last turn (<see cref="ReadTurn"/>, #483).
/// </summary>
public static partial class TranscriptLastReply
{
    /// <summary>
    /// How much of the file's end is read: the last reply and the tool calls after it fit easily, and so does most of the turn
    /// before it, back to its prompt (#483). A turn's tool results are in the file, and in a quarter of this the prompt of two
    /// turns in five was out of reach; as much as <see cref="TranscriptDigest.TailBytes"/> reaches nearly all.
    /// </summary>
    public const int TailBytes = 2 * 1024 * 1024;

    /// <summary>
    /// How much of a turn is given (#483): a reply up to <see cref="WholeChars"/> long whole, of a longer one its start, which
    /// says what came of the turn, and its end, which asks what it asks. The two together are no longer than a whole one, so
    /// they never overlap.
    /// </summary>
    internal const int WholeChars = 850, StartChars = 500, EndChars = 350, AskedChars = 200;

    /// <summary>
    /// The end of the chat's last reply as prose (<see cref="Prose"/>), at most <paramref name="maxChars"/> long and cut at a word
    /// ("…" before it); null when none is found, it has no prose, or the file cannot be read.
    /// </summary>
    public static string? Read(string? path, int maxChars = 300)
    {
        try
        {
            return LastReply(path) is { Said.Length: > 0 } reply ? Shorten(reply.Said, maxChars) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The chat's last turn (#483): its last reply by its start and its end, and what it was asked. A reply that is all table or code is one too, with no words
    /// (<see cref="LastTurn.HasWords"/>): the chat has said something then, and when. Null when there is no reply, or no such file.
    /// </summary>
    /// <exception cref="IOException">
    /// The file is there and cannot be read now, as another program holds it: that says nothing of the chat, and it may be read the next time (#503). So does an
    /// <see cref="UnauthorizedAccessException"/>.
    /// </exception>
    public static LastTurn? ReadTurn(string? path)
    {
        if (LastReply(path) is not { } reply)
        {
            return null;
        }

        var (request, sender) = reply.PromptLine is { } line ? TranscriptDigest.RequestOf(line) : default;
        var asked = request is null ? null : Begin(request, AskedChars);
        var at = TranscriptDigest.TimeOf(reply.Line);
        return reply.Said.Length <= WholeChars
            ? new LastTurn(asked, reply.Said, null, at, sender) { Interrupted = reply.Interrupted }
            : new LastTurn(asked, Begin(reply.Said, StartChars), Shorten(reply.Said, EndChars), at, sender) { Interrupted = reply.Interrupted };
    }

    /// <summary>
    /// The chat's last reply as prose, "" for one that has none, the line it is in, and the line of the prompt it answers; that one is null when
    /// the part of the file read begins after it. Whether the user stopped the turn says the line behind the reply, which Claude Code writes as one of theirs. Null when there is no reply, or no file.
    /// </summary>
    private static (string Said, string Line, string? PromptLine, bool Interrupted)? LastReply(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string tail;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, stream.Length - TailBytes);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            tail = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        // From the end: the newest reply is kept until the prompt it answers is reached, and dropped when that prompt is a
        // keep-alive ping (#386): the "ok" a chat answers the app's ping with is not what it last said to the user.
        var lines = tail.Split('\n');
        string? last = null;
        var lastLine = "";
        string? promptLine = null;
        var interrupted = false;
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (PromptOf(lines[i]) is { } prompt)
            {
                if (last is not null && !KeepAlive.IsPing(prompt))
                {
                    promptLine = lines[i];
                    break;
                }

                last = null;
                if (!prompt.StartsWith("<task-notification>", StringComparison.Ordinal)) // a job's end begins a turn by itself, and the user may stop that one before it says a word (#535)
                {
                    interrupted = prompt.StartsWith(TranscriptLineParser.InterruptPrefix, StringComparison.Ordinal);
                }
            }
            else if (last is null && TextOf(lines[i]) is { } text)
            {
                (last, lastLine) = (text, lines[i]);
            }
        }

        // A reply that is all table or code says nothing: an earlier one ("Now the tests.") would be older news.
        return last is null ? null : (Prose(last), lastLine, promptLine, interrupted);
    }

    /// <summary>
    /// The prompt of a main-chat user line: its content is one string, or blocks with text in them (a prompt with an image),
    /// "" for an image alone, which is a prompt without words; a tool result's blocks are none. Null for every other line, also
    /// one a tool of the turn put in (a skill's text, loaded in the middle of it) and Claude Code's note on a picture.
    /// </summary>
    internal static string? PromptOf(string line)
    {
        // Before parsing: a tool result (often the longest line of all) and a sub-agent's line are no prompt.
        if (!line.Contains("\"type\":\"user\"", StringComparison.Ordinal) || line.Contains("\"tool_result\"", StringComparison.Ordinal)
            || line.Contains("\"isSidechain\":true", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.GetString() != "user"
                || (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)
                || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content))
            {
                return null;
            }

            // What a tool of the turn put in, a skill's text say, is no prompt: the turn's own is before it (#483). Nor is Claude
            // Code's note on a picture, written after the prompt that has it or after a tool that read one. Any other line of
            // Claude Code's own ("continue where you left off") does begin a turn, with no request in words.
            var own = root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True;
            if (own && root.TryGetProperty("sourceToolUseID", out _))
            {
                return null;
            }

            if (content.ValueKind == JsonValueKind.String)
            {
                return own && PictureNote(content.GetString()) ? null : content.GetString();
            }

            if (content.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var text = new StringBuilder();
            var pictured = false;
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var kind))
                {
                    continue;
                }

                if (kind.GetString() == "tool_result")
                {
                    return null;
                }

                pictured |= kind.GetString() == "image";
                if (kind.GetString() == "text" && block.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString()).Append('\n');
                }
            }

            return own && PictureNote(text.ToString()) ? null : text.Length > 0 || pictured ? text.ToString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a string that is not text (half an emoji): no line of the chat's
        }
    }

    /// <summary>Claude Code's note on a picture: "[Image: source: C:\shot.png]", "[Image: original 3840x2160, displayed at ...]".</summary>
    private static bool PictureNote(string? text) => text is not null && text.TrimStart().StartsWith("[Image:", StringComparison.Ordinal);

    /// <summary>The text of a main-chat assistant line; null for every other line, a partial first one too.</summary>
    private static string? TextOf(string line)
    {
        if (!line.Contains("\"assistant\"", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.GetString() != "assistant"
                || (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)
                || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var text = new StringBuilder();
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var kind) && kind.GetString() == "text"
                    && block.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString()).Append('\n');
                }
            }

            var said = text.ToString();
            return string.IsNullOrWhiteSpace(said) ? null : said;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a string that is not text (half an emoji): no line of the chat's
        }
    }

    /// <summary>
    /// A reply's sentences on one line (#301): its table rows, rules and code blocks left out, a link's target too, and the marks
    /// of headings, list items, quotes, bold and code taken off; a heading or list item ends as a sentence. A reply ending in a
    /// table gave its last cells ("| Skipped | 580 rows |") to be told.
    /// </summary>
    internal static string Prose(string text)
    {
        var prose = new StringBuilder();
        string? fence = null; // the open code block's fence ("```", "````", "~~~"): only a run as long, alone, closes it
        foreach (var raw in text.Split('\n'))
        {
            var line = Quote().Replace(raw.Trim(), "").TrimStart(); // quoted code or a quoted table is left out as well
            if (fence is not null)
            {
                if (line.Length >= fence.Length && line.All(c => c == fence[0]))
                {
                    fence = null;
                }

                continue;
            }

            if (Fence().Match(line) is { Success: true } open)
            {
                fence = open.Groups[1].Value;
                continue;
            }

            if (line.StartsWith('|') || Rule().IsMatch(line))
            {
                continue;
            }

            var item = Heading().Match(line) is { Success: true } heading ? heading : Bullet().Match(line);
            var bold = BoldLine().IsMatch(line); // "**Summary**" stands as a heading
            line = Link().Replace(line[item.Length..], "$1").Replace("**", "").Replace("`", "").Trim();
            if (line.Length == 0)
            {
                continue;
            }

            prose.Append(line);
            if ((item.Success || bold) && !".!?:;…".Contains(line[^1]))
            {
                prose.Append('.'); // "## Done" and "- Fixed login" are told as sentences, not "Done Fixed login"
            }

            prose.Append(' ');
        }

        return TextCut.OneLine(prose.ToString());
    }

    /// <summary>A code fence opening: three or more backticks or tildes, then an info string with no backtick ("```npm test``` passes" is prose).</summary>
    [GeneratedRegex(@"^(`{3,}|~{3,})[^`]*$")]
    private static partial Regex Fence();

    /// <summary>A rule or setext underline: "---", "***", "___", "===".</summary>
    [GeneratedRegex(@"^([-*_=])(\s*\1){2,}$")]
    private static partial Regex Rule();

    /// <summary>A heading's marks: one to six '#' and a space, so "#301 is merged" keeps its number.</summary>
    [GeneratedRegex(@"^#{1,6}\s+")]
    private static partial Regex Heading();

    /// <summary>A list item's mark: "-", "*", "+", or a number with "." or ")".</summary>
    [GeneratedRegex(@"^([-*+]|\d+[.)])\s+")]
    private static partial Regex Bullet();

    /// <summary>A line all in bold, as a heading is often written.</summary>
    [GeneratedRegex(@"^\*\*[^*]+\*\*:?$")]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"^(>\s?)+")]
    private static partial Regex Quote();

    /// <summary>A markdown link: its words are told, not its target.</summary>
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    /// <summary>How the text begins: its first <paramref name="maxChars"/> characters cut back to a word, with "…" after; all of it when it is no longer.</summary>
    private static string Begin(string text, int maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        var space = text.LastIndexOf(' ', maxChars); // the one right after them too: they end with a whole word then
        var keep = space > 0 ? space : char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return text[..keep] + "…";
    }

    /// <summary>How the text ends: its last <paramref name="maxChars"/> characters from a word on, with "…" before; all of it when it is no longer.</summary>
    private static string Shorten(string text, int maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        var cut = text[^maxChars..];
        var space = cut.IndexOf(' ');
        return "…" + (space >= 0 && space < cut.Length - 1 ? cut[(space + 1)..] : cut);
    }
}

/// <summary>A chat's last turn (#483), in short: what it was asked and how its reply begins and ends (<see cref="TranscriptLastReply.ReadTurn"/>).</summary>
/// <param name="Asked">The prompt the reply answers, in short, when it is a request in words; null otherwise.</param>
/// <param name="Start">The reply as prose: whole when <paramref name="End"/> is null, else how it begins, ending in "…"; "" for one with none (<see cref="HasWords"/>).</param>
/// <param name="End">How the reply ends, beginning with "…"; null when <paramref name="Start"/> is the whole reply.</param>
/// <param name="At">
/// When the reply's line was written; null for a line without a time. A reply from before the chat's turn began is the turn before
/// it: the transcript does not have this one's yet (#486).
/// </param>
/// <param name="AskedBy">
/// Who asked, when it was not the user (#487): the messaging socket of the session whose message the prompt was
/// (<see cref="CrossSessionMessage.SenderOf"/>), another chat or a brain of Raven's (<see cref="Hooks.RavenMessages.FromRaven"/>). Its name
/// is no use: a chat in a folder named raven has one like a brain's.
/// </param>
public sealed record LastTurn(string? Asked, string Start, string? End, DateTimeOffset? At = null, string? AskedBy = null)
{
    /// <summary>The reply has prose in it. One that is all table or code has none, and nothing to be summed up: only that there is one, and since when.</summary>
    public bool HasWords => Start.Length > 0;

    /// <summary>The user stopped the turn (Esc, or Stop in its chat): the reply is what it had said by then.</summary>
    public bool Interrupted { get; init; }
}
