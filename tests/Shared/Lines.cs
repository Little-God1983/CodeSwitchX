using System.Text.Json;

namespace CodeSwitchX.Tests;

/// <summary>Lines as Claude Code writes them to a transcript (2.1.358), with made-up words.</summary>
internal static class Lines
{
    public const string At = "2026-12-27T14:32:05.000Z";

    public static string Prompt(string text, string id = "u1", DateTimeOffset? at = null) => User(text, id, at: at);

    /// <summary>A prompt as VS Code sends it: blocks, a picture among them.</summary>
    public static string PromptWithPicture(string text, string id = "u1") => User(new object[]
    {
        new { type = "text", text = "<ide_opened_file>The user opened the file C:\\repo\\Lamp.cs in the IDE.</ide_opened_file>" },
        new { type = "image", source = new { type = "base64", media_type = "image/png", data = "AAAA" } },
        new { type = "text", text },
    }, id);

    public static string FromOther(string text, string socket = @"\\.\pipe\LOCAL\cc-msg-1", string id = "p1") => User(
        $"Another Claude session sent a message:\n<cross-session-message from=\"uds:{socket}\">\n{text}\n</cross-session-message>", id, meta: true);

    public static string Answer(string text, string id = "a1") => Assistant(new { type = "text", text }, id);

    public static string Thinking() => Assistant(new { type = "thinking", thinking = "Hm.", signature = "x" }, "a0");

    public static string Tool(string toolUseId, string name, object input) => Assistant(new { type = "tool_use", id = toolUseId, name, input }, "a-" + toolUseId);

    public static string Bash(string toolUseId, string command, string? description = null) => Tool(toolUseId, "Bash", new { command, description });

    public static string Result(string toolUseId, object content, bool error = false, object? toolUseResult = null) => JsonSerializer.Serialize(new
    {
        type = "user",
        uuid = "r-" + toolUseId,
        timestamp = At,
        isSidechain = false,
        message = new { role = "user", content = new object[] { new { tool_use_id = toolUseId, type = "tool_result", content, is_error = error } } },
        toolUseResult,
    });

    public static string Compacted(int before, int after) => JsonSerializer.Serialize(new
    {
        type = "system", subtype = "compact_boundary", uuid = "c1", timestamp = At, isSidechain = false, content = "Conversation compacted",
        compactMetadata = new { trigger = "manual", preTokens = before, postTokens = after },
    });

    /// <param name="source">The id the message was sent with, for one sent by its program (#530).</param>
    public static string Queued(string prompt, string kind, string? source = null) => JsonSerializer.Serialize(new
    {
        type = "attachment", uuid = "q1", timestamp = At, isSidechain = false,
        attachment = new { type = "queued_command", prompt = new object[] { new { type = "text", text = prompt } }, commandMode = "prompt", origin = new { kind }, source_uuid = source },
    });

    public static string User(object content, string id, bool meta = false, bool side = false, bool summary = false, DateTimeOffset? at = null) => JsonSerializer.Serialize(new
    {
        type = "user", uuid = id, timestamp = at?.UtcDateTime.ToString("O") ?? At, isSidechain = side, isMeta = meta, isCompactSummary = summary, message = new { role = "user", content },
    });

    private static string Assistant(object block, string id) => JsonSerializer.Serialize(new
    {
        type = "assistant", uuid = id, timestamp = At, isSidechain = false, message = new { role = "assistant", content = new[] { block } },
    });
}
