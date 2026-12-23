using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// A brain for the rig's own tests (#502): in each turn it does what the test has written for it. It calls the app's tools over their server, found by the same
/// file and under the same name as Claude Code finds it, and says when it is in a question or a report as <see cref="ClaudeCliBrain"/> does; so what the tools
/// refuse, they refuse it too.
/// </summary>
internal sealed class ScriptedBrain(BrainSetup setup, Func<ScriptedTurn, Task> play) : IConductorBrain
{
    /// <summary>As its tool calls name its Raven chat.</summary>
    private readonly string _chat = YardMcp.ChatKey(setup.Chat.WorkspaceId, setup.Role == BrainRole.Overview)!;

    public BrainSetup Setup => setup;

    /// <summary>What it was asked with, in order, and whether as a report.</summary>
    public List<(string Text, bool IsReport)> Asked { get; } = [];

    public bool IsDisposed => _gone.IsCancellationRequested;

    private readonly CancellationTokenSource _gone = new();

    public IAsyncEnumerable<BrainEvent> AskAsync(string text, CancellationToken ct) => TakeAsync(text, isReport: false, ct);

    public IAsyncEnumerable<BrainEvent> ReportAsync(string report, CancellationToken ct) => TakeAsync(report, isReport: true, ct);

    private async IAsyncEnumerable<BrainEvent> TakeAsync(string text, bool isReport, [EnumeratorCancellation] CancellationToken ct)
    {
        Asked.Add((text, isReport));
        var events = Channel.CreateUnbounded<BrainEvent>();
        var playing = PlayAsync(new ScriptedTurn(text, isReport, Asked.Count, events.Writer, ConnectAsync, ct, _gone.Token), events.Writer);
        yield return new BrainQuestionSent();
        await foreach (var e in events.Reader.ReadAllAsync(CancellationToken.None))
        {
            yield return e;
        }

        await playing;
    }

    private async Task PlayAsync(ScriptedTurn turn, ChannelWriter<BrainEvent> events)
    {
        await Task.Yield();
        var (begin, end) = turn.IsReport ? ((Action<string>)setup.Asked.BeginReport, (Action<string>)setup.Asked.EndReport) : (setup.Asked.Begin, setup.Asked.End);
        try
        {
            begin(_chat);
            await play(turn);
            events.Complete();
        }
        catch (Exception ex)
        {
            events.Complete(ex);
        }
        finally
        {
            end(_chat);
        }
    }

    /// <summary>The app's server, by the config the brain's process is started with.</summary>
    private async Task<McpClient> ConnectAsync(CancellationToken ct)
    {
        using var config = JsonDocument.Parse(ChatMcpConfig.Servers(setup.Paths.McpConfigFile, _chat));
        var server = config.RootElement.GetProperty(YardMcp.ServerName);
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(server.GetProperty("url").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = server.GetProperty("headers").EnumerateObject().ToDictionary(h => h.Name, h => h.Value.GetString()!),
        }), cancellationToken: ct);
    }

    public void WarmUp()
    {
    }

    public void Rest()
    {
    }

    public async ValueTask DisposeAsync() => await _gone.CancelAsync();
}

/// <summary>A turn of a <see cref="ScriptedBrain"/>, as the test plays it.</summary>
/// <param name="Number">Which turn of the brain's it is, from 1.</param>
/// <param name="GivenUp">Cancelled when nobody waits for the turn any more.</param>
/// <param name="LetGo">Cancelled when the brain is disposed: its process is killed then, whatever it is at.</param>
internal sealed record ScriptedTurn(string Text, bool IsReport, int Number, ChannelWriter<BrainEvent> Events,
    Func<CancellationToken, Task<McpClient>> ConnectAsync, CancellationToken GivenUp, CancellationToken LetGo)
{
    private int _calls;

    /// <summary>Says it, in two pieces, as an answer streams in.</summary>
    public void Say(string words)
    {
        Write(new BrainText(words[..(words.Length / 2)]));
        Write(new BrainText(words[(words.Length / 2)..]));
    }

    public void Write(BrainEvent e) => Events.TryWrite(e);

    /// <summary>Calls the tool of the app; what came back, and whether it was refused.</summary>
    public async Task<(string Text, bool Refused)> CallAsync(string tool, object? arguments = null)
    {
        var input = JsonSerializer.SerializeToElement(arguments ?? new { });
        var id = $"call {Number}.{++_calls}";
        Write(new BrainToolCall(id, tool, input.GetRawText()));
        await using var server = await ConnectAsync(GivenUp);
        var result = await server.CallToolAsync(tool, input.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value), cancellationToken: GivenUp);
        Write(new BrainToolResult(id, result.IsError == true));
        return (string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)), result.IsError == true);
    }

    /// <summary>Tells a chat something, as Claude Code would for a name no session has: nothing of it reaches the app, and it fails.</summary>
    public void Tell(string sendName, string message)
    {
        var id = $"call {Number}.{++_calls}";
        Write(new BrainToolCall(id, BrainTools.Send, JsonSerializer.Serialize(new { to = sendName, message })));
        Write(new BrainToolResult(id, Failed: true));
    }
}
