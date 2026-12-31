using System.ComponentModel;
using System.Globalization;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>
/// The Yard, as MCP tools for Raven's brain. They only look: nothing here changes a workspace or a chat. What they return
/// is written for a language model to read and repeat: names and states in words, not ids and enum numbers (a chat's id
/// is there only to ask <c>get_chat</c> about it). Looking at one project's chats, or at one chat, makes
/// it what the talk is about (<see cref="IYardActions.ActedOn"/>, #534).
/// </summary>
[McpServerToolType]
public sealed class YardTools(IYardDirectory yard, ChatAsks? asks = null, ChatScope? scope = null, IYardActions? actions = null)
{
    /// <summary>What list_chats takes for every project's chats, as when none is named.</summary>
    public const string AllWorkspaces = "all";

    /// <summary>The filters <see cref="ListChats"/> takes.</summary>
    public static readonly IReadOnlyList<string> ChatFilters = ["needs_me", "working", "live", "all"];

    [McpServerTool(Name = "list_workspaces", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the workspaces on the Yard, the user's board of VS Code workspaces: number, name, track (the group it is in), "
        + "folders, git state (branch and uncommitted changes per repository) and how many chats need the user or are working. opens_in is set only where the user gave the workspace a place of its own to open in.")]
    public async Task<IReadOnlyList<WorkspaceView>> ListWorkspaces(CancellationToken cancellationToken)
    {
        var (workspaces, chats) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return workspaces.Select(w => WorkspaceView.Of(w, chats)).ToList();
    }

    [McpServerTool(Name = "find_workspace", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds the workspaces a name means, best match first. Matches the workspace names and the names of the folders "
        + "inside them, ignoring case, spaces and punctuation, and allows for a misheard name. Use it whenever the user names a "
        + "workspace or a project: they speak, so the name reaches you through speech recognition. A number (\"3\", \"number "
        + "three\", \"Chat drei\") finds the workspace with that number: every workspace has one, shown on its tile.")]
    public async Task<IReadOnlyList<WorkspaceMatchView>> FindWorkspace(
        [Description("The name as the user said it, e.g. \"Diffusion Nexus\".")] string query, CancellationToken cancellationToken)
    {
        var (workspaces, chats) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return WorkspaceMatcher.Find(query ?? "", workspaces)
            .Select(m => new WorkspaceMatchView(m.MatchedName, Math.Round(m.Score, 2), WorkspaceView.Of(m.Workspace, chats)))
            .ToList();
    }

