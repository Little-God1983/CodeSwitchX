using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The Yard of a case, alive (#502): the board as Raven's tools read it, with what the chat ledger has of its chats and the cards that wait in it. It changes as
/// what is done to it does in the app: a chat that is started is on it, one that is closed is not, and what Raven follows changes as the user has it changed.
/// Thread-safe, as the tools run on the server's threads.
/// </summary>
/// <remarks>
/// What is followed changes by the tools alone (#503): watch_chat follows a chat, and change_follow_up changes or ends that. A message sent follows none, as every one of a case is
/// refused. And of what the user says, the words of the turn are noted; the panel notes with them what they said before it in the same exchange, which no case has yet.
/// </remarks>
internal sealed class ScenarioYard : IYardDirectory
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly List<YardChat> _chats = [];
    private readonly Dictionary<string, ChatLedgerEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _everyone = new(StringComparer.Ordinal);

    /// <summary>What Raven follows, in the order it was asked for.</summary>
    private readonly List<FollowUp> _followed = [];
    private readonly string? _startsHere;
    private readonly List<EarlierChat> _earlier = [];
    private int _started;

    /// <summary>A chat Raven follows (<see cref="ScenarioFollowUp"/>), as it was called and where it was as that began: it may leave the board.</summary>
    private sealed record FollowUp(YardChat Of, IReadOnlyList<UserLine> Said, string? Task, DateTimeOffset At, bool Ended)
    {
        public string Id => Of.Id;
    }

    public ScenarioYard(Scenario scenario, TimeProvider time)
    {
        _time = time;
        _startsHere = scenario.StartsHere;
        Windows = [.. scenario.Windows.Select((name, at) => WindowOf(name, at + 1) with { OnScreen = at + 1 == scenario.In })];
        var now = time.GetUtcNow();
        List<ChatAsk> cards = [];
        foreach (var chat in scenario.Chats)
        {
            var window = Windows.Single(w => w.Name == chat.Window);
            var since = now.AddMinutes(-chat.Since);
            Show(new YardChat(chat.Id, chat.Title, window.Id, window.Name, chat.State, chat.State == SessionState.Waiting, since, "", "claude-opus-5-5", "Edit",
                0.3, null, window.RootPath, SendName: chat.SendName, WorkspaceNumber: window.Number, HasTab: chat.SendName is not null || chat.RunsHere,
                TurnFailed: chat.LastTurn?.Kind == LedgerKind.Failed, ForIssues: chat.ForIssues, OnScreen: chat.OnScreen, RunsHere: chat.RunsHere));
            if (chat.LastTurn is { } turn)
            {
                _entries[chat.Id] = new ChatLedgerEntry(chat.Id, window.Id, turn.Kind, since, turn.Asked, turn.Outcome, turn.Asks);
            }

            if (CardOf(chat, window, since) is { } card)
            {
                cards.Add(card);
            }
        }

        _earlier.AddRange(scenario.Earlier.Select(e => new EarlierChat(ScenarioChat.IdOf(e.Title), e.Title, Windows.Single(w => w.Name == e.Window).Id, now.AddDays(-e.DaysAgo), "")));
        Cards = cards;
        _followed.AddRange(scenario.Followed.Select(f => new FollowUp(_chats.Single(c => c.Title == f.Chat), QuestionText.LinesOf(f.Said, f.Answers), f.Task, now.AddMinutes(-f.Ago), f.Ended)));
    }

    /// <summary>The windows on it, in the order of their numbers.</summary>
    public IReadOnlyList<YardWorkspace> Windows { get; }

    /// <summary>What its chats are stopped on, to be held as the app holds it (<see cref="ChatAsks"/>).</summary>
    public IReadOnlyList<ChatAsk> Cards { get; }

    /// <summary>The chats on it now, each with how long it has stood where it stands.</summary>
    public IReadOnlyList<YardChat> Chats
    {
        get
        {
            var now = _time.GetUtcNow();
            lock (_gate)
            {
                return [.. _chats.Select(c => c with { StateFor = ChatRowViewModel.FormatElapsed(now - c.StateSince) })];
            }
        }
    }

    /// <summary>What came of each chat's last turn, as the chat ledger has it.</summary>
    public IReadOnlyList<ChatLedgerEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values];
            }
        }
    }

    /// <summary>What Raven follows now, as the board shows each chat, and one that is off it as that.</summary>
    public IReadOnlyList<Missions.FollowedLine> Followed()
    {
        lock (_gate)
        {
            return
            [
                .. from followed in _followed
                   let shown = _chats.Find(c => c.Id == followed.Id) ?? followed.Of
                   select new Missions.FollowedLine(shown.Title, shown.Workspace, shown.Id, followed.Said, followed.Task, followed.At,
                       Missions.StandingOf(followed.Ended, shown.Id, _chats)),
            ];
        }
    }

    /// <summary>What the user says in the turn that is played now: it is added to what is followed when the brain has that done (<see cref="Follow"/>, <see cref="Watch"/>).</summary>
    public string Saying { get; set; } = "";

    /// <summary>The user said something more of what is followed of the chat; or, dropped, it is followed no longer.</summary>
    public void Follow(string id, bool drop)
    {
        lock (_gate)
        {
            if (drop)
            {
                _followed.RemoveAll(f => f.Id == id);
                return;
            }

            for (var at = 0; at < _followed.Count; at++)
            {
                if (_followed[at] is var followed && followed.Id == id)
                {
                    _followed[at] = followed with { Said = WithSaying(followed.Said) };
                }
            }
        }
    }

    /// <summary>The user wants to hear of the chat, and said so. Followed for it already, that is for both, as one turn of the chat's answers both.</summary>
    public void Watch(string id)
    {
        lock (_gate)
        {
            var before = _followed.Find(f => f.Id == id && !f.Ended);
            if (before is not null)
            {
                _followed.Remove(before);
            }

            _followed.Add(new FollowUp(_chats.Single(c => c.Id == id), WithSaying(before?.Said ?? []), Task: null, _time.GetUtcNow(), Ended: false));
        }
    }

    /// <summary>With what is said now, which is noted with no question of Raven's: the panel would note what Raven had asked in the turn before (#511), and no case has what is said then noted yet.</summary>
    private IReadOnlyList<UserLine> WithSaying(IReadOnlyList<UserLine> said) => [.. said.Where(l => l != new UserLine(Saying)), new UserLine(Saying)];

    /// <summary>All the chats there have been on it, those closed since too: the id of each, and the name it is told something by.</summary>
    public IReadOnlyCollection<(string Id, string? SendName)> Everyone
    {
        get
        {
            lock (_gate)
            {
                return [.. _everyone.Select(c => (c.Key, c.Value))];
            }
        }
    }

    public Task<IReadOnlyList<YardWorkspace>> WorkspacesAsync(CancellationToken ct) => Task.FromResult(Windows);

    public Task<IReadOnlyList<YardChat>> ChatsAsync(CancellationToken ct) => Task.FromResult(Chats);

    public Task<ChatRead?> EarlierOnScreenAsync(CancellationToken ct) => Task.FromResult<ChatRead?>(null);

    public Task<IReadOnlyList<EarlierChat>> EarlierChatsAsync(Guid? workspaceId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<EarlierChat>>([.. _earlier.Where(e => workspaceId is null || e.WorkspaceId == workspaceId)]);
        }
    }

    /// <summary>An earlier chat is on the board again, and runs in CodeSwitchX.</summary>
    public void Reopen(YardWorkspace window, EarlierChat chat)
    {
        lock (_gate)
        {
            _earlier.Remove(chat);
            Show(new YardChat(chat.Id, chat.Title, window.Id, window.Name, SessionState.Idle, false, _time.GetUtcNow(), "", "claude-opus-5-5", null, 0.3, null, window.RootPath,
                WorkspaceNumber: window.Number, OnScreen: true, RunsHere: true));
        }
    }

    /// <summary>
    /// A chat has just been started in the window: empty, at rest, and told things by a name of its own, "harbor-d1" for the first one, so a case can say to
    /// whom the task goes.
    /// </summary>
    public YardChat Start(YardWorkspace window, string? model)
    {
        lock (_gate)
        {
            var number = ++_started;
            var here = window.Name == _startsHere;
            var chat = new YardChat(ScenarioChat.IdOf($"{window.Name}, started {number}"), ChatRowViewModel.NewChatTitle, window.Id, window.Name,
                SessionState.Idle, false, _time.GetUtcNow(), "", model, null, 0, null, window.RootPath, Voice: true,
                SendName: here ? null : $"{window.Name.ToLowerInvariant()}-{0xd0 + number:x2}", WorkspaceNumber: window.Number, HasTab: true, RunsHere: here);
            Show(chat);
            return chat;
        }
    }

    /// <summary>The chat's tab is closed, and the chat is off the board.</summary>
    public void Close(string id)
    {
        lock (_gate)
        {
            _chats.RemoveAll(c => c.Id == id);
            _entries.Remove(id);
        }
    }

    /// <summary>The chat is in a turn from now on.</summary>
    public void Work(string id) => Change(id, c => c with { State = SessionState.Working, NeedsYou = false, StateSince = _time.GetUtcNow() });

    /// <summary>The chat's turn was stopped now.</summary>
    public void Stop(string id)
    {
        Change(id, c => c with { State = SessionState.Idle, NeedsYou = false, StateSince = _time.GetUtcNow() });
        lock (_gate)
        {
            if (_chats.Find(c => c.Id == id) is { } chat)
            {
                _entries[id] = new ChatLedgerEntry(id, chat.WorkspaceId, LedgerKind.Stopped, chat.StateSince, null, null, null);
            }
        }
    }

    private void Change(string id, Func<YardChat, YardChat> change)
    {
        lock (_gate)
        {
            if (_chats.FindIndex(c => c.Id == id) is var at and >= 0)
            {
                _chats[at] = change(_chats[at]);
            }
        }
    }

    private void Show(YardChat chat)
    {
        _chats.Add(chat);
        _everyone[chat.Id] = chat.SendName;
    }

    private static YardWorkspace WindowOf(string name, int number)
    {
        var folder = $@"C:\Repos\{name}";
        return new YardWorkspace(FakeYardDirectory.WorkspaceOf(name), name, "Apps", folder, [new YardFolder(name, folder)],
            [new YardGitLine(null, "main", "clean")], number);
    }

    /// <summary>What the chat is stopped on, as its hook hands it to the app; null for nothing.</summary>
    private static ChatAsk? CardOf(ScenarioChat chat, YardWorkspace window, DateTimeOffset at)
    {
        var id = chat.Id.Replace("-", "", StringComparison.Ordinal);
        if (chat.Question is { } question)
        {
            var step = new HookEvent
            {
                SessionId = chat.Id, EventName = "PreToolUse", At = at, Cwd = window.RootPath, ToolName = "AskUserQuestion", ToolUseId = $"toolu_{id[..12]}",
            };
            return new ChatAsk(step.ToolUseId, step, [question]) { RunsHere = chat.RunsHere };
        }

        if (chat.Command is { } command)
        {
            var step = new HookEvent
            {
                SessionId = chat.Id, EventName = "PermissionRequest", At = at, Cwd = window.RootPath, ToolName = "Bash", ToolInputHash = command,
            };
            var risks = PermissionRisks.OfCommand(command, window.RootPath);
            return new ChatAsk(id, step, [], new ChatPermission("Bash", "run a command", command, null, Risks: risks.Count > 0 ? risks : null));
        }

        return null;
    }
}
