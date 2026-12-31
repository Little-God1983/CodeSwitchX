using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>Records what the tools ask for; <see cref="Refusal"/> makes every action refuse with that message.</summary>
internal sealed class FakeActions : IYardActions
{
    public List<string> Calls { get; } = [];

    public string? Refusal { get; set; }

    /// <summary>What every action throws instead, when set: the app failed, it did not refuse.</summary>
    public Exception? Failure { get; set; }

    public (YardWorkspace Workspace, YardFolder? Folder, string? Model, string? Effort)? Started { get; private set; }

    public YardWorkspace? Opened { get; private set; }

    /// <summary>The chat the last open was to show in front; null for the workspace alone.</summary>
    public YardChat? OpenedChat { get; private set; }

    /// <summary>Whether the last open was to be in VS Code whatever the workspace's place (#520).</summary>
    public bool OpenedInVsCode { get; private set; }

    public HashSet<string> Voice { get; } = [];

    public ChatDefaults Defaults { get; private set; } = new(null, null);

    public bool StartedByRaven(string chatId) => Voice.Contains(chatId);

    /// <summary>The Raven chat the last start was asked in, as its brain names it; null for none.</summary>
    public string? StartedFrom { get; private set; }

    public Task<VoiceChatView> StartChatAsync(YardWorkspace workspace, YardFolder? folder, string? model, string? effort, string? askedIn, CancellationToken ct)
    {
        Act("start_chat");
        Started = (workspace, folder, model, effort);
        StartedFrom = askedIn;
        return Task.FromResult(new VoiceChatView("dddddddd-0004", workspace.Id, workspace.Name, folder?.Path ?? workspace.RootPath,
            "claude-fable-5-1", "high", StartsHere ? null : "diffusionnexus-4f"));
    }

    /// <summary>The chats it starts run in CodeSwitchX, and have no send name.</summary>
    public bool StartsHere { get; set; }

    /// <summary>The orders of the last call that placed some.</summary>
    public IReadOnlyList<RavenOrder>? Placed { get; private set; }

    public Task<string> PlaceOrdersAsync(IReadOnlyList<RavenOrder> orders, string? askedIn, CancellationToken ct)
    {
        Act("place_orders");
        Placed = orders;
        return Task.FromResult("placed");
    }

    public (int? Card, bool Drop)? SendCard { get; private set; }

    public Task<string> SendCardAsync(int? card, bool drop, string? askedIn, CancellationToken ct)
    {
        Act("send_card");
        SendCard = (card, drop);
        return Task.FromResult("card");
    }

    public YardChat? Closed { get; private set; }

    /// <summary>Every chat closed, in order.</summary>
    public List<YardChat> ClosedAll { get; } = [];

    /// <summary>The chats that run outside VS Code's chat tabs (a terminal), whose close the app refuses as such.</summary>
    public HashSet<string> OutsideTabs { get; } = [];

    /// <summary>The chats whose close the app refuses, by id, with what it says.</summary>
    public Dictionary<string, string> CloseRefusals { get; } = [];

    /// <summary>What happens on the Yard as a chat is closed: another chat starts working, say.</summary>
    public Action<YardChat>? OnClose { get; set; }

    public Task<string> CloseChatAsync(YardChat chat, CancellationToken ct)
    {
        Act("close_chat");
        OnClose?.Invoke(chat);
        if (CloseRefusals.TryGetValue(chat.Id, out var refusal))
        {
            throw new YardActionException(refusal);
        }

        if (OutsideTabs.Contains(chat.Id))
        {
            throw new ChatNotInTabException("That chat is not open in a VS Code tab, so there is nothing to close.");
        }

        Closed = chat;
        ClosedAll.Add(chat);
        return Task.FromResult("closed");
    }

    public (YardWorkspace Workspace, EarlierChat Chat)? Reopened { get; private set; }

    public Task<string> ReopenChatAsync(YardWorkspace workspace, EarlierChat chat, CancellationToken ct)
    {
        Act("reopen_chat");
        Reopened = (workspace, chat);
        return Task.FromResult("reopened");
    }

    public (YardChat Chat, string? Keep)? Compacted { get; private set; }

    public Task<string> CompactChatAsync(YardChat chat, string? keep, CancellationToken ct)
    {
        Act("compact_chat");
        Compacted = (chat, keep);
        return Task.FromResult("compacted");
    }

    public Task<string> CompactChatNowAsync(YardChat chat, CancellationToken ct) => CompactChatAsync(chat, null, ct);

    public bool IsCompacting(string chatId) => false;

    public YardChat? Stopped { get; private set; }

    public Task<string> StopChatAsync(YardChat chat, CancellationToken ct)
    {
        Act("stop_chat");
        Stopped = chat;
        return Task.FromResult("stopped");
    }

    /// <summary>The chat to watch, and the Raven chat that asked for it (#489).</summary>
    public (YardChat Chat, string? AskedIn)? Watched { get; private set; }

    public Task<string> WatchChatAsync(YardChat chat, string? askedIn, CancellationToken ct)
    {
        Act("watch_chat");
        Watched = (chat, askedIn);
        return Task.FromResult($"{chat.Title} is watched.");
    }

    /// <summary>The chat whose follow-up is to change, null for the one there is, whether it is to end, and the Raven chat that asked for it (#503).</summary>
    public (string? Chat, bool Drop, string? AskedIn)? FollowUpChanged { get; private set; }

