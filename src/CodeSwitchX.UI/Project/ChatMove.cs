using CodeSwitchX.Chats;
using CodeSwitchX.Core.Paths;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Project;

/// <summary>Takes a chat out of VS Code to go on in CodeSwitchX (#530). Its Claude Code there ends first: two would write one conversation.</summary>
/// <param name="startOf">How the chat's conversation started; null when it cannot be read.</param>
/// <param name="runsInTerminal">Whether it runs outside VS Code's tabs right now.</param>
/// <param name="tabOf">What its tab shows; null for one that does not run in any.</param>
public sealed class ChatMove(IVsCodeChats vsCode, IHostedChats hosted, Func<string, ConversationStart?> startOf, Func<string, bool> runsInTerminal,
    Func<string, ChatTab?> tabOf, ILogger<ChatMove> logger)
{
    internal const string AtWork = "This chat is at work in VS Code. You can continue it here once it is done.";
    internal const string Waits = "This chat waits for your answer in VS Code.";
    internal const string InTerminal = "This chat runs in a terminal. Close it there to continue it here.";

    /// <summary>Reads Claude Code's records: not for the UI thread.</summary>
    public bool RunsInTerminal(string sessionId) => runsInTerminal(sessionId);

    /// <summary>Closes the chat's tab, waits for its Claude Code to end and goes on with the conversation here.</summary>
    /// <param name="hasTab">VS Code lists a tab of it in the project's window, running or not.</param>
    /// <param name="folders">The project's.</param>
    /// <exception cref="YardActionException">
    /// It says why, for the user. The chat is where it was; only when nothing but its start failed is it on the list of those that run here.
    /// </exception>
    public async Task ContinueAsync(string sessionId, Workspace workspace, bool hasTab, IReadOnlyList<string> folders, CancellationToken ct)
    {
        try
        {
            // What the line said may be seconds old.
            if (runsInTerminal(sessionId))
            {
                throw new YardActionException(InTerminal);
            }

            switch (tabOf(sessionId)?.Status)
            {
                case ChatTabStatus.Busy:
                    throw new YardActionException(AtWork);
                case ChatTabStatus.Waiting:
                    throw new YardActionException(Waits);
            }

            try
            {
                await vsCode.CloseAsync(sessionId, hasTab ? workspace : null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ChatNotInTabException or VsCodeNotOpenException)
            {
                logger.LogDebug("Chat {SessionId} has no tab to close: {Reason}", sessionId, ex.Message);
            }

            // Claude Code finds a conversation by the folder it began in, a worktree's too.
            var folder = startOf(sessionId)?.Folder ?? folders[0];
            var others = folders.Where(f => PathNormalizer.Normalize(f) != PathNormalizer.Normalize(folder));
            await hosted.ContinueAsync(sessionId, workspace.Id, folder, [.. others], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (YardActionException or OperationCanceledException))
        {
            logger.LogError(ex, "Moving chat {SessionId} into CodeSwitchX failed", sessionId);
            throw new YardActionException("The chat could not be moved. The log says why.");
        }
    }
}
