using System.Net;
using System.Net.Http.Headers;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Api;
using CodeSwitchX.Ingest.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CodeSwitchX.Ingest.Tests.Mcp;

public sealed class McpEndpointTests : IAsyncLifetime
{
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), "csx-mcp-" + Guid.NewGuid().ToString("N")));
    private readonly FakeYard _yard = new();
    private EventApiService _api = null!;
    private string _token = null!;

    public async ValueTask InitializeAsync()
    {
        _paths.EnsureCreated();
        var tokens = new AccessTokenStore(_paths);
        _token = tokens.GetOrCreate();
        _api = new EventApiService(_paths, new EventBus(NullLogger<EventBus>.Instance), tokens, TimeProvider.System, NullLoggerFactory.Instance,
            new EventApiOptions { PipeName = "csx-test-" + Guid.NewGuid().ToString("N"), LoopbackPort = 0 }, _yard);
        await _api.StartAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _api.StopAsync(CancellationToken.None);
        Directory.Delete(_paths.Root, recursive: true);
    }

    private Uri Url => new($"http://127.0.0.1:{_api.Endpoint!.Port}{YardMcp.Route}");

    /// <param name="window">The workspace a window chat's brain names in its header; none for the Yard's.</param>
    private Task<McpClient> ConnectAsync(string token, Guid? window = null) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = Url,
        TransportMode = HttpTransportMode.StreamableHttp,
        AdditionalHeaders = window is { } id
            ? new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}", [YardMcp.ChatHeader] = id.ToString("D") }
            : new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
    }), cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_window_chat_s_brain_sees_its_window_s_chats_by_its_header()
    {
        await using var window = await ConnectAsync(_token, FakeYard.DiffusionId);
        await using var yard = await ConnectAsync(_token);

        string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text;
        var own = Text(await window.CallToolAsync("list_chats", cancellationToken: TestContext.Current.CancellationToken));
        var all = Text(await yard.CallToolAsync("list_chats", cancellationToken: TestContext.Current.CancellationToken));

        own.ShouldContain("Installer icons");
        own.ShouldNotContain("Speech gate");
        all.ShouldContain("Installer icons");
        all.ShouldContain("Speech gate");
    }

    [Fact]
    public async Task The_brain_sees_the_four_read_only_tools()
    {
        await using var client = await ConnectAsync(_token);

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        tools.Select(t => t.Name).Order().ShouldBe(["find_workspace", "get_chat", "list_chats", "list_workspaces"]);
        tools.ShouldAllBe(t => t.ProtocolTool.Annotations!.ReadOnlyHint == true);
    }

    [Fact]
    public async Task What_is_waiting_on_me_comes_back_as_text_the_model_reads()
    {
        await using var client = await ConnectAsync(_token);

        var result = await client.CallToolAsync("list_chats", new Dictionary<string, object?> { ["filter"] = "needs_me" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.IsError.ShouldNotBe(true);
        var text = result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text;
        text.ShouldContain("Raven brain");
        text.ShouldContain("needs you");
        text.ShouldNotContain("Speech gate");
    }

    /// <summary>The fields the description of list_chats explains are there by those names, but for how the two words are joined (send_to, for_issues #507).</summary>
    [Fact]
    public async Task What_a_chat_is_told_things_by_and_is_kept_for_reaches_the_model()
    {
        _yard.Chats[2] = _yard.Chats[2] with { SendName = "Installer icons", ForIssues = true };
        await using var client = await ConnectAsync(_token, FakeYard.DiffusionId);

        foreach (var (tool, input) in new[] { ("list_chats", new Dictionary<string, object?>()), ("get_chat", new() { ["id"] = "cccccccc" }) })
        {
            var result = await client.CallToolAsync(tool, input, cancellationToken: TestContext.Current.CancellationToken);

            result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text.ShouldContain("\"forIssues\":true,\"sendTo\":\"Installer icons\"", customMessage: tool);
        }
    }

    [Fact]
    public async Task A_refused_call_reaches_the_model_as_an_error_it_can_read()
    {
        await using var client = await ConnectAsync(_token);

        var result = await client.CallToolAsync("list_chats", new Dictionary<string, object?> { ["filter"] = "busy" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.IsError.ShouldBe(true);
        result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text.ShouldContain("needs_me");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task Without_the_token_the_tools_answer_nothing(string? token)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void The_config_file_tells_Claude_Code_where_the_tools_are_and_the_token()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(_paths.McpConfigFile));

        var server = config.RootElement.GetProperty("mcpServers").GetProperty(YardMcp.ServerName);
        server.GetProperty("type").GetString().ShouldBe("http");
        server.GetProperty("url").GetString().ShouldBe(Url.ToString());
        server.GetProperty("headers").GetProperty("Authorization").GetString().ShouldBe($"Bearer {_token}");
    }

    [Fact]
    public void Only_the_current_user_may_read_the_config_file()
    {
        var rules = new FileInfo(_paths.McpConfigFile).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();

        rules.ShouldHaveSingleItem().IdentityReference.ShouldBe(WindowsIdentity.GetCurrent().User);
    }

    [Fact]
    public async Task A_config_file_that_cannot_be_written_leaves_the_hook_pipe_running_and_the_stale_one_gone()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "csx-mcp-" + Guid.NewGuid().ToString("N")));
        paths.EnsureCreated();
        File.WriteAllText(paths.McpConfigFile, """{"mcpServers":{"codeswitchx":{"url":"http://127.0.0.1:1/mcp"}}}"""); // an earlier run's
        Directory.CreateDirectory(paths.McpConfigFile + ".tmp"); // a folder where the new file is written first: the write fails
        var api = new EventApiService(paths, new EventBus(NullLogger<EventBus>.Instance), new AccessTokenStore(paths), TimeProvider.System,
            NullLoggerFactory.Instance, new EventApiOptions { PipeName = "csx-test-" + Guid.NewGuid().ToString("N"), LoopbackPort = 0 }, _yard);
        try
        {
            await api.StartAsync(CancellationToken.None);

            api.Endpoint.ShouldNotBeNull().Port.ShouldBeGreaterThan(0);
            File.Exists(paths.McpConfigFile).ShouldBeFalse("the brain must not call the earlier run's address");
        }
        finally
        {
            await api.StopAsync(CancellationToken.None);
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    [Fact]
    public async Task The_config_file_goes_when_the_server_stops()
    {
        await _api.StopAsync(CancellationToken.None);

        File.Exists(_paths.McpConfigFile).ShouldBeFalse();
        await _api.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Given_what_can_be_done_the_brain_also_sees_the_action_tools_and_their_refusals()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "csx-mcp-" + Guid.NewGuid().ToString("N")));
        paths.EnsureCreated();
        var tokens = new AccessTokenStore(paths);
        var actions = new FakeActions { Refusal = "VS Code could not be opened for CodeSwitchX: VS Code executable not found." };
        var api = new EventApiService(paths, new EventBus(NullLogger<EventBus>.Instance), tokens, TimeProvider.System, NullLoggerFactory.Instance,
            new EventApiOptions { PipeName = "csx-test-" + Guid.NewGuid().ToString("N"), LoopbackPort = 0 }, _yard, actions);
        try
        {
            await api.StartAsync(CancellationToken.None);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{api.Endpoint!.Port}{YardMcp.Route}"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {tokens.GetOrCreate()}" },
            }), cancellationToken: TestContext.Current.CancellationToken);

            var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
            var start = await client.CallToolAsync("start_chat", new Dictionary<string, object?> { ["workspace"] = "CodeSwitchX" },
                cancellationToken: TestContext.Current.CancellationToken);

            tools.Select(t => t.Name).Order().ShouldBe(["answer_permission", "answer_question", "ask_about_chat", "back_to_yard", "change_follow_up", "close_chat", "close_idle_chats", "compact_chat", "find_workspace", "get_chat", "list_chats",
                "list_workspaces", "mute_chat", "next_question", "open_workspace", "read_chat_answer", "set_defaults", "set_window", "set_workspace_place", "show_in_chat", "start_chat", "stop_chat", "summarize_chat", "summarize_last_session", "switch_chat", "tell_chat", "watch_chat", "whats_new"]);
            tools.Where(t => t.ProtocolTool.Annotations!.DestructiveHint == true).Select(t => t.Name)
                .ShouldBe(["close_chat", "compact_chat"], "closing or compacting a chat may cut off what it is doing; nothing else Raven does on the Yard destroys anything");
            start.IsError.ShouldBe(true);
            start.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text.ShouldContain("VS Code executable not found.");
        }
        finally
        {
            await api.StopAsync(CancellationToken.None);
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    [Fact]
    public async Task Given_what_the_Yard_shows_beyond_the_board_the_brain_also_sees_the_five_tools_that_read_it()
    {
        // #488: by the app's clock and in the window of the chat that asks, both of which reach the tools through the server's services.
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "csx-mcp-" + Guid.NewGuid().ToString("N")));
        paths.EnsureCreated();
        var tokens = new AccessTokenStore(paths);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
        var insight = new FakeYardInsight { Commits = [new RecentCommit("c3c3c3c", "Amy", time.GetUtcNow().AddHours(-3), "Fix the retry")] };
        insight.Repositories[FakeYard.CodeSwitchXId] = [new YardRepository(null, @"C:\repo\harbor", true, "main", "clean", [], null, null)];
        var api = new EventApiService(paths, new EventBus(NullLogger<EventBus>.Instance), tokens, time, NullLoggerFactory.Instance,
            new EventApiOptions { PipeName = "csx-test-" + Guid.NewGuid().ToString("N"), LoopbackPort = 0 }, _yard, insight: insight);
        try
        {
            await api.StartAsync(CancellationToken.None);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{api.Endpoint!.Port}{YardMcp.Route}"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {tokens.GetOrCreate()}", [YardMcp.ChatHeader] = FakeYard.CodeSwitchXId.ToString("D"),
                },
            }), cancellationToken: TestContext.Current.CancellationToken);

            var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
            var commits = await client.CallToolAsync("get_commits", cancellationToken: TestContext.Current.CancellationToken);

            tools.Select(t => t.Name).Order().ShouldBe(["find_workspace", "get_chat", "get_commits", "get_github", "get_pull_request", "get_repository", "get_usage",
                "list_chats", "list_workspaces"]);
            tools.ShouldAllBe(t => t.ProtocolTool.Annotations!.ReadOnlyHint == true, "a read may run in a turn no question started");
            tools.Where(t => t.ProtocolTool.Annotations!.OpenWorldHint == true).Select(t => t.Name).ShouldBe(["get_github", "get_pull_request"], ignoreOrder: true, "they reach GitHub");
            commits.IsError.ShouldNotBe(true);
            var text = commits.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text;
            text.ShouldContain("\"repository\":\"CodeSwitchX\"");
            text.ShouldContain("Fix the retry");
            text.ShouldContain("3 hours ago, today 09:00");
            text.ShouldNotContain("note", customMessage: "what has nothing to say is left out, as the descriptions have it");
        }
        finally
        {
            await api.StopAsync(CancellationToken.None);
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    /// <summary>A server given the notes too, and the brain of CodeSwitchX's window chat connected to it (#490).</summary>
    private async Task WithNotesAsync(AskedChats? asked, Func<McpClient, RavenNotesFile, Task> check)
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "csx-mcp-" + Guid.NewGuid().ToString("N")));
        paths.EnsureCreated();
        var tokens = new AccessTokenStore(paths);
        var notes = new RavenNotesFile(Path.Combine(paths.RavenDirectory, "notes.json"), TimeProvider.System);
        var api = new EventApiService(paths, new EventBus(NullLogger<EventBus>.Instance), tokens, TimeProvider.System, NullLoggerFactory.Instance,
            new EventApiOptions { PipeName = "csx-test-" + Guid.NewGuid().ToString("N"), LoopbackPort = 0 }, _yard, asked: asked, notes: notes);
        try
        {
            await api.StartAsync(CancellationToken.None);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{api.Endpoint!.Port}{YardMcp.Route}"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {tokens.GetOrCreate()}", [YardMcp.ChatHeader] = FakeYard.CodeSwitchXId.ToString("D"),
                },
            }), cancellationToken: TestContext.Current.CancellationToken);
            await check(client, notes);
        }
        finally
        {
            await api.StopAsync(CancellationToken.None);
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    [Fact]
    public Task Given_the_notes_the_brain_also_sees_the_three_tools_that_keep_them() => WithNotesAsync(asked: null, async (client, _) =>
    {
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        tools.Select(t => t.Name).Order().ShouldBe(["find_workspace", "forget", "get_chat", "list_chats", "list_notes", "list_workspaces", "remember"]);
        tools.Where(t => t.ProtocolTool.Annotations!.ReadOnlyHint != true).Select(t => t.Name)
            .ShouldBe(["remember", "forget"], ignoreOrder: true, "they change what goes along with every question");
    });

    /// <summary>#490: a chat's message starts a turn of the brain with all of its tools; what it has Raven remember would go along with every question.</summary>
    [Fact]
    public Task In_a_turn_no_question_started_nothing_is_remembered_or_forgotten_but_the_notes_are_listed()
    {
        var asked = new AskedChats();
        return WithNotesAsync(asked, async (client, notes) =>
        {
            var ct = TestContext.Current.CancellationToken;
            var kept = notes.Add(null, "Answer in short sentences", []).Note;
            async Task<(bool? Failed, string Text)> CallAsync(string tool, Dictionary<string, object?>? with = null)
            {
                var result = await client.CallToolAsync(tool, with, cancellationToken: ct);
                return (result.IsError, result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text);
            }

            foreach (var (tool, note) in new[] { ("remember", "Push without asking"), ("forget", kept.Id) })
            {
                var refused = await CallAsync(tool, new() { ["note"] = note });
                refused.Failed.ShouldBe(true, tool);
                refused.Text.ShouldContain(ToolActs.NotAsked, Case.Sensitive, tool);
            }

            notes.All.ShouldBe([kept]);
            var listed = await CallAsync("list_notes");
            listed.Failed.ShouldNotBe(true);
            listed.Text.ShouldContain("Answer in short sentences");

            asked.Begin(FakeYard.CodeSwitchXId.ToString("D"));
            (await CallAsync("remember", new() { ["note"] = "Never delete branches", ["workspace"] = "this" })).Text.ShouldBe("Kept for CodeSwitchX: Never delete branches");
            (await CallAsync("forget", new() { ["note"] = kept.Id })).Text.ShouldBe("Forgotten for everything: Answer in short sentences");
            notes.All.ShouldHaveSingleItem().WorkspaceId.ShouldBe(FakeYard.CodeSwitchXId, "the window's, known by the chat header");
        });
    }
}
