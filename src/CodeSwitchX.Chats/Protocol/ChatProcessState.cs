using System.Text;
using System.Text.Json;

namespace CodeSwitchX.Chats.Protocol;

/// <summary>What a line of Claude Code's did to the chat's status.</summary>
/// <param name="Written">Text to add to the answer being written; it alone is no change.</param>
/// <param name="Unsupported">The id of a request nobody can answer here.</param>
public readonly record struct LineOutcome(bool Changed, string? Written, string? Unsupported);

/// <summary>A running chat's status, from the lines its Claude Code writes (measured on 2.1.358, #530). Knows no process and no pipe. Not thread-safe.</summary>
public sealed class ChatProcessState(string chatId, TimeProvider time)
{
    private readonly List<HostedPrompt> _prompts = [];
    private readonly List<WaitingMessage> _waiting = [];
    private readonly StringBuilder _live = new();

    private IReadOnlyList<HostedJob> _jobs = [];
    private HostedState _told = HostedState.Idle;
    private bool _tellsState;
    private HostedState _state = HostedState.Idle;
    private DateTimeOffset _since = time.GetUtcNow();
    private int? _pid;
    private string? _lastAnswerId;
    private string? _ended;

    public ChatStatus Status => new(chatId, _pid, _state, _since, [.. _prompts], [.. _waiting], _jobs, _live.ToString(), _lastAnswerId, _ended);

    /// <summary>A new process knows nothing of what the one before had not taken.</summary>
    public void Started(int pid)
    {
        Clear();
        _waiting.Clear();
        _pid = pid;
        _ended = null;
        Settle();
    }

    /// <summary>The waiting messages stay: the app puts them back where the user wrote them.</summary>
    /// <param name="why">Null when it was ended on purpose.</param>
    public void Stopped(string? why)
    {
        Clear();
        _pid = null;
        _ended = why;
        Settle();
    }

    public void Sent(string messageId, string text)
    {
        _waiting.Add(new WaitingMessage(messageId, text, time.GetUtcNow()));
        if (!_tellsState)
        {
            _told = HostedState.Working;
        }

        Settle();
    }

    /// <returns>False when the prompt is not open any more.</returns>
    public bool Answered(string requestId)
    {
        if (_prompts.RemoveAll(p => p.RequestId == requestId) == 0)
        {
            return false;
        }

        _told = HostedState.Working;
        Settle();
        return true;
    }

    /// <summary>Takes a line of Claude Code's; one that cannot be read, or says nothing of the status, changes nothing.</summary>
    public LineOutcome Apply(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(WholeText.Of(line));
            return document.RootElement is { ValueKind: JsonValueKind.Object } root ? Apply(root) : default;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return default;
        }
    }

    private LineOutcome Apply(JsonElement root)
    {
        switch (Text(root, "type"))
        {
            case "stream_event":
                return Written(root);

            case "control_request":
                return Asked(root);

            case "control_cancel_request":
                return Changed(Text(root, "request_id") is { } gone && _prompts.RemoveAll(p => p.RequestId == gone) > 0);

            case "command_lifecycle":
                return Changed(Text(root, "state") is "started" or "completed" or "cancelled" && Taken(Text(root, "command_uuid")));

            case "user":
                return Changed(Taken(Text(root, "uuid"))); // the message comes back as the chat reads it

            case "assistant" when !OfSubAgent(root):
                _live.Clear();
                if (HasText(root))
                {
                    _lastAnswerId = Text(root, "uuid"); // a thought or a step shows no answer under its id
                }

                return Changed(true);

            case "result":
                _live.Clear();
                if (!_tellsState)
                {
                    _told = _waiting.Count > 0 ? HostedState.Working : HostedState.Idle;
                }

                return Changed(true);

            case "system":
                return Changed(Told(root));

            default:
                return default;
        }
    }

    private LineOutcome Written(JsonElement root)
    {
        if (OfSubAgent(root) || Object(root, "event") is not { } happened || Text(happened, "type") != "content_block_delta"
            || Object(happened, "delta") is not { } delta || Text(delta, "type") != "text_delta" || Text(delta, "text") is not { Length: > 0 } text)
        {
            return default;
        }

        _live.Append(text);
        return new LineOutcome(Changed: false, text, Unsupported: null);
    }

    private LineOutcome Asked(JsonElement root)
    {
        if (Text(root, "request_id") is not { } id || Object(root, "request") is not { } request)
        {
            return default;
        }

        if (Text(request, "subtype") != "can_use_tool")
        {
            return new LineOutcome(Changed: false, Written: null, id);
        }

        _prompts.RemoveAll(p => p.RequestId == id);
        _prompts.Add(new HostedPrompt(id, Text(request, "tool_name") ?? "", request.GetRawText(), time.GetUtcNow()));
        return Changed(true);
    }

    private bool Told(JsonElement root)
    {
        switch (Text(root, "subtype"))
        {
            case "session_state_changed":
                HostedState? state = Text(root, "state") switch
                {
                    "running" => HostedState.Working,
                    "requires_action" => HostedState.Waiting,
                    "idle" => HostedState.Idle,
                    _ => null,
                };
                _tellsState |= state is not null;
                _told = state ?? _told;
                return state is not null;

            case "background_tasks_changed" when root.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array:
                _jobs = [.. tasks.EnumerateArray().Where(t => Text(t, "task_id") is not null).Select(t => new HostedJob(Text(t, "task_id")!, Text(t, "description") ?? "", Text(t, "task_type") ?? HostedJob.Command))];
                return true;

            default:
                return false;
        }
    }

    private bool Taken(string? messageId) => messageId is not null && _waiting.RemoveAll(m => m.Id == messageId) > 0;

    private LineOutcome Changed(bool changed)
    {
        if (changed)
        {
            Settle();
        }

        return new LineOutcome(changed, Written: null, Unsupported: null);
    }

    /// <summary>An open prompt is what the chat waits for, whatever it said of its state.</summary>
    private void Settle()
    {
        var state = _prompts.Count > 0 ? HostedState.Waiting : _told;
        if (state != _state)
        {
            _state = state;
            _since = time.GetUtcNow();
        }
    }

    private void Clear()
    {
        _prompts.Clear();
        _jobs = [];
        _live.Clear();
        _told = HostedState.Idle;
    }

    private static bool OfSubAgent(JsonElement root) => Text(root, "parent_tool_use_id") is not null;

    private static bool HasText(JsonElement root) => Object(root, "message") is { } message && message.TryGetProperty("content", out var content)
        && content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(b => Text(b, "type") == "text");

    private static JsonElement? Object(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? Text(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
