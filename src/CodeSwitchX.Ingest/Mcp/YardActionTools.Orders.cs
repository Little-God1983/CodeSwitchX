using System.ComponentModel;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using static CodeSwitchX.Ingest.Mcp.ToolActs;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>What the brain wants sent (<c>tell_chat</c>), as it gives it.</summary>
public sealed record ChatOrder(
    [property: Description("What the chat is to read, complete in itself, word for word: it knows nothing of what the user said to you.")] string Message,
    [property: Description("The chat it is for: its id from the briefing or list_chats; its start is enough. Not with project.")] string? Chat = null,
    [property: Description("For work in a new chat: the workspace or project as the user named it. Not with chat.")] string? Project = null,
    [property: Description("What the same chat is to do once that is done, when the user said so now (\"and when that is done, run the tests\"): one message a step, in order, at most two. "
        + "The app sends each by itself once the turn before it is through, unless it failed or asks something. Not for a step whose words depend on what comes of the first, nor for "
        + "another chat: those you place when the time comes.")] string[]? Then = null,
    [property: Description("With project: a folder of it, only when the user named one apart from the project.")] string? Folder = null,
    [property: Description("With project: a model for this chat only: an alias (Fable, Opus, Sonnet, Haiku) or a full id.")] string? Model = null,
    [property: Description("With project: an effort level for this chat only: low, medium, high, xhigh or max.")] string? Effort = null,
    [property: Description("True when it changes something on GitHub, or was your idea and not the user's: then it is asked for even where the user has you send at once.")] bool NeedsYes = false);

public sealed partial class YardActionTools
{
    private const string NothingPlaced = " Nothing was put on a card.";

    [McpServerTool(Name = "tell_chat", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Has something sent to chats: a task, an answer to what one asked at the end of its turn, \"continue\"; or a new chat started with its task. For every chat, in CodeSwitchX or "
        + "in a VS Code tab. Give every order of the user's words in one call. It sends nothing: the orders go on a card, the app reads it to the user once you are done, finds their yes itself "
        + "and sends each word for word. So do not ask the user first, and say nothing after the call. Where the user has you send at once, it says so and what became of it.")]
    public async Task<string> TellChat([Description("One order for each chat.")] ChatOrder[] orders, CancellationToken cancellationToken = default)
    {
        List<RavenOrder> placed = [];
        try
        {
            foreach (var order in orders ?? [])
            {
                placed.Add(await OrderOfAsync(order, cancellationToken).ConfigureAwait(false));
            }

            if (placed.Count == 0)
            {
                throw new McpException("Give at least one order: whom it is for, and the message.");
            }
        }
        catch (McpException ex)
        {
            throw new McpException(ex.Message + NothingPlaced);
        }

        return await PlaceAsync(placed, cancellationToken).ConfigureAwait(false);
    }

