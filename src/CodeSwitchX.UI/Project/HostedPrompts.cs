using System.IO;
using System.Text;
using System.Text.Json;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Hooks;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// What the chats that run in CodeSwitchX ask, and the way back for the answers (#530). The chat host has the prompts, without a time limit; the Yard
/// is told here that a chat waits, as its hooks tell it of a chat in VS Code. Each is offered to Raven too (#531), and answered in the chat or on her card,
/// whichever comes first. Any thread.
/// </summary>
public sealed class HostedPrompts
{
    private const string Denied = "The user denied this";

    private readonly IHostedChats _hosted;
    private readonly ChatAsks _asks;
    private readonly IEventBus _bus;
    private readonly TimeProvider _time;
    private readonly ILogger<HostedPrompts> _logger;
    private readonly Lock _lock = new();

    /// <summary>The prompts the Yard was told of, by their chat.</summary>
    private readonly Dictionary<string, IReadOnlyList<ChatAsk>> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

    public HostedPrompts(IHostedChats hosted, ChatAsks asks, IEventBus bus, TimeProvider time, ILogger<HostedPrompts> logger)
    {
        _asks = asks;
        _logger = logger;
        _hosted = hosted;
        _bus = bus;
        _time = time;
        _hosted.Changed += Look;
        foreach (var chat in _hosted.AtWork)
        {
            Look(chat.Id); // it asked before the app was started anew
        }
    }

    /// <summary>A prompt of the chat came or went.</summary>
    public event Action<string>? Changed;

    /// <summary>What the chat asks now, in the order it came.</summary>
    public IReadOnlyList<ChatAsk> Open(string chatId)
    {
        lock (_lock)
        {
            return Read(_hosted.Get(chatId));
        }
    }

    /// <summary>Raven may take now what she did not before (<see cref="ChatAsks.Takes"/>), and holds nothing twice.</summary>
    public void OfferAgain()
    {
        IReadOnlyList<ChatAsk> open;
        lock (_lock)
        {
            open = [.. _open.Values.SelectMany(asks => asks).Where(a => !_answered.Contains(a.Id))]; // one answered goes with the host's next word
        }

        foreach (var ask in open)
        {
            _ = OfferAsync(ask);
        }
    }

    /// <summary>Raven holds the ask until it is answered, there or in the chat, or let go. Never fails.</summary>
    private async Task OfferAsync(ChatAsk ask)
    {
        try
        {
            var holding = _asks.HoldAsync(ask, CancellationToken.None);
            if (!IsOpen(ask))
            {
                _asks.EndInChat(ask.Id, answered: false); // it went before she held it
            }

            switch (await holding.ConfigureAwait(false))
            {
                case { Answers: { } answers }:
                    await RespondAsync(ask, answers).ConfigureAwait(false);
                    break;
                case { Permit: var (allow, message, always) }:
                    await RespondAsync(ask, allow, message == ChatAsks.DeniedMessage ? null : message, always).ConfigureAwait(false);
                    break;
            }
        }
        catch (YardActionException ex)
        {
            _logger.LogWarning("Raven's answer did not reach the chat {SessionId}, and she asks again: {Reason}", ask.SessionId, ex.Message);
            if (IsOpen(ask))
            {
                _ = OfferAsync(ask);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "What the chat {SessionId} asks could not be offered to Raven", ask.SessionId);
        }
    }

    private bool IsOpen(ChatAsk ask) => _hosted.Get(ask.SessionId)?.Status?.Prompts.Any(p => p.RequestId == ask.Id) == true;

    /// <summary>One answer per question, in their order. Does nothing when the prompt is gone or answered.</summary>
    /// <exception cref="YardActionException">The answer did not get there.</exception>
    public Task AnswerAsync(ChatAsk ask, IReadOnlyList<string> answers) => InChatAsync(ask, () => RespondAsync(ask, answers));

    /// <summary>Raven lets it go first, so that no yes of hers comes between; one that did not get there is hers again.</summary>
    private async Task InChatAsync(ChatAsk ask, Func<Task> respond)
    {
        _asks.EndInChat(ask.Id, answered: true);
        try
        {
            await respond().ConfigureAwait(false);
        }
        catch
        {
            if (IsOpen(ask))
            {
                _ = OfferAsync(ask);
            }

            throw;
        }
    }

