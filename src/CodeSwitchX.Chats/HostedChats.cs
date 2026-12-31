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
public sealed record HostedChat(string Id, Guid WorkspaceId, string Folder, DateTimeOffset AddedAt, ChatStatus? Status, string? Trouble = null, bool BeganHere = false)
{
    /// <summary>The messages on their way to it: one at rest takes a few seconds to start.</summary>
    public IReadOnlyList<WaitingMessage> Sending { get; init; } = [];

    /// <summary>Closing it now would cut something off, or lose a message.</summary>
    public bool IsBusy => Status is { AtWork: true } || Sending.Count > 0;
}

/// <summary>A chat's draft as a box takes it over.</summary>
/// <param name="Text">All of it, what came back in front.</param>
/// <param name="Returned">What the chat was sent and did not take, and no box had yet: it did not get there, or its Claude Code ended before.</param>
/// <param name="Reason">Why the last of them did not get there; null when the chat's end says it.</param>
public sealed record TakenDraft(string Text, IReadOnlyList<WaitingMessage> Returned, string? Reason);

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

    /// <summary>A message came back to the chat, and is in front of its draft until a box takes it (<see cref="TakeDraft"/>).</summary>
    event Action<string>? Returned;

    bool Has(string sessionId);

    HostedChat? Get(string sessionId);

    /// <summary>In the order they came.</summary>
    IReadOnlyList<HostedChat> Of(Guid workspaceId);

    /// <summary>Puts a new chat on the list and returns its id. Its Claude Code starts with <see cref="WakeAsync"/> or the first message.</summary>
    Task<string> NewAsync(Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, string? model, string? effort, CancellationToken ct);

    /// <summary>Takes over a chat that began elsewhere and does not run there any more. When only its start fails, it is on the list.</summary>
    /// <param name="folder">Where its conversation began.</param>
    Task ContinueAsync(string sessionId, Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, CancellationToken ct);

    /// <summary>Starts the chat first when it is at rest. A message that does not get there is <see cref="Returned"/>, unless it was cancelled.</summary>
    Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct);

    /// <summary>As <see cref="SendAsync"/>, for what is not the user's own (Raven's, a compaction): one that does not get there is the caller's to tell of.</summary>
    Task SendForAppAsync(string sessionId, string messageId, string text, CancellationToken ct);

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

    /// <summary>Those a stop would cut off, or that wait for the user.</summary>
    IReadOnlyList<HostedChat> AtWork { get; }

    /// <summary>The program the chats run in is an older one, which is replaced once no chat is at work.</summary>
    bool HostIsOutdated { get; }

    /// <summary><see cref="HostIsOutdated"/> may say something else now.</summary>
    event Action? HostChanged;

    /// <summary>Ends the chat's Claude Code, whatever it does; the next message starts it again.</summary>
    Task RestAsync(string sessionId, CancellationToken ct);

    /// <summary>Ends every chat's Claude Code, whatever it does, and the program they run in. The chats stay on the list.</summary>
    Task StopAllAsync(CancellationToken ct);

    /// <summary>What the user wrote in it and has not sent, what came back in front; null for nothing.</summary>
    string? DraftOf(string sessionId);

    /// <summary>For the box the chat is written to in: from here on what came back is the box's, and in the text it saves.</summary>
    TakenDraft TakeDraft(string sessionId);

    /// <param name="text">What the box has. A message that came back and that no box has taken stays in front of it.</param>
    Task SaveDraftAsync(string sessionId, string? text);
}

/// <inheritdoc cref="IHostedChats"/>
public sealed class HostedChats : IHostedChats, IHostedService
{
    /// <summary>A chat with nothing going on for so long has its Claude Code ended: each holds memory, and nobody closes chats.</summary>
    public static readonly TimeSpan RestAfter = TimeSpan.FromMinutes(60);

    private static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(1);

