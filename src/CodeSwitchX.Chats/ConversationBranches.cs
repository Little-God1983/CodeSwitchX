using System.Text.Json;

namespace CodeSwitchX.Chats;

/// <param name="Folder">Where the chat worked then; null when it does not say.</param>
/// <param name="Branch">The branch git was on there, by Claude Code's own record; "HEAD" on no branch.</param>
public sealed record WorkedOn(string? Folder, string Branch);

/// <summary>Which branches a chat worked on (#539), from its transcript: Claude Code writes the folder and its branch with every line.</summary>
public static class ConversationBranches
{
    private const string Key = "\"gitBranch\":\"";

    /// <summary>
    /// Each folder and branch once, in the order they came. Reads the whole file, which may be hundreds of MB: not for the UI thread.
    /// </summary>
    /// <returns>Null when it cannot be read.</returns>
    public static IReadOnlyList<WorkedOn>? Of(string path, CancellationToken ct = default)
    {
        List<WorkedOn> found = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var reader = new StreamReader(file);
            while (reader.ReadLine() is { } line)
            {
                ct.ThrowIfCancellationRequested();
                // Nearly every line says what the one before it did: only one that says something else is worth reading as JSON.
                if (line.LastIndexOf(Key, StringComparison.Ordinal) is var at and >= 0 && seen.Add(ValueAt(line, "\"cwd\":\"") + "|" + ValueFrom(line, at + Key.Length))
                    && Read(line) is { } worked && !found.Contains(worked))
                {
                    found.Add(worked);
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ValueAt(string line, string key) => line.LastIndexOf(key, StringComparison.Ordinal) is var at and >= 0 ? ValueFrom(line, at + key.Length) : "";

    private static string ValueFrom(string line, int start) => line.IndexOf('"', start) is var end and >= 0 ? line[start..end] : line[start..];

    private static WorkedOn? Read(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            return json.RootElement is { ValueKind: JsonValueKind.Object } root && TextOf(root, "gitBranch") is { Length: > 0 } branch ? new WorkedOn(TextOf(root, "cwd"), branch) : null;
        }
        catch (JsonException)
        {
            return null; // the last line may be half written
        }
    }

    private static string? TextOf(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
