using System.Text.RegularExpressions;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What Raven offered to tell a chat, in its own question: "Shall I tell it to publish the pages?" (#552). The app finds it, and no model: a plain yes to it sends these words to the chat the
/// question named, without the card. In doubt there is none, and the message is read back as ever (<see cref="OrderCard"/>).
/// </summary>
/// <param name="Message">What the chat would be told, as a sentence of its own.</param>
internal sealed partial record SpokenOffer(string Message)
{
    /// <summary>The offer in what Raven asked; null where it holds no message, or one that a yes alone does not settle.</summary>
    /// <param name="asked">The question, with the sentence in front of it (<see cref="UserLine.AskedOf"/>).</param>
    public static SpokenOffer? In(string? asked)
    {
        if (asked is null || asked.Count(c => c == '?') != 1 || Offer().Match(asked) is not { Success: true } offer || AnotherOne().IsMatch(asked[..offer.Index]))
        {
            return null;
        }

        var message = offer.Groups["message"].Value.Trim();
        return message.Length == 0 || NotThisOne().IsMatch(offer.Groups["whom"].Value) || Unsettled().IsMatch(message) ? null
            : new SpokenOffer(char.ToUpperInvariant(message[0]) + message[1..] + (message[^1] is '.' or '!' ? "" : "."));
    }

    /// <summary>The message is word for word the one that was offered, but for a "Yes," or "Please" in front of it.</summary>
    public bool Says(string message)
    {
        var words = WordsOf(message);
        return words.Count > 0 && words.SequenceEqual(WordsOf(Message));
    }

    /// <summary>
    /// The one chat that Raven named as it asked: by its title or by what it is about, or by its project where that has no other. Null with any doubt, as where a second chat or project is named.
    /// </summary>
    /// <param name="chats">Every chat of the Yard.</param>
    /// <param name="about">What a chat's work is about; null when that is not known.</param>
    public static YardChat? ChatIn(string asked, IReadOnlyList<YardChat> chats, Func<YardChat, string?> about)
    {
        var words = PlainWordsOf(asked);
        List<Guid> projects = [.. chats.Where(c => Names(c.Workspace)).Select(c => c.WorkspaceId).Distinct()];
        if (projects.Count > 1)
        {
            return null;
        }

        var ofProject = projects.Count == 1 ? projects[0] : (Guid?)null;
        List<YardChat> named = [.. chats.Where(c => IsNamed(c, Briefing.TitleOf(c)) || (about(c) is { } subject && IsNamed(c, subject)))];
        if (ofProject is not null && named.Exists(c => c.WorkspaceId == ofProject))
        {
            // The same title in another project: the one it was said with is meant. Another title there is another chat.
            var titles = named.Where(c => c.WorkspaceId == ofProject).Select(Briefing.TitleOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            named.RemoveAll(c => c.WorkspaceId != ofProject && titles.Contains(Briefing.TitleOf(c)));
        }

        return named switch
        {
            [var one] => ofProject is null || one.WorkspaceId == ofProject ? one : null,
            [] when ofProject is not null => chats.Where(c => c.WorkspaceId == ofProject).ToList() is [var only] ? only : null,
            _ => null,
        };

        // One word, as "test", is said of many things: it is a name only beside its project.
        bool IsNamed(YardChat chat, string name) => Names(name) && (PlainWordsOf(name).Count > 1 || chat.WorkspaceId == ofProject);

        bool Names(string name)
        {
            var its = PlainWordsOf(name);
            return its.Count > 0 && Enumerable.Range(0, Math.Max(0, words.Count - its.Count + 1)).Any(at => words.Skip(at).Take(its.Count).SequenceEqual(its));
        }
    }

    /// <summary>The words as they are written, but for case and what stands at their ends: a sign within one ("*.log") makes it another word.</summary>
    private static List<string> WordsOf(string text)
    {
        List<string> words = [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', '!', ';', ':', '"', '“', '”').ToLowerInvariant()).Where(w => w.Length > 0)];
        return [.. words.SkipWhile(w => w is "yes" or "please")];
    }

    /// <summary>Letters and digits alone, for a name: "the docs-pass", "Docs pass".</summary>
    private static List<string> PlainWordsOf(string text) => [.. PlainWord().Matches(text).Select(m => m.Value.ToLowerInvariant())];

    /// <summary>The question to its end; what stands between "tell" and "to" is whom.</summary>
    [GeneratedRegex(@"\b(?:(?:shall|should) I|want me to) (?:(?:tell|ask) (?<whom>[^?.!;:""“”]{1,80}?) to|have (?<whom>it|them)) (?<message>[^?""“”]+)\?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Offer();

    /// <summary>In front of the offer: it is one of two, and a yes could be to the other.</summary>
    [GeneratedRegex(@"\b(?:or|(?:shall|should) I|want me to)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnotherOne();

    /// <summary>"Tell it not to …" says the opposite, "ask it why it failed to …" asks something else.</summary>
    [GeneratedRegex(@"\b(?:not|never|whether|if|why|what|which|who|how|when|where|that|or)\b|n['’]t\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotThisOne();

    /// <summary>A choice, which a yes does not make, or a time or a condition: said to go out once something else is done, it would go out now.</summary>
    [GeneratedRegex(@"\b(?:or|if|unless|once|when|whenever|until|till|after|afterwards|before|while|as soon as|later)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unsettled();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex PlainWord();
}