    public Task<string> ChangeFollowUpAsync(string? chat, bool drop, string? askedIn, CancellationToken ct)
    {
        Act("change_follow_up");
        FollowUpChanged = (chat, drop, askedIn);
        return Task.FromResult(drop ? "It is followed no longer." : "It is noted.");
    }

    public Task<ChatDefaults> SetDefaultsAsync(string? model, string? effort, CancellationToken ct)
    {
        Act($"set_defaults {model} {effort}");
        Defaults = new ChatDefaults(model ?? Defaults.Model, effort ?? Defaults.Effort);
        return Task.FromResult(Defaults);
    }

    public (int Number, bool Muted)? MuteSet { get; private set; }

    public Task<string> MuteChatAsync(int number, bool muted, CancellationToken ct)
    {
        Act("mute_chat");
        MuteSet = (number, muted);
        return Task.FromResult($"Chat {number} muted: {muted}.");
    }

    public (string? Chat, TimeSpan? Time)? SnoozedFor { get; private set; }

    public Task<string> SnoozeAsync(YardChat? chat, TimeSpan? time, CancellationToken ct)
    {
        Act("snooze_reminders");
        SnoozedFor = (chat?.Id, time);
        return Task.FromResult("Snoozed.");
    }

    public (YardChat Chat, string? AskedIn)? Summarized { get; private set; }

    public Task<string> SummarizeChatAsync(YardChat chat, string? askedIn, CancellationToken ct)
    {
        Act("summarize_chat");
        Summarized = (chat, askedIn);
        return Task.FromResult($"{chat.Title} is summed up.");
    }

    public (YardChat Chat, string Question)? AskedAbout { get; private set; }

    public Task<string> AskAboutChatAsync(YardChat chat, string question, CancellationToken ct)
    {
        Act("ask_about_chat");
        AskedAbout = (chat, question);
        return Task.FromResult($"{chat.Title} says so.");
    }

    public (YardChat Chat, ChatPlace Place)? Shown { get; private set; }

    public Task<string> ShowInChatAsync(YardChat chat, ChatPlace place, CancellationToken ct)
    {
        Act("show_in_chat");
        Shown = (chat, place);
        return Task.FromResult($"On screen now: {chat.Title}.");
    }

    public (YardChat Chat, string? AskedIn)? ReadOut { get; private set; }

    public Task<string> ReadAnswerAsync(YardChat chat, string? askedIn, CancellationToken ct)
    {
        Act("read_chat_answer");
        ReadOut = (chat, askedIn);
        return Task.FromResult("It is read out once you are done.");
    }

    public string? RecappedFor { get; private set; }

    public Task<string> RecapLastSessionAsync(string? askedIn, CancellationToken ct)
    {
        Act("summarize_last_session");
        RecappedFor = askedIn;
        return Task.FromResult("Yesterday it got done.");
    }

    public (string? AskedIn, int? Number)? WhatsNewFor { get; private set; }

    public Task<string> WhatsNewAsync(string? askedIn, int? number, CancellationToken ct)
    {
        Act("whats_new");
        WhatsNewFor = (askedIn, number);
        return Task.FromResult("New in chat 2: a chat finished.");
    }

    public string? NextQuestionFrom { get; private set; }

    public Task<string> NextQuestionAsync(string? askedIn, CancellationToken ct)
    {
        Act("next_question");
        NextQuestionFrom = askedIn;
        return Task.FromResult("Chat 3, RawCutX. Its question is read out next.");
    }

    public Task<string> OpenWorkspaceAsync(YardWorkspace workspace, YardChat? chat, bool inVsCode, CancellationToken ct)
    {
        Act("open_workspace");
        Opened = workspace;
        OpenedChat = chat;
        OpenedInVsCode = inVsCode;
        return Task.FromResult("open");
    }

    /// <summary>The workspace whose place was set, and the place as said (#520).</summary>
    public (string Workspace, string Place)? PlaceSet { get; private set; }

    public Task<string> SetWorkspacePlaceAsync(YardWorkspace workspace, string place, CancellationToken ct)
    {
        Act("set_workspace_place");
        PlaceSet = (workspace.Name, place);
        return Task.FromResult($"{workspace.Name} opens in {place}.");
    }

    public Task BackToYardAsync(CancellationToken ct)
    {
        Act("back_to_yard");
        return Task.CompletedTask;
    }

    public WindowRequest? Window { get; private set; }

    public Task<string> SetWindowAsync(WindowRequest request, CancellationToken ct)
    {
        Act("set_window");
        Window = request;
        return Task.FromResult($"CodeSwitchX: {request}.");
    }

    /// <summary>What the tools said they acted on, in order: who asked, the project and the chat (null for none in particular).</summary>
    public List<(string? AskedIn, Guid? Workspace, string? Session)> Acted { get; } = [];

    public void ActedOn(string? askedIn, Guid? workspaceId, string? sessionId = null) => Acted.Add((askedIn, workspaceId, sessionId));

    private void Act(string call)
    {
        Calls.Add(call);
        if (Failure is { } failure)
        {
            throw failure;
        }

        if (Refusal is { } refusal)
        {
            throw new YardActionException(refusal);
        }
    }
}
