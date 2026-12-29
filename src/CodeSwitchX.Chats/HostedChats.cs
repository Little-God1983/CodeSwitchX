using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Chats;

/// <summary>A chat that runs in CodeSwitchX.</summary>
/// <param name="Status">Null while its Claude Code does not run: at rest.</param>
/// <param name="Trouble">How its Claude Code ended by itself, for the user; null once it runs again.</param>
/// <param name="BeganHere">It was started here, so VS Code never lists it; not one of VS Code's taken over.</param>
public sealed record HostedChat(string Id, Guid WorkspaceId, string Folder, DateTimeOffset AddedAt, ChatStatus? Status, string? Trouble = null, bool BeganHere = false);

/// <summary>What a chat was sent and had not taken when its Claude Code ended.</summary>
public sealed class ReturnedText(string sessionId, IReadOnlyList<WaitingMessage> messages)
{
    public string SessionId => sessionId;

    public IReadOnlyList<WaitingMessage> Messages => messages;

    public string Text => string.Join("\n\n", messages.Select(m => m.Text));

    /// <summary>Set by whoever shows it to the user, before the event returns; else it goes in front of the chat's saved draft.</summary>
    public bool IsTaken { get; set; }
}

/// <summary>Whether a conversation runs in a Claude Code that is not the app's: two would write one conversation.</summary>
public sealed record ChatsElsewhere(Func<string, bool> InVsCode, Func<string, bool> InTerminal);

/// <summary>
/// The chats that run in CodeSwitchX (#530): on the list from their start until the user closes them, while their Claude Code comes and goes. What goes
/// wrong is a <see cref="YardActionException"/> made for the user.
/// </summary>
public interface IHostedChats
{
    // The events come on any thread.

    /// <summary>A chat came, went, or stands elsewhere.</summary>
    event Action<string>? Changed;

    /// <summary>A chat, and what to add to its <see cref="ChatStatus.LiveText"/>.</summary>
    event Action<string, string>? Written;

    event Action<ReturnedText>? Returned;

    bool Has(string sessionId);

    HostedChat? Get(string sessionId);

    /// <summary>In the order they came.</summary>
    IReadOnlyList<HostedChat> Of(Guid workspaceId);

    /// <summary>Puts a new chat on the list and returns its id. Its Claude Code starts with <see cref="WakeAsync"/> or the first message.</summary>
    Task<string> NewAsync(Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, string? model, string? effort, CancellationToken ct);

    /// <summary>Takes over a chat that began elsewhere and does not run there any more. When only its start fails, it is on the list.</summary>
    /// <param name="folder">Where its conversation began.</param>
    Task ContinueAsync(string sessionId, Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, CancellationToken ct);

    /// <summary>Starts the chat first when it is at rest.</summary>
    Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct);

    /// <summary>Starts the chat's Claude Code, unless it runs.</summary>
    Task WakeAsync(string sessionId, CancellationToken ct);

    Task StopTurnAsync(string sessionId, CancellationToken ct);

    /// <summary>Does nothing when the prompt is not open any more.</summary>
    Task AnswerAsync(string sessionId, string requestId, string responseJson, CancellationToken ct);

    /// <summary>Its conversation stays on disk.</summary>
    Task CloseAsync(string sessionId, CancellationToken ct);

    Task CloseAllOfAsync(Guid workspaceId, CancellationToken ct);

    /// <summary>It began here, and nobody said anything in it or wrote something to send.</summary>
    bool IsUnused(string sessionId);

    /// <summary>Closes the chat if it is unused still. Never fails: it is logged, and the chat stays.</summary>
    Task CloseUnusedAsync(string sessionId);

    /// <summary>What the user wrote in it and has not sent; null for nothing.</summary>
    string? DraftOf(string sessionId);

    Task SaveDraftAsync(string sessionId, string? text);
}

/// <inheritdoc cref="IHostedChats"/>
public sealed class HostedChats : IHostedChats, IHostedService
{
    private readonly IChatHostClient _host;
    private readonly IHostedChatStore _store;
    private readonly Func<SessionEngine> _engine;
    private readonly ChatsElsewhere _elsewhere;
    private readonly Func<string?> _findClaude;
    private readonly Func<string, bool> _hasConversation;
    private readonly TimeProvider _time;
    private readonly ILogger<HostedChats> _logger;

    /// <summary>One thing at a time is done with a chat, so that two messages start one Claude Code.</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _savingDrafts = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _drafts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How the Claude Code of each chat ended last, for one that ended by itself.</summary>
    private readonly ConcurrentDictionary<string, string> _troubles = new(StringComparer.OrdinalIgnoreCase);
    private ImmutableDictionary<string, HostedChatRecord> _list = ImmutableDictionary.Create<string, HostedChatRecord>(StringComparer.OrdinalIgnoreCase);

