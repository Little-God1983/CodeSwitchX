using System.Globalization;
using System.Text;

namespace CodeSwitchX.Chats;

/// <summary>A conversation as a numbered record, to be read by a model that answers a question about it (#517).</summary>
public static class ConversationBrief
{
    /// <summary>The most of one prompt or answer: its beginning, and its end, where an answer often says what came of it.</summary>
    private const int MostWords = 4_000, OfItsEnd = 1_500;

    /// <summary>The most of a step's result, from its end, and of a diff, in lines and in characters of one.</summary>
    private const int MostOfResult = 600, MostLines = 40, MostOfLine = 200;

    private const string LeftOut = "(What came before is left out.)";

    /// <summary>
    /// "[12] 14:32 Ran: dotnet test -> failed: …", an entry for each item, the oldest first. When not all of it goes into <paramref name="maxChars"/>, the oldest is
    /// left out; the newest is always there. Of an entry of several lines all but the first are indented, so that none passes for an entry of its own.
    /// </summary>
    /// <param name="more">There is more before the items, which was not read: the record says so.</param>
    /// <param name="zone">Whose time it tells; the computer's, when not given.</param>
    /// <returns>The record, and the items' ids: the entry numbered 1 is the first.</returns>
    public static (string Text, IReadOnlyList<string> Ids) Of(IReadOnlyList<ChatItem> items, int maxChars = 60_000, bool more = false, TimeZoneInfo? zone = null)
    {
        List<(string Id, string Entry)> kept = [];
        var length = LeftOut.Length;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var entry = EntryOf(items[i], zone ?? TimeZoneInfo.Local);
            length += entry.Length + items.Count.ToString(CultureInfo.InvariantCulture).Length + "[] \n".Length;
            if (kept.Count > 0 && length > maxChars)
            {
                more = true;
                break;
            }

            kept.Add((items[i].Id, entry));
        }

        kept.Reverse();
        var lines = kept.Select((e, i) => string.Create(CultureInfo.InvariantCulture, $"[{i + 1}] {e.Entry}"));
        return (string.Join('\n', more ? lines.Prepend(LeftOut) : lines), [.. kept.Select(e => e.Id)]);
    }

    private static string EntryOf(ChatItem item, TimeZoneInfo zone)
    {
        var said = item switch
        {
            PromptItem prompt => $"{(prompt.FromChat ? "Another chat, or Raven" : "The user")}: {Words(prompt.Text)}{Pictures(prompt.Pictures)}",
            AnswerItem answer => "Claude: " + Words(answer.Markdown),
            StepItem step => $"{(step.Tool is "Bash" or "PowerShell" ? "Ran" : step.Tool)}: {Line(step.About)} -> {Came(step.State, step.Result)}",
            ChangeItem { State: StepState.Failed } change => $"Changed {change.File} -> {Came(StepState.Failed, change.Problem)}",
            ChangeItem change => string.Create(CultureInfo.InvariantCulture, $"Changed {change.File} (+{change.Added} -{change.Removed}){Diff(change)}"),
            AskItem ask => string.Join('\n', ask.Questions.Select(q => $"Asked the user: {q.Text} ({string.Join("; ", q.Options)}) -> "
                + (q.Answer ?? (ask.Answered ? "turned away without an answer" : "no answer yet")))),
            NoteItem note => note.Text,
            _ => "",
        };
        var time = item.At is { } at ? TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm ", CultureInfo.InvariantCulture) : "";
        return time + said.ReplaceLineEndings("\n").Trim().Replace("\n", "\n  ");
    }

    private static string Came(StepState state, string? result)
    {
        var how = state switch { StepState.Done => "done", StepState.Failed => "failed", _ => "no end yet" };
        return result?.Trim() is { Length: > 0 } text ? $"{how}: {(text.Length > MostOfResult ? "…" + text[Start(text, text.Length - MostOfResult)..] : text)}" : how;
    }

    private static string Diff(ChangeItem change)
    {
        var lines = change.Hunks.SelectMany(h => h.Lines).ToList();
        if (lines.Count == 0)
        {
            return "";
        }

        var text = new StringBuilder(":");
        foreach (var line in lines.Take(MostLines))
        {
            text.Append('\n').Append(Line(line));
        }

        return lines.Count > MostLines ? text.Append(CultureInfo.InvariantCulture, $"\n({lines.Count - MostLines} more lines)").ToString() : text.ToString();
    }

    private static string Pictures(int count) => count switch { 0 => "", 1 => " (1 picture)", _ => string.Create(CultureInfo.InvariantCulture, $" ({count} pictures)") };

    private static string Words(string text)
    {
        if (text.Length <= MostWords)
        {
            return text;
        }

        var (head, tail) = (Start(text, MostWords - OfItsEnd), Start(text, text.Length - OfItsEnd));
        return string.Create(CultureInfo.InvariantCulture, $"{text.AsSpan(0, head)} … ({tail - head} characters left out) … {text.AsSpan(tail)}");
    }

    private static string Line(string text) => text.Length <= MostOfLine ? text : string.Concat(text.AsSpan(0, Start(text, MostOfLine)), "…");

    /// <summary>The place itself, or the one after it in the middle of an emoji.</summary>
    private static int Start(string text, int at) => char.IsLowSurrogate(text[at]) ? at + 1 : at;
}
