using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.UI.Tests;

/// <summary>The chats that run in CodeSwitchX, as a test puts them, and what was asked of them.</summary>
internal sealed class FakeHostedChats : IHostedChats
{
    private readonly Lock _gate = new();
    private readonly List<HostedChat> _chats = [];
    private readonly Dictionary<string, string?> _drafts = [];
    private readonly Dictionary<string, (List<WaitingMessage> Messages, string? Reason)> _returned = [];

    public event Action<string>? Changed;

    public event Action<string, string>? Written;

    public event Action<string>? Returned;

    /// <summary>"send a: Brighter" and so on, in their order.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>What an ask fails with, or waits for; null for neither.</summary>
    public Func<string, Task>? On { get; set; }

    public static ChatStatus Status(string id, HostedState state = HostedState.Idle, DateTimeOffset since = default) => new(id, 42, state, since, [], [], [], "", null, null);

    public void Put(HostedChat chat)
    {
        lock (_gate)
        {
            var at = _chats.FindIndex(c => c.Id == chat.Id);
            if (at < 0)
            {
                _chats.Add(chat);
            }
            else
            {
                _chats[at] = chat;
            }
        }

        Changed?.Invoke(chat.Id);
    }

    public void Take(string id)
    {
        lock (_gate)
        {
            _chats.RemoveAll(c => c.Id == id);
        }

        Changed?.Invoke(id);
    }

    public void Show(ChatStatus status) => Put(Get(status.ChatId)! with { Status = status });

    /// <summary>The chat asks this and nothing else.</summary>
    public void Ask(string id, params HostedPrompt[] prompts) =>
        Show(Status(id, prompts.Length > 0 ? HostedState.Waiting : HostedState.Working) with { Prompts = [.. prompts] });

    /// <param name="all">What the answer says with it.</param>
    public void Write(string id, string text, string all)
    {
        lock (_gate)
        {
            var at = _chats.FindIndex(c => c.Id == id);
            _chats[at] = _chats[at] with { Status = _chats[at].Status! with { LiveText = all } };
        }

        Written?.Invoke(id, text);
    }

    public string? LastMessageId { get; private set; }

    /// <param name="heard">Whether the event comes with it; false for one that comes too late.</param>
    public void Return(string sessionId, WaitingMessage message, string? reason = null, bool heard = true)
    {
        lock (_gate)
        {
            _returned[sessionId] = ([.. _returned.GetValueOrDefault(sessionId).Messages ?? [], message], reason);
        }

        if (heard)
        {
            Returned?.Invoke(sessionId);
        }
    }

    public bool Has(string sessionId) => Get(sessionId) is not null;

    public HostedChat? Get(string sessionId)
    {
        lock (_gate)
        {
            return _chats.Find(c => c.Id == sessionId);
        }
    }

    public IReadOnlyList<HostedChat> Of(Guid workspaceId)
    {
        lock (_gate)
        {
            return [.. _chats.Where(c => c.WorkspaceId == workspaceId)];
        }
    }

    public async Task<string> NewAsync(Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, string? model, string? effort, CancellationToken ct)
    {
        await AskAsync($"new {folder} [{string.Join(", ", otherFolders)}]");
        var id = Guid.NewGuid().ToString();
        LastNew = id;
        Put(new HostedChat(id, workspaceId, folder, DateTimeOffset.MinValue, null, BeganHere: true));
        return id;
    }

    public async Task ContinueAsync(string sessionId, Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, CancellationToken ct)
    {
        await AskAsync($"continue {sessionId} in {folder} [{string.Join(", ", otherFolders)}]");
        Put(new HostedChat(sessionId, workspaceId, folder, DateTimeOffset.MinValue, Status(sessionId)));
    }

