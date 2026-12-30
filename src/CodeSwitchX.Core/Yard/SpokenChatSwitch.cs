namespace CodeSwitchX.Core.Yard;

/// <summary>
/// Reads from what the user said that they want the project of a number, as the app checks a spoken yes (<see cref="Sessions.SpokenYes"/>):
/// "chat three", "project three", "go to chat 3", "zu Chat drei", "open project three". The whole of what was said must be that,
/// so a sentence about a chat ("what is chat three doing") goes to the brain, and a bare number is never taken for one:
/// it may answer something else.
/// </summary>
public static class SpokenChatSwitch
{
    /// <summary>Words that may come before the chat: "go to", "switch to", "zu", "wechsel zu", "Raven".</summary>
    private static readonly HashSet<string> Lead = new(StringComparer.Ordinal)
    {
        "raven", "hey", "please", "bitte", "go", "to", "switch", "show", "me", "the", "back", "zu", "zum", "geh", "gehe", "wechsel",
        "wechsle", "zeig", "zeige", "mir", "den", "das", "zurück", "open", "öffne", "öffnen", "offne",
    };
    /// <param name="number">The project's number; 0 for the Yard.</param>
    public static bool TryRead(string? said, out int number)
    {
        number = 0;
        var words = (said ?? "").ToLowerInvariant()
            .Split([' ', '\t', '\r', '\n', '.', ',', '!', '?', ':', ';', '"', '\''], StringSplitOptions.RemoveEmptyEntries);
        var at = 0;
        while (at < words.Length && Lead.Contains(words[at]))
        {
            at++;
        }

        // "chat" or "project" and its number: SpokenNumber reads the rest ("chat number three", "Projekt Nummer elf"), all of it.
        return at < words.Length - 1 && words[at] is ("chat" or "project" or "projekt")
            && SpokenNumber.TryRead(string.Join(' ', ["chat", .. words[(at + 1)..]]), out number);
    }

}
