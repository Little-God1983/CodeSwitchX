using System.Text.Json.Nodes;

namespace CodeSwitchX.Chats.Protocol;

/// <summary>The lines a running Claude Code is written to with (<c>--input-format stream-json</c>, 2.1.358).</summary>
public static class ClaudeLines
{
    public static string Message(string id, string text) => Line(new JsonObject
    {
        ["type"] = "user",
        ["uuid"] = id,
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = text },
    });

    /// <summary>The first line of all: without it no prompt comes.</summary>
    public static string Initialize(string requestId) => Request(requestId, "initialize");

    public static string Interrupt(string requestId) => Request(requestId, "interrupt");

    public static string Answer(string requestId, string responseJson) => Line(new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = JsonNode.Parse(WholeText.Of(responseJson)) },
    });

    /// <summary>For a request the app has no view for: unanswered, the chat would wait for good for what nobody can see.</summary>
    public static string Unsupported(string requestId) => Line(new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = "CodeSwitchX does not know this request." },
    });

    private static string Request(string requestId, string subtype) => Line(new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = requestId,
        ["request"] = new JsonObject { ["subtype"] = subtype },
    });

    private static string Line(JsonObject line) => line.ToJsonString();
}