    private readonly IChatHostClient _host;
    private readonly IHostedChatStore _store;
    private readonly Func<SessionEngine> _engine;
    private readonly ChatsElsewhere _elsewhere;
    private readonly Func<string?> _findClaude;
    private readonly Func<string, bool> _hasConversation;
    private readonly TimeProvider _time;
    private readonly ILogger<HostedChats> _logger;
    private readonly TimeSpan _restAfter;
    private readonly Func<string, CancellationToken, Task<SessionSnapshot?>>? _stored;

    /// <summary>One thing at a time is done with a chat, so that two messages start one Claude Code.</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _savingDrafts = new(1, 1);

    /// <summary>For <see cref="_drafts"/> and <see cref="_returned"/>, which make up a draft together.</summary>
    private readonly Lock _draftGate = new();
    private readonly Dictionary<string, string> _drafts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What came back and no box has yet, as they were sent: a box that knows nothing of it must not write over it.</summary>
    private readonly Dictionary<string, (ImmutableList<WaitingMessage> Messages, string? Reason)> _returned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What is on its way to the host is nobody's else: it is stored with the draft, as the app may end first.</summary>
    private readonly ConcurrentDictionary<string, ImmutableList<WaitingMessage>> _sending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How the Claude Code of each chat ended last, for one that ended by itself.</summary>
    private readonly ConcurrentDictionary<string, string> _troubles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the host last said something of a chat: the end of a job, say, which <see cref="ChatStatus.Since"/> does not tell.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _heardOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The messages that went back to the user: an end can be heard of twice.</summary>
    private readonly ConcurrentDictionary<string, bool> _givenBack = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Task, bool> _tidying = new();
    private ITimer? _looks;
    private ImmutableDictionary<string, HostedChatRecord> _list = ImmutableDictionary.Create<string, HostedChatRecord>(StringComparer.OrdinalIgnoreCase);

    /// <param name="engine">Asked for when first needed: the engine asks this list in turn (<see cref="HostedChatTabs"/>).</param>
    /// <param name="findClaude">The <c>claude.exe</c> to start, null when there is none.</param>
    /// <param name="hasConversation">Whether there is a transcript to go on with.</param>
    /// <param name="restAfter"><see cref="RestAfter"/> by default.</param>
    /// <param name="stored">What is stored of a chat the engine does not know: it holds only the last day's.</param>
    public HostedChats(IChatHostClient host, IHostedChatStore store, Func<SessionEngine> engine, ChatsElsewhere elsewhere, Func<string?> findClaude,
        Func<string, bool> hasConversation, TimeProvider time, ILogger<HostedChats> logger, TimeSpan? restAfter = null,
        Func<string, CancellationToken, Task<SessionSnapshot?>>? stored = null)
    {
        _stored = stored;
        _restAfter = restAfter ?? RestAfter;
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
        _host.ConnectionChanged += () => HostChanged?.Invoke();
    }

    public event Action<string>? Changed;

    public event Action<string, string>? Written;

    public event Action<string>? Returned;

    public event Action? HostChanged;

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
                    lock (_draftGate)
                    {
                        _drafts[chat.SessionId] = draft;
                    }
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

