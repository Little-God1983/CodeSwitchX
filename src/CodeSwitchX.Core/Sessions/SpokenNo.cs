namespace CodeSwitchX.Core.Sessions;

/// <summary>
/// Whether what the user said is a no and nothing else, to a message that was read back to them (#535): then the app drops it itself. As strict as <see cref="SpokenYes"/>, for the
/// other reason: with any word more ("no, the other one") they say what they want instead, which Raven's brain has to hear.
/// </summary>
public static class SpokenNo
{
    private static readonly string[][] No = Phrases(
        "no", "nope", "nah", "don't", "do not", "don't send it", "don't send that", "don't send them", "do not send it", "do not send that", "do not send them",
        "cancel", "cancel it", "cancel that", "never mind", "nevermind", "forget it", "forget that", "drop it", "drop that",
        "nein", "nicht schicken", "nicht senden", "schick es nicht", "schick es nicht ab", "vergiss es", "lass es");

    /// <summary>A no to an offer to close a chat (#539), which may say what is to be with it instead.</summary>
    private static readonly string[][] NotToClose = [.. No, .. Phrases("keep it", "keep it open", "keep that", "keep the chat", "leave it", "leave it open", "don't close it", "do not close it", "not yet", "not now",
        "lass es offen", "lass ihn offen", "noch nicht")];

    /// <summary>What may stand beside it, and is none by itself.</summary>
    private static readonly string[][] Beside = Phrases("thanks", "thank you", "please", "raven", "danke", "bitte");

    public static bool IsNo(string text) => IsNo(text, No);

    /// <summary>The same for an offer to close a chat: "keep it" is one there too.</summary>
    public static bool IsNoToClose(string text) => IsNo(text, NotToClose);

    private static bool IsNo(string text, string[][] phrases)
    {
        if (text.Contains('?'))
        {
            return false;
        }

        var words = SpokenYes.Words(text);
        var found = false;
        for (var at = 0; at < words.Count;)
        {
            var (no, other) = (Longest(phrases, words, at), Longest(Beside, words, at));
            if (no + other == 0)
            {
                return false;
            }

            found |= no > 0;
            at += Math.Max(no, other);
        }

        return found;
    }

    private static int Longest(string[][] phrases, List<string> words, int at) =>
        phrases.Where(p => words.Skip(at).Take(p.Length).SequenceEqual(p)).Select(p => p.Length).DefaultIfEmpty(0).Max();

    private static string[][] Phrases(params string[] of) => [.. of.Select(p => p.Split(' '))];
}
