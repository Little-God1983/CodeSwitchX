using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Yard;

/// <summary>
/// What Raven's brain can do on the Yard, through the MCP tools: open, stop and close Claude chats in a workspace's VS Code, change the
/// model and effort chats start with, and move between the Yard and a workspace in the Cab. Names are resolved before
/// these are called (<see cref="WorkspaceMatcher"/>). A request that cannot be done throws <see cref="YardActionException"/>,
/// whose message is written for the brain to repeat.
/// </summary>
public interface IYardActions
{
    /// <summary>The model and effort a chat starts with when none is said for it.</summary>
    ChatDefaults Defaults { get; }

    /// <summary>
    /// Opens a new, empty chat of <paramref name="workspace"/>, shown on its tile: in a tab of its VS Code window, or in CodeSwitchX where the project opens there.
    /// Returns once the chat runs; its first message is sent to it by name (<see cref="VoiceChatView.SendTo"/>), or with <see cref="PlaceOrdersAsync"/>.
    /// </summary>
    /// <param name="folder">The folder the user named for it; null for wherever VS Code starts a chat.</param>
    /// <param name="model">A name the alias table knows, or a full id; null for the default.</param>
    /// <param name="effort">An effort level, or how it is said; null for the default.</param>
    /// <param name="askedIn">
    /// Raven's key (<see cref="YardMcp.RavenChat"/>); null for a caller that is not Raven.
    /// </param>
    Task<VoiceChatView> StartChatAsync(YardWorkspace workspace, YardFolder? folder, string? model, string? effort, string? askedIn, CancellationToken ct);

    /// <summary>
    /// What Raven's brain wants sent (#535): it goes on a card, which the user is read once the brain's turn is over and says yes or no to. Sent at once is what takes no yes: a look-up, and
    /// where the user has turned "Ask before sending" off, what they ordered themselves.
    /// </summary>
    /// <param name="askedIn">As for <see cref="StartChatAsync"/>.</param>
    /// <returns>What the brain is told.</returns>
    Task<string> PlaceOrdersAsync(IReadOnlyList<RavenOrder> orders, string? askedIn, CancellationToken ct);

    /// <summary>Has a card nobody answered read to the user again once the brain's turn is over, or takes it away unsent.</summary>
    /// <param name="card">Its number; null for the only one there is.</param>
    /// <param name="askedIn">As for <see cref="StartChatAsync"/>.</param>
    Task<string> SendCardAsync(int? card, bool drop, string? askedIn, CancellationToken ct);

    /// <summary>
    /// Closes the chat, here or its tab in VS Code, any chat open there, Raven's or not, and takes its row off the tile at once.
    /// Returns once it has ended; it is an earlier chat then (<see cref="IYardDirectory.EarlierChatsAsync"/>).
    /// </summary>
    Task<string> CloseChatAsync(YardChat chat, CancellationToken ct);

    /// <summary>
    /// Goes on with an earlier chat (#548) in CodeSwitchX, wherever its workspace opens, and shows it there. Nothing is sent to it. Returns what Raven says of it.
    /// </summary>
    /// <exception cref="YardActionException">It runs elsewhere, or could not be shown; the message says why.</exception>
    Task<string> ReopenChatAsync(YardWorkspace workspace, EarlierChat chat, CancellationToken ct);

    /// <summary>
    /// Compacts the chat as <c>/compact</c> in its tab would (#226): its tab closes, Claude Code compacts the conversation,
    /// and the tab opens again. Returns once it is done, with what Raven says of it; a long one goes on after a minute, the
    /// answer says so, and what comes of it is written in the chat's window chat in Raven's panel.
    /// </summary>
    /// <param name="keep">What the summary is to keep ("the test plan"); null for a plain compaction.</param>
    Task<string> CompactChatAsync(YardChat chat, string? keep, CancellationToken ct);

    /// <summary>
    /// Compacts the chat as <see cref="CompactChatAsync"/> does, for "Compact now" on the Yard (#386): no brain waits on it, so
    /// it returns only once the compaction is done, however long that takes, and nothing is written in Raven's panel.
    /// </summary>
    /// <exception cref="YardActionException">It was not compacted, or its tab did not come back; the message says why.</exception>
    Task<string> CompactChatNowAsync(YardChat chat, CancellationToken ct);

    /// <summary>Whether the chat is being compacted right now, by either way. Any thread.</summary>
    bool IsCompacting(string chatId);

    /// <summary>
    /// Stops the chat's running turn at its next tool step, keeping the chat. Returns what came of it: stopped, stopping
    /// at its next step (it writes, or is in a long step), or done before the stop came.
    /// </summary>
    Task<string> StopChatAsync(YardChat chat, CancellationToken ct);

    /// <summary>
    /// Notes that the user wants to hear when the chat's turn ends (#489): the brain of the Raven chat <paramref name="askedIn"/> names is told
    /// then what came of it, and tells them. Returns what that brain is told of it now.
    /// </summary>
    /// <param name="askedIn">The key of the Raven chat whose brain asks, as its chat header names it; null for a caller that is
    /// no Raven chat, for which nothing is noted.</param>
    Task<string> WatchChatAsync(YardChat chat, string? askedIn, CancellationToken ct);

