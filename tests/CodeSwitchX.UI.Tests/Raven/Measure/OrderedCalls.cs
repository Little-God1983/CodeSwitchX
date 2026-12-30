using System.Text.Json;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The calls of a turn as the checks see them (#535): behind each tell_chat that the app took, what it ordered. An order for a chat is an <see cref="BrainTools.Order"/> with the chat's send
/// name as "to"; work in a new chat is a start_chat, as if the brain had called it, and an order to the chat of that. What was refused ordered nothing.
/// </summary>
internal static class OrderedCalls
{
    public const string TellChat = "tell_chat";

    public static IReadOnlyList<RecordedCall> Of(IReadOnlyList<RecordedCall> calls, IReadOnlyCollection<(string Id, string? SendName)> chats) =>
        [.. calls.SelectMany(call => call is { Tool: TellChat, Failed: not true } ? [call, .. In(call, chats)] : (IEnumerable<RecordedCall>)[call])];

    private static List<RecordedCall> In(RecordedCall call, IReadOnlyCollection<(string Id, string? SendName)> chats)
    {
        List<RecordedCall> ordered = [];
        using var input = JsonDocument.Parse(call.Input);
        if (!input.RootElement.TryGetProperty("orders", out var orders) || orders.ValueKind != JsonValueKind.Array)
        {
            return ordered;
        }

        foreach (var order in orders.EnumerateArray())
        {
            var project = Text(order, "project");
            if (project is not null)
            {
                ordered.Add(new RecordedCall("start_chat",
                    JsonSerializer.Serialize(new { workspace = project, folder = Text(order, "folder"), model = Text(order, "model"), effort = Text(order, "effort") }), call.Failed));
            }

            var chat = Text(order, "chat");
            var to = project is not null ? $"{project.Replace(" ", "").ToLowerInvariant()}-d1" // the name its folder gives it (ScenarioYard.Start)
                : chat is null ? "" : chats.FirstOrDefault(c => c.Id.StartsWith(chat, StringComparison.OrdinalIgnoreCase)).SendName ?? chat;
            ordered.Add(new RecordedCall(BrainTools.Order,
                JsonSerializer.Serialize(new { to, message = Text(order, "message"), then = Value(order, "then"), needsYes = Value(order, "needsYes") }, Readable), call.Failed));
        }

        return ordered;
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonElement? Value(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.Clone() : null;

    private static string? Text(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
}
