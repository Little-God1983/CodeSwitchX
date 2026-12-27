namespace CodeSwitchX.Core.Transcripts;

/// <summary>A prompt's own words, apart from what VS Code and Claude Code put around them: for every reader of a transcript alike (#516).</summary>
public static class PromptText
{
    /// <summary>The tags VS Code puts around text the user pasted into a prompt.</summary>
    public static readonly System.Text.RegularExpressions.Regex PastedTags = new("</?pasted_content[^>]*>");

    /// <summary>
    /// A prompt given as one string, with what goes along with it before its words (#236): a reminder, VS Code's open file
    /// or selection. Those blocks are taken off, and the words after them are the prompt; "" when nothing follows them, or
    /// a block is not closed.
    /// </summary>
    public static string WithoutAsidesBefore(string text)
    {
        var rest = text.TrimStart();
        while (Aside(rest))
        {
            // The tag's name ends at its '>', a space or a line break, or its "/>" when it closes itself.
            var end = rest.IndexOfAny(['>', ' ', '\t', '\r', '\n', '/']);
            if (end < 2)
            {
                return "";
            }

            var tagEnd = rest.IndexOf('>');
            if (tagEnd > end - 1 && tagEnd > 0 && rest[tagEnd - 1] == '/')
            {
                rest = rest[(tagEnd + 1)..].TrimStart(); // "<system-reminder/>", "<ide_opened_file />": closes itself
                continue;
            }

            var closed = ClosingOf(rest, rest[1..end]);
            if (closed < 0)
            {
                return "";
            }

            rest = rest[closed..].TrimStart();
        }

        return rest;
    }

    /// <summary>
    /// Where the block <paramref name="text"/> begins with ends: past its closing tag, the one at its own depth when blocks
    /// of the same name are nested in it (#258); -1 when it is not closed. A block that only names its own tag in its text
    /// ("wrapped in &lt;system-reminder&gt; tags") never comes back to its depth: then its first closing tag ends it.
    /// </summary>
    private static int ClosingOf(string text, string name)
    {
        var close = "</" + name + ">";
        var open = "<" + name;
        var depth = 0;
        var first = -1; // the first closing tag: what ends the block when the depth never comes back
        var nextOpen = -1;
        var nextClose = -1;
        for (var at = 0; at < text.Length;)
        {
            // Each found once: searched again only once passed, so the scan stays linear however many tags there are.
            nextOpen = nextOpen >= at ? nextOpen : text.IndexOf(open, at, StringComparison.Ordinal) is var o and >= 0 ? o : int.MaxValue;
            nextClose = nextClose >= at ? nextClose : text.IndexOf(close, at, StringComparison.Ordinal);
            if (nextClose < 0)
            {
                break;
            }

            if (first < 0)
            {
                first = nextClose + close.Length;
            }

            if (nextOpen < nextClose)
            {
                at = nextOpen + open.Length;
                if (OpensBlock(text, at))
                {
                    depth++;
                }

                continue;
            }

            if (--depth == 0)
            {
                return nextClose + close.Length;
            }

            at = nextClose + close.Length;
        }

        return first;
    }

    /// <summary>
    /// The tag whose name ends at <paramref name="after"/> opens a block: "&lt;name&gt;" or "&lt;name ...&gt;", its own '&gt;'
    /// before any other tag begins; not "&lt;names&gt;", one that closes itself, nor the name in a sentence with no '&gt;'.
    /// </summary>
    private static bool OpensBlock(string text, int after)
    {
        if (after >= text.Length || text[after] is not ('>' or ' ' or '\t' or '\r' or '\n'))
        {
            return false;
        }

        for (var i = after; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '>':
                    return text[i - 1] != '/';
                case '<':
                    return false;
            }
        }

        return false;
    }

    /// <summary>What goes along with a prompt, and is none: a reminder, VS Code's open file or selection, a shell command typed with "!" and its output.</summary>
    private static bool Aside(string text)
    {
        var start = text.TrimStart();
        const string Reminder = "<system-reminder";
        return (start.StartsWith(Reminder, StringComparison.Ordinal) && start.Length > Reminder.Length
                && start[Reminder.Length] is '>' or '/' or ' ' or '\t' or '\r' or '\n')
            || start.StartsWith("<ide_", StringComparison.Ordinal) || start.StartsWith("<bash-", StringComparison.Ordinal);
    }
}
