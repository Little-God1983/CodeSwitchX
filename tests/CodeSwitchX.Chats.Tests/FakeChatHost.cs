using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.Chats.Tests;

/// <summary>A chat host that does what it is asked, in memory.</summary>
internal sealed class FakeChatHost(TimeProvider time) : IChatHostClient
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ChatStatus> _chats = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HostMessage> _asked = [];

    public event Action<ChatStatus>? Changed;

    public event Action<string, string>? Written;

    public event Action? ConnectionChanged;

    public event Action<IReadOnlyList<ChatStatus>>? Died;

    /// <summary>A host runs already when the app starts.</summary>
    public bool Runs { get; set; }

    /// <summary>What it says to an ask; null is yes.</summary>
    public Func<HostMessage, string?> Refuses { get; set; } = _ => null;

    /// <summary>Holds up every start until it is done.</summary>
    public Task Starts { get; set; } = Task.CompletedTask;

    public bool IsConnected { get; private set; }

    public string? HostVersion => IsConnected ? "fake" : null;

    public bool IsOutdated { get; set; }

    public IReadOnlyDictionary<string, ChatStatus> Chats
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, ChatStatus>(_chats, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public IReadOnlyList<HostMessage> Asked
    {
        get
        {
            lock (_gate)
            {
                return [.. _asked];
            }
        }
    }

    public Task ConnectAsync(bool start, CancellationToken ct)
    {
        if (!IsConnected && (start || Runs))
        {
            (IsConnected, Runs) = (true, true);
            ConnectionChanged?.Invoke();
        }

        return Task.CompletedTask;
    }

    public async Task AskAsync(Func<string, HostMessage> message, CancellationToken ct)
    {
        if (!IsConnected)
        {
            throw new ChatHostException("The chat host is not connected.");
        }

        var asked = message("1");
        lock (_gate)
        {
            _asked.Add(asked);
        }

        if (asked is StartChat)
        {
            await Starts;
        }

        if (Refuses(asked) is { } why)
        {
            throw new ChatHostException(why);
        }

        switch (asked)
        {
            case StartChat start:
                Show(Status(start.ChatId));
                break;
            case SendText send when Chats.GetValueOrDefault(send.ChatId) is { Pid: not null } chat:
                Show(chat with { State = HostedState.Working, Waiting = [.. chat.Waiting, new WaitingMessage(send.MessageId, send.Text, time.GetUtcNow())] });
                break;
            case SendText:
                throw new ChatHostException(Reply.NotRunning);
            case EndChat end when Chats.GetValueOrDefault(end.ChatId) is { Pid: not null } chat:
                Show(chat with { Pid = null, State = HostedState.Idle, Prompts = [], Jobs = [] });
                break;
            case EndHost:
                lock (_gate)
                {
                    _chats.Clear();
                }

                (IsConnected, Runs) = (false, false);
                ConnectionChanged?.Invoke();
                break;
            case EndChat end:
                lock (_gate)
                {
                    _chats.Remove(end.ChatId);
                }

                break;
        }
    }

    public ChatStatus Status(string id) => new(id, 42, HostedState.Idle, time.GetUtcNow(), [], [], [], "", null, null);

    public void Show(ChatStatus chat)
    {
        lock (_gate)
        {
            if (chat is { Pid: null, Ended: null })
            {
                _chats.Remove(chat.ChatId);
            }
            else
            {
                _chats[chat.ChatId] = chat;
            }
        }

        Changed?.Invoke(chat);
    }

    public void Write(string id, string text) => Written?.Invoke(id, text);

    public void Die()
    {
        IReadOnlyList<ChatStatus> chats;
        lock (_gate)
        {
            chats = [.. _chats.Values];
            _chats.Clear();
        }

        (IsConnected, Runs) = (false, false);
        ConnectionChanged?.Invoke();
        Died?.Invoke(chats);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
