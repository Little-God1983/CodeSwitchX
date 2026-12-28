using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CodeSwitchX.Chats;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>Answers a question about a Claude Code chat from its conversation (#517).</summary>
public interface IChatAnswers
{
    /// <exception cref="YardActionException">It could not be answered; the message says why.</exception>
    Task<ChatAnswer> AnswerAsync(YardChat chat, string question, CancellationToken ct);
}

/// <param name="Said">One to three sentences, said.</param>
/// <param name="ItemId">The item of the conversation that shows it best; null for none.</param>
public sealed record ChatAnswer(string Said, string? ItemId);

/// <summary>
/// The chat's conversation as a numbered record (<see cref="ConversationBrief"/>), given with the question to a reader (<see cref="BrainRole.ChatReader"/>) that has no
/// tools and forgets each question after it: whatever a chat wrote, nobody who can act reads it. One question at a time, as the reader takes them.
/// </summary>
/// <param name="conversationOf">The file of the chat's conversation, by its id; null when it has none.</param>
public sealed partial class ChatAnswers(IConductorBrain reader, Func<string, string?> conversationOf, TimeProvider time, ILogger<ChatAnswers> logger,
    int pageBytes = 4 * 1024 * 1024) : IChatAnswers
{
    /// <summary>The reader's key among the app's brains.</summary>
    public const string BrainKey = "raven-chat-answers";

    /// <summary>How long an answer may take: well under the brain's patience with a tool (<see cref="ClaudeCliBrain.Silence"/>).</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>The most pages of the conversation that are read for a record: a chat of few words may have written many MB.</summary>
    private const int MostPages = 5;

    private readonly SemaphoreSlim _one = new(1, 1);

    public async Task<ChatAnswer> AnswerAsync(YardChat chat, string question, CancellationToken ct)
    {
        // The limit counts the reading and the wait behind another question too: the brain's patience with the tool does.
        using var limit = new CancellationTokenSource(Limit, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var held = false;
        try
        {
            var (record, ids) = await RecordAsync(chat, both.Token).ConfigureAwait(false);
            await _one.WaitAsync(both.Token).ConfigureAwait(false);
            held = true;
            var reply = new StringBuilder();
            var asked = $"The record of the chat \"{chat.Title}\" in {chat.Workspace}:\n{record}\n\nThe user's question about it: {question}";
            await foreach (var e in reader.AskAsync(asked, both.Token).ConfigureAwait(false))
            {
                switch (e)
                {
                    case BrainText { Delta: var piece }:
                        reply.Append(piece);
                        break;
                    case BrainFailed { Reason: var why }:
                        logger.LogWarning("A question about chat {Id} could not be answered: {Why}", chat.Id, why);
                        throw new YardActionException($"The question about the {chat.Title} chat could not be answered: {why}");
                }
            }

            logger.LogInformation("Answered a question about chat {Id} from {Chars} characters of its conversation", chat.Id, record.Length);
            return Parse(reply.ToString(), ids) ?? throw new YardActionException($"The question about the {chat.Title} chat got no answer.");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new YardActionException($"Answering the question about the {chat.Title} chat took longer than {Limit.TotalSeconds:0} seconds and was given up.");
        }
        finally
        {
            if (held)
            {
                _one.Release();
            }
        }
    }

    /// <summary>The conversation from its end, as far back as a record holds.</summary>
    private async Task<(string Text, IReadOnlyList<string> Ids)> RecordAsync(YardChat chat, CancellationToken ct)
    {
        var none = new YardActionException($"CodeSwitchX cannot read the conversation of the {chat.Title} chat, so it cannot answer questions about it.");
        if (conversationOf(chat.Id) is not { } path)
        {
            throw none;
        }

        try
        {
            return await Task.Run(() =>
            {
                var file = new ConversationFile(path, pageBytes);
                var page = file.ReadNewest();
                IReadOnlyList<ChatItem> items = page.Items;
                for (var pages = 1; ; pages++)
                {
                    var (text, ids) = ConversationBrief.Of(items, more: page.HasOlder, zone: time.LocalTimeZone);
                    if (!page.HasOlder || ids.Count < items.Count || pages == MostPages)
                    {
                        return ids.Count > 0 ? (text, ids) : throw none;
                    }

                    ct.ThrowIfCancellationRequested();
                    page = file.ReadOlder();
                    items = [.. page.Items, .. items.ExceptBy(page.Items.Select(i => i.Id), i => i.Id, StringComparer.Ordinal)];
                }
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The conversation of chat {Id} could not be read for a question about it", chat.Id);
            throw none;
        }
    }

    /// <summary>The answer on one line, and the item its last line names; null for a reply that says nothing.</summary>
    /// <param name="ids">The record's items: the entry numbered 1 is the first.</param>
    internal static ChatAnswer? Parse(string reply, IReadOnlyList<string> ids)
    {
        var lines = reply.Replace("**", "").Replace("`", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        string? item = null;
        if (lines.Count > 0 && Shows().Match(lines[^1]) is { Success: true } shows)
        {
            lines.RemoveAt(lines.Count - 1);
            item = int.TryParse(shows.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= ids.Count
                ? ids[number - 1]
                : null;
        }

        return lines.Count == 0 ? null : new ChatAnswer(string.Join(' ', lines), item);
    }

    /// <summary>"Shows: 12", with the brackets a model may leave around the number, or anything that is no number.</summary>
    [GeneratedRegex(@"^Shows:\s*\[?(\w*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shows();
}