    /// <param name="engine">Asked for when first needed: the engine asks this list in turn (<see cref="HostedChatTabs"/>).</param>
    /// <param name="findClaude">The <c>claude.exe</c> to start, null when there is none.</param>
    /// <param name="hasConversation">Whether there is a transcript to go on with.</param>
    public HostedChats(IChatHostClient host, IHostedChatStore store, Func<SessionEngine> engine, ChatsElsewhere elsewhere, Func<string?> findClaude,
        Func<string, bool> hasConversation, TimeProvider time, ILogger<HostedChats> logger)
    {
        _host = host;
        _store = store;
        _engine = engine;
        _elsewhere = elsewhere;
        _findClaude = findClaude;
        _hasConversation = hasConversation;
        _time = time;
        _logger = logger;
        _host.Changed += OnChanged;
        _host.Written += OnWritten;
        _host.Died += OnDied;
    }

    public event Action<string>? Changed;

    public event Action<string, string>? Written;

    public event Action<ReturnedText>? Returned;

    /// <summary>
    /// Before the session engine takes up where the last run left it, which asks what these chats do now. A host is looked for only when there is a
    /// chat it could run, and started only when one is needed.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var chat in await _store.LoadAsync(cancellationToken).ConfigureAwait(false))
            {
                Add(chat);
                if (chat.Draft is { Length: > 0 } draft)
                {
                    _drafts[chat.SessionId] = draft;
                }
            }

            if (!_list.IsEmpty)
            {
                await _host.ConnectAsync(start: false, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The chats that run in CodeSwitchX could not be taken up; {Count} are on the list", _list.Count);
        }
    }

    /// <summary>The chats run on.</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public bool Has(string sessionId) => Volatile.Read(ref _list).ContainsKey(sessionId);

    public HostedChat? Get(string sessionId) => Volatile.Read(ref _list).GetValueOrDefault(sessionId) is { } chat ? Shown(chat) : null;

    public IReadOnlyList<HostedChat> Of(Guid workspaceId) =>
        [.. Volatile.Read(ref _list).Values.Where(c => c.WorkspaceId == workspaceId).OrderBy(c => c.AddedAt).Select(Shown)];

    public async Task<string> NewAsync(Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, string? model, string? effort, CancellationToken ct)
    {
        var chat = NewRecord(Guid.NewGuid().ToString(), workspaceId, folder, otherFolders);
        (chat.Model, chat.Effort, chat.BeganHere) = (model, effort, true);
        await InTurnAsync(chat.SessionId, () => ListAsync(chat, ct), ct).ConfigureAwait(false);
        return chat.SessionId;
    }

