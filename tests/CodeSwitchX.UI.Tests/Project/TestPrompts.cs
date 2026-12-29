using CodeSwitchX.Chats;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The prompts of hosted chats where Raven takes none.</summary>
internal static class TestPrompts
{
    public static HostedPrompts Of(IHostedChats hosted, IEventBus? bus = null, TimeProvider? time = null)
    {
        bus ??= new EventBus(NullLogger<EventBus>.Instance);
        time ??= new FakeTimeProvider();
        return new HostedPrompts(hosted, new ChatAsks(bus, time), bus, time, NullLogger<HostedPrompts>.Instance);
    }
}