    [McpServerTool(Name = "send_card", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("A card that was not answered (they stand in front of the question under \"Cards not sent yet\"): read has the app read it to the user again and ask for their yes (\"yes, send that "
        + "now\", \"what did you want to send?\"), drop takes it away unsent (\"forget that message\"). To change what it says, call tell_chat anew. After read say nothing more.")]
    public Task<string> SendCard(
        [Description("The card's number. Left out: the only one there is.")] int? card = null,
        [Description("read or drop.")] string what = "read",
        CancellationToken cancellationToken = default)
    {
        var drop = (what ?? "").Trim().ToLowerInvariant() switch
        {
            "read" => false,
            "drop" => true,
            _ => throw new McpException($"what is \"read\" or \"drop\", not '{what}'. A card is sent by the user's yes alone."),
        };
        return Act(() => actions.SendCardAsync(card, drop, scope?.Key, cancellationToken));
    }

    [McpServerTool(Name = "look_up_issue", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Finds out what one GitHub issue says, open or closed (\"what is issue 12 about?\"), or which issues there are about something (\"is there an issue about the sidebar?\"). A chat of the "
        + "workspace reads it; the answer comes with its report. It changes nothing, so it asks the user nothing. Which issues are open you see with get_github, without this.")]
    public async Task<string> LookUpIssue(
        [Description("The workspace or project as the user named it, or as the talk makes clear. Left out: the one on screen.")] string? project = null,
        [Description("The issue's number.")] int? number = null,
        [Description("Words to look for, when no number was said: few and telling ones.")] string? words = null,
        CancellationToken cancellationToken = default)
    {
        var sought = Sought(words);
        if (number is > 0 == sought.Length > 0)
        {
            throw new McpException("Give the issue's number, or words to look for, and not both. Nothing was looked up.");
        }

        var workspace = string.IsNullOrWhiteSpace(project)
            ? await OnScreenAsync(cancellationToken).ConfigureAwait(false) ?? throw new McpException("Say which project the issue is of. Nothing was looked up.")
            : (await OneWorkspaceAsync(project, cancellationToken).ConfigureAwait(false)).Workspace;
        var message = number is { } one
            ? $"{RavenOrder.IssueJob} view {one} --comments here and tell me in two sentences what it is about and where it stands."
            : $"{RavenOrder.IssueJob} list --state all --search \"{sought}\" here and name what you find, with its number and whether it is open.";

        // One that is there for issues and at rest; any other has work in it.
        var chat = (await yard.ChatsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(c => c is { ForIssues: true, State: SessionState.Idle, NeedsYou: false } && c.WorkspaceId == workspace.Id && CanBeTold(c));
        return await PlaceAsync([chat is null ? new NewChatOrder(workspace, null, null, null, message, [], IsLookUp: true) : new MessageOrder(chat, message, [], IsLookUp: true)],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Letters, digits and what stands within a word, and nothing else: these go into a command line, and a chat may have put them into the talk.</summary>
    private static string Sought(string? words) => string.Join(' ', new string([.. (words ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_' or '#' ? c : ' ')])
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(12)).TrimStart('-');

    private async Task<RavenOrder> OrderOfAsync(ChatOrder order, CancellationToken ct)
    {
        List<string> then = [.. (order.Then ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())];
        if (string.IsNullOrWhiteSpace(order.Chat) == string.IsNullOrWhiteSpace(order.Project))
        {
            throw new McpException("An order is for one chat or for a new one in a project: give chat or project.");
        }

        if (string.IsNullOrWhiteSpace(order.Message))
        {
            throw new McpException("Say what to send: a message is empty.");
        }

        if (then.Count > RavenOrder.MostSteps - 1)
        {
            throw new McpException($"At most {RavenOrder.MostSteps - 1} steps can follow a message. Leave the later ones out, and say so.");
        }

        var message = order.Message.Trim();
        if (string.IsNullOrWhiteSpace(order.Chat))
        {
            var (workspace, folder) = await PlaceForChatAsync(order.Project, order.Folder, ct).ConfigureAwait(false);
            return new NewChatOrder(workspace, folder, ChatSettings(order.Model), ChatSettings(order.Effort), message, then, order.NeedsYes);
        }

        var chat = await OneChatAsync(order.Chat, "", ct).ConfigureAwait(false);
        return CanBeTold(chat) ? new MessageOrder(chat, message, then, order.NeedsYes)
            : throw new McpException($"The {chat.Title} chat is not open in a VS Code tab and does not run in CodeSwitchX, so nothing can be told to it.");

        static string? ChatSettings(string? said) => string.IsNullOrWhiteSpace(said) ? null : said.Trim();
    }

    private static bool CanBeTold(YardChat chat) => chat.RunsHere || chat.SendName is { Length: > 0 };

    /// <summary>The talk is about whom they are for, whatever becomes of them.</summary>
    private Task<string> PlaceAsync(IReadOnlyList<RavenOrder> orders, CancellationToken ct)
    {
        foreach (var order in orders)
        {
            _ = order switch
            {
                MessageOrder o => On(o.Chat).Id,
                AnswerOrder o => On(o.Chat).Id,
                NewChatOrder o => Showing(o.Workspace).Name,
                _ => "",
            };
        }

        return Act(() => actions.PlaceOrdersAsync(orders, scope?.Key, ct));
    }
}
