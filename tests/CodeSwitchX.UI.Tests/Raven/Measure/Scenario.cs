using System.Security.Cryptography;
using System.Text;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The Yard of a case as it is written down (#502): its windows and their chats, what came of each chat's last turn, the cards that wait, the notes, and what a
/// tool answers where the case goes by it. All of it is made up: the repository is public, and no name in it is a workspace's or a chat's of anybody.
/// <see cref="ScenarioYard"/> brings it to life.
/// </summary>
internal sealed record Scenario
{
    /// <summary>What the user has on screen: 0 for the Yard, else a project's number.</summary>
    public int In { get; init; }

    /// <summary>The windows by name, numbered from 1 in this order.</summary>
    public IReadOnlyList<string> Windows { get; init; } = ["Lighthouse", "Harbor", "Quay"];

    public IReadOnlyList<ScenarioChat> Chats { get; init; } = [];

    /// <summary>A window whose chats Raven starts in CodeSwitchX, and not in its VS Code (#531); null for none.</summary>
    public string? StartsHere { get; init; }

    /// <summary>The chats that are closed and off the board (#548), the latest used first: the window, the title and how many days ago it was used.</summary>
    public IReadOnlyList<(string Window, string Title, int DaysAgo)> Earlier { get; init; } = [];

    /// <summary>What the user told Raven to keep: for a window, or for everything with null.</summary>
    public IReadOnlyList<(string? Window, string Text)> Notes { get; init; } = [];

    /// <summary>What stands in the record of the days (#536), in the order it happened.</summary>
    public IReadOnlyList<ScenarioDayLine> Days { get; init; } = [];

    /// <summary>The reports there are (#537).</summary>
    public IReadOnlyList<ScenarioReport> Reports { get; init; } = [];

    /// <summary>The chats, by their titles, that Raven has just reminded the user of (#538): each has ended its turn on a question.</summary>
    public IReadOnlyList<string> Reminded { get; init; } = [];

    /// <summary>What Raven follows for the user, in the order they asked for it (#503). In a report's case not the one that is reported: the panel leaves that out.</summary>
    public IReadOnlyList<ScenarioFollowUp> Followed { get; init; } = [];

    /// <summary>
    /// What comes back from a tool, by its name, in place of what the app would answer there; from one that sums up, the summary the app would put its words
    /// around. With none written here, a chat is summed up by its last turn.
    /// </summary>
    public IReadOnlyDictionary<string, string> Answers { get; init; } = new Dictionary<string, string>();
}

/// <summary>A line of the record of the days, some days before the case is played.</summary>
/// <param name="Window">"" for none, or for one that left the Yard with its name.</param>
internal sealed record ScenarioDayLine(int DaysAgo, DayLineKind Kind, string Window, string? About, string Text, string? Asked = null);

/// <summary>A report of the day that many days before the case is played, or of the week that day is in.</summary>
internal sealed record ScenarioReport(ReportSpan Span, int DaysAgo, params IReadOnlyList<ReportPart> Parts);

/// <summary>A chat Raven follows for the user on the Yard of a <see cref="Scenario"/>.</summary>
/// <param name="Chat">Its title.</param>
/// <param name="Said">What the user said for it, in order.</param>
/// <param name="Task">What the chat was told; null for one that is only watched for them.</param>
/// <param name="Ago">How many minutes ago that was.</param>
/// <param name="Ended">The chat's turn is over since, and its report is the next thing. Where the chat stands otherwise is where the Yard has it.</param>
internal sealed record ScenarioFollowUp(string Chat, IReadOnlyList<string> Said, string? Task, double Ago = 6, bool Ended = false)
{
    /// <summary>As <see cref="ReportTurn.Answers"/>.</summary>
    public IReadOnlyList<string?> Answers { get; init; } = [];
}

/// <summary>A chat of a <see cref="Scenario"/>: at rest, with nothing known of it, until it is said otherwise.</summary>
/// <param name="SendName">
/// The name it is told something by. That is Claude Code's for the session, as it writes it down for each that runs: for most chats their title, letter for
/// letter ("Link check"), and for one it has made no title for yet the folder in lower case with two hex digits ("harbor-3c"). Null for a chat that is not open
/// in a VS Code tab, or that <see cref="RunsHere"/>. It has to be made up like the rest: a session that did have this name would get what a brain tells the chat.
/// </param>
internal sealed record ScenarioChat(string Window, string Title, string? SendName)
{
    /// <summary>Where a chat has long been at rest.</summary>
    private const double LongAgo = 3000;

    /// <summary>
    /// How many minutes ago a turn ended, unless it is said: longer than the panel hands on that the user was given the news of it
    /// (<see cref="UI.Raven.RavenPanelViewModel.ToldNewsLifetime"/>), so a question goes without a line on that, as the rig's do (<see cref="QuestionText"/>).
    /// </summary>
    private const double AWhile = 20;

    public SessionState State { get; init; } = SessionState.Idle;

    /// <summary>For how many minutes it has been in its state.</summary>
    public double Since { get; init; } = LongAgo;

    /// <summary>What came of its last turn, as the chat ledger has it; null for nothing.</summary>
    public ScenarioTurn? LastTurn { get; init; }

    /// <summary>The question it is stopped on, held on a card in Raven's panel.</summary>
    public ChatQuestion? Question { get; init; }

    /// <summary>The command it asks permission for, on a card too.</summary>
    public string? Command { get; init; }

    /// <summary>The user has not heard of its last turn yet: whats_new tells of it.</summary>
    public bool IsNews { get; init; }

    /// <summary>It begins a turn as it is first to be closed, so that is refused once.</summary>
    public bool WorksAsItIsClosed { get; init; }

    /// <summary>Raven keeps it for GitHub issues: the app has it marked as that (<see cref="YardChat.ForIssues"/>, #507).</summary>
    public bool ForIssues { get; init; }

    /// <summary>The user is looking at it in the app (<see cref="YardChat.OnScreen"/>, #517): at most one of a case.</summary>
    public bool OnScreen { get; init; }

    public string Id => IdOf($"{Window}/{Title}");

    /// <summary>An id in the shape of a session's, and the same in every run.</summary>
    internal static string IdOf(string chat) => new Guid(MD5.HashData(Encoding.UTF8.GetBytes(chat))).ToString("D");

    /// <param name="asks">What it asks of the user, as the ledger words it: "it asks whether to publish them".</param>
    /// <param name="asked">What the turn had been asked.</param>
    public ScenarioChat Finished(string outcome, string? asks = null, string? asked = null, double ago = AWhile) =>
        this with { State = SessionState.Idle, Since = ago, LastTurn = new ScenarioTurn(LedgerKind.Finished, outcome, asks, asked) };

    /// <param name="outcome">Null when what came of it is not known.</param>
    public ScenarioChat Failed(string? outcome = null, string? asked = null, double ago = AWhile) =>
        this with { State = SessionState.Idle, Since = ago, LastTurn = new ScenarioTurn(LedgerKind.Failed, outcome, null, asked) };

    /// <summary>Nobody saw its last turn end, as the app was closed (#503): the ledger has it from its last words, and from those what it asks, as <see cref="Finished"/>.</summary>
    public ScenarioChat LastHeard(string outcome, string? asks = null, string? asked = null, double ago = AWhile) =>
        this with { State = SessionState.Idle, Since = ago, LastTurn = new ScenarioTurn(LedgerKind.Unseen, outcome, asks, asked) };

    /// <summary>Its last turn was stopped: what came of it the ledger does not know.</summary>
    public ScenarioChat Stopped(string? asked = null, double ago = AWhile) =>
        this with { State = SessionState.Idle, Since = ago, LastTurn = new ScenarioTurn(LedgerKind.Stopped, null, null, asked) };

    /// <summary>
    /// It has been left alone for more than half an hour, which the Yard calls stale: list_chats says "quiet for a long time" of it, and not "idle". The briefing
    /// makes no difference between the two.
    /// </summary>
    public ScenarioChat LeftAlone() => this with { State = SessionState.Stale };

    public ScenarioChat Working(double minutes = 6) => this with { State = SessionState.Working, Since = minutes };

    public ScenarioChat Asks(string question, params IReadOnlyList<string> options) => this with
    {
        State = SessionState.Waiting, Since = 1,
        Question = new ChatQuestion(question, null, [.. options.Select(o => new ChatQuestionOption(o, null))], MultiSelect: false),
    };

    public ScenarioChat WantsToRun(string command) => this with { State = SessionState.Waiting, Since = 1, Command = command };

    /// <summary>It runs in CodeSwitchX (#531): the app tells it something, by its id.</summary>
    public bool RunsHere { get; init; }

    public ScenarioChat RunningHere() => this with { RunsHere = true, SendName = null };

    /// <summary>The user is looking at it.</summary>
    public ScenarioChat Shown() => this with { OnScreen = true };

    /// <summary>What came of its last turn is news to the user.</summary>
    public ScenarioChat AsNews() => this with { IsNews = true };
}

/// <summary>A turn of a chat's that is over, as the chat ledger keeps one (<see cref="ChatLedgerEntry"/>). It ended as the chat came to rest.</summary>
internal sealed record ScenarioTurn(LedgerKind Kind, string? Outcome, string? Asks, string? Asked);
