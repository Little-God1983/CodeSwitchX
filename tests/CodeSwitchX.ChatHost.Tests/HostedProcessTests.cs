using System.Diagnostics;
using System.Globalization;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Tests;

namespace CodeSwitchX.ChatHost.Tests;

/// <summary>The program itself, as the app starts it (#530).</summary>
public sealed class HostedProcessTests : IDisposable
{
    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "CodeSwitchX.ChatHost.exe");

    private readonly string _pipe = "csx-host-test-" + Guid.NewGuid().ToString("N");
    private readonly string _log = Path.Combine(Path.GetTempPath(), "csx-hostlog-" + Guid.NewGuid().ToString("N"));
    private readonly List<Process> _hosts = [];
    private readonly List<FakeChat> _chats = [];

    public void Dispose()
    {
        foreach (var host in _hosts)
        {
            host.Kill();
            host.WaitForExit();
            host.Dispose();
        }

        _chats.ForEach(c => c.Dispose());
        if (Directory.Exists(_log))
        {
            Directory.Delete(_log, recursive: true);
        }
    }

    [Fact]
    public async Task When_the_host_dies_its_chats_die()
    {
        var host = Host();
        var chat = Chat("""{"deaf":true}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        (await app.AskAsync(a => chat.Start(a))).ShouldBeNull();
        var pid = await chat.PidAsync();
        app.Welcome.Pid.ShouldBe(host.Id);

        host.Kill();

        await Patience.Shared.UntilAsync(() => !FakeChat.IsAlive(pid), "the chat outlived its host");
    }

    [Fact]
    public async Task What_a_chat_started_goes_on_when_the_host_dies()
    {
        // The VS Code or the app it opened for the user, as with a chat in VS Code.
        var host = Host();
        var chat = Chat("""{"starts":true}""", """{"deaf":true}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        (await app.AskAsync(a => chat.Start(a))).ShouldBeNull();
        var pid = await chat.PidAsync();
        var file = Path.Combine(chat.Folder, "started.txt");
        var id = 0;
        await Patience.Shared.UntilAsync(async () =>
        {
            try
            {
                id = int.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
                return true;
            }
            catch (IOException)
            {
                return false; // not there yet, or still held for a moment by who wrote it
            }
        });
        using var started = Process.GetProcessById(id);
        try
        {
            host.Kill();
            await Patience.Shared.UntilAsync(() => !FakeChat.IsAlive(pid), "the chat outlived its host");

            // Windows ends all of a job at once.
            started.HasExited.ShouldBeFalse();
        }
        finally
        {
            started.Kill();
            await started.WaitForExitAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_second_host_ends_at_once()
    {
        var first = Host();
        await using var app = await HostConnection.OpenAsync(_pipe);

        var second = Host();

        await Patience.Shared.WithinAsync(second.WaitForExitAsync(TestContext.Current.CancellationToken));
        second.ExitCode.ShouldBe(0);
        first.HasExited.ShouldBeFalse();
    }

    [Fact]
    public async Task Its_environment_has_nothing_of_the_session_it_was_started_from()
    {
        Host(("CLAUDECODE", "1"), ("CLAUDE_CODE_ENTRYPOINT", "x"), ("VSCODE_PID", "1"), ("ELECTRON_RUN_AS_NODE", "1"), ("MCP_CONNECTION_NONBLOCKING", "1"), ("CLAUDE_CONFIG_DIR", @"C:\claude"), ("LAMP", "on"));
        var chat = Chat();
        await using var app = await HostConnection.OpenAsync(_pipe);

        await app.AskAsync(a => chat.Start(a));

        var environment = await chat.LeftAsync("env.txt");
        environment.Where(v => v.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || v.StartsWith("VSCODE_", StringComparison.OrdinalIgnoreCase)
                || v.StartsWith("ELECTRON_", StringComparison.OrdinalIgnoreCase) || v.StartsWith("MCP_CONNECTION", StringComparison.OrdinalIgnoreCase))
            .ShouldBe([@"CLAUDE_CONFIG_DIR=C:\claude", "CLAUDE_CODE_EMIT_SESSION_STATE_EVENTS=1"], ignoreOrder: true);
        environment.ShouldContain("CODESWITCHX_HOSTED=1");
        environment.ShouldContain("LAMP=on");
    }

    [Fact]
    public async Task Its_log_has_starts_and_ends_and_nothing_that_was_said()
    {
        Host();
        var chat = Chat(FakeChat.Wait("A secret"), FakeChat.Answers("Another secret", "a-1"), """{"exit":1}""");
        await using var app = await HostConnection.OpenAsync(_pipe);
        await app.AskAsync(a => chat.Start(a));

        await app.AskAsync(a => new SendText(a, chat.Id, "m-1", "A secret"));
        await app.StatusAsync(chat.Id, s => s.Ended is not null);

        string Log() => string.Concat(Directory.GetFiles(_log, "chathost-*.log").Select(ReadShared));
        await Patience.Shared.UntilAsync(() => Log().Contains("exit code 1", StringComparison.Ordinal), "its end is not in the log");
        Log().ShouldContain(chat.Id);
        Log().ShouldNotContain("secret");
    }

    [Fact]
    public void It_compiles_the_protocol_in_and_references_nothing_of_the_app() =>
        typeof(ChatHostServer).Assembly.GetReferencedAssemblies().ShouldNotContain(a => a.Name!.StartsWith("CodeSwitchX", StringComparison.Ordinal));

    private static string ReadShared(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    private Process Host(params (string Name, string Value)[] environment)
    {
        var start = new ProcessStartInfo(Exe) { UseShellExecute = false };
        start.ArgumentList.Add("--pipe");
        start.ArgumentList.Add(_pipe);
        start.ArgumentList.Add("--log");
        start.ArgumentList.Add(_log);
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        var host = Process.Start(start)!;
        _hosts.Add(host);
        return host;
    }

    private FakeChat Chat(params string[] script)
    {
        var chat = new FakeChat(script);
        _chats.Add(chat);
        return chat;
    }
}