    /// <summary>
    /// The user says something later of work that is followed for them (#503). What they say in the question that is being answered is added to what they asked, so the
    /// report on that chat repeats it: a step called off, one more, or one put otherwise. Or the chat is followed no longer, whichever Raven chat asked for it. Returns
    /// what the brain that asks is told of it: done, or why not.
    /// </summary>
    /// <param name="chat">The id of the chat that is followed, or its start: the Yard need not show it. Null for the one follow-up there is.</param>
    /// <param name="drop">Follow it no longer: what its turn comes to is told as any chat's news.</param>
    /// <param name="askedIn">As for <see cref="WatchChatAsync"/>: only words said in a question of the user's are added.</param>
    /// <exception cref="YardActionException">No chat has that id, neither on the Yard nor among what is followed.</exception>
    Task<string> ChangeFollowUpAsync(string? chat, bool drop, string? askedIn, CancellationToken ct);

    /// <summary>Changes the defaults; a null leaves that one as it is.</summary>
    Task<ChatDefaults> SetDefaultsAsync(string? model, string? effort, CancellationToken ct);

    /// <summary>Shows the workspace where it opens, in the Cab or on the app's own page (#516), with the chat in front when one is given.</summary>
    /// <param name="inVsCode">In its VS Code this once, wherever it opens (#520).</param>
    Task<string> OpenWorkspaceAsync(YardWorkspace workspace, YardChat? chat, bool inVsCode, CancellationToken ct);

    /// <summary>
    /// Sets where this workspace opens from now on (#520), whatever is set for all: "CodeSwitchX", "VS Code", or "settings" for as set for all. Opens nothing.
    /// Returns what Raven says of it; throws for any other place.
    /// </summary>
    Task<string> SetWorkspacePlaceAsync(YardWorkspace workspace, string place, CancellationToken ct);

    /// <summary>Shows the Yard.</summary>
    Task BackToYardAsync(CancellationToken ct);

    /// <summary>
    /// Minimizes, maximizes or restores CodeSwitchX's own window (#117); maximize and restore also bring it to the front.
    /// Returns what Raven says: done, already so, or that Windows kept another window in front.
    /// </summary>
    Task<string> SetWindowAsync(WindowRequest request, CancellationToken ct);

    /// <summary>
    /// Mutes or unmutes a project (#153, #534): nothing unasked is said of it, and it makes no sound; its cards and news are written.
    /// Returns what Raven says of it; throws for a number no project has.
    /// </summary>
    Task<string> MuteChatAsync(int number, bool muted, CancellationToken ct);

    /// <summary>
    /// Quiets the reminders of what waits for the user (#538), or lets them go on. Returns what Raven says of it.
    /// </summary>
    /// <param name="chat">The chat whose thing it is; null for everything, or, with <paramref name="time"/> null, for what the last reminder named.</param>
    /// <param name="time">For how long; zero to go on again; null when the user is on it: until the chat has had another turn.</param>
    Task<string> SnoozeAsync(YardChat? chat, TimeSpan? time, CancellationToken ct);

    /// <summary>
    /// Takes the user to the oldest question or permission prompt waiting in any project (#230): its card is
    /// shown, and read out once Raven's answer is over. Returns what Raven says of it; with none waiting, which
    /// chats asked something at the end of their turn, or that no questions are waiting (#499).
    /// </summary>
    /// <param name="askedIn">The key of the Raven chat whose brain asks, as its chat header names it; null for a caller that is
    /// no Raven chat. Muted, the card is read out only when that brain answers words said aloud (#254).</param>
    Task<string> NextQuestionAsync(string? askedIn, CancellationToken ct);

    /// <summary>
    /// What is new for the user (#243): the news not read yet of every project, muted ones too, or only of
    /// project <paramref name="number"/>; the cards that
    /// wait for the user; and what chats asked at the end of their turns and nobody has answered since (#499). The facts, and
    /// what came of a turn that ended, as the chat ledger's teller worded it (#487); never what
    /// a chat said. The news it gives counts as read once the answer of the brain that asked is heard, or at once when that is only
    /// written.
    /// </summary>
    /// <param name="askedIn">The key of the Raven chat whose brain asks, as its chat header names it; null for a caller that
    /// is no Raven chat, whose answer nothing counts as read by (#254).</param>
    Task<string> WhatsNewAsync(string? askedIn, int? number, CancellationToken ct);

    /// <summary>
    /// Sums the chat up from its conversation (#234): what it was asked, what it did, where it stands, what it waits for. The
    /// whole summary is written in the Raven chat <paramref name="askedIn"/> names (the one the user is in for null); returns
    /// the short part, which Raven says.
    /// </summary>
    /// <exception cref="YardActionException">It could not be summed up; the message says why.</exception>
    Task<string> SummarizeChatAsync(YardChat chat, string? askedIn, CancellationToken ct);

