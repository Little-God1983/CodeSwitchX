namespace CodeSwitchX.Core;

/// <summary>Shortens text for a line, a card button or a sentence to say, never in the middle of an emoji.</summary>
public static class TextCut
{
    /// <summary>The text's words on one line: every run of white space, line breaks included, is one space, none at the ends.</summary>
    public static string OneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// <paramref name="text"/> as it is when it has at most <paramref name="max"/> characters; otherwise its first
    /// <paramref name="max"/> − 1 (one fewer where that would split a surrogate pair), trimmed, with <paramref name="suffix"/>
    /// after them: "dotnet test tests/Pro… (the rest is on the card)".
    /// </summary>
    public static string Cut(string text, int max, string suffix = "…")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 2);
        if (text.Length <= max)
        {
            return text;
        }

        var keep = max - 1;
        if (char.IsHighSurrogate(text[keep - 1]))
        {
            keep--; // never half an emoji
        }

        return text[..keep].TrimEnd() + suffix;
    }

    /// <summary>
    /// <paramref name="text"/> as it is when it has at most <paramref name="max"/> characters; otherwise the whole words that fit, with "…" after
    /// them: "keep the old…". Where the words before a long one (a path, a link) are less than half of that, it is cut like any text
    /// (<see cref="Cut"/>): little would be left.
    /// </summary>
    public static string CutAtWord(string text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 2);
        if (text.Length <= max)
        {
            return text;
        }

        var space = text.LastIndexOf(' ', max - 1); // the one right after what fits too: that ends with a whole word then
        return space > max / 2 ? text[..space].TrimEnd() + "…" : Cut(text, max);
    }
}
