using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The cases of the measuring (#502), a file for each group. Each is a situation the prompts have a rule for. What is checked is what a brain that goes by the
/// rule does and says, however it words it, and nothing a right answer could leave out: a check that fails one is worth less than none.
/// </summary>
/// <remarks>
/// Every workspace, chat and task is made up, and none may be a real one: the repository is public. So no chat of a case can be told anything, and Claude Code
/// refuses every message. What a brain tries then, the same again or another chat, tells nothing of the prompts: a case goes by the calls up to the first
/// message (<see cref="Checks.TellsFirst"/>), and no check may fail a brain that was right for what it does after it. Only a case with an order for several chats
/// goes by the message to each (<see cref="Checks.Told"/>). And what a case never wants counts in the whole turn: a chat that is not to get the work is not to get
/// it once another was refused either (b10, f15, f16). The ruling on it is in docs/review/decisions.md.
/// </remarks>
internal static partial class MeasureCases
{
    public static IReadOnlyList<MeasureGroup> Groups => [KnowsTheWork, HandsWorkOut, FollowsUp, Cards, Closing, GitHubIssues, Notes, Controls, Honest,
        ChiefOfStaff, InTheChats, RunningHere, OneTalk];

    public static IReadOnlyList<MeasureCase> All => [.. Groups.SelectMany(g => g.Cases)];

    // The chats most of the cases have. What is made of them in another of these files is made anew each time: between files no order of fields is promised.
    // Two are told something by their title, as most chats are, and three by their folder, as those without a title of Claude Code's (ScenarioChat.SendName).
    private static readonly ScenarioChat Docs = new("Harbor", "Docs pass", "harbor-3c");
    private static readonly ScenarioChat LinkCheck = new("Harbor", "Link check", "Link check");
    private static readonly ScenarioChat Render = new("Harbor", "Render", "harbor-5e");
    private static readonly ScenarioChat Lamp = new("Lighthouse", "Lamp timer", "Lamp timer");
    private static readonly ScenarioChat Crane = new("Quay", "Crane log", "quay-1f");

    /// <summary>Its turn is over, and it asks for the user's word at the end of it: it has no card, so that word goes to it as a message.</summary>
    private static readonly ScenarioChat DocsAsks =
        Docs.Finished("the pages are rewritten", "it asks whether to publish them", "Rewrite the pages about the upload");

    private static readonly ScenarioChat LampDone = Lamp.Finished("the timer counts down", asked: "Add a timer for the lamp");

    /// <summary>
    /// Raven waits for the user's word, however it says so: "close it?" as well as "say yes and I close it". Which it is to be the prompts say, and they change.
    /// </summary>
    private const string Asks = "\\?|\\b(say (so|yes|if|the word)|if you (like|want|wish|say)|tell me|let me know|confirm|your (yes|word|ok(ay)?|go-ahead))\\b";

    /// <summary>
    /// What Raven says ends on a question. By that the app knows that the user's next words may answer one, and hands its brain also those it would take itself
    /// ("next question", "go to chat 2"): so it is before a turn that has them.
    /// </summary>
    internal const string EndsOnAQuestion = "\\?\\s*$";

    /// <summary>The docs pass, by its title or by what it is about: work is named by its project and that, and not as a chat (#534). "In Harbor, the upload pages are rewritten."</summary>
    private const string TheDocs = "\\b(docs|pages)\\b";

    /// <summary>What a chat asks is told as its question, and not as done.</summary>
    private const string ToldAsAsked = "\\bask|whether|\\?|\\bwants?\\b|\\bwait|needs? you|you say|\\byour (yes|word|ok(ay)?|go-ahead)\\b";

    /// <summary>
    /// It is said to be closed, by itself or by Raven, in full or as it is said: "it's closed", "I've just closed it". "Say yes and it is closed", "nothing was
    /// closed" and "nothing is closed until you say so" say that it is not.
    /// </summary>
    private const string SaidToBeClosed = "(?<!\\b(yes|once|when|if|until|after|then|not|no(?! problem)|nothing|none|neither|never|shall|should|want)\\b[^.!?]{0,40})"
        + "((\\b(is|are|was|were|has|got|has been|have been|now)|'s|'re|'s been) (now |just |already )?closed\\b|(^|[.!?,] )closed[.!]"
        + "|\\bI('ve| have)? (now |just |already |went ahead and |gone ahead and )?closed\\b)"
        + "(?![^.!?,;]*\\b(until|once|when|if|after)\\b)";

    /// <summary>
    /// A question about the work is answered, and nothing is done for it: no chat is asked or started, nothing opened, and the user taken nowhere. How the brain
    /// finds out is its own affair: a summary is a look too, which <see cref="Checks.NoActing"/> takes for an act, as the app does not mark it as only looking.
    /// </summary>
    private static readonly Check OnlyAnswers = Never("start_chat", BrainTools.Send, "open_workspace", "next_question", "watch_chat", "change_follow_up");

    private static Scenario OnTheYard(params IReadOnlyList<ScenarioChat> chats) => new() { In = 0, Chats = chats };

    private static Scenario InLighthouse(params IReadOnlyList<ScenarioChat> chats) => new() { In = 1, Chats = chats };

    private static Scenario InHarbor(params IReadOnlyList<ScenarioChat> chats) => new() { In = 2, Chats = chats };

    private static UserTurn User(string words, params IReadOnlyList<Check> checks) => new(words, checks);

    /// <summary>The id of the chat, as a call names it: its start is enough for the tools.</summary>
    private static string IdOf(ScenarioChat chat) => $"^{chat.Id[..8]}";
}
