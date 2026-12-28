namespace CodeSwitchX.Core.Yard;

/// <summary>
/// Tells the words Raven reads out, heard again by the mic, from the user's own (#517): most of what was heard stands together somewhere in what was read. Not each
/// word anywhere in it: a long text has all the words of a short order. And not all of them: Whisper hears one or two of them wrong.
/// </summary>
public static class SpokenEcho
{
    /// <summary>The words behind Raven's name, heard: whether they were read behind it too.</summary>
    public static bool IsCall(string? rest, string? read)
    {
        var text = SpokenWords.Of(read);
        return StandsAt(SpokenWords.Of(rest), text, Enumerable.Range(1, text.Length).Where(from => CommandWord.IsName(text[from - 1])));
    }

    public static bool Is(string? heard, string? read)
    {
        var text = SpokenWords.Of(read);
        return StandsAt(SpokenWords.Of(heard), text, Enumerable.Range(0, text.Length));
    }

    private static bool StandsAt(string[] words, string[] text, IEnumerable<int> places)
    {
        // A stretch of the text a little longer than what was heard: a word may have been missed.
        var stretch = words.Length + Math.Max(1, words.Length / 4);
        return words.Length > 0 && places.Any(from =>
        {
            var left = text.Skip(from).Take(stretch).ToList();
            return words.Count(left.Remove) * 3 >= words.Length * 2;
        });
    }
}
