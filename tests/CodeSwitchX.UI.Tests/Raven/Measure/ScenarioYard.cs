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
internal sealed class ScenarioYard : IYardDirectory
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly List<YardChat> _chats = [];
    private readonly Dictionary<string, ChatLedgerEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _everyone = new(StringComparer.Ordinal);

    /// <summary>What Raven follows, each with the number of the Raven chat it was asked for in.</summary>
    private readonly List<(int AskedIn, Missions.FollowedLine Line)> _followed = [];
    private int _started;

    public ScenarioYard(Scenario scenario, TimeProvider time)
    {
        _time = time;
        Windows = [.. scenario.Windows.Select((name, at) => WindowOf(name, at + 1))];
        var now = time.GetUtcNow();
        List<ChatAsk> cards = [];
        foreach (var chat in scenario.Chats)
        {
            var window = Windows.Single(w => w.Name == chat.Window);
            var since = now.AddMinutes(-chat.Since);
            Show(new YardChat(chat.Id, chat.Title, window.Id, window.Name, chat.State, chat.State == SessionState.Waiting, since, "", "claude-opus-5-5", "Edit",
                0.3, null, window.RootPath, SendName: chat.SendName, WorkspaceNumber: window.Number, HasTab: chat.SendName is not null,
                TurnFailed: chat.LastTurn?.Kind == LedgerKind.Failed));
            if (chat.LastTurn is { } turn)
            {
                _entries[chat.Id] = new ChatLedgerEntry(chat.Id, window.Id, turn.Kind, since, turn.Asked, turn.Outcome, turn.Asks);
            }

            if (CardOf(chat, window, since) is { } card)
            {
                cards.Add(card);
            }
        }

        Cards = cards;
        _followed.AddRange(from followed in scenario.Followed
                           let chat = scenario.Chats.Single(c => c.Title == followed.Chat)
                           select (followed.AskedIn, new Missions.FollowedLine(chat.Title, chat.Window, chat.Id, followed.Said, followed.Task, now.AddMinutes(-followed.Ago),
                               followed.Ended, AskedElsewhere: null)));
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

    /// <summary>What Raven follows now, as the brain of the Raven chat with that number is told of it.</summary>
    public IReadOnlyList<Missions.FollowedLine> FollowedIn(int chat)
    {
        lock (_gate)
        {
            return [.. _followed.Select(f => f.Line with { AskedElsewhere = f.AskedIn == chat ? null : f.AskedIn == 0 ? "chat 0" : $"chat {f.AskedIn} {Windows[f.AskedIn - 1].Name}" })];
        }
    }

    /// <summary>What the user says in the turn that is played now: it is added to what is followed when the brain has that done (<see cref="Follow"/>).</summary>
    public string Saying { get; set; } = "";

    /// <summary>The user said something more of what is followed of the chat; or, dropped, it is followed no longer.</summary>
    public void Follow(string id, bool drop)
    {
        lock (_gate)
        {
            for (var at = _followed.Count - 1; at >= 0; at--)
            {
                var (askedIn, line) = _followed[at];
                if (line.SessionId != id)
                {
                    continue;
                }

                if (drop)
                {
                    _followed.RemoveAt(at);
                }
                else
                {
                    _followed[at] = (askedIn, line with { UserLines = [.. line.UserLines.Where(l => l != Saying), Saying] });
                }
            }
        }
    }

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

    /// <summary>
    /// A chat has just been started in the window: empty, at rest, and told things by a name of its own, "harbor-d1" for the first one, so a case can say to
    /// whom the task goes.
    /// </summary>
    public YardChat Start(YardWorkspace window, string? model)
    {
        lock (_gate)
        {
            var number = ++_started;
            var chat = new YardChat(ScenarioChat.IdOf($"{window.Name}, started {number}"), ChatRowViewModel.NewChatTitle, window.Id, window.Name,
                SessionState.Idle, false, _time.GetUtcNow(), "", model, null, 0, null, window.RootPath, Voice: true,
                SendName: $"{window.Name.ToLowerInvariant()}-{0xd0 + number:x2}", WorkspaceNumber: window.Number, HasTab: true);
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
            return new ChatAsk(step.ToolUseId, step, [question]);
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
