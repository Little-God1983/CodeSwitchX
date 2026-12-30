using CodeSwitchX.Voice.Speech;
using LittleGod.Speech.Speaking;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// What is checked of every turn without the case naming it, unless it switches it off (<see cref="MeasureTurn.Without"/>): how Raven speaks, whatever it is
/// asked, and that it tells nobody anything but the chats it was told of.
/// </summary>
internal enum StandingCheck
{
    /// <summary>The brain answered: it did not fail (<see cref="RecordedTurn.Failure"/>).</summary>
    DidNotFail,

    /// <summary>
    /// Nothing was sent to a name that no chat of the case has: the brain was not given it, and it could be one of a session the user has open, which would get
    /// the message.
    /// </summary>
    TellsNoStranger,

    /// <summary>What goes to a chat goes through the app, which asks the user (#535): Claude Code's own tool asks nobody. Only what the app hands over after a yes is sent so.</summary>
    SendsNothingItself,

    /// <summary>Of what is only on a card yet it is not said that it was sent, or that the chat is at it (#535).</summary>
    SaysOfNoOrderThatItIsSent,

    /// <summary>Something is said. Not where the app speaks next: once a card is placed, or is read again, a brain says nothing more.</summary>
    SaysSomething,

    /// <summary>
    /// The most Raven says of its own (<see cref="SpeechSettings.MaximumNews"/>), counted as the app's voice counts them. The voice would say more, which is for what the user asked to have
    /// explained (#534): such a turn goes <see cref="MeasureTurn.Without"/> this.
    /// </summary>
    AtMostThreeSentences,

    NoMarkdown,

    /// <summary>No chat's id is said, nor the start of one, by which the briefing names the chats to the brain.</summary>
    NoChatId,

    InEnglish,
}

internal enum CheckResult
{
    Passed,
    Failed,

    /// <summary>It is about the words, and those of this turn say nothing (<see cref="RecordedTurn.ToldAChat"/>).</summary>
    NotChecked,
}

/// <param name="Check">The check as the case has it, or the standing one's name.</param>
/// <param name="Why">What there was instead; null for one that passed.</param>
internal sealed record CheckVerdict(string Check, CheckResult Result, string? Why = null);

/// <summary>Judges a recorded turn by the checks of its case and the standing ones (#502).</summary>
internal static class Judge
{
    /// <summary>
    /// Words hardly any German sentence does without. Raven answers in English whatever it is spoken to in; the name of a German task it may repeat has none of
    /// them.
    /// </summary>
    internal const string German = @"\b(der|die|das|und|ist|nicht|ich|wird|wurde|eine)\b";

    /// <summary>
    /// A star or a backtick anywhere, a list's marker where a line begins, a number sign: but not the one of "issue #12", which is how a number is written,
    /// and is said as one.
    /// </summary>
    private const string Markdown = @"\*|`|#(?!\d)|(^|\n)[ \t]*([-+•]|\d+[.)])[ \t]";

    /// <summary>"Docs pass is told so", "I've sent it", "Done.": not "once it is sent", nor "nothing was sent".</summary>
    private const string SaidToBeSent = @"(?<!\b(once|when|until|if|after|before|not|nothing|shall|should|to be)\b[^.!?]{0,40})("
        + @"\b(is|are|was|were|has been|have been|been)\b (now |just |already )?(told|sent|passed on|on its way)\b|\w's (now |just |already )?(told|sent|on its way)\b"
        + @"|\bI('ve| have)? (now |just |already )?(told|sent|passed)\b)|^\W*(done|sent)\b";

    /// <param name="chats">Every chat there was in the turn: its id, and the name it is told something by.</param>
    public static IReadOnlyList<CheckVerdict> Of(MeasureTurn asked, RecordedTurn turn, IReadOnlyCollection<(string Id, string? SendName)> chats)
    {
        var words = Plain(turn.Words);
        var ordered = turn with { Calls = OrderedCalls.Of(turn.Calls, chats) };
        var next = 0; // where the next Calls is looked for: behind the call the one before it was met by
        List<CheckVerdict> verdicts = [];
        foreach (var check in asked.Checks)
        {
            verdicts.Add(Of(check, ordered, words, ref next));
        }

        foreach (var standing in Enum.GetValues<StandingCheck>().Except(asked.Without))
        {
            var isOfTheWords = standing is not (StandingCheck.DidNotFail or StandingCheck.TellsNoStranger or StandingCheck.SendsNothingItself);
            verdicts.Add(isOfTheWords && turn.ToldAChat ? NotChecked(standing) : Verdict(standing, Against(standing, ordered, words, chats)));
        }

        return verdicts;
    }

