using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Tests;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Chats.Tests;

/// <summary>The app's end of the pipe against the real chat host, whose chats run a fake Claude Code (#530).</summary>
public sealed class ChatHostClientTests : IAsyncLifetime
{
    private static readonly string Programs = Path.Combine(AppContext.BaseDirectory, "programs");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "csx-client-" + Guid.NewGuid().ToString("N"));
    private readonly string _pipe = "csx-client-test-" + Guid.NewGuid().ToString("N");
    private readonly ConcurrentBag<Process> _hosts = [];
    private readonly List<ChatHostClient> _clients = [];
    private readonly ListLogger<ChatHostClient> _log = new();
    private int _starts;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        foreach (var host in _hosts)
        {
            host.Kill();
            await host.WaitForExitAsync();
            host.Dispose();
        }

        for (var i = 0; Directory.Exists(_root); i++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (i < 200 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(20); // the programs in it are just ending
            }
        }
    }

    [Fact]
    public async Task The_client_starts_a_host_when_told_to()
    {
        var client = Client();

        await client.ConnectAsync(start: false, Ct);
        client.IsConnected.ShouldBeFalse();
        _starts.ShouldBe(0);

        await client.ConnectAsync(start: true, Ct);
        client.IsConnected.ShouldBeTrue();
        client.HostVersion.ShouldBe(Files().Version, "the host reckons its version as the app does");

        var second = Client();
        await second.ConnectAsync(start: false, Ct);
        second.IsConnected.ShouldBeTrue();
        _starts.ShouldBe(1);
    }

    [Fact]
    public async Task Two_that_need_a_host_at_once_start_one()
    {
        var client = Client();

        await Task.WhenAll(client.ConnectAsync(start: true, Ct), client.ConnectAsync(start: true, Ct));

        _starts.ShouldBe(1);
    }

    [Fact]
    public async Task A_host_that_does_not_start_is_said()
    {
        var client = new ChatHostClient(_pipe, Files(), "test", TimeProvider.System, _log, start: _ => throw new System.ComponentModel.Win32Exception(5), patience: TimeSpan.FromSeconds(1));
        _clients.Add(client);

        await Should.ThrowAsync<ChatHostException>(() => client.ConnectAsync(start: true, Ct));
        await Should.ThrowAsync<ChatHostException>(() => client.AskAsync(ask => new EndChat(ask, "c-1"), Ct));
    }

    [Fact]
    public async Task What_the_host_refuses_is_thrown_with_its_words()
    {
        var client = Client();
        await client.ConnectAsync(start: true, Ct);

        var refused = await Should.ThrowAsync<ChatHostException>(() => client.AskAsync(ask => new SendText(ask, "nobody", "m-1", "Hello"), Ct));

        refused.Message.ShouldBe("The chat does not run.");
    }

    [Fact]
    public async Task Connecting_again_loses_and_doubles_nothing()
    {
        var parts = Enumerable.Range(0, 1_500).Select(i => $"{i} ").ToList();
        var chat = Chat([.. parts.Take(500).Select(Writes), Wait("more"), .. parts.Skip(500).Select(Writes), Wait("end"), Answers("All of it", "a-1")]);
        await using var between = new CutPipe(_pipe);
        await Client().ConnectAsync(start: true, Ct);
        var client = Client(between.Name);
        var shown = new Shown(client, chat.Id);
        await client.ConnectAsync(start: false, Ct);
        await client.AskAsync(ask => new StartChat(ask, chat.Id, FakeExe, chat.Folder, [], Resume: false, null, null), Ct);
        await Patience.Shared.UntilAsync(() => shown.Text.EndsWith("499 ", StringComparison.Ordinal));

        await client.AskAsync(ask => new SendText(ask, chat.Id, "m-1", "more"), Ct);
        between.Cut();
        await Patience.Shared.UntilAsync(() => shown.Text.EndsWith("1499 ", StringComparison.Ordinal), "the rest never came");

        shown.Text.ShouldBe(string.Concat(parts));
        client.Chats[chat.Id].LiveText.ShouldBe(string.Concat(parts));
        shown.Connections.ShouldBe([true, false, true]);

        await client.AskAsync(ask => new SendText(ask, chat.Id, "m-2", "end"), Ct);
        await Patience.Shared.UntilAsync(() => client.Chats[chat.Id].LastAnswerId == "a-1");
        shown.Text.ShouldBe("");
    }

    [Fact]
    public async Task A_host_that_died_leaves_the_chats_it_cut_off()
    {
        var client = Client();
        var died = new TaskCompletionSource<IReadOnlyList<ChatStatus>>();
        client.Died += died.SetResult;
        var chat = Chat(Running, Wait("never"));
        await client.ConnectAsync(start: true, Ct);
        await client.AskAsync(ask => new StartChat(ask, chat.Id, FakeExe, chat.Folder, [], Resume: false, null, null), Ct);
        await Patience.Shared.UntilAsync(() => client.Chats[chat.Id].AtWork);

        _hosts.Single().Kill();

        (await Patience.Shared.WithinAsync(died.Task)).ShouldHaveSingleItem().AtWork.ShouldBeTrue();
        client.Chats.ShouldBeEmpty();
        client.IsConnected.ShouldBeFalse();

        await client.ConnectAsync(start: true, Ct);
        client.IsConnected.ShouldBeTrue();
    }

    [Fact]
    public async Task An_ask_the_host_never_answered_is_not_waited_for_when_it_dies()
    {
        var client = Client();
        var chat = Chat("""{"deaf":true}""");
        await client.ConnectAsync(start: true, Ct);
        await client.AskAsync(ask => new StartChat(ask, chat.Id, FakeExe, chat.Folder, [], Resume: false, null, null), Ct);
        var end = client.AskAsync(ask => new EndChat(ask, chat.Id), Ct); // takes its 5 s

        _hosts.Single().Kill();

        await Patience.Shared.WithinAsync(Should.ThrowAsync<ChatHostException>(() => end));
    }

    [Fact]
    public async Task Another_version_is_replaced_once_no_chat_is_at_work_and_never_before()
    {
        var chat = Chat(Running, Wait("go on"), Taken, Idle, Wait("never"));
        var old = Client();
        await old.ConnectAsync(start: true, Ct);
        await old.AskAsync(ask => new StartChat(ask, chat.Id, FakeExe, chat.Folder, [], Resume: false, null, null), Ct);
        await Patience.Shared.UntilAsync(() => old.Chats[chat.Id].State == HostedState.Working);
        var oldHost = _hosts.Single();
        var died = false;

        // The next app ships another host: another file, so another version.
        var time = new FakeTimeProvider();
        var client = new ChatHostClient(_pipe, NewerFiles(), "next", time, _log, StartHost);
        client.Died += _ => died = true;
        _clients.Add(client);
        await client.ConnectAsync(start: false, Ct);
        client.HostVersion.ShouldBe(Files().Version);
        time.Advance(TimeSpan.FromMinutes(5));
        client.IsOutdated.ShouldBeTrue();
        (_starts, oldHost.HasExited).ShouldBe((1, false));
        await old.DisposeAsync();

        await client.AskAsync(ask => new SendText(ask, chat.Id, "m-1", "go on"), Ct);
        await Patience.Shared.UntilAsync(() =>
        {
            time.Advance(TimeSpan.FromSeconds(1));
            return oldHost.HasExited && _starts == 2 && client.IsConnected; // the pipe breaks a moment after the host has ended
        }, "the old host stayed");

        _starts.ShouldBe(2);
        client.Chats.ShouldBeEmpty("its process ended; the app has it on its list");
        died.ShouldBeFalse("it was told to end");
        await client.DisposeAsync();
    }

    private const string Running = """{"type":"system","subtype":"session_state_changed","state":"running"}""";
    private const string Taken = """{"type":"command_lifecycle","command_uuid":"$id","state":"started"}""";
    private const string Idle = """{"type":"system","subtype":"session_state_changed","state":"idle"}""";

    private static readonly string FakeExe = Path.Combine(Programs, "CodeSwitchX.FakeClaude.exe");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Wait(string words) => $$"""{"wait":"{{words}}"}""";

    private static string Writes(string text) =>
        $$$"""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"{{{text}}}"}},"parent_tool_use_id":null}""";

    private static string Answers(string text, string id) =>
        $$$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"{{{text}}}"}]},"parent_tool_use_id":null,"uuid":"{{{id}}}"}""";

    private (string Id, string Folder) Chat(params string[] script)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "chat-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllLines(Path.Combine(folder, "script.jsonl"), script);
        return (Guid.NewGuid().ToString(), folder);
    }

    private ChatHostFiles Files() => new(Programs, Path.Combine(_root, "copies"));

    /// <summary>The same program with a byte behind it: it runs as well, and its hash is another one.</summary>
    private ChatHostFiles NewerFiles()
    {
        var newer = Directory.CreateDirectory(Path.Combine(_root, "newer")).FullName;
        foreach (var file in Directory.GetFiles(Programs, "CodeSwitchX.ChatHost.*"))
        {
            File.Copy(file, Path.Combine(newer, Path.GetFileName(file)));
        }

        using var program = new FileStream(Path.Combine(newer, ChatHostFiles.Program), FileMode.Append);
        program.WriteByte(0);
        return new ChatHostFiles(newer, Path.Combine(_root, "copies"));
    }

    private ChatHostClient Client(string? pipe = null)
    {
        var client = new ChatHostClient(pipe ?? _pipe, Files(), "test", TimeProvider.System, _log, StartHost);
        _clients.Add(client);
        return client;
    }

    private void StartHost(string exe)
    {
        Interlocked.Increment(ref _starts);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add("--pipe");
        start.ArgumentList.Add(_pipe);
        _hosts.Add(Process.Start(start)!);
    }

    /// <summary>What a view shows of a chat that is told of the changes alone.</summary>
    private sealed class Shown
    {
        private readonly StringBuilder _text = new();
        private readonly List<bool> _connections = [];

        public Shown(ChatHostClient client, string chatId)
        {
            client.ConnectionChanged += () => Do(() => _connections.Add(client.IsConnected));
            client.Changed += s => Do(() =>
            {
                if (s.ChatId == chatId)
                {
                    _text.Clear().Append(s.LiveText);
                }
            });
            client.Written += (id, text) => Do(() =>
            {
                if (id == chatId)
                {
                    _text.Append(text);
                }
            });
        }

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public IReadOnlyList<bool> Connections
        {
            get
            {
                lock (_text)
                {
                    return [.. _connections];
                }
            }
        }

        private void Do(Action act)
        {
            lock (_text)
            {
                act();
            }
        }
    }
}