        _looks = _time.CreateTimer(_ => _ = LetIdleOnesRestAsync(), null, LookEvery, LookEvery);
    }

    /// <summary>The chats run on.</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _looks?.Dispose();
        return Task.CompletedTask;
    }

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
            var stored = _stored is not null && _engine().Get(sessionId) is null ? await _stored(sessionId, ct).ConfigureAwait(false) : null;
            await ListAsync(NewRecord(sessionId, workspaceId, folder, otherFolders), ct).ConfigureAwait(false);
            _engine().Recall(sessionId, stored); // once it is on the list: before that, one that was closed on purpose has no row to be told of
            _engine().Rest(sessionId); // it ended in VS Code, and goes on here
        }

        await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false);
    }, ct);

    public Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct) => SendAsync(sessionId, messageId, text, isUsers: true, ct);

    public Task SendForAppAsync(string sessionId, string messageId, string text, CancellationToken ct)
    {
        if (text.StartsWith('/'))
        {
            _givenBack[messageId] = true; // a command of the app's (/compact) is never the user's to send
        }

        return SendAsync(sessionId, messageId, text, isUsers: false, ct);
    }

    private async Task SendAsync(string sessionId, string messageId, string text, bool isUsers, CancellationToken ct)
    {
        var message = new WaitingMessage(messageId, text, _time.GetUtcNow());
        _sending.AddOrUpdate(sessionId, [message], (_, others) => others.Add(message));
        try
        {
            await StoreDraftAsync(sessionId).ConfigureAwait(false);
            await InTurnAsync(sessionId, async () =>
            {
                RefuseNewChat(text);
                await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false);
                try
                {
                    await TellHostAsync().ConfigureAwait(false);
                }
                catch (ChatHostException ex) when (ex.Message == Reply.NotRunning)
                {
                    await EnsureRunsAsync(sessionId, ct).ConfigureAwait(false); // it ended just now
                    await TellHostAsync().ConfigureAwait(false);
                }
            }, ct, why => isUsers ? GiveBackAsync(sessionId, [message], why) : Task.CompletedTask).ConfigureAwait(false);
        }
        finally
        {
            _sending.AddOrUpdate(sessionId, [], (_, all) => all.Remove(message));
            await StoreDraftAsync(sessionId).ConfigureAwait(false);
        }

        Task TellHostAsync() => _host.AskAsync(ask => new SendText(ask, sessionId, messageId, text), ct);
    }

    /// <summary>What Raven sent comes back in its words alone: sent again, it is the user's.</summary>
    private static WaitingMessage InWords(WaitingMessage message) => message with { Text = CrossSessionMessage.WordsOf(message.Text) };

    /// <summary>With one of these, Claude Code goes on under another id (measured on 2.1.358), and the app would show the old conversation for good.</summary>
    private static void RefuseNewChat(string text)
    {
        if (text.Trim().Split((char[]?)null, 2)[0].ToLowerInvariant() is "/clear" or "/new" or "/reset")
        {
            throw new YardActionException("That does not work in a chat that runs in CodeSwitchX. Start a new chat instead.");
        }
    }

    public Task WakeAsync(string sessionId, CancellationToken ct) => InTurnAsync(sessionId, () => EnsureRunsAsync(sessionId, ct), ct);

    public Task StopTurnAsync(string sessionId, CancellationToken ct) => TellRunningAsync(ask => new Interrupt(ask, sessionId), ct);

    public Task AnswerAsync(string sessionId, string requestId, string responseJson, CancellationToken ct) =>
        TellRunningAsync(ask => new AnswerPrompt(ask, sessionId, requestId, responseJson), ct);

    public IReadOnlyList<HostedChat> AtWork => [.. Volatile.Read(ref _list).Values.OrderBy(c => c.AddedAt).Select(Shown).Where(c => c.Status is { AtWork: true })];

    public bool HostIsOutdated => _host.IsOutdated;

    public Task RestAsync(string sessionId, CancellationToken ct) => InTurnAsync(sessionId, () => RestInTurnAsync(sessionId, ct), ct);

    public async Task StopAllAsync(CancellationToken ct)
    {
        try
        {
            await _host.ConnectAsync(start: false, ct).ConfigureAwait(false);
            if (!_host.IsConnected)
            {
                return;
            }

            // Kept before: as the app ends, nobody may hear the host's word on each chat's end any more.
            var last = _host.Chats.Values.Where(c => Has(c.ChatId)).ToList();
            await _host.AskAsync(ask => new EndHost(ask, EvenAtWork: true), ct).ConfigureAwait(false);
            foreach (var chat in last)
            {
                Tidy(chat with { Ended = null });
            }

            await Task.WhenAll(_tidying.Keys).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ChatHostException ex)
        {
            throw new YardActionException(ex.Message);
        }
    }

    public Task CloseAsync(string sessionId, CancellationToken ct) => InTurnAsync(sessionId, () => CloseInTurnAsync(sessionId, ct), ct);

    public bool IsUnused(string sessionId) =>
        Get(sessionId) is { BeganHere: true, Status: null or { AtWork: false }, Sending.Count: 0 } && string.IsNullOrWhiteSpace(DraftOf(sessionId)) && !_hasConversation(sessionId);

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

    private Task RestInTurnAsync(string sessionId, CancellationToken ct) => _host.Chats.GetValueOrDefault(sessionId) is { Pid: not null }
        ? _host.AskAsync(ask => new EndChat(ask, sessionId), ct)
        : Task.CompletedTask;

    private async Task LetIdleOnesRestAsync()
    {
        foreach (var chat in _host.Chats.Values.Where(c => Has(c.ChatId) && IdleTooLong(c)))
        {
            try
            {
                // In its turn: a message sent to it just now is on its way first.
                await InTurnAsync(chat.ChatId, () => _host.Chats.GetValueOrDefault(chat.ChatId) is { } now && IdleTooLong(now)
                    ? RestInTurnAsync(chat.ChatId, CancellationToken.None)
                    : Task.CompletedTask, CancellationToken.None).ConfigureAwait(false);
            }
            catch (YardActionException ex)
            {
                _logger.LogWarning("The idle chat {SessionId} was not put to rest: {Reason}", chat.ChatId, ex.Message);
            }
        }
    }

    private bool IdleTooLong(ChatStatus chat)
    {
        if (chat is not { Pid: not null, AtWork: false })
        {
            return false;
        }

        var since = _heardOf.TryGetValue(chat.ChatId, out var heard) && heard > chat.Since ? heard : chat.Since;
        return _time.GetUtcNow() - since >= _restAfter;
    }

    private async Task CloseInTurnAsync(string sessionId, CancellationToken ct)
    {
        if (!Has(sessionId))
        {
            return;
        }

        await _store.RemoveAsync(sessionId, ct).ConfigureAwait(false);
        ImmutableInterlocked.TryRemove(ref _list, sessionId, out _); // first, so that the end of its process is the chat's end
        lock (_draftGate)
        {
            _drafts.Remove(sessionId);
            _returned.Remove(sessionId);
        }

        _sending.TryRemove(sessionId, out _);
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

    public string? DraftOf(string sessionId)
    {
        lock (_draftGate)
        {
            return Joined(_returned.TryGetValue(sessionId, out var back) ? back.Messages : [], _drafts.GetValueOrDefault(sessionId));
        }
    }

    public TakenDraft TakeDraft(string sessionId)
    {
        lock (_draftGate)
        {
            var (messages, reason) = _returned.Remove(sessionId, out var back) ? back : ([], null);
            if (Joined(messages, _drafts.GetValueOrDefault(sessionId)) is not { } text)
            {
                return new TakenDraft("", messages, reason);
            }

            _drafts[sessionId] = text;
            return new TakenDraft(text, messages, reason);
        }
    }

    public Task SaveDraftAsync(string sessionId, string? text)
    {
        lock (_draftGate)
        {
            if (!Has(sessionId) || (_drafts.GetValueOrDefault(sessionId) ?? "") == (text ?? ""))
            {
                return Task.CompletedTask;
            }

            if (string.IsNullOrEmpty(text))
            {
                _drafts.Remove(sessionId);
            }
            else
            {
                _drafts[sessionId] = text;
            }
        }

        return StoreDraftAsync(sessionId);
    }

    private HostedChat Shown(HostedChatRecord chat) =>
        _host.Chats.GetValueOrDefault(chat.SessionId) is { Pid: not null } status
            ? new HostedChat(chat.SessionId, chat.WorkspaceId, chat.Folder, chat.AddedAt, status, BeganHere: chat.BeganHere) { Sending = SendingTo(chat.SessionId) }
            : new HostedChat(chat.SessionId, chat.WorkspaceId, chat.Folder, chat.AddedAt, Status: null, _troubles.GetValueOrDefault(chat.SessionId), chat.BeganHere) { Sending = SendingTo(chat.SessionId) };

    private IReadOnlyList<WaitingMessage> SendingTo(string sessionId) => _sending.GetValueOrDefault(sessionId) ?? [];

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

    private void RefuseInVsCode(string sessionId)
    {
        if (_elsewhere.InVsCode(sessionId))
        {
            throw new YardActionException("This chat is open in VS Code. Close it there first.");
        }
    }

    private void RefuseElsewhere(string sessionId)
    {
        RefuseInVsCode(sessionId);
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
            RefuseInVsCode(sessionId); // opened there meanwhile: from now on two Claude Codes would write it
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

    /// <param name="failed">Told why, still in the turn; not when it was cancelled.</param>
    private async Task InTurnAsync(string sessionId, Func<Task> act, CancellationToken ct, Func<string, Task>? failed = null)
    {
        var turn = _turns.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await act().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var why = ex.Message;
            if (ex is OperationCanceledException)
            {
                why = "That did not get there: CodeSwitchX is closing."; // nobody called it off: the app lets go of the host as it ends
            }
            else if (ex is not (ChatHostException or YardActionException))
            {
                _logger.LogError(ex, "Something went wrong with the chat {SessionId}", sessionId);
                why = $"That did not work: {why}";
            }

            if (failed is not null)
            {
                await failed(why).ConfigureAwait(false);
            }

            if (ex is YardActionException)
            {
                throw;
            }

            throw new YardActionException(why);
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

        _heardOf[status.ChatId] = _time.GetUtcNow();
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

            Tidy(status);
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

            Tidy(chat with { Ended = null });
            Changed?.Invoke(chat.ChatId);
        }
    }

    private void Tidy(ChatStatus ended)
    {
        var tidying = GiveBackAsync(ended);
        _tidying[tidying] = true;
        _ = tidying.ContinueWith(t => _tidying.TryRemove(t, out _), TaskScheduler.Default);
    }

    /// <summary>What was sent and never taken goes back to the user, and only then the host may forget it.</summary>
    private async Task GiveBackAsync(ChatStatus ended)
    {
        var id = ended.ChatId;
        try
        {
            await GiveBackAsync(id, ended.Waiting, reason: null).ConfigureAwait(false);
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

    /// <summary>First to the draft: between the two, the app that ends has it twice rather than not at all.</summary>
    private async Task GiveBackAsync(string sessionId, IReadOnlyList<WaitingMessage> messages, string? reason)
    {
        List<WaitingMessage> back = [.. messages.Where(m => _givenBack.TryAdd(m.Id, true)).Select(InWords)];
        if (back.Count == 0)
        {
            return;
        }

        lock (_draftGate)
        {
            if (!Has(sessionId))
            {
                return; // closed by the user
            }

            var before = _returned.TryGetValue(sessionId, out var waiting) ? waiting : ([], null);
            _returned[sessionId] = ([.. before.Messages.Concat(back).OrderBy(m => m.SentAt)], reason ?? before.Reason);
        }

        _sending.AddOrUpdate(sessionId, [], (_, all) => all.RemoveAll(m => back.Exists(b => b.Id == m.Id)));
        Returned?.Invoke(sessionId);
        await StoreDraftAsync(sessionId).ConfigureAwait(false);
    }

    private static string? Joined(IEnumerable<WaitingMessage> messages, string? draft) =>
        string.Join("\n\n", messages.Select(m => m.Text).Append(draft).Where(t => !string.IsNullOrEmpty(t))) is { Length: > 0 } text ? text : null;

    /// <summary>One at a time, each the newest there is, so that an older one is never written over a newer.</summary>
    private async Task StoreDraftAsync(string sessionId)
    {
        await _savingDrafts.WaitAsync().ConfigureAwait(false);
        try
        {
            var draft = Joined(SendingTo(sessionId).Where(m => !_givenBack.ContainsKey(m.Id)).Select(InWords), DraftOf(sessionId));
            await _store.SaveDraftAsync(sessionId, draft).ConfigureAwait(false);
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