    private Task RespondAsync(ChatAsk ask, IReadOnlyList<string> answers) => RespondAsync(ask, (writer, request) =>
    {
        writer.WriteString("behavior", "allow");
        writer.WriteStartObject("updatedInput");
        foreach (var property in request.GetProperty("input").EnumerateObject().Where(p => !p.NameEquals("answers")))
        {
            writer.WritePropertyName(property.Name);
            writer.WriteRawValue(property.Value.GetRawText());
        }

        writer.WriteStartObject("answers");
        foreach (var (question, answer) in ask.Questions.Zip(answers))
        {
            writer.WriteString(question.Text, answer);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    });

    /// <summary>Does nothing when the prompt is gone or answered.</summary>
    /// <param name="message">Why not, for the chat; null for no reason.</param>
    /// <param name="always">The rule the user allows for good with it, which Claude Code writes itself.</param>
    /// <exception cref="YardActionException">The answer did not get there.</exception>
    public Task PermitAsync(ChatAsk ask, bool allow, string? message, ChatPermissionSuggestion? always) =>
        InChatAsync(ask, () => RespondAsync(ask, allow, message, always));

    private Task RespondAsync(ChatAsk ask, bool allow, string? message, ChatPermissionSuggestion? always) => RespondAsync(ask, (writer, request) =>
    {
        writer.WriteString("behavior", allow ? "allow" : "deny");
        if (!allow)
        {
            writer.WriteString("message", string.IsNullOrWhiteSpace(message) ? Denied + "." : $"{Denied}: {message.Trim()}");
            return;
        }

        writer.WritePropertyName("updatedInput");
        writer.WriteRawValue(request.GetProperty("input").GetRawText());
        if (always is not null)
        {
            writer.WriteStartArray("updatedPermissions");
            writer.WriteRawValue(always.Json);
            writer.WriteEndArray();
        }
    });

    private async Task RespondAsync(ChatAsk ask, Action<Utf8JsonWriter, JsonElement> write)
    {
        if (_hosted.Get(ask.SessionId)?.Status?.Prompts.FirstOrDefault(p => p.RequestId == ask.Id) is not { } prompt)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var request = JsonDocument.Parse(prompt.RequestJson))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer, request.RootElement);
            writer.WriteEndObject();
        }

        lock (_lock)
        {
            if (!_answered.Add(ask.Id)) // first: the prompt may go before the host says that it took the answer
            {
                return;
            }
        }

        try
        {
            await _hosted.AnswerAsync(ask.SessionId, ask.Id, Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length), CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            lock (_lock)
            {
                _answered.Remove(ask.Id);
            }

            throw;
        }
    }

    private void Look(string chatId)
    {
        List<ChatAsk> came;
        List<(ChatAsk Ask, bool Answered)> ended = [];
        lock (_lock)
        {
            var chat = _hosted.Get(chatId);
            var before = _open.GetValueOrDefault(chatId) ?? [];
            var now = Read(chat);
            came = now.Where(n => before.All(b => b.Id != n.Id)).ToList();
            var gone = before.Where(b => now.All(n => n.Id != b.Id)).ToList();
            if (came.Count == 0 && gone.Count == 0)
            {
                return;
            }

            if (now.Count > 0)
            {
                _open[chatId] = now;
            }
            else
            {
                _open.Remove(chatId);
            }

            foreach (var ask in gone)
            {
                var answered = _answered.Remove(ask.Id);
                ended.Add((ask, answered));
                // The end of its Claude Code says itself where the chat stands; and an agent with another prompt waits on.
                if (chat?.Status is not null && now.All(n => n.Step.AgentId != ask.Step.AgentId))
                {
                    _bus.Publish(new HookEventReceived(answered ? ChatAsks.WorksOn(ask, _time.GetUtcNow()) : ChatAsks.LetGo(ask, _time.GetUtcNow())));
                }
            }

            foreach (var ask in came)
            {
                _bus.Publish(new HookEventReceived(ChatAsks.Asking(ask)));
            }
        }

        Changed?.Invoke(chatId);
        foreach (var (ask, answered) in ended)
        {
            _asks.EndInChat(ask.Id, answered);
        }

        foreach (var ask in came)
        {
            _ = OfferAsync(ask);
        }
    }

    /// <summary>One known already stays the same ask.</summary>
    private IReadOnlyList<ChatAsk> Read(HostedChat? chat)
    {
        if (chat?.Status is not { Prompts: { Count: > 0 } prompts })
        {
            return [];
        }

        var known = _open.GetValueOrDefault(chat.Id) ?? [];
        return [.. prompts.Select(p => known.FirstOrDefault(a => a.Id == p.RequestId) ?? ChatAskParser.OfHosted(chat.Id, chat.Folder, p.RequestId, p.RequestJson, p.At)).OfType<ChatAsk>()];
    }
}