    public async Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct)
    {
        LastMessageId = messageId;
        var message = new WaitingMessage(messageId, text, default);
        Sending(sessionId, s => [.. s, message]);
        try
        {
            await AskAsync($"send {sessionId}: {text}");
        }
        catch (Exception ex)
        {
            Sending(sessionId, s => [.. s.Where(m => m != message)]);
            Return(sessionId, message, ex.Message);
            throw;
        }

        Sending(sessionId, s => [.. s.Where(m => m != message)]);
    }

    public Task SendForAppAsync(string sessionId, string messageId, string text, CancellationToken ct)
    {
        LastMessageId = messageId;
        return AskAsync($"send {sessionId}: {text}");
    }

    private void Sending(string sessionId, Func<IReadOnlyList<WaitingMessage>, IReadOnlyList<WaitingMessage>> change)
    {
        lock (_gate)
        {
            var at = _chats.FindIndex(c => c.Id == sessionId);
            if (at >= 0)
            {
                _chats[at] = _chats[at] with { Sending = change(_chats[at].Sending) };
            }
        }
    }

    public Task WakeAsync(string sessionId, CancellationToken ct) => AskAsync($"wake {sessionId}");

    public Task StopTurnAsync(string sessionId, CancellationToken ct) => AskAsync($"stop {sessionId}");

    public Task AnswerAsync(string sessionId, string requestId, string responseJson, CancellationToken ct) => AskAsync($"answer {sessionId} {requestId}: {responseJson}");

    public async Task CloseAsync(string sessionId, CancellationToken ct)
    {
        await AskAsync($"close {sessionId}");
        Take(sessionId);
    }

    public async Task CloseAllOfAsync(Guid workspaceId, CancellationToken ct)
    {
        foreach (var chat in Of(workspaceId))
        {
            await CloseAsync(chat.Id, ct);
        }
    }

    /// <summary>The new chats something was said in.</summary>
    public HashSet<string> Used { get; } = [];

    public string? LastNew { get; private set; }

    public bool IsUnused(string sessionId) => Get(sessionId) is { BeganHere: true } && !Used.Contains(sessionId) && string.IsNullOrWhiteSpace(DraftOf(sessionId));

    public Task CloseUnusedAsync(string sessionId) => IsUnused(sessionId) ? CloseAsync(sessionId, CancellationToken.None) : Task.CompletedTask;

    public IReadOnlyList<HostedChat> AtWork
    {
        get
        {
            lock (_gate)
            {
                return [.. _chats.Where(c => c.Status is { AtWork: true })];
            }
        }
    }

    public bool HostIsOutdated { get; private set; }

    public event Action? HostChanged;

    public void Outdate(bool value)
    {
        HostIsOutdated = value;
        HostChanged?.Invoke();
    }

    public async Task RestAsync(string sessionId, CancellationToken ct)
    {
        await AskAsync($"rest {sessionId}");
        Put(Get(sessionId)! with { Status = null });
    }

    public Task StopAllAsync(CancellationToken ct) => AskAsync("stop all");

    public string? DraftOf(string sessionId)
    {
        lock (_gate)
        {
            var parts = (_returned.GetValueOrDefault(sessionId).Messages ?? []).Select(m => m.Text).Append(_drafts.GetValueOrDefault(sessionId));
            return string.Join("\n\n", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : null;
        }
    }

    public TakenDraft TakeDraft(string sessionId)
    {
        lock (_gate)
        {
            var text = DraftOf(sessionId);
            _drafts[sessionId] = text;
            return _returned.Remove(sessionId, out var back) ? new TakenDraft(text ?? "", back.Messages, back.Reason) : new TakenDraft(text ?? "", [], null);
        }
    }

    public Task SaveDraftAsync(string sessionId, string? text)
    {
        _drafts[sessionId] = text;
        return Task.CompletedTask;
    }

    private Task AskAsync(string what)
    {
        lock (_gate)
        {
            Asked.Add(what);
        }

        return On?.Invoke(what) ?? Task.CompletedTask;
    }
}
