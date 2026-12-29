using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeSwitchX.Chats.Protocol;

public enum HostedState
{
    Idle,
    Working,
    Waiting,
}

/// <summary>A question or permission prompt a chat waits with.</summary>
/// <param name="RequestJson">Claude Code's <c>request</c>, unchanged: what is shown of it is the app's business.</param>
public sealed record HostedPrompt(string RequestId, string ToolName, string RequestJson, DateTimeOffset At);

/// <summary>A message the chat has not taken yet.</summary>
public sealed record WaitingMessage(string Id, string Text, DateTimeOffset SentAt);

/// <summary>A command or agent that runs in the background.</summary>
/// <param name="Kind">Claude Code's <c>task_type</c>.</param>
public sealed record HostedJob(string Id, string Description, string Kind)
{
    /// <summary>A command: a server may run for days without the chat being at anything.</summary>
    public const string Command = "local_bash";
}

/// <summary>Where a chat stands.</summary>
/// <param name="Pid">Null without a process.</param>
/// <param name="LiveText">What the answer being written says so far.</param>
/// <param name="LastAnswerId">The id the last whole answer has in the transcript too.</param>
/// <param name="Ended">Why its process ended by itself; null else.</param>
public sealed record ChatStatus(
    string ChatId,
    int? Pid,
    HostedState State,
    DateTimeOffset Since,
    IReadOnlyList<HostedPrompt> Prompts,
    IReadOnlyList<WaitingMessage> Waiting,
    IReadOnlyList<HostedJob> Jobs,
    string LiveText,
    string? LastAnswerId,
    string? Ended)
{
    /// <summary>
    /// Nothing at work is ended by a rest, by a new host or by the host's own end. Without a process nothing is: messages it left behind go back to
    /// the user, and must not keep the host for good.
    /// </summary>
    [JsonIgnore]
    public bool AtWork => Pid is not null && (State != HostedState.Idle || Prompts.Count > 0 || Waiting.Count > 0 || Jobs.Count > 0);
}

/// <summary>
/// What the app and the chat host say to each other, one JSON object per line. Messages and fields are only ever added: an app goes on with an older
/// host until no chat is at work.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(StartChat), "startChat")]
[JsonDerivedType(typeof(SendText), "sendText")]
[JsonDerivedType(typeof(Interrupt), "interrupt")]
[JsonDerivedType(typeof(AnswerPrompt), "answerPrompt")]
[JsonDerivedType(typeof(EndChat), "endChat")]
[JsonDerivedType(typeof(EndHost), "endHost")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(StatusChanged), "status")]
[JsonDerivedType(typeof(TextWritten), "text")]
[JsonDerivedType(typeof(Reply), "reply")]
public abstract record HostMessage;

// App to host. Each but Hello is answered by a Reply with its Ask.

public sealed record Hello(string AppVersion) : HostMessage;

/// <param name="Resume">The chat has a conversation, which goes on; else it begins one under its id.</param>
public sealed record StartChat(
    string Ask, string ChatId, string Exe, string Folder, IReadOnlyList<string> OtherFolders, bool Resume, string? Model, string? Effort) : HostMessage;

public sealed record SendText(string Ask, string ChatId, string MessageId, string Text) : HostMessage;

public sealed record Interrupt(string Ask, string ChatId) : HostMessage;

public sealed record AnswerPrompt(string Ask, string ChatId, string RequestId, string ResponseJson) : HostMessage;

/// <summary>Ends the chat's process, if it has one, and the host forgets the chat.</summary>
public sealed record EndChat(string Ask, string ChatId) : HostMessage;

public sealed record EndHost(string Ask, bool EvenAtWork) : HostMessage;

// Host to app.

public sealed record Welcome(string HostVersion, int Pid, IReadOnlyList<ChatStatus> Chats) : HostMessage;

public sealed record StatusChanged(ChatStatus Chat) : HostMessage;

/// <summary>To add to the chat's <see cref="ChatStatus.LiveText"/>.</summary>
public sealed record TextWritten(string ChatId, string Text) : HostMessage;

/// <param name="Error">Null when it was done.</param>
public sealed record Reply(string Ask, string? Error) : HostMessage
{
    // What the app acts on, so it stays as it is.
    public const string NotRunning = "The chat does not run.";
    public const string PromptGone = "The prompt is not open any more.";
}

public static class HostMessages
{
    public static string Write(HostMessage message) => JsonSerializer.Serialize(message, HostMessagesContext.Default.HostMessage);

    /// <summary>Null for a line that is no message this side knows.</summary>
    public static HostMessage? Read(string line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, HostMessagesContext.Default.HostMessage);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}

[JsonSerializable(typeof(HostMessage))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
internal sealed partial class HostMessagesContext : JsonSerializerContext;
