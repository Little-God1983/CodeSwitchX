using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Chats;

/// <summary>What the chats that run in CodeSwitchX do, said by the chat host, before what Claude Code's records say of VS Code's (#530).</summary>
public sealed class HostedChatTabs(IHostedChats hosted, IChatTabs vsCode) : IChatTabs
{
    public ChatTab? TabOf(string sessionId)
    {
        if (hosted.Get(sessionId) is not { } chat)
        {
            return vsCode.TabOf(sessionId);
        }

        if (chat.Status is not { } status)
        {
            return new ChatTab(ChatTabStatus.Idle, Since: null);
        }

        return new ChatTab(status.State switch
        {
            HostedState.Waiting => ChatTabStatus.Waiting,
            HostedState.Working => ChatTabStatus.Busy,
            _ when status.Jobs.Any(j => j.Kind != HostedJob.Command) => ChatTabStatus.Busy, // an agent is work, a server is none (#458)
            _ => ChatTabStatus.Idle,
        }, status.Since);
    }

    public bool Keeps(string sessionId) => hosted.Has(sessionId);
}
