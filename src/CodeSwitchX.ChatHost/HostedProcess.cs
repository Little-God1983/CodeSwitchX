using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.ChatHost;

/// <summary>The Claude Code of one chat.</summary>
internal interface IHostedProcess
{
    int Pid { get; }

    /// <summary>Hands it a line; one that has ended does not take it, and says so by its end.</summary>
    void Write(string line);

    /// <summary>Ends its input, and it too when it does not end by that. It is gone when the task is done.</summary>
    Task EndAsync();
}

internal interface IHostedProcessStarter
{
    /// <param name="read">Gets each line it writes.</param>
    /// <param name="ended">Gets how it ended, once, after its last line.</param>
    /// <exception cref="Win32Exception">The program, or the folder, is not there.</exception>
    IHostedProcess Start(StartChat chat, Action<string> read, Action<string> ended);
}

/// <summary>Starts <c>claude</c> as Claude Code's own VS Code extension does (2.1.358, #530), tied to this program's life.</summary>
/// <param name="grace">How long one told to end may take before it is killed; 5 s by default.</param>
internal sealed class HostedProcessStarter(TimeSpan? grace = null) : IHostedProcessStarter, IDisposable
{
    private readonly ProcessJob _job = new();

    public IHostedProcess Start(StartChat chat, Action<string> read, Action<string> ended)
    {
        var process = new Process { StartInfo = InfoFor(chat) };
        process.Start();
        try
        {
            _job.Add(process);
        }
        catch (Win32Exception)
        {
            process.Kill(entireProcessTree: true); // it would outlive the host
            process.Dispose();
            throw;
        }

        return new HostedProcess(process, grace ?? TimeSpan.FromSeconds(5), read, ended);
    }

    public void Dispose() => _job.Dispose();

    private static ProcessStartInfo InfoFor(StartChat chat)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var info = new ProcessStartInfo(chat.Exe)
        {
            WorkingDirectory = chat.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        foreach (var argument in ArgumentsFor(chat))
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var name in info.Environment.Keys.Where(ClaudeEnvironment.OfASession).ToList())
        {
            info.Environment.Remove(name);
        }

        info.Environment["CLAUDE_CODE_EMIT_SESSION_STATE_EVENTS"] = "1";
        info.Environment[HostPipe.HostedVariable] = "1";
        return info;
    }

    private static IEnumerable<string> ArgumentsFor(StartChat chat) =>
    [
        "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages", "--replay-user-messages",
        "--permission-prompt-tool", "stdio", chat.Resume ? "--resume" : "--session-id", chat.ChatId,
        .. chat.OtherFolders.SelectMany(f => new[] { "--add-dir", f }),
        .. chat.Model is { } model ? new[] { "--model", model } : [],
        .. chat.Effort is { } effort ? new[] { "--effort", effort } : [],
    ];

    private sealed class HostedProcess : IHostedProcess
    {
        private static readonly TimeSpan LastLines = TimeSpan.FromSeconds(2);

        private readonly Process _process;
        private readonly TimeSpan _grace;
        private readonly Channel<string> _input = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Task _ended;
        private volatile string? _trouble;

        public HostedProcess(Process process, TimeSpan grace, Action<string> read, Action<string> ended)
        {
            _process = process;
            _grace = grace;
            Pid = process.Id;
            _ = Task.Run(WriteAllAsync);
            _ended = Task.Run(() => FollowAsync(read, ended));
        }

        public int Pid { get; }

        public void Write(string line) => _input.Writer.TryWrite(line);

        public async Task EndAsync()
        {
            _input.Writer.TryComplete();
            try
            {
                await _ended.WaitAsync(_grace).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException)
            {
                // it does not end by itself
            }

            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException)
            {
                // it ended meanwhile, or a part of its tree cannot be reached; the chat itself is in the job
            }

            await _ended.ConfigureAwait(false);
        }

        private async Task WriteAllAsync()
        {
            try
            {
                var input = _process.StandardInput;
                input.NewLine = "\n";
                await foreach (var line in _input.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    await input.WriteLineAsync(line).ConfigureAwait(false);
                    await input.FlushAsync().ConfigureAwait(false);
                }

                input.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // it has ended: FollowAsync says so
            }
        }

        private async Task FollowAsync(Action<string> read, Action<string> ended)
        {
            var lines = Task.WhenAll(ReadAsync(_process.StandardOutput, read), ReadAsync(_process.StandardError, line => _trouble = line));
            await _process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAny(lines, Task.Delay(LastLines)).ConfigureAwait(false); // a command it left running may hold its output open for good
            _input.Writer.TryComplete();
            var code = _process.ExitCode;
            _process.Dispose();
            ended(_trouble is { } trouble ? $"exit code {code}: {trouble}" : $"exit code {code}");
        }

        private static async Task ReadAsync(StreamReader from, Action<string> read)
        {
            try
            {
                while (await from.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        read(line.Trim());
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // the process is gone
            }
        }
    }
}

internal static partial class ClaudeEnvironment
{
    /// <summary>
    /// A host started from within a chat inherits what that chat's Claude Code, or VS Code, set for its own processes. Handed on, a new chat would
    /// take itself for a part of that one.
    /// </summary>
    public static bool OfASession(string name) => Session.IsMatch(name) && !name.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^(CLAUDE|VSCODE_|ELECTRON_|MCP_CONNECTION)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Session { get; }
}
