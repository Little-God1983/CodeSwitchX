using CodeSwitchX.Core;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// How Raven names a piece of work (#534): the project, and in a few words what it is about. It does not say "chat". The longer ago the user was last on it, the more of it is told.
/// </summary>
internal static class WorkNames
{
    /// <summary>So long after the user's last word on it the work needs no name, while the talk is still on it.</summary>
    internal static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);

    /// <summary>Longer ago than this, the user is reminded of what they were at.</summary>
    internal static readonly TimeSpan SameDay = TimeSpan.FromHours(8);

    /// <summary>The most characters of what was asked that a reminder repeats.</summary>
    private const int MostAsked = 120;

    /// <param name="subject">What the work is about, as the ledger's teller has it (<see cref="ChatLedgerEntry.Subject"/>); null when nothing is known, and the title stands in.</param>
    /// <param name="lastOn">When the user last said something of it, to it or to Raven; null when that is not known.</param>
    /// <param name="inMind">The talk is still on it: nothing else was spoken of since.</param>
    /// <param name="asked">What it was asked last; null when that is not known, or there is no room to say it.</param>
    /// <param name="askedAt">When that was, and where the clock stands; null when it is not known.</param>
    public static WorkName Of(string project, string? subject, string title, DateTimeOffset? lastOn, DateTimeOffset now, bool inMind, string? asked,
        (DateTimeOffset At, TimeZoneInfo Zone)? askedAt = null)
    {
        var about = InSentence(subject is { Length: > 0 } ? subject : Briefing.TitleOf(title));
        if (about.Length == 0)
        {
            about = "some work";
        }

        var name = project.Length > 0 ? $"In {InSentence(project)}, {about}" : char.ToUpperInvariant(about[0]) + about[1..];
        if (lastOn is not { } last)
        {
            return new WorkName("", name);
        }

        if (inMind && now - last < Fresh)
        {
            return new WorkName("", null);
        }

        if (now - last <= SameDay)
        {
            return new WorkName("", name);
        }

        var reminder = $"{(project.Length > 0 ? $"In {InSentence(project)}, you" : "You")} were working on {about}. ";
        if (asked is not { Length: > 0 })
        {
            return new WorkName(reminder, null);
        }

        var repeated = InSentence(TextCut.CutAtWord(TextCut.OneLine(asked), MostAsked));
        var when = askedAt is { } known ? $"{WorkDay.When(known.At, now, known.Zone)} you" : "You";
        return new WorkName($"{reminder}{when} had asked: {repeated}{(repeated.EndsWith('…') ? "" : ".")} ", null);
    }

    /// <summary>The work of a news line by its name, with nothing known of when the user was on it.</summary>
    public static WorkName Of(ChatNewsLine line) => Of(line.Workspace, null, line.Title, null, default, false, null);

    /// <summary>"In Harbor, Docs pass": the work of a chat, in what a tool answers.</summary>
    public static string Of(YardChat chat) => In(chat.Workspace, Briefing.TitleOf(chat));

    /// <summary>The same for a chat that is known by its title alone.</summary>
    public static string In(string workspace, string title) => $"In {InSentence(workspace)}, {InSentence(title)}";

    /// <summary>
    /// A name as a part of a sentence that is said: where the voice would take a sentence in it to end ("Why does it jump? Please fix it.") there is a comma,
    /// and at the name's own end nothing.
    /// </summary>
    internal static string InSentence(string name)
    {
        for (var before = ""; name != before;)
        {
            (before, name) = (name, SentenceEnd.Replace(name, "$1,").TrimEnd(',')); // again: of "(now!)?" and "Stop!," the first round leaves an end
        }

        return name;
    }

    /// <summary>The marks that end a sentence where a blank or nothing follows, and the quotes and brackets that close after them.</summary>
    private static readonly System.Text.RegularExpressions.Regex SentenceEnd = new(@"[.!?]+([""'’”)\]]*)(?=\s|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}

/// <summary>A piece of work as a line of Raven's begins with it (<see cref="WorkNames"/>).</summary>
/// <param name="Reminder">What the user was at, in sentences of its own; "" when they need none.</param>
/// <param name="Named">"In Harbor, the lamp that flickers at dusk"; null where "it" says enough.</param>
internal sealed record WorkName(string Reminder, string? Named)
{
    /// <summary>"In Harbor, the lamp wants to run npm test.", "It wants to run npm test."</summary>
    /// <param name="what">What it does, with the end of the sentence.</param>
    /// <param name="agent">The sub-agent of it that does it; null for the work itself.</param>
    public string Does(string what, string? agent = null) => Reminder + (agent, Named) switch
    {
        (null, null) => $"It {what}",
        (null, _) => $"{Named} {what}",
        (_, null) => $"Its {agent} sub-agent {what}",
        _ => $"{Named}: its {agent} sub-agent {what}",
    };

    /// <summary>"In Harbor, the lamp: the tests pass.", "The tests pass."</summary>
    /// <param name="outcome">What came of it, a sentence in lower case.</param>
    public string Came(string outcome) => Named is null ? Reminder + char.ToUpperInvariant(outcome[0]) + outcome[1..] : $"{Reminder}{Named}: {outcome}";
}
