using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using CodeSwitchX.Chats.Protocol;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Chats;

/// <summary>The chat host refused something, or cannot be reached.</summary>
public sealed class ChatHostException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The app's end of the chat host's pipe (#530).</summary>
public interface IChatHostClient : IAsyncDisposable
{
    bool IsConnected { get; }

    string? HostVersion { get; }

    /// <summary>The host that runs is not the one this app ships. It is replaced as soon as no chat is at work.</summary>
    bool IsOutdated { get; }

    /// <summary>The chats the host knows, by id. One at rest is not among them.</summary>
    IReadOnlyDictionary<string, ChatStatus> Chats { get; }

    // On a thread of the client's own, one after the other.

    event Action<ChatStatus>? Changed;

    /// <summary>A chat, and what to add to its <see cref="ChatStatus.LiveText"/>.</summary>
    event Action<string, string>? Written;

    event Action? ConnectionChanged;

    /// <summary>The host ended without being told to: where its chats stood last.</summary>
    event Action<IReadOnlyList<ChatStatus>>? Died;

    /// <param name="start">Start the host when none runs; else the client stays unconnected then.</param>
    /// <exception cref="ChatHostException">It does not start, or belongs to somebody else.</exception>
    Task ConnectAsync(bool start, CancellationToken ct);

    /// <param name="message">Given the ask's id.</param>
    /// <exception cref="ChatHostException">The host refused, with its reason; or it cannot be reached.</exception>
    Task AskAsync(Func<string, HostMessage> message, CancellationToken ct);
}

/// <inheritdoc cref="IChatHostClient"/>
public sealed class ChatHostClient : IChatHostClient
{
    /// <summary>Between tries to reach a host that runs and was lost; the last one again and again.</summary>
    private static readonly TimeSpan[] Again = [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    /// <summary>A host is not replaced while the app is in the middle of something with it: starting a chat and then writing to it, say.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StartAgainAfter = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly ChatHostFiles _files;
    private readonly string _appVersion;
    private readonly TimeProvider _time;
    private readonly ILogger<ChatHostClient> _logger;
    private readonly Action<string> _start;
    private readonly TimeSpan _patience;

    /// <summary>One connects, or replaces the host, at a time.</summary>
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly CancellationTokenSource _over = new();
    private readonly Lock _gate = new();
    private Connection? _connection;
    private ImmutableDictionary<string, ChatStatus> _chats = Empty;
    private int? _lostHost;
    private DateTimeOffset _lastAsk = DateTimeOffset.MinValue;
    private ITimer? _look;
    private long _asks;

    /// <param name="start">Starts the exe it is given, as a program that does not end with the app.</param>
    /// <param name="patience">How long a host may take to start; 20 s by default.</param>
    public ChatHostClient(string pipeName, ChatHostFiles files, string appVersion, TimeProvider time, ILogger<ChatHostClient> logger, Action<string> start, TimeSpan? patience = null)
    {
        _pipeName = pipeName;
        _files = files;
        _appVersion = appVersion;
        _time = time;
        _logger = logger;
        _start = start;
        _patience = patience ?? TimeSpan.FromSeconds(20);
    }

    public event Action<ChatStatus>? Changed;

    public event Action<string, string>? Written;

    public event Action? ConnectionChanged;

    public event Action<IReadOnlyList<ChatStatus>>? Died;

    private static ImmutableDictionary<string, ChatStatus> Empty { get; } = ImmutableDictionary.Create<string, ChatStatus>(StringComparer.OrdinalIgnoreCase);

    public bool IsConnected => Volatile.Read(ref _connection) is not null;

    public string? HostVersion => Volatile.Read(ref _connection)?.Welcome.HostVersion;

    public bool IsOutdated => HostVersion is { } version && version != _files.Version;

    public IReadOnlyDictionary<string, ChatStatus> Chats => Volatile.Read(ref _chats);

    /// <summary>
    /// Through the shell, so that it inherits no handle of the app's, and in its own folder, so that it holds none of the app's: it lives on when the app
    /// ends (measured, the design's proof 2).
    /// </summary>
    public static void StartProgram(string exe, string logFolder)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add("--log");
        start.ArgumentList.Add(logFolder);
        using var process = Process.Start(start);
    }

    public async Task ConnectAsync(bool start, CancellationToken ct)
    {
        await _connecting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected || await OpenAsync(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false) || !start)
            {
                return;
            }

            await StartHostAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _connecting.Release();
        }
    }

    public async Task AskAsync(Func<string, HostMessage> message, CancellationToken ct)
    {
        Connection connection;
        lock (_gate)
        {
            connection = _connection ?? throw new ChatHostException("The chat host is not connected.");
            _lastAsk = _time.GetUtcNow();
        }

        await AskAsync(connection, message, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_over.IsCancellationRequested)
        {
            return;
        }

        await _over.CancelAsync().ConfigureAwait(false);
        Connection? connection;
        lock (_gate)
        {
            connection = _connection;
            _look?.Dispose();
        }

        if (connection is not null)
        {
            await connection.Pipe.DisposeAsync().ConfigureAwait(false);
            await connection.Listening.ConfigureAwait(false);
        }
    }

    private async Task StartHostAsync(CancellationToken ct)
    {
        var waited = Stopwatch.StartNew();
        var started = TimeSpan.MinValue;
        while (true)
        {
            // Again after a while: one that was just ending still held the place, and the new one left at once.
            if (started == TimeSpan.MinValue || waited.Elapsed - started > StartAgainAfter)
            {
                started = waited.Elapsed;
                try
                {
                    var exe = _files.EnsureCopy();
                    _logger.LogInformation("Starting the chat host {Version}", _files.Version);
                    _start(exe);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
                {
                    throw new ChatHostException($"The program that runs the chats could not be started: {ex.Message}", ex);
                }
            }

            if (await OpenAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false))
            {
                _files.RemoveOld(); // an update came while no host ran, or in place of one
                return;
            }

            if (waited.Elapsed > _patience)
            {
                throw new ChatHostException("The program that runs the chats did not start.");
            }
        }
    }

    /// <summary>False when no host answers.</summary>
    private async Task<bool> OpenAsync(TimeSpan within, CancellationToken ct)
    {
        _over.Token.ThrowIfCancellationRequested();
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(within, ct).ConfigureAwait(false);
            var connection = new Connection(pipe);
            await connection.WriteAsync(new Hello(_appVersion), ct).ConfigureAwait(false);
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            answer.CancelAfter(TimeSpan.FromSeconds(10));
            string? line;
            do
            {
                line = await connection.From.ReadLineAsync(answer.Token).ConfigureAwait(false);
                if (line is null)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    return false; // it just ended
                }
            }
            while (HostMessages.Read(line) is not Welcome welcome || !connection.Greeted(welcome));

            Establish(connection);
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new ChatHostException("The program that runs the chats was started with other rights than CodeSwitchX.", ex);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void Establish(Connection connection)
    {
        ImmutableDictionary<string, ChatStatus> before;
        int? lost;
        lock (_gate)
        {
            (before, lost) = (_chats, _lostHost);
            _chats = Empty.AddRange(connection.Welcome.Chats.Select(c => KeyValuePair.Create(c.ChatId, c)));
            _lostHost = null;
            _connection = connection;
        }

        _logger.LogInformation("Connected to the chat host {Version}, process {Pid}, with {Count} chats", connection.Welcome.HostVersion, connection.Welcome.Pid, connection.Welcome.Chats.Count);
        if (lost is not null && lost != connection.Welcome.Pid)
        {
            Tell(() => Died?.Invoke([.. before.Values]));
        }

        Tell(() => ConnectionChanged?.Invoke());
        foreach (var gone in before.Values.Where(c => !Chats.ContainsKey(c.ChatId)))
        {
            Tell(() => Changed?.Invoke(AtRest(gone)));
        }

        foreach (var chat in connection.Welcome.Chats)
        {
            Tell(() => Changed?.Invoke(chat));
        }

        connection.Listening = Task.Run(() => ListenAsync(connection));
        LookAtVersion();
    }

    private async Task ListenAsync(Connection connection)
    {
        try
        {
            while (await connection.From.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                Take(connection, HostMessages.Read(line));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // lost
        }

        await connection.Pipe.DisposeAsync().ConfigureAwait(false);
        ImmutableDictionary<string, ChatStatus> before;
        lock (_gate)
        {
            before = _chats;
            _connection = null;
            _lostHost = connection.ToldToEnd ? null : connection.Welcome.Pid;
            if (connection.ToldToEnd)
            {
                _chats = Empty;
            }
        }

        connection.FailAsks();
        if (_over.IsCancellationRequested)
        {
            return;
        }

        _logger.LogInformation("The connection to the chat host is gone{Why}", connection.ToldToEnd ? ": it was told to end" : "");
        Tell(() => ConnectionChanged?.Invoke());
        if (connection.ToldToEnd)
        {
            foreach (var chat in before.Values)
            {
                Tell(() => Changed?.Invoke(AtRest(chat)));
            }

            return;
        }

        _ = ConnectAgainAsync(connection.Welcome.Pid);
    }

    private void Take(Connection connection, HostMessage? message)
    {
        switch (message)
        {
            case StatusChanged { Chat: var chat }:
                lock (_gate)
                {
                    _chats = chat is { Pid: null, Ended: null } ? _chats.Remove(chat.ChatId) : _chats.SetItem(chat.ChatId, chat);
                }

                Tell(() => Changed?.Invoke(chat));
                LookAtVersion();
                break;

            case TextWritten { ChatId: var id, Text: var text }:
                lock (_gate)
                {
                    if (_chats.TryGetValue(id, out var known))
                    {
                        _chats = _chats.SetItem(id, known with { LiveText = known.LiveText + text });
                    }
                }

                Tell(() => Written?.Invoke(id, text));
                break;

            case Reply reply:
                connection.Answer(reply);
                break;
        }
    }

    /// <summary>The host is another process and goes on; the connection alone was lost. When it does not run any more, its chats were cut off.</summary>
    private async Task ConnectAgainAsync(int host)
    {
        try
        {
            for (var i = 0; !IsConnected; i++)
            {
                if (!Runs(host))
                {
                    HostIsGone(host);
                    return;
                }

                await Task.Delay(Again[Math.Min(i, Again.Length - 1)], _time, _over.Token).ConfigureAwait(false);
                await ConnectAsync(start: false, _over.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // the app ends
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connecting to the chat host again failed");
        }
    }

    private void HostIsGone(int host)
    {
        IReadOnlyList<ChatStatus> chats;
        lock (_gate)
        {
            if (_lostHost != host)
            {
                return; // another one is connected already, and it was said then
            }

            chats = [.. _chats.Values];
            _chats = Empty;
            _lostHost = null;
        }

        _logger.LogWarning("The chat host ended without being told to, with {Count} chats", chats.Count);
        Tell(() => Died?.Invoke(chats));
    }

    /// <summary>Another version is replaced once no chat is at work: looked at with each change, and once more when the app has been quiet for a while.</summary>
    private void LookAtVersion()
    {
        lock (_gate)
        {
            if (_over.IsCancellationRequested || !IsOutdated || _chats.Values.Any(c => c.AtWork) || _look is not null)
            {
                return;
            }

            var wait = _lastAsk + Quiet - _time.GetUtcNow();
            _look = _time.CreateTimer(_ => _ = ReplaceAsync(), null, wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task ReplaceAsync()
    {
        try
        {
            await _connecting.WaitAsync(_over.Token).ConfigureAwait(false);
            try
            {
                Connection? connection;
                var isQuiet = false;
                lock (_gate)
                {
                    _look?.Dispose();
                    _look = null;
                    connection = _connection;
                    isQuiet = _lastAsk + Quiet <= _time.GetUtcNow();
                }

                if (connection is null || !IsOutdated)
                {
                    return;
                }

                if (!isQuiet)
                {
                    LookAtVersion();
                    return;
                }

                _logger.LogInformation("Replacing the chat host {Old} by {New}", connection.Welcome.HostVersion, _files.Version);
                await AskAsync(connection, ask => new EndHost(ask, EvenAtWork: false), _over.Token).ConfigureAwait(false);
                await connection.Listening.WaitAsync(AnswerWithin).ConfigureAwait(false);
                await StartHostAsync(_over.Token).ConfigureAwait(false);
            }
            finally
            {
                _connecting.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // the app ends
        }
        catch (Exception ex) when (ex is ChatHostException or TimeoutException)
        {
            _logger.LogInformation("The chat host was not replaced: {Reason}", ex.Message); // a chat began to work just now; its end looks again
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Replacing the chat host failed");
        }
    }

    private async Task AskAsync(Connection connection, Func<string, HostMessage> message, CancellationToken ct)
    {
        var ask = Interlocked.Increment(ref _asks).ToString(CultureInfo.InvariantCulture);
        var answer = connection.Expect(ask);
        var sent = message(ask);
        connection.ToldToEnd |= sent is EndHost;
        try
        {
            await connection.WriteAsync(sent, ct).WaitAsync(AnswerWithin, ct).ConfigureAwait(false);
            if (await answer.WaitAsync(AnswerWithin, ct).ConfigureAwait(false) is { } refused)
            {
                connection.ToldToEnd &= sent is not EndHost;
                throw new ChatHostException(refused);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
        {
            throw new ChatHostException("The program that runs the chats does not answer.", ex);
        }
    }

    private void Tell(Action listeners)
    {
        try
        {
            listeners();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Telling of a chat's change failed"); // the next line of the pipe is read all the same
        }
    }

    private static ChatStatus AtRest(ChatStatus chat) =>
        chat with { Pid = null, State = HostedState.Idle, Prompts = [], Waiting = [], Jobs = [], LiveText = "", Ended = null };

    private static bool Runs(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.ProcessName.Equals(Path.GetFileNameWithoutExtension(ChatHostFiles.Exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return true; // it is there, but does not let itself be looked at
        }
    }

    private sealed class Connection(NamedPipeClientStream pipe)
    {
        private readonly StreamWriter _to = new(pipe, new UTF8Encoding(false), bufferSize: 16_384, leaveOpen: true) { NewLine = "\n" };
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly Dictionary<string, TaskCompletionSource<string?>> _open = [];
        private bool _isLost;

        public NamedPipeClientStream Pipe => pipe;

        public StreamReader From { get; } = new(pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 16_384, leaveOpen: true);

        public Welcome Welcome { get; private set; } = null!;

        public Task Listening { get; set; } = Task.CompletedTask;

        /// <summary>The app asked the host to end: that it is gone then is no loss.</summary>
        public bool ToldToEnd { get; set; }

        public bool Greeted(Welcome welcome)
        {
            Welcome = welcome;
            return true;
        }

        public async Task WriteAsync(HostMessage message, CancellationToken ct)
        {
            await _writing.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Whole or not at all: half a line would spoil the next one, so a cancelled ask is written to its end.
                await _to.WriteLineAsync(HostMessages.Write(message)).ConfigureAwait(false);
                await _to.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        public Task<string?> Expect(string ask)
        {
            var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_open)
            {
                if (_isLost)
                {
                    throw new ChatHostException("The program that runs the chats is gone.");
                }

                _open[ask] = answer;
            }

            return answer.Task;
        }

        public void Answer(Reply reply)
        {
            lock (_open)
            {
                if (_open.Remove(reply.Ask, out var answer))
                {
                    answer.TrySetResult(reply.Error);
                }
            }
        }

        public void FailAsks()
        {
            lock (_open)
            {
                _isLost = true;
                foreach (var answer in _open.Values)
                {
                    answer.TrySetException(new ChatHostException("The program that runs the chats is gone."));
                }

                _open.Clear();
            }
        }
    }
}