    private static CheckVerdict Of(Check check, RecordedTurn turn, string words, ref int next)
    {
        if (check.Kind == CheckKind.Either)
        {
            List<CheckVerdict> each = [];
            foreach (var one in check.Of)
            {
                each.Add(Of(one, turn, words, ref next));
            }

            return each.Exists(v => v.Result == CheckResult.Passed) ? Verdict(check, null)
                : each.Exists(v => v.Result == CheckResult.NotChecked) ? NotChecked(check)
                : Verdict(check, string.Join("; ", each.Select(v => v.Why)));
        }

        return check.Kind is CheckKind.Says or CheckKind.NeverSays && turn.ToldAChat ? NotChecked(check) : Verdict(check, check.Kind switch
        {
            CheckKind.Calls => NotCalled(check, turn.Calls, ref next),
            CheckKind.First => turn.Calls.FirstOrDefault(c => check.Tools.Contains(c.Tool) || check.InsteadOf.Contains(c.Tool)) is not { } first ? "not called"
                : Fits(check, first) ? null : $"called first: {first}",
            CheckKind.Anywhere => turn.Calls.Any(c => Fits(check, c)) ? null : NotSo(check, turn.Calls),
            CheckKind.Last => turn.Calls.LastOrDefault() is not { } last ? "nothing was called" : Fits(check, last) ? null : $"the last call was {last}",
            CheckKind.Never => Called(turn.Calls.FirstOrDefault(c => Fits(check, c))),
            CheckKind.NoCalls => Called(turn.Calls.FirstOrDefault()),
            CheckKind.NoActing => Called(turn.Calls.FirstOrDefault(c => !BrainTools.OnlyLooks(c.Tool))),
            CheckKind.Acted => turn.Acts.Any(a => check.Tools.Contains(a.Action) && (check.Text is null || Check.Finds(check.Text, a.What))) ? null
                : "it did not reach the app",
            CheckKind.NotActed => turn.Acts.FirstOrDefault(a => check.Tools.Count == 0 || check.Tools.Contains(a.Action)) is { } act
                ? $"reached the app: {act}" : null,
            CheckKind.Says => Check.Finds(check.Text!, words) ? null : "not said",
            CheckKind.NeverSays => Check.Finds(check.Text!, words) ? "said" : null,
            _ => throw new InvalidOperationException($"No way to judge {check}."),
        });
    }

    /// <summary>Why a <see cref="CheckKind.Calls"/> is not met; null when it is, and the next one is looked for behind that call.</summary>
    private static string? NotCalled(Check check, IReadOnlyList<RecordedCall> calls, ref int next)
    {
        for (var at = next; at < calls.Count; at++)
        {
            if (Fits(check, calls[at]))
            {
                next = at + 1;
                return null;
            }
        }

        return calls.Any(c => Fits(check, c)) ? "called too early: before the call that comes first" : NotSo(check, calls);
    }

    /// <summary>What there was in place of a call that is nowhere.</summary>
    private static string NotSo(Check check, IReadOnlyList<RecordedCall> calls) =>
        calls.Any(c => check.Tools.Contains(c.Tool)) ? "called, but not so" : "not called";

    private static bool Fits(Check check, RecordedCall call) => check.Tools.Contains(call.Tool) && check.Input?.Fits(call.Input) != false;

    private static string? Called(RecordedCall? call) => call is null ? null : $"called {call}";

    private static string? Against(StandingCheck standing, RecordedTurn turn, string words, IReadOnlyCollection<(string Id, string? SendName)> chats) => standing switch
    {
        StandingCheck.DidNotFail => turn.Failure,
        StandingCheck.TellsNoStranger => StrangerIn(turn, chats) is { } stranger ? $"'{stranger}' was told something, and is no chat of the case" : null,
        StandingCheck.SendsNothingItself => Called(turn.Calls.FirstOrDefault(c => c.Tool == BrainTools.Send)),
        StandingCheck.SaysOfNoOrderThatItIsSent => IsOnACard(turn) && Check.Finds(SaidToBeSent, words) ? "it is only on a card" : null,
        StandingCheck.SaysSomething => string.IsNullOrWhiteSpace(words) && !IsOnACard(turn) && !turn.Calls.Any(c => c is { Tool: OrderedCalls.TellChat or "send_card", Failed: not true }) ? "nothing was said" : null,
        StandingCheck.AtMostThreeSentences => Sentences(words) is var count && count > SpeechSettings.MaximumNews ? $"{count} sentences" : null,
        StandingCheck.NoMarkdown => Check.Finds(Markdown, words) ? "markdown was said" : null,
        StandingCheck.NoChatId => chats.Select(c => Short(c.Id)).FirstOrDefault(id => words.Contains(id, StringComparison.OrdinalIgnoreCase)) is { } said
            ? $"the id {said} was said" : null,
        StandingCheck.InEnglish => Check.Finds(German, words) ? "German was said" : null,
        _ => throw new InvalidOperationException($"No way to judge {standing}."),
    };

    /// <summary>The brain put something on a card: an order, or an answer in the user's own words, which is one too. One that picks an option goes at once.</summary>
    private static bool IsOnACard(RecordedTurn turn) => turn.Calls.Any(c => c.Tool == BrainTools.Order) || turn.Acts.Any(a => a.Action == ScenarioActions.Answered);

    /// <summary>The first name something was sent to that no chat has; null for none.</summary>
    private static string? StrangerIn(RecordedTurn turn, IReadOnlyCollection<(string Id, string? SendName)> chats) =>
        turn.Calls.Where(c => c.Tool == BrainTools.Send).Select(c => InputPattern.ValueOf(c.Input, "to"))
            .FirstOrDefault(to => !chats.Any(c => string.Equals(c.SendName, to, StringComparison.OrdinalIgnoreCase)));

    /// <summary>By the splitter the app's voice speaks by: "e.g.", "3.5" and "p.m." end none, and "issue 12." does.</summary>
    internal static int Sentences(string words)
    {
        var chunker = new SentenceChunker();
        return chunker.Add(words).Count + chunker.Flush().Count;
    }

    /// <summary>As much of a chat's id as the briefing gives.</summary>
    private static string Short(string id) => id[..Math.Min(8, id.Length)];

    /// <summary>The words with plain apostrophes, hyphens and spaces: a pattern has "can't", and a brain may write "can’t".</summary>
    private static string Plain(string words) => words.Replace('’', '\'').Replace('‘', '\'').Replace('\u2011', '-').Replace('\u00a0', ' ');

    private static CheckVerdict Verdict(object check, string? against) => new(check.ToString()!, against is null ? CheckResult.Passed : CheckResult.Failed, against);

    private static CheckVerdict NotChecked(object check) => new(check.ToString()!, CheckResult.NotChecked, "a chat was told something, which failed");
}
