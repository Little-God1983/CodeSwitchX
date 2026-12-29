using System.IO;
using System.Text;
using System.Text.Json;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Hooks;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// What the chats that run in CodeSwitchX ask, and the way back for the answers (#530). The chat host has the prompts, without a time limit; the Yard
/// is told here that a chat waits, as its hooks tell it of a chat in VS Code. Any thread.
/// </summary>
public sealed class HostedPrompts
{
    private const string Denied = "The user denied this";

    private readonly IHostedChats _hosted;
    private readonly IEventBus _bus;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();

    /// <summary>The prompts the Yard was told of, by their chat.</summary>
    private readonly Dictionary<string, IReadOnlyList<ChatAsk>> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

    public HostedPrompts(IHostedChats hosted, IEventBus bus, TimeProvider time)
    {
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

    /// <summary>One answer per question, in their order. Does nothing when the prompt is gone.</summary>
    /// <exception cref="Core.Yard.YardActionException">The answer did not get there.</exception>
    public Task AnswerAsync(ChatAsk ask, IReadOnlyList<string> answers) => RespondAsync(ask, (writer, request) =>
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

    /// <summary>Does nothing when the prompt is gone.</summary>
    /// <param name="message">Why not, for the chat; null for no reason.</param>
    /// <param name="always">The rule the user allows for good with it, which Claude Code writes itself.</param>
    /// <exception cref="Core.Yard.YardActionException">The answer did not get there.</exception>
    public Task PermitAsync(ChatAsk ask, bool allow, string? message, ChatPermissionSuggestion? always) => RespondAsync(ask, (writer, request) =>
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
            _answered.Add(ask.Id); // first: the prompt may go before the host says that it took the answer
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
        lock (_lock)
        {
            var chat = _hosted.Get(chatId);
            var before = _open.GetValueOrDefault(chatId) ?? [];
            var now = Read(chat);
            var came = now.Where(n => before.All(b => b.Id != n.Id)).ToList();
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
