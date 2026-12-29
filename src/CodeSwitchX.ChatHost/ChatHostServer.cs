using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;
using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.ChatHost;

/// <summary>
/// Runs the chats and serves every app that connects (#530). It holds processes, passes messages and remembers where each chat stands; what is
/// shown, counted or decided is the app's business. A chat's lines, the apps' asks and what they are told all pass one lock, so that an app that
/// connects is told where all stands and then each change after it, none lost and none twice.
/// </summary>
/// <param name="log">Gets starts, ends and errors: never what is said in a chat.</param>
internal sealed class ChatHostServer(string pipeName, IHostedProcessStarter starter, TimeProvider time, string version = "", Action<string>? log = null)
{
    /// <summary>What an app may be behind before it is let go: it connects again and is told where all stands.</summary>
    private const int MaxBehind = 2_000;

    private static readonly TimeSpan Alone = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LastWords = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Chat> _chats = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Connection> _connections = [];
    private readonly CancellationTokenSource _over = new();
    private ITimer? _alone;
    private bool _ending;

    /// <summary>Until it is told to end, or was alone with nothing at work for ten minutes. No chat runs any more then.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _over.Token);
        lock (_gate)
        {
            WatchAlone();
        }

        while (!stop.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(
                pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(new Connection(pipe)), CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false); // whoever connected left at once, or the host ends
            }
        }

        await EndAllAsync().ConfigureAwait(false);
        List<Connection> connections;
        lock (_gate)
        {
            _alone?.Dispose();
            connections = [.. _connections];
        }

        await Task.WhenAll(connections.Select(c => c.CloseAsync(LastWords))).ConfigureAwait(false);
    }

    private async Task ServeAsync(Connection connection)
    {
        var writing = connection.WriteAllAsync();
        try
        {
            using var from = new StreamReader(connection.Pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 16_384, leaveOpen: true);
            while (await from.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (HostMessages.Read(line) is { } message)
                {
                    Take(connection, message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // the app is gone, or was let go
        }
        catch (Exception ex)
        {
            log?.Invoke($"a connection failed: {ex}");
        }
        finally
        {
            lock (_gate)
            {
                _connections.Remove(connection);
                WatchAlone();
            }

            await connection.CloseAsync(TimeSpan.Zero).ConfigureAwait(false);
            await writing.ConfigureAwait(false);
        }
    }

    private void Take(Connection connection, HostMessage message)
    {
        lock (_gate)
        {
            switch (message)
            {
                case Hello hello:
                    log?.Invoke($"CodeSwitchX {hello.AppVersion} connected");
                    connection.Tell(new Welcome(version, Environment.ProcessId, [.. _chats.Values.Select(c => c.State.Status)]));
                    _connections.Add(connection);
                    WatchAlone();
                    break;

                case StartChat start:
                    connection.Tell(new Reply(start.Ask, Start(start)));
                    break;

                case SendText send:
                    connection.Tell(new Reply(send.Ask, With(send.ChatId, chat =>
                    {
                        chat.State.Sent(send.MessageId, send.Text);
                        chat.Process.Write(ClaudeLines.Message(send.MessageId, send.Text));
                        TellStatus(chat);
                        return null;
                    })));
                    break;

                case Interrupt interrupt:
                    connection.Tell(new Reply(interrupt.Ask, With(interrupt.ChatId, chat =>
                    {
                        chat.Process.Write(ClaudeLines.Interrupt(NewId()));
                        return null;
                    })));
                    break;

                case AnswerPrompt answer:
                    connection.Tell(new Reply(answer.Ask, With(answer.ChatId, chat =>
                    {
                        if (!chat.State.Answered(answer.RequestId))
                        {
                            return "The prompt is not open any more.";
                        }

                        chat.Process.Write(ClaudeLines.Answer(answer.RequestId, answer.ResponseJson));
                        TellStatus(chat);
                        return null;
                    })));
                    break;

                case EndChat end:
                    _ = EndAsync(connection, end);
                    break;

                case EndHost end when !end.EvenAtWork && _chats.Values.Any(c => c.State.Status.AtWork):
                    connection.Tell(new Reply(end.Ask, "A chat is at work."));
                    break;

                case EndHost end:
                    _ = EndAsync(connection, end);
                    break;
            }
        }
    }

    /// <returns>Null when it runs, else why not.</returns>
    private string? Start(StartChat start)
    {
        if (_ending)
        {
            return "The chat host is ending.";
        }

        if (_chats.TryGetValue(start.ChatId, out var known) && known.State.Status.Pid is not null)
        {
            return "The chat runs already.";
        }

        var chat = new Chat(new ChatProcessState(start.ChatId, time));
        try
        {
            chat.Process = starter.Start(start, line => Read(chat, line), how => Ended(start.ChatId, chat, how));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            log?.Invoke($"chat {start.ChatId} could not be started: {ex.Message}");
            return ex.Message;
        }

        _chats[start.ChatId] = chat;
        chat.State.Started(chat.Process.Pid);
        chat.Process.Write(ClaudeLines.Initialize(NewId()));
        log?.Invoke($"chat {start.ChatId} started, process {chat.Process.Pid}{(start.Resume ? ", with its conversation" : "")}");
        TellStatus(chat);
        return null;
    }

    private string? With(string chatId, Func<Chat, string?> act) =>
        _chats.TryGetValue(chatId, out var chat) && chat.State.Status.Pid is not null && !chat.IsEnding ? act(chat) : "The chat does not run.";

    private void Read(Chat chat, string line)
    {
        lock (_gate)
        {
            var outcome = chat.State.Apply(line);
            if (outcome.Unsupported is { } request)
            {
                chat.Process.Write(ClaudeLines.Unsupported(request));
            }

            if (outcome.Written is { } text)
            {
                TellAll(new TextWritten(chat.State.Status.ChatId, text));
            }

            if (outcome.Changed)
            {
                TellStatus(chat);
            }
        }
    }

    private void Ended(string chatId, Chat chat, string how)
    {
        lock (_gate)
        {
            log?.Invoke($"chat {chatId} ended{(chat.IsEnding ? " as told" : "")}, {how}");
            chat.State.Stopped(chat.IsEnding ? null : how);
            if (chat.IsEnding)
            {
                _chats.Remove(chatId);
            }

            TellStatus(chat);
        }
    }

    private async Task EndAsync(Connection connection, EndChat end)
    {
        Task ending;
        lock (_gate)
        {
            ending = EndChat(end.ChatId);
        }

        await ending.ConfigureAwait(false);
        connection.Tell(new Reply(end.Ask, null));
    }

    private async Task EndAsync(Connection connection, EndHost end)
    {
        lock (_gate)
        {
            _ending = true;
        }

        log?.Invoke($"told to end{(end.EvenAtWork ? ", whatever is at work" : "")}");
        await EndAllAsync().ConfigureAwait(false);
        connection.Tell(new Reply(end.Ask, null));
        await _over.CancelAsync().ConfigureAwait(false);
    }

    private Task EndAllAsync()
    {
        lock (_gate)
        {
            _ending = true;
            return Task.WhenAll(_chats.Keys.ToList().Select(EndChat));
        }
    }

    /// <summary>One without a process is only forgotten.</summary>
    private Task EndChat(string chatId)
    {
        if (!_chats.TryGetValue(chatId, out var chat))
        {
            return Task.CompletedTask;
        }

        if (chat.State.Status.Pid is null)
        {
            _chats.Remove(chatId);
            return Task.CompletedTask;
        }

        chat.IsEnding = true;
        return chat.Process.EndAsync();
    }

    private void TellStatus(Chat chat)
    {
        TellAll(new StatusChanged(chat.State.Status));
        WatchAlone();
    }

    private void TellAll(HostMessage message)
    {
        foreach (var connection in _connections)
        {
            connection.Tell(message);
        }
    }

    /// <summary>Its ten minutes begin when the last app has gone and nothing is at work, and are over when either changes.</summary>
    private void WatchAlone()
    {
        if (_connections.Count > 0 || _chats.Values.Any(c => c.State.Status.AtWork))
        {
            _alone?.Dispose();
            _alone = null;
            return;
        }

        _alone ??= time.CreateTimer(_ => LeaveAlone(), null, Alone, Timeout.InfiniteTimeSpan);
    }

    private void LeaveAlone()
    {
        lock (_gate)
        {
            if (_alone is null)
            {
                return; // an app came just now
            }

            _ending = true;
        }

        log?.Invoke("alone, and nothing at work: ends");
        _over.Cancel();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private sealed class Chat(ChatProcessState state)
    {
        public ChatProcessState State { get; } = state;

        /// <summary>Set under the lock its first line waits for.</summary>
        public IHostedProcess Process { get; set; } = null!;

        /// <summary>It was told to end: how it ends is no news.</summary>
        public bool IsEnding { get; set; }
    }

    /// <summary>One app. What it is told waits in a queue, so that one that does not listen never holds up a chat.</summary>
    private sealed class Connection(NamedPipeServerStream pipe)
    {
        private readonly Channel<HostMessage> _tell = Channel.CreateBounded<HostMessage>(new BoundedChannelOptions(MaxBehind) { SingleReader = true });
        private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public NamedPipeServerStream Pipe => pipe;

        public void Tell(HostMessage message)
        {
            if (!_tell.Writer.TryWrite(message) && _tell.Writer.TryComplete())
            {
                pipe.Dispose(); // too far behind
            }
        }

        public async Task WriteAllAsync()
        {
            try
            {
                var to = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 16_384, leaveOpen: true) { NewLine = "\n" };
                await foreach (var message in _tell.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    await to.WriteLineAsync(HostMessages.Write(message)).ConfigureAwait(false);
                    if (_tell.Reader.Count == 0)
                    {
                        await to.FlushAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // the app is gone
            }
            finally
            {
                _written.TrySetResult();
            }
        }

        /// <param name="lastWords">How long what it was told last may take to reach it.</param>
        public async Task CloseAsync(TimeSpan lastWords)
        {
            _tell.Writer.TryComplete();
            await Task.WhenAny(_written.Task, Task.Delay(lastWords)).ConfigureAwait(false);
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}
