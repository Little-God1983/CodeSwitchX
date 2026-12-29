using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Settings;

namespace CodeSwitchX.UI.Tests.Settings;

/// <summary>What the new version of the chat host waits for (#530).</summary>
public sealed class ChatHostViewModelTests
{
    private readonly FakeHostedChats _hosted = new();
    private readonly ChatHostViewModel _host;

    public ChatHostViewModelTests()
    {
        _host = new ChatHostViewModel(_hosted, id => id == "a" ? "Lamp shades" : null, new ImmediateDispatcher());
        Put("a", HostedState.Working);
        Put("b", HostedState.Working);
        Put("c", HostedState.Idle);
    }

    private void Put(string id, HostedState state) => _hosted.Put(new HostedChat(id, Guid.Empty, "", DateTimeOffset.MinValue, FakeHostedChats.Status(id, state)));

    [Fact]
    public void The_chats_a_new_version_waits_for_are_named()
    {
        _host.WaitsFor.ShouldBeNull();

        _hosted.Outdate(true);
        _host.WaitsFor.ShouldBe("A new version of the chat host waits for: Lamp shades, a chat without a title");

        Put("b", HostedState.Idle);
        _host.WaitsFor.ShouldBe("A new version of the chat host waits for: Lamp shades");
        Put("a", HostedState.Idle);
        _host.WaitsFor.ShouldBeNull("it comes by itself now");
    }

    [Fact]
    public async Task Stopping_them_ends_those_at_work_and_no_other()
    {
        _hosted.Outdate(true);

        await _host.StopCommand.ExecuteAsync(null);

        _hosted.Asked.Order().ShouldBe(["rest a", "rest b"]);
        _host.WaitsFor.ShouldBeNull();
        _host.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task One_that_does_not_stop_is_said()
    {
        _hosted.Outdate(true);
        _hosted.On = _ => throw new YardActionException("The chat host does not answer.");

        await _host.StopCommand.ExecuteAsync(null);

        _host.Problem.ShouldBe("The chat host does not answer.");
        _host.WaitsFor.ShouldNotBeNull();
    }
}
