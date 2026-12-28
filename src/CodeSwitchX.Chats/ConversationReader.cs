using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Transcripts;

namespace CodeSwitchX.Chats;

/// <summary>
/// Turns the lines Claude Code writes of a chat into what is shown of it (#516), in the order they are given. A step comes twice: as it begins, and
/// again under the same id with what came of it. What it does not know, or cannot read, gives nothing. Not thread-safe.
/// </summary>
public sealed partial class ConversationReader
{
    internal const int MaxAbout = 200, MaxResult = 4_000;

    /// <summary>The steps begun whose result has not come.</summary>
    private readonly Dictionary<string, ChatItem> _open = new(StringComparer.Ordinal);

    /// <summary>The results that came for a step not seen, by the step's id: it may stand in an older part that is read later.</summary>
    private readonly Dictionary<string, JsonElement> _early = new(StringComparer.Ordinal);

    /// <summary>The last prompt read was a ping that keeps the cache warm (#386): the "ok" it is answered with is no part of the talk either.</summary>
    /// <remarks>Set by whoever reads parts of a file out of their order.</remarks>
    internal bool IsAfterPing { get; set; }

    public IReadOnlyList<ChatItem> Read(string line)
    {
        // Before parsing: most of a file's lines are the app's own records, and a sub-agent's are not of this conversation.
        if (!(line.Contains("\"type\":\"user\"", StringComparison.Ordinal) || line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)
                || line.Contains("\"compact_boundary\"", StringComparison.Ordinal) || line.Contains("\"queued_command\"", StringComparison.Ordinal))
            || line.Contains("\"isSidechain\":true", StringComparison.Ordinal))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(WithoutHalves(line));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Is(root, "isSidechain"))
            {
                return [];
            }

            var id = Text(root, "uuid") ?? "";
            var at = DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : (DateTimeOffset?)null;
            return Text(root, "type") switch
            {
                "user" when Content(root) is { } content => UserLine(root, content, id, at),
                "assistant" when Content(root) is { ValueKind: JsonValueKind.Array } content => [.. AssistantLine(content, id, at, ofModel: Object(root, "message") is not { } message || Text(message, "model") != "<synthetic>")],
                "system" when Text(root, "subtype") == "compact_boundary" => [new NoteItem(id, at, NoteKind.Compacted, CompactedText(root))],
                "attachment" when Object(root, "attachment") is { } queued && Text(queued, "type") == "queued_command" && queued.TryGetProperty("prompt", out var prompt) =>
                    Words(prompt, id, at, own: false),
                _ => [],
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return []; // not JSON, or not as Claude Code writes it
        }
    }

    /// <summary>A text cut in the middle of an emoji ends with half of one, which is no text to .NET: a mark takes its place, and the rest can be read.</summary>
    private static string WithoutHalves(string line) => line.Contains("\\ud", StringComparison.OrdinalIgnoreCase)
        ? Escapes.Replace(line, m => m.Length == 6 ? "\\ufffd" : m.Value)
        : line;

    /// <summary>A backslash that is written, a whole emoji, or half of one: only the last has six characters.</summary>
    [GeneratedRegex(@"\\\\|\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|\\u[dD][89a-fA-F][0-9a-fA-F]{2}", RegexOptions.CultureInvariant)]
    private static partial Regex Escapes { get; }

    private IReadOnlyList<ChatItem> UserLine(JsonElement root, JsonElement content, string id, DateTimeOffset? at)
    {
        if (content.ValueKind == JsonValueKind.Array)
        {
            var results = content.EnumerateArray().Where(b => Text(b, "type") == "tool_result").ToList();
            if (results.Count > 0)
            {
                return [.. results.Select(b => Finish(b, root)).OfType<ChatItem>()];
            }
        }

        return Is(root, "isCompactSummary") ? [] : Words(content, id, at, Is(root, "isMeta"));
    }

    /// <summary>What a prompt's words are; nothing for Claude Code's own.</summary>
    /// <param name="own">Claude Code marks the line as its own: only another chat's message counts then.</param>
    private IReadOnlyList<ChatItem> Words(JsonElement content, string id, DateTimeOffset? at, bool own)
    {
        var pictures = 0;
        string text;
        if (content.ValueKind == JsonValueKind.String)
        {
            text = PromptText.WithoutAsidesBefore(content.GetString()!).Trim();
        }
        else if (content.ValueKind == JsonValueKind.Array)
        {
            pictures = content.EnumerateArray().Count(b => Text(b, "type") == "image");
            text = string.Join('\n', content.EnumerateArray().Where(b => Text(b, "type") == "text").Select(b => PromptText.WithoutAsidesBefore(Text(b, "text") ?? "").Trim())
                .Where(t => t.Length > 0));
        }
        else
        {
            return [];
        }

        if (CrossSessionMessage.BodyOf(text) is { } message)
        {
            IsAfterPing = KeepAlive.IsPing(text);
            return IsAfterPing ? [] : [new PromptItem(id, at, message, pictures, CrossSessionMessage.SenderOf(text), FromChat: true)];
        }

        if (own || (text.Length == 0 && pictures == 0) || text.StartsWith("<command-", StringComparison.Ordinal) || text.StartsWith("<local-command", StringComparison.Ordinal)
            || text.StartsWith("Caveat:", StringComparison.Ordinal))
        {
            return [];
        }

        IsAfterPing = false;
        if (text.StartsWith("<task-notification>", StringComparison.Ordinal))
        {
            return [new NoteItem(id, at, NoteKind.JobEnded, Between(text, "<summary>", "</summary>") is { Length: > 0 } summary ? TextCut.OneLine(summary) : "A background job ended")];
        }

        return text.StartsWith("[Request interrupted", StringComparison.Ordinal)
            ? [new NoteItem(id, at, NoteKind.Interrupted, "Stopped")]
            : [new PromptItem(id, at, PromptText.PastedTags.Replace(text, "").Trim(), pictures, null, FromChat: false)];
    }

    /// <param name="ofModel">False for a line Claude Code wrote itself: a limit, a failure, or that nothing was said.</param>
    private IEnumerable<ChatItem> AssistantLine(JsonElement content, string id, DateTimeOffset? at, bool ofModel)
    {
        var place = -1;
        foreach (var block in content.EnumerateArray())
        {
            place++;
            if (Text(block, "type") == "text" && Text(block, "text")?.Trim() is { Length: > 0 } said)
            {
                if ((IsAfterPing && IsOk(said)) || (!ofModel && said == "No response requested."))
                {
                    continue;
                }

                yield return new AnswerItem($"{id}#{place}", at, said);
            }
            else if (Text(block, "type") == "tool_use" && Text(block, "id") is { } step && Text(block, "name") is { } tool)
            {
                var item = Begin(step, at, tool, Object(block, "input") ?? default);
                if (_early.Remove(step, out var result))
                {
                    yield return Finished(item, result);
                }
                else
                {
                    _open[step] = item;
                    yield return item;
                }
            }
        }
    }

    /// <summary>The one word a ping asks for, however the chat writes it.</summary>
    internal static bool IsOk(string said) => said.Trim('"', '\'', '*', '`', '.', '!', ' ', '\u201c', '\u201d').Equals("ok", StringComparison.OrdinalIgnoreCase);

    private static ChatItem Begin(string id, DateTimeOffset? at, string tool, JsonElement input) => tool switch
    {
        "Edit" or "Write" or "MultiEdit" or "NotebookEdit" =>
            new ChangeItem(id, at, First(input, "file_path", "notebook_path", "path") ?? "", [], StepState.Running, null),
        "AskUserQuestion" => new AskItem(id, at, QuestionsOf(input, null), Answered: false),
        _ => new StepItem(id, at, tool, TextCut.Cut(TextCut.OneLine(First(input, "description", "command", "file_path", "path", "pattern", "url", "query", "skill", "subject")), MaxAbout), StepState.Running, null),
    };

    /// <summary>The step a result belongs to, with it; null when it was not seen, and the result is kept for it.</summary>
    private ChatItem? Finish(JsonElement block, JsonElement root)
    {
        if (Text(block, "tool_use_id") is not { } step)
        {
            return null;
        }

        if (_open.Remove(step, out var item))
        {
            return Finished(item, Outcome(block, root));
        }

        _early[step] = Outcome(block, root);
        return null;
    }

    /// <summary>What <see cref="Finished"/> needs of a result's line, apart from the line, which is let go.</summary>
    private static JsonElement Outcome(JsonElement block, JsonElement root)
    {
        var details = Object(root, "toolUseResult");
        var isWrite = details is { } d && d.TryGetProperty("structuredPatch", out _);
        return JsonSerializer.SerializeToElement(new
        {
            failed = Is(block, "is_error"),
            text = ResultText(block),
            patch = Property(details, "structuredPatch"),
            content = isWrite ? Text(details!.Value, "content") : null,
            answers = Property(details, "answers"),
        });
    }

    private static ChatItem Finished(ChatItem item, JsonElement outcome)
    {
        var state = Is(outcome, "failed") ? StepState.Failed : StepState.Done;
        var text = Text(outcome, "text") ?? "";
        return item switch
        {
            StepItem step => step with { State = state, Result = text },
            ChangeItem change when state == StepState.Failed => change with { State = state, Problem = text },
            ChangeItem change => change with { State = state, Hunks = HunksOf(outcome) },
            AskItem ask => ask with { Answered = true, Questions = [.. ask.Questions.Select(q => q with { Answer = Object(outcome, "answers") is { } answers ? Text(answers, q.Text) : null })] },
            _ => item,
        };
    }

    private static IReadOnlyList<DiffHunk> HunksOf(JsonElement outcome)
    {
        List<DiffHunk> hunks = [];
        if (outcome.TryGetProperty("patch", out var patch) && patch.ValueKind == JsonValueKind.Array)
        {
            foreach (var hunk in patch.EnumerateArray().Where(h => h.ValueKind == JsonValueKind.Object))
            {
                hunks.Add(new DiffHunk(Number(hunk, "oldStart"), Number(hunk, "newStart"),
                    [.. Strings(hunk, "lines").Where(l => l.Length > 0 && l[0] is ' ' or '+' or '-')]));
            }
        }

        // A file written new has no patch: all of it is added.
        return hunks.Count == 0 && Text(outcome, "content") is { Length: > 0 } content
            ? [new DiffHunk(0, 1, [.. content.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select(l => "+" + l)])]
            : hunks;
    }

    private static IReadOnlyList<AskedQuestion> QuestionsOf(JsonElement input, JsonElement? answers) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array
            ? [.. questions.EnumerateArray().Where(q => q.ValueKind == JsonValueKind.Object).Select(q => new AskedQuestion(Text(q, "header") ?? "", Text(q, "question") ?? "",
                q.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array ? [.. options.EnumerateArray().Select(o => Text(o, "label")).OfType<string>()] : [],
                null))]
            : [];

    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
        {
            return "";
        }

        var text = (content.ValueKind == JsonValueKind.String ? content.GetString()!
            : content.ValueKind == JsonValueKind.Array ? string.Join('\n', content.EnumerateArray().Select(b => Text(b, "text")).OfType<string>()) : "").Trim();
        return text.Length <= MaxResult ? text : "…" + text[^(MaxResult - 1)..];
    }

    private static string CompactedText(JsonElement root)
    {
        static string Thousands(int tokens) => $"{Math.Round(tokens / 1000.0).ToString(CultureInfo.InvariantCulture)}k";
        return Object(root, "compactMetadata") is { } figures && Number(figures, "preTokens") is var before and > 0 && Number(figures, "postTokens") is var after and > 0
            ? $"Compacted: {Thousands(before)} → {Thousands(after)} tokens" : "Compacted";
    }

    private static string? Between(string text, string open, string close)
    {
        var from = text.IndexOf(open, StringComparison.Ordinal);
        var to = from < 0 ? -1 : text.IndexOf(close, from, StringComparison.Ordinal);
        return to < 0 ? null : text[(from + open.Length)..to].Trim();
    }

    private static JsonElement? Content(JsonElement root) => Object(root, "message") is { } message && message.TryGetProperty("content", out var content) ? content : null;

    private static JsonElement? Object(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.Object } value ? value : null;

    private static JsonElement? Property(JsonElement? of, string name) =>
        of is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool Is(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.True };

    private static int Number(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : 0;

    private static IEnumerable<string> Strings(JsonElement of, string name) =>
        Property(of, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()!) : [];

    private static string? First(JsonElement input, params string[] names) => names.Select(n => Text(input, n)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
