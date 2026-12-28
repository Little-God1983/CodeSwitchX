namespace CodeSwitchX.Core.Yard;

/// <summary>
/// Tells the words Raven reads out, heard again by the mic, from the user's own (#517): most of what was heard stands together somewhere in what was read. Not each
/// word anywhere in it: a long text has all the words of a short order. And not all of them: Whisper hears one or two of them wrong.
/// </summary>
public static class SpokenEcho
{
    public static bool Is(string? heard, string? read)
    {
        var words = SpokenWords.Of(heard);
        var text = SpokenWords.Of(read);
        if (words.Length == 0)
        {
            return false;
        }

        // A stretch of the text a little longer than what was heard: a word may have been missed.
        var stretch = words.Length + Math.Max(1, words.Length / 4);
        for (var from = 0; from < text.Length; from++)
        {
            var left = text.Skip(from).Take(stretch).ToList();
            if (words.Count(left.Remove) * 3 >= words.Length * 2)
            {
                return true;
            }
        }

        return false;
    }
}
