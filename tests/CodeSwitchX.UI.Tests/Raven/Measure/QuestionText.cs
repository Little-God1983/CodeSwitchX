using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What the panel goes by as it asks a brain something, as it is then.</summary>
/// <param name="Windows">The windows on the Yard.</param>
/// <param name="Entries">What the chat ledger has of the chats' last turns, one a chat.</param>
/// <param name="Followed">What Raven follows for the user, as the brain that is asked is told of it; for a report without the one that is reported (#503).</param>
/// <param name="Cards">What chats are stopped on, held for the user in Raven's panel (<see cref="ChatAsks.Open"/>).</param>
internal sealed record Known(IReadOnlyList<YardWorkspace> Windows, IReadOnlyList<YardChat> Chats, IReadOnlyList<ChatLedgerEntry> Entries,
    IReadOnlyList<Missions.FollowedLine> Followed, IReadOnlyList<ChatAsk> Cards, IRavenNotes Notes, DateTimeOffset Now);

/// <summary>
/// The text a brain is asked with (#502), composed as the panel does it: its own way there is the panel's private code, which has a window, a voice and a clock
/// around it. What is worded elsewhere is taken from there; the rest is written again, and <c>RavenPanelViewModelTests.Measure.cs</c> holds the whole of it to
/// what the panel gives its brain for the same state.
/// </summary>
/// <remarks>
/// Of the news the panel hands on with a question, only the cards are in it. For ten minutes it also tells a window's brain that the user was given the news of a
/// turn that ended there: no case has a turn like that (<see cref="MeasureCasesTests"/>), and the text is the panel's all the same.
/// </remarks>
internal static class QuestionText
{
    /// <param name="chat">The number of the Raven chat the user says it in.</param>
    /// <param name="newCards">The cards that chat's brain was not told of yet: each goes with one question.</param>
    public static string Of(Known known, int chat, string words, IReadOnlyList<ChatAsk> newCards) =>
        InFront(known, chat) + CardsOf(known, WindowOf(known, chat), newCards) + WhereTheUserIs(known, WindowOf(known, chat)) + words;

    /// <param name="chat">The number of the Raven chat the task was handed out in, whose brain is told what came of it.</param>
    public static string Of(Known known, int chat, ReportTurn report, IConductorBrain brain)
    {
        var about = known.Chats.Single(c => c.Title == report.Chat);
        var ended = known.Entries.Single(e => e.SessionId == about.Id);
        var raven = WindowOf(known, chat) is { } window ? RavenChat.Of(window.Id, window.Number, window.Name) : RavenChat.Yard();
        var mission = new Missions.Mission(report.Task is null ? null : "the send", about.Id, about.WorkspaceId, about.Title, about.Workspace, brain, raven,
            LinesOf(report.Said, report.Answers), report.Task, ended.At, report.Step, Aloud: true, WasWorking: false) { Restored = report.Restored };
        return InFront(known, chat) + Missions.Report(mission, ended, known.Now);
    }

    /// <summary>What the user said, each line with what Raven had asked right before it: a case has the two side by side (<see cref="ReportTurn.Answers"/>).</summary>
    public static IReadOnlyList<UserLine> LinesOf(IReadOnlyList<string> said, IReadOnlyList<string?> answers) =>
        [.. said.Select((line, at) => new UserLine(line, answers.ElementAtOrDefault(at)))];

    /// <summary>The window of the Raven chat with the number; null for chat 0, the Yard.</summary>
    private static YardWorkspace? WindowOf(Known known, int chat) => chat == 0 ? null : known.Windows.Single(w => w.Number == chat);

    /// <summary>The notes, then the briefing, then what is followed: in front of a question as of a report.</summary>
    private static string InFront(Known known, int chat)
    {
        var windowOf = known.Chats.ToDictionary(c => c.Id, c => c.WorkspaceId);
        var windows = known.Windows.Select(w => new Briefing.Window(w.Number, w.Name, w.Id, known.Cards.Count(c => windowOf[c.SessionId] == w.Id))).ToList();
        return NotesFor(known, WindowOf(known, chat)) + (chat == 0
            ? Briefing.ForYard(windows, known.Chats, known.Entries, known.Now)
            : Briefing.ForWindow(windows.Single(w => w.Number == chat), windows, known.Chats, known.Entries, known.Now)) + Missions.Followed(known.Followed, known.Now);
    }

    private static string NotesFor(Known known, YardWorkspace? window)
    {
        var yard = known.Windows.Select(Noted).ToList();
        var lines = from note in window is null ? known.Notes.All : known.Notes.For(Noted(window), yard)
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

    /// <summary>What the cards of the window ask. Chat 0 is told of none: it knows from the briefing how many wait, and where.</summary>
    private static string CardsOf(Known known, YardWorkspace? window, IReadOnlyList<ChatAsk> cards)
    {
        var facts = from card in cards
                    let its = known.Chats.Single(c => c.Id == card.SessionId)
                    where its.WorkspaceId == window?.Id
                    select RavenPanelViewModel.QuestionFact(new ChatAskCard(card) { Said = $"{its.Workspace}, chat \"{its.Title}\"" });
        return string.Join("; ", facts) is { Length: > 0 } told ? $"[Chat news the user was given since their last question: {told}.]\n" : "";
    }

    /// <summary>Chat 0's brain is not told where the user is: it only ever hears what they say there.</summary>
    private static string WhereTheUserIs(Known known, YardWorkspace? window) => window is null ? ""
        : $"[The user is in chat {window.Number}, {window.Name}: \"it\" and \"this\" mean that window unless they name another.{Briefing.OnScreen(known.Chats, window.Id)}]\n";
}