    [McpServerTool(Name = "list_chats", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the Claude Code chats the Yard shows: title, workspace, state, how long it has been in it, model, last tool "
        + "and how full its context is. \"needs you\" means the chat is stopped on the user: a question to answer or something "
        + "to allow. \"idle\" means its turn is over and it waits for a new prompt; it is not in needs_me. send_to is the name "
        + "SendMessage takes to tell the chat something; a chat that runs_here runs in CodeSwitchX, at rest or not, and tell_chat "
        + "tells it something; one with neither is closed, or runs in a terminal, and cannot be told anything from here. for_issues marks a chat Raven keeps for GitHub issues in its "
        + "workspace. asks is the question the chat waits on in Raven's panel, with its "
        + "options: answer_question answers it; or the permission it asks there (\"permission to run a command: …\", with its ask "
        + "id): answer_permission denies it on the user's word, or proposes an allow that only the user's next yes, checked by the "
        + "app, makes real. on_screen marks the chat the user has in front of them now.")]
    public async Task<IReadOnlyList<ChatView>> ListChats(
        [Description("needs_me: waiting for the user. working: busy right now. live: every chat that has not ended. all: every chat shown.")]
        string filter = "all",
        [Description("Only the chats of the workspace this name finds best, matched like find_workspace; \"all\", or left out, for every workspace.")]
        string? workspace = null,
        CancellationToken cancellationToken = default)
    {
        // An argument sent as JSON null is bound as null, not as the default.
        filter ??= "all";
        var everywhere = string.Equals(workspace?.Trim(), AllWorkspaces, StringComparison.OrdinalIgnoreCase);
        var byName = !everywhere && !string.IsNullOrWhiteSpace(workspace);
        var (workspaces, chats) = byName
            ? await ReadAsync(cancellationToken).ConfigureAwait(false)
            : ([], await yard.ChatsAsync(cancellationToken).ConfigureAwait(false));
        IEnumerable<YardChat> shown = filter.Trim().ToLowerInvariant() switch
        {
            "needs_me" => chats.Where(c => c.NeedsYou),
            "working" => chats.Where(c => c.State == SessionState.Working),
            "live" => chats.Where(c => SessionStateMachine.IsLive(c.State)),
            "all" or "" => chats,
            _ => throw new McpException($"Unknown filter '{filter}'. Use one of: {string.Join(", ", ChatFilters)}."),
        };

        if (byName)
        {
            // The best match only (and its ties): the chats of a workspace that merely looks a little like the name
            // would be reported as the named workspace's.
            var ids = WorkspaceMatcher.Best(WorkspaceMatcher.Find(workspace!, workspaces)).Select(m => m.Workspace.Id).ToHashSet();
            if (ids.Count == 0)
            {
                throw new McpException($"No workspace matches '{workspace}'. list_workspaces lists them all.");
            }

            shown = shown.Where(c => ids.Contains(c.WorkspaceId));
            if (ids.Count == 1)
            {
                actions?.ActedOn(scope?.Key, ids.Single());
            }
        }

        var asked = asks?.Open().ToLookup(a => a.SessionId);
        return shown.Select(c => ChatView.Of(c, AsksOf(asked, c.Id))).ToList();
    }

