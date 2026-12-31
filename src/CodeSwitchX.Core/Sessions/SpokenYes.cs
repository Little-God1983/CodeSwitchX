namespace CodeSwitchX.Core.Sessions;

/// <summary>
/// Whether what the user said is a yes: the app's own check of the user's next words after Raven's brain proposed an allow
/// (<see cref="ChatAsks.Propose"/>), so that no model and nothing a chat wrote can allow a command. A yes runs a command,
/// so the check is strict: a plain yes ("yes", "yeah", "ja", "do it", "go ahead"), or "okay"/"sure" on their own, with
/// at most a few words after it that only add to it ("yes, run it now"). A question, words that point elsewhere ("allow
/// the other one", "do it after the build"), a call to Raven ("hey Raven"), a word said twice ("okay, okay", "ja ja", a
/// dismissive repeat) or anything longer is no yes.
/// </summary>
public static class SpokenYes
{
    /// <summary>A yes, at the start of the words.</summary>
    private static readonly string[] Strong =
    [
        "yes", "yeah", "yep", "yup", "ja", "jawohl", "do it", "go ahead", "go for it", "allow it", "allow", "allowed", "run it",
        "confirm", "confirmed", "approved", "affirmative", "proceed", "please do", "mach es", "mach das", "mach schon",
    ];

    /// <summary>A yes of their own, alone or before a strong one: "okay", "okay, do it".</summary>
    private static readonly HashSet<string> Weak = new(StringComparer.Ordinal) { "ok", "okay", "sure", "alright", "klar" };

    /// <summary>
    /// Words that may come before a yes, but are none: "Raven, yes", "please, do it". On their own, or after "okay"
    /// ("Okay Raven", as one calls an assistant), they are no yes. Not "na": "na ja" is a German "well…".
    /// </summary>
    private static readonly HashSet<string> Before = new(StringComparer.Ordinal) { "raven", "hey", "please", "bitte", "well", "so" };

    /// <summary>
    /// The only words that may follow a yes, and only <see cref="MaxAfter"/> of them: "yes, run it now", "ja bitte".
    /// </summary>
    private static readonly HashSet<string> After = new(StringComparer.Ordinal)
    {
        "it", "that", "please", "now", "thanks", "thank", "you", "raven", "go", "ahead", "do", "run", "allow", "bitte", "jetzt",
        "es", "das", "mach", "danke", "ok", "okay", "sure",
    };

    private const int MaxAfter = 4;

    /// <summary>
    /// The words that may not be said twice: those of a yes, not the ones that only go with it ("it", "please"): "allow
    /// it, run it" is a yes, "do it, do it" is none.
    /// </summary>
    private static readonly HashSet<string> YesWords = Strong.SelectMany(s => s.Split(' ')).Concat(Weak)
        .Except(["it", "that", "es", "das", "please", "bitte", "now", "jetzt"]).ToHashSet(StringComparer.Ordinal);

    /// <summary>A yes to a permission prompt and to nothing else: one may have come up as a message waited for its yes, and that is not what they answer (#535).</summary>
    private static readonly string[] ToAllow = ["allow it", "allow", "allowed", "run it", "approved"];

    /// <summary>A yes to a message that was read back (#535), which may say so. None of what only it has allows a permission prompt.</summary>
    private static readonly string[] ToSend =
        [.. Strong.Except(ToAllow), "send it", "send them", "send that", "send both", "send all", "schick es", "schick es ab", "schick sie", "schick sie ab", "abschicken"];

    private static readonly HashSet<string> AfterToSend = new(StringComparer.Ordinal) { "and", "it", "that", "please", "now", "thanks", "thank", "you", "raven", "go", "ahead", "do", "bitte", "jetzt", "es", "das",
        "mach", "danke", "ok", "okay", "sure", "send", "them", "both", "all", "of", "off", "und", "schick", "sie", "ab" };

    private const int MaxAfterToSend = 6;

    /// <summary>A yes to an offer to close a chat (#539): "send it" is none there, as nothing is to be sent.</summary>
    private static readonly string[] ToClose = [.. Strong.Except(ToAllow), "close it", "close that", "close the chat", "schließ es", "schließ ihn", "schließen"];

    private static readonly HashSet<string> AfterToClose = new(StringComparer.Ordinal) { "and", "it", "that", "please", "now", "thanks", "thank", "you", "raven", "go", "ahead", "do", "bitte", "jetzt", "es", "das",
        "mach", "danke", "ok", "okay", "sure", "close", "the", "chat", "und", "schließ", "ihn", "schließen" };

    public static bool IsYes(string text) => IsYes(text, Strong, After.Contains, MaxAfter);

    /// <summary>The same for a message that was read back (#535): "yes, send it" is one there too.</summary>
    public static bool IsYesToSend(string text) => IsYes(text, ToSend, AfterToSend.Contains, MaxAfterToSend);

    /// <summary>The same for an offer to close a chat (#539).</summary>
    public static bool IsYesToClose(string text) => IsYes(text, ToClose, AfterToClose.Contains, MaxAfterToSend);

    private static bool IsYes(string text, IReadOnlyList<string> strong, Func<string, bool> mayFollow, int most)
    {
        if (text.Contains('?'))
        {
            return false; // "yeah, what does it want to run?" asks; it does not answer
        }

        var words = Words(text);
        var yesWords = words.Select(w => w == "ok" ? "okay" : w).Where(YesWords.Contains).ToList();
        if (yesWords.Distinct().Count() < yesWords.Count)
        {
            return false; // "okay, okay", "ja ja", "sure, sure": an impatient "yeah yeah", not a yes to what was read
        }

        var at = 0;
        var weak = false;
        var calls = false; // a word of address after "okay": "Okay Raven" calls Raven, it does not answer
        while (at < words.Count && (Before.Contains(words[at]) || Weak.Contains(words[at])))
        {
            calls |= weak && Before.Contains(words[at]);
            weak |= Weak.Contains(words[at]);
            at++;
        }

        if (at == words.Count)
        {
            return weak && !calls; // "okay", "sure", "Raven, okay": a yes on its own; "hey Raven", "please", "Okay Raven" are none
        }

        var rest = words.Skip(at).ToList();
        var yes = strong.Select(s => s.Split(' ')).Where(s => rest.Count >= s.Length && rest.Take(s.Length).SequenceEqual(s))
            .OrderByDescending(s => s.Length).FirstOrDefault();
        if (yes is null)
        {
            return false;
        }

        var tail = rest.Skip(yes.Length).ToList();
        return tail.Count <= most && tail.All(mayFollow);
    }

    /// <summary>The words, lower case, without punctuation; an apostrophe inside a word stays ("don't").</summary>
    internal static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || (c is '\'' or '’' && word.Length > 0))
            {
                word.Append(c == '’' ? '\'' : c);
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString().TrimEnd('\''));
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString().TrimEnd('\''));
        }

        return words;
    }
}
