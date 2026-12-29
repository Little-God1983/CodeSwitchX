using System.Globalization;
using System.IO.Pipes;
using System.Text;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Tests;

namespace CodeSwitchX.ChatHost.Tests;

/// <summary>An app at the other end of the host's pipe: it says hello, keeps all it is told, and asks.</summary>
internal sealed class HostConnection : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamWriter _to;
    private readonly List<HostMessage> _heard = [];
    private int _asks;

    private HostConnection(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _to = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    }

    public bool IsClosed { get; private set; }

    /// <param name="reads">False for an app that hangs: it is told, and does not listen.</param>
    public static async Task<HostConnection> OpenAsync(string pipeName, bool reads = true)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync((int)Patience.Shared.Limit.TotalMilliseconds, TestContext.Current.CancellationToken);
        var connection = new HostConnection(pipe);
        await connection.SendAsync(new Hello("test"));
        if (reads)
        {
            _ = Task.Run(connection.ListenAsync);
            await connection.HearAsync<Welcome>();
        }

        return connection;
    }

    public Welcome Welcome => Heard().OfType<Welcome>().Single();

    public IReadOnlyList<HostMessage> Heard()
    {
        lock (_heard)
        {
            return [.. _heard];
        }
    }

    public Task SendAsync(HostMessage message) => _to.WriteLineAsync(HostMessages.Write(message));

    /// <summary>Null when it was done, else why not.</summary>
    public async Task<string?> AskAsync(Func<string, HostMessage> message)
    {
        var ask = Interlocked.Increment(ref _asks).ToString(CultureInfo.InvariantCulture);
        await SendAsync(message(ask));
        return (await HearAsync<Reply>(r => r.Ask == ask)).Error;
    }

    public async Task<T> HearAsync<T>(Func<T, bool>? which = null)
        where T : HostMessage
    {
        T? found = null;
        await Patience.Shared.UntilAsync(() => (found = Heard().OfType<T>().FirstOrDefault(m => which?.Invoke(m) ?? true)) is not null, $"no such {typeof(T).Name} came");
        return found!;
    }

    public Task<StatusChanged> StatusAsync(string chatId, Func<ChatStatus, bool> which) => HearAsync<StatusChanged>(m => m.Chat.ChatId == chatId && which(m.Chat));

    /// <summary>All that was written in a chat, as an app puts it together from here on.</summary>
    public string Written(string chatId) => string.Concat(Heard().OfType<TextWritten>().Where(t => t.ChatId == chatId).Select(t => t.Text));

    public async ValueTask DisposeAsync() => await _pipe.DisposeAsync();

    private async Task ListenAsync()
    {
        try
        {
            using var from = new StreamReader(_pipe, new UTF8Encoding(false), leaveOpen: true);
            while (await from.ReadLineAsync() is { } line)
            {
                var message = HostMessages.Read(line).ShouldNotBeNull();
                lock (_heard)
                {
                    _heard.Add(message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // the test, or the host, closed it
        }

        IsClosed = true;
    }
}
