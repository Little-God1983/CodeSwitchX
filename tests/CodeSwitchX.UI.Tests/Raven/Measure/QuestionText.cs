using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What the panel goes by as it asks a brain something, as it is then.</summary>
/// <param name="Windows">The windows on the Yard.</param>
/// <param name="Entries">What the chat ledger has of the chats' last turns, one a chat.</param>
/// <param name="Followed">What Raven follows for the user; for a report without the one that is reported (#503).</param>
/// <param name="Cards">What chats are stopped on, held for the user in Raven's panel (<see cref="ChatAsks.Open"/>).</param>
internal sealed record Known(IReadOnlyList<YardWorkspace> Windows, IReadOnlyList<YardChat> Chats, IReadOnlyList<ChatLedgerEntry> Entries,
    IReadOnlyList<Missions.FollowedLine> Followed, IReadOnlyList<ChatAsk> Cards, IRavenNotes Notes, DateTimeOffset Now)
{
    /// <summary>The record of the days (#536), today's lines of which a conversation that begins has in front: a case's always does.</summary>
    public IReadOnlyList<DayLine> Days { get; init; } = [];

    /// <summary>The reports (#537), of which it has the last seven days in front.</summary>
    public IReadOnlyList<DayReport> Reports { get; init; } = [];

    /// <summary>What Raven has just reminded the user of (#538), by the chats' titles.</summary>
    public IReadOnlyList<string> Reminded { get; init; } = [];
}

/// <summary>
/// The text a brain is asked with (#502), composed as the panel does it: its own way there is the panel's private code, which has a window, a voice and a clock
/// around it. What is worded elsewhere is taken from there; the rest is written again, and <c>RavenPanelViewModelTests.Measure.cs</c> holds the whole of it to
/// what the panel gives its brain for the same state.
/// </summary>
/// <remarks>
/// For ten minutes the panel also tells the brain that the user was given the news of a turn that ended: no case has a turn like that
/// (<see cref="MeasureCasesTests"/>), and the text is the panel's all the same. Nor is a case's card read out yet, which the panel would tell too: the brain
/// then has to find by itself which one the words are for.
/// </remarks>
internal static class QuestionText
{
    /// <param name="onScreen">The number of the project the user has on screen; 0 for the Yard.</param>
    /// <param name="card">As <see cref="UserTurn.Card"/>.</param>
    public static string Of(Known known, int onScreen, string words, CardTurn? card = null)
    {
        if (card is null)
        {
            return InFront(known, onScreen, NamedIn(known, words)) + Reminder(known) + words;
        }

        var order = new MessageOrder(known.Chats.Single(c => c.Title == card.Chat), card.Message, []);
        var onCard = new OrderCard(1, [order], known.Now);
        var open = card.Stands == CardStands.SaidYesTo ? "" : RavenPanelViewModel.OpenCards([onCard]);
        var before = card.Stands switch
        {
            CardStands.JustRead => RavenPanelViewModel.GoesOnFrom(onCard),
            CardStands.SaidYesTo => RavenPanelViewModel.HandsOver([new Delivery(order, order.Chat, SendTo: order.Chat.SendName)], [], ""),
            _ => "",
        };
        return InFront(known, onScreen, NamedIn(known, words), open) + before + words;
    }

    /// <summary>The news the user was given, for which a case has the reminder alone.</summary>
    private static string Reminder(Known known) => known.Reminded.Count == 0 ? ""
        : "[News the user was given since their last question: " + ReminderWords.Fact([.. known.Reminded.Select(t => known.Chats.Single(c => c.Title == t))
            .Select(c => new WaitingThing(c.Id, known.Now, c.WorkspaceId, c.Workspace, c.Title, WaitingFor.Answer))]) + ".]\n";

    /// <param name="onScreen">As for a question.</param>
    public static string Of(Known known, int onScreen, ReportTurn report)
    {
        var about = known.Chats.Single(c => c.Title == report.Chat);
        var ended = known.Entries.Single(e => e.SessionId == about.Id);
        var mission = new Missions.Mission(report.Task is null ? null : "the send", about.Id, about.WorkspaceId, about.Title, about.Workspace,
            LinesOf(report.Said, report.Answers), report.Task, ended.At, report.Step, Aloud: true, WasWorking: false) { Restored = report.Restored, Taken = report.Taken };
        return InFront(known, onScreen, null) + Missions.Report(mission, ended, known.Now);
    }

    /// <summary>What the user said, each line with what Raven had asked right before it: a case has the two side by side (<see cref="ReportTurn.Answers"/>).</summary>
    public static IReadOnlyList<UserLine> LinesOf(IReadOnlyList<string> said, IReadOnlyList<string?> answers) =>
        [.. said.Select((line, at) => new UserLine(line, answers.ElementAtOrDefault(at)))];

    /// <summary>The project the words name, the last of several: what the talk is about, for the panel too.</summary>
    private static Guid? NamedIn(Known known, string words) =>
        known.Windows.Select(w => (w.Id, At: words.LastIndexOf(w.Name, StringComparison.OrdinalIgnoreCase))).Where(w => w.At >= 0).OrderByDescending(w => w.At)
            .Select(w => (Guid?)w.Id).FirstOrDefault();

    /// <summary>The notes, the briefing, what is followed and what is on screen: in front of a question as of a report.</summary>
    private static string InFront(Known known, int onScreen, Guid? talkedAbout, string openCards = "")
    {
        var chatOf = known.Chats.ToDictionary(c => c.Id);
        var windows = known.Windows.Select(w => new Briefing.Window(w.Number, w.Name, w.Id, known.Cards.Count(c => chatOf[c.SessionId].WorkspaceId == w.Id))).ToList();
        var cards = known.Cards.Select(c => new Briefing.Card($"{chatOf[c.SessionId].Workspace}, chat \"{chatOf[c.SessionId].Title}\"", c.SessionId, c.Kind == ChatAskKind.Permission,
            c.Describe())).ToList();
        var shown = known.Windows.FirstOrDefault(w => w.Number == onScreen);
        return NotesOf(known) + ReportWords.LastDays(known.Reports, WorkDay.Of(known.Now, TimeZoneInfo.Local)) + DayWords.Today(known.Days, known.Now, TimeZoneInfo.Local) + Briefing.ForYard(windows, known.Chats, known.Entries, known.Now, talkedAbout, cards) + Missions.Followed(known.Followed, known.Now) + openCards
            + Briefing.OnScreen(known.Chats, shown?.Name, shown?.Id);
    }

    private static string NotesOf(Known known)
    {
        var yard = known.Windows.Select(Noted).ToList();
        var lines = from note in known.Notes.All
                    let about = AboutOf(note)
                    where about.Length > 0
                    select $"({about}) {note.Text.TrimEnd('.')}";
        return string.Join("; ", lines) is { Length: > 0 } notes
            ? $"[Notes the user told you to keep: {TextCut.OneLine(notes).Replace('[', '(').Replace(']', ')')}.]\n"
            : "";

        static NoteWorkspace Noted(YardWorkspace window) => new(window.Id, window.RootPath);
        string AboutOf(RavenNote note) => note.WorkspaceId is null ? "everything"
            : string.Join(" and ", known.Windows.Where(w => note.IsOf(Noted(w), yard)).Select(w => w.Name));
    }
}
