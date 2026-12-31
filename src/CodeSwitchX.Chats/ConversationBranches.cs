using System.Text.Json;

namespace CodeSwitchX.Chats;

/// <param name="Folder">Where the chat worked then; null when it does not say.</param>
/// <param name="Branch">The branch git was on there, by Claude Code's own record; "HEAD" on no branch.</param>
public sealed record WorkedOn(string? Folder, string Branch);

/// <param name="Repository">"owner/name", on GitHub.</param>
public sealed record PullRequestMade(string Repository, int Number);

/// <summary>What a chat worked on (#539).</summary>
/// <param name="Branches">Those its folders were on, and, with no folder, those its git commands name: a chat that stays in its folder and works in a worktree beside it is on none of them itself.</param>
/// <param name="PullRequests">Those Claude Code has linked to the conversation.</param>
public sealed record ConversationWork(IReadOnlyList<WorkedOn> Branches, IReadOnlyList<PullRequestMade> PullRequests);

/// <summary>
/// Which branches a chat worked on (#539), from its transcript and those of its subagents: Claude Code writes the folder and its branch with every line, and a line for each pull request that
/// was made.
/// </summary>
public static class ConversationBranches
{
    private const string Key = "\"gitBranch\":\"";

    /// <summary>
    /// Each branch and pull request once, in the order they came. Reads the whole files, which may be hundreds of MB: not for the UI thread.
    /// </summary>
    /// <returns>Null when one cannot be read: it may be the one that tells of more.</returns>
    public static ConversationWork? Of(string path, CancellationToken ct = default)
    {
        var found = new Found();
        try
        {
            found.Read(path, ct);
            var subagents = Path.Combine(Path.ChangeExtension(path, null), "subagents");
            if (Directory.Exists(subagents))
            {
                foreach (var subagent in Directory.EnumerateFiles(subagents, "*.jsonl", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    found.Read(subagent, ct);
                }
            }

            return found.Work;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class Found
    {
        private readonly List<WorkedOn> _branches = [];
        private readonly List<string> _named = [];
        private readonly List<PullRequestMade> _pullRequests = [];
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

        /// <summary>A branch a folder was on is not told again as one a command named.</summary>
        public ConversationWork Work => new([.. _branches, .. _named.Where(n => !_branches.Exists(b => b.Branch == n)).Select(n => new WorkedOn(null, n))], _pullRequests);

        public void Read(string path, CancellationToken ct)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var reader = new StreamReader(file);
            while (reader.ReadLine() is { } line)
            {
                ct.ThrowIfCancellationRequested();
                // Nearly every line says what the one before it did: only one that says something else is worth reading as JSON.
                var isNew = line.LastIndexOf(Key, StringComparison.Ordinal) is var at and >= 0 && _seen.Add(ValueAt(line, "\"cwd\":\"") + "|" + ValueFrom(line, at + Key.Length));
                if (isNew || MayNameBranches(line) || line.Contains("\"pr-link\"", StringComparison.Ordinal))
                {
                    Read(line);
                }
            }
        }

        private void Read(string line)
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                if (json.RootElement is not { ValueKind: JsonValueKind.Object } root)
                {
                    return;
                }

                if (TextOf(root, "gitBranch") is { Length: > 0 } branch)
                {
                    AddTo(_branches, new WorkedOn(TextOf(root, "cwd"), branch));
                }

                if (TextOf(root, "type") == "pr-link")
                {
                    if (TextOf(root, "prRepository") is { } repository && root.TryGetProperty("prNumber", out var of) && of.ValueKind == JsonValueKind.Number && of.TryGetInt32(out var number))
                    {
                        AddTo(_pullRequests, new PullRequestMade(repository, number));
                    }

                    return;
                }

                var cwd = TextOf(root, "cwd");
                bool IsFolder(string word) => cwd is not null && Directory.Exists(Path.Combine(cwd, word));
                foreach (var named in CommandsOf(root).SelectMany(c => GitCommands.BranchesIn(c, IsFolder)))
                {
                    AddTo(_named, named);
                }
            }
            catch (JsonException)
            {
                // The last line may be half written.
            }
        }

        private static void AddTo<T>(List<T> list, T one)
        {
            if (!list.Contains(one))
            {
                list.Add(one);
            }
        }
    }

    /// <summary>Whether a tool may have run git there with a branch's name.</summary>
    private static bool MayNameBranches(string line) =>
        line.Contains("\"tool_use\"", StringComparison.Ordinal) && line.Contains("git", StringComparison.OrdinalIgnoreCase)
        && (line.Contains("push", StringComparison.Ordinal) || line.Contains("switch", StringComparison.Ordinal) || line.Contains("checkout", StringComparison.Ordinal)
            || line.Contains("worktree", StringComparison.Ordinal));

    private static IEnumerable<string> CommandsOf(JsonElement root) =>
        root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray()
                .Where(c => c.ValueKind == JsonValueKind.Object && TextOf(c, "type") == "tool_use" && TextOf(c, "name") is "Bash" or "PowerShell")
                .Select(c => c.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object ? TextOf(input, "command") : null)
                .OfType<string>()
            : [];

    private static string ValueAt(string line, string key) => line.LastIndexOf(key, StringComparison.Ordinal) is var at and >= 0 ? ValueFrom(line, at + key.Length) : "";

    private static string ValueFrom(string line, int start) => line.IndexOf('"', start) is var end and >= 0 ? line[start..end] : line[start..];

    private static string? TextOf(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