    public Task ContinueAsync(string sessionId, Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, CancellationToken ct) => InTurnAsync(sessionId, async () =>
    {
        if (!Has(sessionId))
        {
            RefuseElsewhere(sessionId);
            await ListAsync(NewRecord(sessionId, workspaceId, folder, otherFolders), ct).ConfigureAwait(false);
            _engine().Rest(sessionId); // it ended in VS Code, and goes on here
        }

        await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false);
    }, ct);

    public Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct) => InTurnAsync(sessionId, async () =>
    {
        await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false);
        try
        {
            await SendAsync().ConfigureAwait(false);
        }
        catch (ChatHostException ex) when (ex.Message == Reply.NotRunning)
        {
            await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false); // it ended just now
            await SendAsync().ConfigureAwait(false);
        }

        Task SendAsync() => _host.AskAsync(ask => new SendText(ask, sessionId, messageId, text), ct);
    }, ct);

    public Task WakeAsync(string sessionId, CancellationToken ct) => InTurnAsync(sessionId, () => EnsureRunsAsync(sessionId, ct), ct);

    public Task StopTurnAsync(string sessionId, CancellationToken ct) => TellRunningAsync(ask => new Interrupt(ask, sessionId), ct);

    public Task AnswerAsync(string sessionId, string requestId, string responseJson, CancellationToken ct) =>
        TellRunningAsync(ask => new AnswerPrompt(ask, sessionId, requestId, responseJson), ct);

    public Task CloseAsync(string sessionId, CancellationToken ct) => InTurnAsync(sessionId, () => CloseInTurnAsync(sessionId, ct), ct);

    public bool IsUnused(string sessionId) =>
        Get(sessionId) is { BeganHere: true, Status: null or { AtWork: false } } && string.IsNullOrWhiteSpace(DraftOf(sessionId)) && !_hasConversation(sessionId);

    public async Task CloseUnusedAsync(string sessionId)
    {
        if (!Has(sessionId))
        {
            return;
        }

        try
        {
            // In its turn: a message sent to it just now is on its way first.
            await InTurnAsync(sessionId, () => IsUnused(sessionId) ? CloseInTurnAsync(sessionId, CancellationToken.None) : Task.CompletedTask, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The chat {SessionId}, in which nothing was said, was not closed", sessionId);
        }
    }

    private async Task CloseInTurnAsync(string sessionId, CancellationToken ct)
    {
        if (!Has(sessionId))
        {
            return;
        }

        await _store.RemoveAsync(sessionId, ct).ConfigureAwait(false);
        ImmutableInterlocked.TryRemove(ref _list, sessionId, out _); // first, so that the end of its process is the chat's end
        _drafts.TryRemove(sessionId, out _);
        _troubles.TryRemove(sessionId, out _);
        Changed?.Invoke(sessionId);
        try
        {
            await _host.ConnectAsync(start: false, CancellationToken.None).ConfigureAwait(false);
            if (_host.IsConnected)
            {
                await _host.AskAsync(ask => new EndChat(ask, sessionId), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (ChatHostException ex)
        {
            _logger.LogWarning("The Claude Code of the closed chat {SessionId} was not ended: {Reason}", sessionId, ex.Message);
        }

        _engine().End(sessionId);
    }

    public async Task CloseAllOfAsync(Guid workspaceId, CancellationToken ct) => await Task.WhenAll(Of(workspaceId).Select(c => CloseAsync(c.Id, ct))).ConfigureAwait(false);

    public string? DraftOf(string sessionId) => _drafts.GetValueOrDefault(sessionId);

    public Task SaveDraftAsync(string sessionId, string? text)
    {
        if (!Has(sessionId) || (_drafts.GetValueOrDefault(sessionId) ?? "") == (text ?? ""))
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrEmpty(text))
        {
            _drafts.TryRemove(sessionId, out _);
        }
        else
        {
            _drafts[sessionId] = text;
        }

        return StoreDraftAsync(sessionId);
    }

    private HostedChat Shown(HostedChatRecord chat) =>
        _host.Chats.GetValueOrDefault(chat.SessionId) is { Pid: not null } status
            ? new HostedChat(chat.SessionId, chat.WorkspaceId, chat.Folder, chat.AddedAt, status, BeganHere: chat.BeganHere)
            : new HostedChat(chat.SessionId, chat.WorkspaceId, chat.Folder, chat.AddedAt, Status: null, _troubles.GetValueOrDefault(chat.SessionId), chat.BeganHere);

    private HostedChatRecord NewRecord(string sessionId, Guid workspaceId, string folder, IReadOnlyList<string> otherFolders) => new()
    {
        SessionId = sessionId,
        WorkspaceId = workspaceId,
        Folder = folder,
        OtherFolders = otherFolders.Count > 0 ? JsonSerializer.Serialize(otherFolders) : null,
        AddedAt = _time.GetUtcNow(),
    };

    private async Task ListAsync(HostedChatRecord chat, CancellationToken ct)
    {
        await _store.SaveAsync(chat, ct).ConfigureAwait(false);
        Add(chat);
        Changed?.Invoke(chat.SessionId);
    }

    private void Add(HostedChatRecord chat)
    {
        ImmutableInterlocked.AddOrUpdate(ref _list, chat.SessionId, chat, (_, _) => chat);
        _engine().Claim(chat.SessionId, chat.WorkspaceId);
    }

    private void RefuseElsewhere(string sessionId)
    {
        if (_elsewhere.InVsCode(sessionId))
        {
            throw new YardActionException("This chat is open in VS Code. Close it there first.");
        }

        if (_elsewhere.InTerminal(sessionId))
        {
            throw new YardActionException("This chat runs in a terminal. Close it there first.");
        }
    }

    /// <summary>
    /// In the chat's turn. The host is asked first, and only when it does not run the chat, Claude Code's own list: that has the host's processes too,
    /// as such that run in no VS Code.
    /// </summary>
    private async Task EnsureRunsAsync(string sessionId, CancellationToken ct)
    {
        var chat = Volatile.Read(ref _list).GetValueOrDefault(sessionId) ?? throw new YardActionException("This chat does not run in CodeSwitchX any more.");
        await _host.ConnectAsync(start: false, ct).ConfigureAwait(false);
        if (_host.Chats.GetValueOrDefault(sessionId) is { Pid: not null })
        {
            return;
        }

        RefuseElsewhere(sessionId);
        var exe = _findClaude() ?? throw new YardActionException("Claude Code was not found on this PC.");
        if (!Directory.Exists(chat.Folder))
        {
            throw new YardActionException($"The folder this chat runs in, {chat.Folder}, no longer exists.");
        }

        await _host.ConnectAsync(start: true, ct).ConfigureAwait(false);
        var others = chat.OtherFolders is { } json ? JsonSerializer.Deserialize<string[]>(json) ?? [] : [];
        await _host.AskAsync(ask => new StartChat(ask, sessionId, exe, chat.Folder, others, _hasConversation(sessionId), chat.Model, chat.Effort), ct).ConfigureAwait(false);
    }

    /// <summary>What it asks of a chat, or of a prompt, that is gone meanwhile is done already.</summary>
    private async Task TellRunningAsync(Func<string, HostMessage> message, CancellationToken ct)
    {
        try
        {
            await _host.AskAsync(message, ct).ConfigureAwait(false);
        }
        catch (ChatHostException ex) when (ex.Message is Reply.NotRunning or Reply.PromptGone)
        {
            _logger.LogDebug("Nothing to tell the chat: {Reason}", ex.Message);
        }
        catch (ChatHostException ex)
        {
            throw new YardActionException(ex.Message);
        }
    }

    private async Task InTurnAsync(string sessionId, Func<Task> act, CancellationToken ct)
    {
        var turn = _turns.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await act().ConfigureAwait(false);
        }
        catch (ChatHostException ex)
        {
            throw new YardActionException(ex.Message);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or YardActionException))
        {
            _logger.LogError(ex, "Something went wrong with the chat {SessionId}", sessionId);
            throw new YardActionException($"That did not work: {ex.Message}");
        }
        finally
        {
            turn.Release();
        }
    }

    private void OnWritten(string sessionId, string text)
    {
        if (Has(sessionId))
        {
            Written?.Invoke(sessionId, text);
        }
    }

    private void OnChanged(ChatStatus status)
    {
        if (!Has(status.ChatId))
        {
            return; // closed, or of another CodeSwitchX of the user's
        }

        if (status.Pid is null)
        {
            if (status.Ended is { } why)
            {
                CutOff(status.ChatId, $"Its Claude Code ended: {why}. Your next message starts it again.");
            }
            else
            {
                _engine().Rest(status.ChatId);
            }

            _ = GiveBackAsync(status);
        }

        Changed?.Invoke(status.ChatId);
    }

    private void CutOff(string sessionId, string why)
    {
        _troubles[sessionId] = why;
        _engine().CutOff(sessionId, why);
    }

    private void OnDied(IReadOnlyList<ChatStatus> chats)
    {
        foreach (var chat in chats.Where(c => Has(c.ChatId)))
        {
            if (chat.AtWork)
            {
                CutOff(chat.ChatId, "The chat was cut off. Your next message continues it.");
            }
            else
            {
                _engine().Rest(chat.ChatId);
            }

            _ = GiveBackAsync(chat with { Ended = null });
            Changed?.Invoke(chat.ChatId);
        }
    }

    /// <summary>What was sent and never taken goes back to the user, and only then the host may forget it.</summary>
    private async Task GiveBackAsync(ChatStatus ended)
    {
        var id = ended.ChatId;
        try
        {
            if (ended.Waiting.Count > 0)
            {
                var returned = new ReturnedText(id, ended.Waiting);
                Returned?.Invoke(returned);
                if (!returned.IsTaken)
                {
                    await SaveDraftAsync(id, _drafts.GetValueOrDefault(id) is { Length: > 0 } draft ? $"{returned.Text}\n\n{draft}" : returned.Text).ConfigureAwait(false);
                }
            }

            if (ended.Ended is not null)
            {
                await InTurnAsync(id, async () =>
                {
                    if (_host.Chats.GetValueOrDefault(id) is { Pid: null })
                    {
                        await _host.AskAsync(ask => new EndChat(ask, id), CancellationToken.None).ConfigureAwait(false);
                    }
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The end of the chat {SessionId} was not tidied up", id);
        }
    }

    /// <summary>One at a time, each the newest there is, so that an older one is never written over a newer.</summary>
    private async Task StoreDraftAsync(string sessionId)
    {
        await _savingDrafts.WaitAsync().ConfigureAwait(false);
        try
        {
            await _store.SaveDraftAsync(sessionId, _drafts.GetValueOrDefault(sessionId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "What is written in the chat {SessionId} was not saved", sessionId);
        }
        finally
        {
            _savingDrafts.Release();
        }
    }
}