    [McpServerTool(Name = "get_chat", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One chat in detail: everything list_chats says, plus its last notification, its folder and since when it is in its state.")]
    public async Task<ChatDetailView> GetChat(
        [Description("The chat's id from list_chats; its first 8 characters are enough.")] string id, CancellationToken cancellationToken)
    {
        var key = (id ?? "").Trim();
        var chats = await yard.ChatsAsync(cancellationToken).ConfigureAwait(false);
        var found = chats.Where(c => c.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase)).ToList();
        return found switch
        {
            _ when key.Length == 0 => throw new McpException("Give a chat id from list_chats."),
            [var chat] => ChatDetailView.Of(On(chat), AsksOf(asks?.Open().ToLookup(a => a.SessionId), chat.Id)),
            [] => throw new McpException($"The Yard shows no chat '{id}'. list_chats lists them."),
            _ => throw new McpException($"'{id}' fits {found.Count} chats. Give more of the id."),
        };
    }

    /// <summary>How many earlier chats are told at most: they are said, or picked from.</summary>
    private const int MostEarlier = 10;

    [McpServerTool(Name = "find_earlier_chats", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds chats that are closed and no longer on the Yard, by words of their title (\"the chat about the flicker\", \"what did we have on the login?\"): title, workspace, when each "
        + "was last used, the latest first. list_chats has those on the Yard: look there first. reopen_chat opens one of these again.")]
    public async Task<EarlierChatsView> FindEarlierChats(
        [Description("Only those of the workspace this name finds best, matched like find_workspace; left out for every workspace.")] string? workspace = null,
        [Description("Words that are all in the title, one or two that say it best; left out for the ones used last.")] string? words = null,
        CancellationToken cancellationToken = default)
    {
        var everywhere = string.IsNullOrWhiteSpace(workspace) || string.Equals(workspace.Trim(), AllWorkspaces, StringComparison.OrdinalIgnoreCase);
        var window = everywhere ? null : (await YardLookup.OneWorkspaceAsync(yard, workspace, cancellationToken).ConfigureAwait(false)).Workspace;
        if (window is not null)
        {
            actions?.ActedOn(scope?.Key, window.Id);
        }

        var workspaces = (await yard.WorkspacesAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(w => w.Id);
        var fitting = (await yard.EarlierChatsAsync(window?.Id, cancellationToken).ConfigureAwait(false)).Where(c => c.Fits(words) && workspaces.ContainsKey(c.WorkspaceId)).ToList();
        return new EarlierChatsView(
            [.. fitting.Take(MostEarlier).Select(c => new EarlierChatView(c.Id, c.Title, workspaces[c.WorkspaceId].Name, workspaces[c.WorkspaceId].Number, c.LastUsedAt.ToLocalTime()))],
            Math.Max(0, fitting.Count - MostEarlier));
    }

    /// <summary>The turn looks at <paramref name="chat"/>: the talk is about it.</summary>
    private YardChat On(YardChat chat)
    {
        actions?.ActedOn(scope?.Key, chat.WorkspaceId, chat.Id);
        return chat;
    }

    /// <summary>
    /// What the chat asks in Raven's panel, as the brain reads it; null when it asks nothing there. Two held asks (agents
    /// asking side by side) read apart from one ask of two questions, whose questions "; " joins. A permission prompt
    /// carries its ask id, which answer_permission names it by.
    /// </summary>
    private static string? AsksOf(ILookup<string, ChatAsk>? asked, string chatId) =>
        asked?[chatId].Select(a => a.Kind == ChatAskKind.Permission ? $"{a.Describe()} (ask id {a.Id})" : a.Describe()).ToList() is { Count: > 0 } said
            ? string.Join(AlsoAsks, said)
            : null;

    /// <summary>Between two asks of one chat.</summary>
    internal const string AlsoAsks = " | Separately, it also asks: ";

    /// <summary>The workspaces and the chats, both read at once: each read waits for the UI thread.</summary>
    private async Task<(IReadOnlyList<YardWorkspace> Workspaces, IReadOnlyList<YardChat> Chats)> ReadAsync(CancellationToken ct)
    {
        var workspaces = yard.WorkspacesAsync(ct);
        var chats = yard.ChatsAsync(ct);
        await Task.WhenAll(workspaces, chats).ConfigureAwait(false);
        return (await workspaces.ConfigureAwait(false), await chats.ConfigureAwait(false));
    }

    internal static string StateText(YardChat chat) => chat.State switch
    {
        _ when chat.NeedsYou => "needs you",
        SessionState.Working when chat.WaitsOnJobs => "waiting on a background job, its turn is over",
        SessionState.Working => "working",
        SessionState.Idle => "idle, its turn is over",
        SessionState.Starting => "starting",
        SessionState.Stale => "quiet for a long time",
        SessionState.Ended => "ended",
        SessionState.Errored => "failed",
        var other => other.ToString().ToLowerInvariant(),
    };

    internal static string Percent(double fill) => (Math.Clamp(fill, 0, 1) * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}

/// <param name="Number">The workspace's number, on its tile: the user may name the workspace by it ("chat 3").</param>
/// <param name="Git">One line per repository: "main, clean", "main, 12 behind" (GitHub has commits the checkout lacks), or "DiffusionNexus: main, 3 changed" on a tile with several.</param>
/// <param name="OpensIn">Where it opens when the user gave it a place of its own (#520); null for as set for all.</param>
public sealed record WorkspaceView(int Number, string Name, string Track, IReadOnlyList<string> Folders, IReadOnlyList<string> Git, int ChatsNeedingYou,
    int ChatsWorking, int Chats, string? OpensIn = null)
{
    internal static WorkspaceView Of(YardWorkspace workspace, IReadOnlyList<YardChat> chats)
    {
        var own = chats.Where(c => c.WorkspaceId == workspace.Id).ToList();
        return new WorkspaceView(
            workspace.Number,
            workspace.Name,
            workspace.Track,
            workspace.Folders.Select(f => f.Name).ToList(),
            workspace.Git.Select(Line).ToList(),
            own.Count(c => c.NeedsYou),
            own.Count(c => c.State == SessionState.Working),
            own.Count,
            workspace.OpensIn);
    }

    private static string Line(YardGitLine line)
    {
        var state = line.Branch is null ? "no git" : line.Changes is null ? line.Branch : $"{line.Branch}, {line.Changes}";
        return line.Folder is null ? state : $"{line.Folder}: {state}";
    }
}

/// <param name="Id">For reopen_chat; its first 8 characters are enough.</param>
public sealed record EarlierChatView(string Id, string Title, string Workspace, int WorkspaceNumber, DateTimeOffset LastUsed);

/// <param name="More">How many fit beside these.</param>
public sealed record EarlierChatsView(IReadOnlyList<EarlierChatView> Chats, int More);

/// <param name="MatchedName">The name that matched: the workspace's, or one of its folders'.</param>
public sealed record WorkspaceMatchView(string MatchedName, double Score, WorkspaceView Workspace);

/// <param name="StartedByRaven">Raven started it (start_chat) while CodeSwitchX ran.</param>
/// <param name="ForIssues">Raven keeps it for GitHub issues (<see cref="YardChat.ForIssues"/>, #507): the next job for one goes to such a chat.</param>
/// <param name="SendTo">
/// The name SendMessage takes to tell this chat something; null for a chat not open in a VS Code tab (closed, or run in a
/// terminal).
/// </param>
/// <param name="Asks">
/// The question the chat waits on in Raven's panel, with its options, or the permission it asks there; null when it asks
/// nothing there.
/// </param>
/// <param name="WorkspaceNumber">The number of the chat's workspace.</param>
/// <param name="OnScreen">The user has it in front of them now (<see cref="YardChat.OnScreen"/>, #517).</param>
/// <param name="RunsHere">It runs in CodeSwitchX (<see cref="YardChat.RunsHere"/>, #531), and tell_chat tells it something.</param>
public sealed record ChatView(string Id, string Title, string Workspace, int WorkspaceNumber, string State, string For, string? Model, string? LastTool, string Context,
    bool StartedByRaven, bool ForIssues, string? SendTo, string? Asks = null, bool OnScreen = false, bool RunsHere = false)
{
    internal static ChatView Of(YardChat chat, string? asks = null) => new(
        chat.Id, chat.Title, chat.Workspace, chat.WorkspaceNumber, YardTools.StateText(chat), chat.StateFor, chat.Model, chat.LastTool,
        YardTools.Percent(chat.ContextFill), chat.Voice, chat.ForIssues, chat.SendName, asks, chat.OnScreen, chat.RunsHere);
}

/// <param name="ForIssues">As <see cref="ChatView.ForIssues"/>.</param>
/// <param name="SendTo">As <see cref="ChatView.SendTo"/>.</param>
/// <param name="Asks">As <see cref="ChatView.Asks"/>.</param>
/// <param name="OnScreen">As <see cref="ChatView.OnScreen"/>.</param>
/// <param name="RunsHere">As <see cref="ChatView.RunsHere"/>.</param>
public sealed record ChatDetailView(string Id, string Title, string Workspace, int WorkspaceNumber, string State, string For, DateTimeOffset Since, string? Model,
    string? LastTool, string Context, string? LastNotification, string? Folder, bool StartedByRaven, bool ForIssues, string? SendTo, string? Asks = null, bool OnScreen = false,
    bool RunsHere = false)
{
    internal static ChatDetailView Of(YardChat chat, string? asks = null, bool overview = false) => new(
        chat.Id, chat.Title, chat.Workspace, chat.WorkspaceNumber, YardTools.StateText(chat), chat.StateFor, chat.StateSince, chat.Model, chat.LastTool,
        YardTools.Percent(chat.ContextFill), chat.LastNotification, chat.Cwd, chat.Voice, chat.ForIssues, chat.SendName, asks, chat.OnScreen, chat.RunsHere);
}
