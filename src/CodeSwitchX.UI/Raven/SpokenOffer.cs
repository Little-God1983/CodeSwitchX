using System.Text.RegularExpressions;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What Raven offered to tell a chat, in its own question: "In Harbor, the docs pass is through. Shall I tell it to publish the pages?" (#552). The app finds it, and no model: a plain yes to it
/// sends these words to that chat, without the card.
/// </summary>
/// <remarks>
/// Only a question of this one form is an offer, and whatever else is said in it makes it none: a choice, a condition, a time, a word that means somebody else once the chat reads it ("your
/// changes"), a sign the voice leaves out. The message is read back then as ever (<see cref="OrderCard"/>), which costs a yes more; a wrong one sent costs work.
/// </remarks>
/// <param name="Chat">The one chat Raven named as it asked.</param>
/// <param name="Message">What it would be told, as a sentence of its own.</param>
internal sealed partial record SpokenOffer(YardChat Chat, string Message)
{
    /// <summary>The most words of a message that are kept in mind from hearing them once in a question.</summary>
    private const int MostWords = 20;

    /// <summary>The most characters of a question that is looked at: Raven speaks in short sentences, and a long one is no plain offer.</summary>
    private const int Longest = 600;

    /// <summary>The offer in what Raven asked; null where it holds none, or one that a yes alone does not settle.</summary>
    /// <param name="asked">The question, with the sentence in front of it (<see cref="UserLine.AskedOf"/>).</param>
    /// <param name="chats">Every chat of the Yard.</param>
    /// <param name="about">What a chat's work is about; null when that is not known.</param>
    public static SpokenOffer? In(string? asked, IReadOnlyList<YardChat> chats, Func<YardChat, string?> about)
    {
        if (asked is not { Length: <= Longest } || Question().Match(asked) is not { Success: true } question)
        {
            return null;
        }

        var (front, whom, message) = (question.Groups["front"].Value, question.Groups["whom"].Value, question.Groups["message"].Value.Trim());
        if (front.Contains('?') || FrontEnds().Match(front) is not { Success: true } lead || Conditional().IsMatch(front) || Unsettled().IsMatch(SentencesOf(front, '.', '!')[^1])
            || Unsettled().IsMatch(message) || SaysOnlyWhich().IsMatch(message) || OfSomebody().IsMatch(message) || WordsOf(message).Count > MostWords)
        {
            return null;
        }

        // "In Harbor, shall I …": where it is. "In that case, shall I …" is a condition, and "In January, …" a time.
        return ChatOf(asked, front, whom, chats, about) is { } chat && (!lead.Groups["project"].Success || PlainWordsOf(lead.Groups["project"].Value).SequenceEqual(PlainWordsOf(chat.Workspace)))
            ? new SpokenOffer(chat, char.ToUpperInvariant(message[0]) + message[1..] + ".") : null;
    }

    /// <summary>The message is word for word the one that was offered, but for a "Yes," or "Please" in front of it.</summary>
    public bool Says(string message)
    {
        var words = WordsOf(message);
        return words.Count > 0 && words.Skip(words[0] is "yes" or "please" ? 1 : 0).SequenceEqual(WordsOf(Message));
    }

    /// <summary>The chat that is to be told: the one named in front of the offer for "it", else the one "whom" is the name of. Null with any doubt, as where another chat or project is named too.</summary>
    private static YardChat? ChatOf(string asked, string front, string whom, IReadOnlyList<YardChat> chats, Func<YardChat, string?> about)
    {
        var (all, before, named) = (PlainWordsOf(asked), PlainWordsOf(front), PlainWordsOf(whom));
        var sentences = SentencesOf(front, '.', '!', ';').ConvertAll(PlainWordsOf);
        named = named is ["the", ..] ? named[1..] : named;
        List<YardChat> meant = named is ["it"]
            ? [.. chats.Where(c => NamesOf(c).Any(n => sentences.Exists(s => BeginsWith(s, c, n))))]
            : [.. chats.Where(c => NamesOf(c).Any(n => Named(c, n).Any(named.SequenceEqual)))];
        if (meant.Count > 1)
        {
            meant.RemoveAll(c => !IsIn(before, ["in", .. PlainWordsOf(c.Workspace)])); // the same title in two projects: the one it was said with
        }

        if (meant.Count == 0)
        {
            // By its project alone, where that has no other.
            meant = [.. chats.Where(c => named is ["it"] ? IsIn(before, ["in", .. PlainWordsOf(c.Workspace)]) : named.SequenceEqual(PlainWordsOf(c.Workspace)))];
        }

        return meant is [var chat] && !chats.Any(c => c.WorkspaceId != chat.WorkspaceId && IsIn(all, PlainWordsOf(c.Workspace)))
            && !chats.Any(c => c.Id != chat.Id && NamesOf(c).Any(n => IsIn(all, n) && !NamesOf(chat).Any(n.SequenceEqual) && (n.Count > 1 || c.WorkspaceId == chat.WorkspaceId))) ? chat : null;

        // "It" is what a sentence before it is about, and so begins with: "the writer waits for the docs pass" is on the writer. A title of one word only with its project.
        static bool BeginsWith(List<string> sentence, YardChat chat, List<string> name)
        {
            var project = PlainWordsOf(chat.Workspace);
            var (inProject, ofProject) = (After(sentence, ["in", .. project]), After(sentence, [.. project, "s"]));
            var rest = inProject ?? ofProject ?? (name.Count > 1 ? sentence : null);
            return rest is not null && After(After(rest, ["the"]) ?? rest, name) is not null;
        }

        static List<string>? After(List<string> words, List<string> start) => words.Count >= start.Count && words.Take(start.Count).SequenceEqual(start) ? words[start.Count..] : null;

        IEnumerable<List<string>> NamesOf(YardChat chat) => new[] { PlainWordsOf(Briefing.TitleOf(chat)), PlainWordsOf(about(chat) ?? "") }.Where(n => n.Count > 0).Select(n => n is ["the", _, ..] ? n[1..] : n);

        // "Docs pass", "docs pass chat", "docs pass in Harbor", "Harbor's docs pass"; a title of one word, as "test", only with its project.
        static IEnumerable<List<string>> Named(YardChat chat, List<string> name)
        {
            var project = PlainWordsOf(chat.Workspace);
            List<List<string>> with = [[.. name, "in", .. project], [.. name, "chat", "in", .. project], [.. project, "s", .. name]];
            return name.Count > 1 ? [name, [.. name, "chat"], .. with] : with;
        }
    }

    /// <summary>What the text is made of, cut behind each of these signs that a blank follows. The last is what goes on into the offer; "" for nothing.</summary>
    private static List<string> SentencesOf(string text, params ReadOnlySpan<char> ends)
    {
        List<string> sentences = [];
        var from = 0;
        for (var at = 0; at < text.Length - 1; at++)
        {
            if (ends.Contains(text[at]) && text[at + 1] == ' ')
            {
                sentences.Add(text[from..at]);
                from = at + 2;
            }
        }

        return [.. sentences, text[from..]];
    }

    private static bool IsIn(List<string> words, List<string> name) =>
        name.Count > 0 && Enumerable.Range(0, Math.Max(0, words.Count - name.Count + 1)).Any(at => words.Skip(at).Take(name.Count).SequenceEqual(name));

    /// <summary>The words as they are written, but for case and what ends a sentence: a sign that stands at one ("--force", "*.log") makes it another word.</summary>
    private static List<string> WordsOf(string text) =>
        [.. text.Replace('’', '\'').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimEnd(',', '.', '!').ToLowerInvariant()).Where(w => w.Length > 0)];

    /// <summary>Letters and digits alone, for a name: "the docs-pass", "Docs pass".</summary>
    private static List<string> PlainWordsOf(string text) => [.. PlainWord().Matches(text).Select(m => m.Value.ToLowerInvariant())];

    /// <summary>The whole of it. The message is of words alone: no comma, no quote, and nothing the voice says otherwise or not at all.</summary>
    [GeneratedRegex(@"^(?<front>.*?)\b(?:shall I|should I|do you want me to) (?:tell|ask) (?<whom>[\p{L}\p{Nd}'’ -]{1,80}?) to (?<message>[\p{L}\p{Nd}]+(?:[ '’-][\p{L}\p{Nd}]+)*)\?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Question();

    /// <summary>In front of the offer stands nothing, or something that is said to its end; between the two at most "so" or "In Harbor,".</summary>
    [GeneratedRegex(@"(?:^|[.!;] )(?:so,? |and |now,? )?(?:in (?<project>[\p{L}\p{Nd}' -]+), )?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FrontEnds();

    /// <summary>The front begins with a condition or a time, though a full stop ends it: "Once the tests pass."</summary>
    [GeneratedRegex(@"(?:^|[.!;,] )(?:and |but |so |only )?(?:if|unless|once|when|whenever|until|till|after|before|while|as soon as|provided|assuming|in case)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Conditional();

    /// <summary>A no, a choice or a second thing to do, which one yes does not settle; or a time or a condition: said to go out then, it would go out now.</summary>
    [GeneratedRegex(@"\b(?:no|not|never|nothing|or|either|instead|and|then|first|next|if|unless|once|when|whenever|until|till|after|afterwards|before|while|provided|assuming|in case|soon|later"
        + @"|today|tonight|tomorrow|(?:mon|tues|wednes|thurs|fri|satur|sun)days?|mornings?|afternoons?|evenings?|nights?|noon|midnight|weekends?|weeks?|months?|hours?|minutes?"
        + @"|(?:in|at|by) (?:a|an|\d+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|half|quarter))\b|n['’]t\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unsettled();

    /// <summary>
    /// A message that holds no more than which of the things said before is meant: "do that". The user has heard them, and the chat has not. A job for a GitHub issue neither: it goes out in the
    /// user's name, and is always read back (#535).
    /// </summary>
    [GeneratedRegex(@"\b(?:this|that|these|those|so|same|other|others|another|one|ones|former|latter|second|third|last|do it|gh)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaysOnlyWhich();

    /// <summary>Words that mean somebody else once the chat reads them: "keep your changes" are the user's as Raven says it.</summary>
    [GeneratedRegex(@"\b(?:you|your|yours|yourself|I|me|my|mine|myself|we|us|our|ours|its|itself|he|him|his|she|her|hers|they|their|theirs)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OfSomebody();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex PlainWord();
}