    /// <summary>
    /// Answers the user's question about what was said and done in the chat, from its conversation (#517); returns what Raven says. When the chat is on screen, the
    /// place that shows it best is marked there.
    /// </summary>
    /// <exception cref="YardActionException">It could not be answered; the message says why.</exception>
    Task<string> AskAboutChatAsync(YardChat chat, string question, CancellationToken ct);

    /// <summary>
    /// Shows a place in the chat's conversation (#517): the project opens at the chat in the app's own view, wherever projects open else, with a frame around the
    /// place. Returns what Raven says of it, in the app's words: nothing the chat wrote.
    /// </summary>
    /// <exception cref="YardActionException">Nothing fits, or it could not be shown; the message says why.</exception>
    Task<string> ShowInChatAsync(YardChat chat, ChatPlace place, CancellationToken ct);

    /// <summary>
    /// Has the app read the chat's last answer out (#517), once the answer of the brain that asked is over, and writes it in the Raven chat of its window. The
    /// brain is given none of it: returns only what it is to say of that.
    /// </summary>
    /// <param name="askedIn">The key of the Raven chat whose brain asks; null for a caller that is no Raven chat. Muted, it is read out only when that brain
    /// answers words said aloud (#254).</param>
    /// <exception cref="YardActionException">There is no answer, or it could not be read; the message says why.</exception>
    Task<string> ReadAnswerAsync(YardChat chat, string? askedIn, CancellationToken ct);

    /// <summary>
    /// Sums the user's last working session up (#237): when it was, what each chat got done, what is still open. Written
    /// in the Raven chat <paramref name="askedIn"/> names (the one the user is in for null); returns what Raven says. One
    /// that takes longer than a minute goes on, and is only written when done.
    /// </summary>
    /// <exception cref="YardActionException">There is none to sum up, or it could not be; the message says why.</exception>
    Task<string> RecapLastSessionAsync(string? askedIn, CancellationToken ct);

    /// <summary>Whether Raven started the chat while this app runs. Any thread.</summary>
    bool StartedByRaven(string chatId);

    /// <summary>
    /// A tool of Raven's turn acted on a project, or looked at it: the talk is about it from here on (#534). Nothing is shown and nobody is moved by it. Never throws.
    /// </summary>
    /// <param name="askedIn">Raven's key (<see cref="YardMcp.RavenChat"/>); null for a caller that is not Raven, which changes nothing.</param>
    /// <param name="workspaceId">The project; null for the Yard.</param>
    /// <param name="sessionId">The chat it was about; null for none in particular.</param>
    void ActedOn(string? askedIn, Guid? workspaceId, string? sessionId = null);
}

/// <summary>A place in a chat's conversation as the user names it (#517).</summary>
/// <param name="Part">One of <see cref="Parts"/>.</param>
/// <param name="File">For a change or a failure: a part of the file's name; null for any.</param>
/// <param name="Words">For "words": what stands there.</param>
public sealed record ChatPlace(string Part, string? File, string? Words)
{
    public static IReadOnlyList<string> Parts { get; } = ["last_answer", "last_request", "last_change", "last_failure", "last_question", "words"];
}

/// <summary>What the user asks of CodeSwitchX's own window.</summary>
public enum WindowRequest
{
    Minimize,
    Maximize,
    Restore,

    /// <summary>To the front as it is, maximized too, out of the minimized state: never a change of size (#222).</summary>
    Front,
}

/// <summary>A request the Yard cannot carry out; the message says why, in words for the user.</summary>
public class YardActionException(string message) : Exception(message);

/// <summary>
/// The chat is no chat of VS Code's tabs right now (#297 review): it runs in a terminal, a script or another app, or has no tab
/// at all. Closing all idle chats of a window leaves it as one that runs elsewhere, not as a close that failed.
/// </summary>
public sealed class ChatNotInTabException(string message) : YardActionException(message);

/// <summary>The project's VS Code is closed, and keeps the chat's tab to bring it back: nothing of the chat runs there (#530).</summary>
public sealed class VsCodeNotOpenException(string message) : YardActionException(message);

/// <param name="Model">The alias name or id chats start with; null for Claude Code's own default.</param>
/// <param name="Effort">The effort level; null for Claude Code's own default.</param>
public sealed record ChatDefaults(string? Model, string? Effort);

/// <summary>A chat Raven started, as the brain is told about it.</summary>
/// <param name="Folder">The folder it runs in.</param>
/// <param name="Model">The full model id, or null for Claude Code's own.</param>
/// <param name="Effort">The effort level, or null for Claude Code's own.</param>
/// <param name="SendTo">The name it is messaged by (<c>SendMessage</c>); null for one that runs in CodeSwitchX, which the app sends to (#531).</param>
public sealed record VoiceChatView(string Id, Guid WorkspaceId, string Workspace, string Folder, string? Model, string? Effort, string? SendTo);
