using CodeSwitchX.Chats;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Data;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Ingest.Api;
using CodeSwitchX.Ingest.Live;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.Telemetry;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Tests.Raven;
using CodeSwitchX.UI.Yard;
using LittleGod.Speech.Speaking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Infrastructure;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CurrentDirectoryCollection
{
    /// <summary>Tests that change the process's current directory, which every other test would see.</summary>
    public const string Name = "Current directory";
}

[Collection(CurrentDirectoryCollection.Name)]
public class AppHostTests
{
    [Fact]
    public void A_malformed_appsettings_json_in_the_folder_CodeSwitchX_is_started_from_does_not_stop_the_start()
    {
        var folder = Directory.CreateTempSubdirectory("csx-cwd-").FullName;
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), """{ "Logging": """);
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder;
        try
        {
            using var host = App.CreateHostBuilder(TempPaths()).Build();
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Hosted services start in registration order, which is spread over the registration calls, and the flows depend on a
    /// few pairs of it. Only those pairs are pinned, on the builder the app uses, so a hosted service no flow depends on
    /// can be registered anywhere.
    /// </summary>
    [Fact]
    public void Hosted_services_start_in_the_order_the_flows_depend_on()
    {
        using var host = Builder().Build();

        var order = host.Services.GetServices<IHostedService>().Select(s => s.GetType()).ToList();

        StartsBefore<PersistenceWriter, StartupCoordinator>(order,
            "the writer must listen before the engine restores, re-resolves and sweeps, or what those change is never saved");
        StartsBefore<HostedChats, StartupCoordinator>(order,
            "the engine asks what the app's own chats do as it restores: unknown, one at work would come up idle (#530)");
        StartsBefore<StartupCoordinator, EventApiService>(order,
            "the engine must listen before the pipe opens, or the first hook events are saved but never applied");
        StartsBefore<EventApiService, TelemetryService>(order,
            "telemetry's start loads seven days of usage; a hook fired while the pipe waits for that is lost");
        StartsBefore<TelemetryService, TranscriptIndexer>(order,
            "telemetry must listen before the first scan, or the usage that scan finds is in neither the database it loaded nor its memory until the next start");
    }

    /// <summary>#305: the sliders on the Sounds page set the levels the chime and the voice play at, not a copy of their own.</summary>
    [Fact]
    public async Task The_settings_sliders_set_the_levels_the_audio_plays_at()
    {
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(NSubstitute.Substitute.For<CodeSwitchX.Core.Persistence.ISettingsStore>()));
        using var host = builder.Build();
        var settings = host.Services.GetRequiredService<SettingsViewModel>();

        settings.RavenVoiceVolume = 50;
        settings.RavenSoundVolume = 0;
        await settings.FlushSavesAsync(TestContext.Current.CancellationToken);

        var levels = host.Services.GetRequiredService<AudioLevels>();
        (levels.Voice, levels.Sounds).ShouldBe((0.25f, 0f));
    }

    /// <summary>#456: the engine's parameter is optional, so without its registration every long command would silently look like a prompt again after a restart.</summary>
    [Fact]
    public void The_engine_asks_the_chat_host_and_Claude_Codes_own_records_what_a_tab_does()
    {
        var builder = Builder();
        using (var host = builder.Build())
        {
            host.Services.GetRequiredService<IChatTabs>().ShouldBeOfType<HostedChatTabs>();
            host.Services.GetRequiredService<IHostedChats>().ShouldBeSameAs(host.Services.GetRequiredService<HostedChats>());
            ActivatorUtilities.CreateInstance<SessionEngine>(host.Services).Dispose(); // no circle: the list asks the engine, and the engine the list
        }

        var tabs = Substitute.For<IChatTabs>();
        builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(tabs));
        using var replaced = builder.Build();
        var now = TimeProvider.System.GetUtcNow();

        replaced.Services.GetRequiredService<SessionEngine>().Apply(new TranscriptUpdate
        {
            SessionId = "s1", TranscriptPath = "p", ObservedAt = now, LastActivityAt = now.AddMinutes(-2), InferredSignal = SessionSignal.Notification, PendingToolUse = true,
        });

        tabs.Received().TabOf("s1");
    }

    /// <summary>
    /// #486: the Yard and the Raven panel take the ledger as an optional parameter, so without its registration the rows would silently
    /// say nothing of a chat's last turn, and the news would ask the teller again.
    /// </summary>
    [Fact]
    public void The_app_keeps_the_chat_ledger_and_its_Yard_reads_it()
    {
        using (var host = Builder().Build())
        {
            host.Services.GetRequiredService<IChatLedger>().ShouldBeOfType<ChatLedger>();
        }

        var ledger = Substitute.For<IChatLedger>();
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(ledger));
        using var replaced = builder.Build();

        replaced.Services.GetRequiredService<YardViewModel>().LastTurnTipOf("s1");

        ledger.Received().Of("s1");
    }

    /// <summary>
    /// #487: how the ledger tells a task of Raven's from another chat's words is an optional parameter too: without it no task Raven handed over
    /// would be in a briefing. From the transcript and Claude Code's records of its sessions to the entry, as the app puts them together.
    /// </summary>
    [Theory]
    [InlineData("raven", "Run the tests")]
    [InlineData("harbor", null)]
    public async Task The_app_s_ledger_keeps_what_a_brain_of_Raven_s_asked_and_not_what_another_chat_did(string folder, string? asked)
    {
        var root = Directory.CreateTempSubdirectory("csx-ledger-").FullName;
        try
        {
            var paths = new AppPaths(Path.Combine(root, "app"));
            var claude = new ClaudeCodePaths(Path.Combine(root, "home"));
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
            var teller = new FakeBrain { Answer = _ => [new BrainText("1. the tests pass")] };
            using var host = LedgerHost(paths, claude, time, teller);

            Directory.CreateDirectory(Path.Combine(claude.ClaudeDirectory, "sessions"));
            File.WriteAllText(Path.Combine(claude.ClaudeDirectory, "sessions", "4711.json"), System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["pid"] = 4711, ["sessionId"] = "sender", ["cwd"] = folder == "raven" ? paths.RavenDirectory : Path.Combine(root, folder), ["procStart"] = "1",
                ["kind"] = "print", ["entrypoint"] = "sdk-cli", ["messagingSocketPath"] = "cc-msg-1", ["name"] = "raven-72",
            }));
            var transcript = Path.Combine(root, "a.jsonl");
            File.WriteAllLines(transcript, [
                """{"type":"user","isMeta":true,"message":{"role":"user","content":"Another Claude session sent a message:\n<cross-session-message from=\"uds:cc-msg-1\" from-name=\"raven-72\">\nRun the tests\n</cross-session-message>"}}""",
                """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"All green."}]}}"""]);
            var ledger = host.Services.GetRequiredService<IChatLedger>();
            SessionSnapshot Chat(SessionState state) =>
                ChatNewsTests.Chat("a", state, time.GetUtcNow()) with { WorkspaceId = Guid.NewGuid(), HookSeen = true, TranscriptPath = transcript };

            host.Services.GetRequiredService<IEventBus>().Publish(new SessionChanged(Chat(SessionState.Working), Chat(SessionState.Idle)));
            var made = ledger.EntryAsync("a", time.GetUtcNow(), TestContext.Current.CancellationToken);
            for (var deadline = DateTime.UtcNow.AddSeconds(5); !made.IsCompleted;)
            {
                DateTime.UtcNow.ShouldBeLessThan(deadline, "the entry was never made");
                time.Advance(TimeSpan.FromMilliseconds(50));
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            var entry = (await made).ShouldNotBeNull();
            (entry.Asked, entry.Outcome).ShouldBe((asked, "the tests pass"));
            teller.Asked.ShouldHaveSingleItem().ShouldContain("Asked: \"Run the tests\".", customMessage: "the teller is given it whoever asked");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// #498: the ledger takes the notes as an optional parameter as well, and after a start of the app nothing has read their file before the user asks
    /// Raven something. Without either, a wish such as "keep the news shorter" would silently shape no news of the morning. From the file an earlier run
    /// left to the teller's question, as the app puts them together.
    /// </summary>
    [Fact]
    public async Task What_the_user_told_Raven_in_an_earlier_run_is_in_the_first_question_to_the_ledger_s_teller()
    {
        var root = Directory.CreateTempSubdirectory("csx-ledger-").FullName;
        try
        {
            var paths = new AppPaths(Path.Combine(root, "app"));
            new RavenNotesFile(Path.Combine(paths.RavenDirectory, "notes.json"), TimeProvider.System).Add(null, "keep the news shorter", []);
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero));
            var teller = new FakeBrain { Answer = _ => [new BrainText("1. the tests pass")] };
            using var host = LedgerHost(paths, new ClaudeCodePaths(Path.Combine(root, "home")), time, teller);
            var transcript = Path.Combine(root, "a.jsonl");
            File.WriteAllLines(transcript, [
                """{"type":"user","message":{"role":"user","content":"Run the tests"}}""",
                """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"All green."}]}}"""]);
            var ledger = host.Services.GetRequiredService<IChatLedger>();
            var ended = time.GetUtcNow();
            SessionSnapshot Chat(SessionState state) =>
                ChatNewsTests.Chat("a", state, ended) with { WorkspaceId = Guid.NewGuid(), HookSeen = true, TranscriptPath = transcript };

            host.Services.GetRequiredService<IEventBus>().Publish(new SessionChanged(Chat(SessionState.Working), Chat(SessionState.Idle)));
            var made = ledger.EntryAsync("a", ended, TestContext.Current.CancellationToken);
            time.Advance(ChatLedger.Settle); // and no further: the clock also limits how long the notes may take to be read

            (await made.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).ShouldNotBeNull().Outcome.ShouldBe("the tests pass");
            teller.Asked.ShouldHaveSingleItem().ShouldStartWith("[The user has told Raven how they want things: (1) keep the news shorter. Take them one by one. ");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// #503: the ledger takes the engine's word on a chat as an optional parameter too. Without it no chat is known to it, and what ended while the app was closed is never told to who
    /// waits for it. From the chat the engine restored and its transcript to the entry, as the app puts them together.
    /// </summary>
    [Fact]
    public async Task The_app_s_ledger_catches_up_with_a_chat_the_engine_knows()
    {
        var root = Directory.CreateTempSubdirectory("csx-ledger-").FullName;
        try
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
            using var host = LedgerHost(new AppPaths(Path.Combine(root, "app")), new ClaudeCodePaths(Path.Combine(root, "home")), time,
                new FakeBrain { Answer = _ => [new BrainText("1. the pages are online")] });
            var transcript = Path.Combine(root, "a.jsonl");
            File.WriteAllLines(transcript, [
                """{"type":"user","timestamp":"2026-12-23T11:40:00Z","message":{"role":"user","content":"Publish the pages"}}""",
                """{"type":"assistant","timestamp":"2026-12-23T11:45:00Z","message":{"role":"assistant","content":[{"type":"text","text":"They are online."}]}}"""]);
            var workspace = Guid.NewGuid();
            host.Services.GetRequiredService<SessionEngine>().Restore([
                ChatNewsTests.Chat("a", SessionState.Idle, time.GetUtcNow().AddMinutes(-30)) with { WorkspaceId = workspace, TranscriptPath = transcript }]);

            var ledger = host.Services.GetRequiredService<IChatLedger>();
            var making = ledger.CatchUpAsync("a", time.GetUtcNow().AddMinutes(-30), TestContext.Current.CancellationToken);
            for (var deadline = DateTime.UtcNow.AddSeconds(60); !making.IsCompleted;)
            {
                DateTime.UtcNow.ShouldBeLessThan(deadline, "the entry was never made");
                time.Advance(TimeSpan.FromMilliseconds(50));
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            (await making).ShouldBe(new CaughtUp(new ChatLedgerEntry("a", workspace, LedgerKind.Unseen, new DateTimeOffset(2026, 12, 23, 11, 45, 0, TimeSpan.Zero),
                "Publish the pages", "the pages are online", null)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The app with a chat ledger on the test's clock and teller, which saves nothing and reads Claude Code's files where the test has them.</summary>
    private static IHost LedgerHost(AppPaths paths, ClaudeCodePaths claude, TimeProvider time, IConductorBrain teller)
    {
        var builder = Builder(paths);
        builder.Services.Replace(ServiceDescriptor.Singleton(claude));
        builder.Services.Replace(ServiceDescriptor.Singleton(time));
        builder.Services.Replace(ServiceDescriptor.Singleton<IChatLedgerStore>(new FakeLedgerStore()));
        builder.Services.RemoveAllKeyed<IConductorBrain>(ChatLedger.BrainKey);
        builder.Services.AddKeyedSingleton(ChatLedger.BrainKey, teller);
        return builder.Build();
    }

    /// <summary>
    /// #489: the panel follows up on what Raven handed out only when it is given the ledger and a brain for each chat, both optional parameters; without
    /// one of them no result would ever come back to a brain. It listens until the app closes.
    /// </summary>
    [Fact]
    public void The_app_s_panel_is_told_of_every_turn_s_end_until_the_app_closes()
    {
        var ledger = Substitute.For<IChatLedger>();
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(ledger));
        RavenPanelViewModel panel;
        using (var host = builder.Build())
        {
            panel = host.Services.GetRequiredService<RavenPanelViewModel>();

            ledger.Received(1).Changed += Arg.Is<Action<ChatLedgerEntry>>(h => h.Target == panel); // the Yard listens to it too
            ledger.DidNotReceive().Changed -= Arg.Is<Action<ChatLedgerEntry>>(h => h.Target == panel);
        }

        ledger.Received(1).Changed -= Arg.Is<Action<ChatLedgerEntry>>(h => h.Target == panel);
    }

    /// <summary>#488: the Event API's parameter is optional, so without its registration the tools that read the Yard would silently not be served.</summary>
    [Fact]
    public void The_Event_API_is_given_what_the_Yard_shows_beyond_the_board()
    {
        var builder = Builder();
        using (var host = builder.Build())
        {
            host.Services.GetRequiredService<IYardInsight>().ShouldBeOfType<YardInsight>();
        }

        var given = false;
        builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            given = true;
            return Substitute.For<IYardInsight>();
        }));
        using var replaced = builder.Build();

        replaced.Services.GetRequiredService<EventApiService>();

        given.ShouldBeTrue();
    }

    /// <summary>#536: what was said to Raven goes on after a restart, from its folder.</summary>
    [Fact]
    public async Task The_talk_with_Raven_is_kept_in_its_folder()
    {
        var paths = TempPaths();
        try
        {
            using (var host = WithoutLedgerReads(Builder(paths)).Build())
            {
                var talk = host.Services.GetRequiredService<RavenTalk>();
                talk.Add("keep the banner green", "I leave it.");
                await talk.SaveAsync();
            }

            File.ReadAllText(Path.Combine(paths.RavenDirectory, "talk.json")).ShouldContain("keep the banner green");
            using var next = WithoutLedgerReads(Builder(paths)).Build();
            var kept = next.Services.GetRequiredService<RavenTalk>();
            await kept.SaveAsync();
            kept.Recent.ShouldHaveSingleItem().User.ShouldBe("keep the banner green");
        }
        finally
        {
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    /// <summary>#536: as the notes are, the record of the days is an optional parameter of both: without it Raven would forget, and nobody would be told.</summary>
    [Theory]
    [InlineData(typeof(EventApiService))]
    [InlineData(typeof(RavenPanelViewModel))]
    public void The_Event_API_and_the_panel_are_given_the_record_of_the_days(Type taker)
    {
        var given = false;
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            given = true;
            return Substitute.For<IDayRecord>();
        }));
        using var host = builder.Build();

        host.Services.GetRequiredService(taker);

        given.ShouldBeTrue();
    }

    /// <summary>#537: and so are the reports.</summary>
    [Theory]
    [InlineData(typeof(EventApiService))]
    [InlineData(typeof(RavenPanelViewModel))]
    public void The_Event_API_and_the_panel_are_given_the_reports(Type taker)
    {
        var given = false;
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            given = true;
            return Substitute.For<IDayReports>();
        }));
        using var host = builder.Build();

        host.Services.GetRequiredService(taker);

        given.ShouldBeTrue();
    }

    /// <summary>
    /// #490: the Event API and the Raven panel take the notes as an optional parameter, so without their registration the tools that keep them
    /// would silently not be served, and no question would carry them.
    /// </summary>
    [Theory]
    [InlineData(typeof(EventApiService))]
    [InlineData(typeof(RavenPanelViewModel))]
    public void The_Event_API_and_the_panel_are_given_the_notes(Type taker)
    {
        var given = false;
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            given = true;
            return Substitute.For<IRavenNotes>();
        }));
        using var host = builder.Build();

        host.Services.GetRequiredService(taker);

        given.ShouldBeTrue();
    }

    /// <summary>
    /// #503: the panel takes the file of what it follows as an optional parameter, and without it, or without its registration, a restart of the app would silently lose what the
    /// user asked to hear of. In Raven's folder, where the brains' conversations and the notes are.
    /// </summary>
    [Fact]
    public async Task What_Raven_follows_is_kept_in_its_folder_and_followed_again_by_the_next_start()
    {
        var paths = TempPaths();
        try
        {
            var record = new FollowUpRecord("t1", "docs", Guid.NewGuid(), "Docs pass", "Harbor", null, null, ["publish them"], "Publish the pages.", TimeProvider.System.GetUtcNow(), 1,
                Aloud: true, OnlyWritten: false, WasWorking: false, LetGo: null, Replaced: null);
            using (var host = WithoutLedgerReads(Builder(paths)).Build())
            {
                var file = host.Services.GetRequiredService<FollowUpsFile>();
                file.Save([record]);
                await file.FlushAsync();
            }

            File.ReadAllText(Path.Combine(paths.RavenDirectory, "follow-ups.json")).ShouldContain("Publish the pages.");
            using var next = WithoutLedgerReads(Builder(paths)).Build();
            var panel = next.Services.GetRequiredService<RavenPanelViewModel>();
            panel.SetWorkspaces([(record.WorkspaceId, 1, "Harbor")]);
            await panel.RestoreFollowUpsAsync();

            (await panel.ChangeFollowUpAsync(null, null, drop: true)).ShouldStartWith("No longer followed: \"Docs pass\".");
            await next.Services.GetRequiredService<FollowUpsFile>().FlushAsync(); // the panel's own: what it saved is written before the folder goes
        }
        finally
        {
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    /// <summary>
    /// #507: the Yard's directory takes the chats kept for GitHub issues as an optional parameter: without them no brain would be told of a mark, and each question
    /// on an issue would silently start a chat again. From the settings an earlier run left to the chats a brain is told of, as the app puts them together.
    /// </summary>
    [Fact]
    public async Task A_chat_that_was_kept_for_GitHub_issues_in_an_earlier_run_is_told_as_that()
    {
        var root = Directory.CreateTempSubdirectory("csx-issues-").FullName;
        try
        {
            var settings = Substitute.For<ISettingsStore>();
            settings.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(["s1"]);
            var builder = Builder(new AppPaths(Path.Combine(root, "app")));
            builder.Services.Replace(ServiceDescriptor.Singleton(settings));
            builder.Services.Replace(ServiceDescriptor.Singleton(new ClaudeCodePaths(Path.Combine(root, "home"))));
            using var host = builder.Build();
            var yard = host.Services.GetRequiredService<YardViewModel>();
            var tile = new WorkspaceTileViewModel(new Workspace { Name = "Harbor", RootPath = Path.Combine(root, "Harbor") }, yard);
            tile.Chats.Add(new ChatRowViewModel("s1"));
            tile.Chats.Add(new ChatRowViewModel("s2"));
            yard.Groups[0].Tiles.Add(tile);

            await host.Services.GetRequiredService<IssueChats>().LoadAsync(TestContext.Current.CancellationToken);

            var chats = await host.Services.GetRequiredService<IYardDirectory>().ChatsAsync(TestContext.Current.CancellationToken);
            chats.Select(c => (c.Id, c.ForIssues, c.Voice)).ShouldBe([("s1", true, false), ("s2", false, false)]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>And the panel, which marks them, takes them as one too (#507): without them no chat would ever be marked.</summary>
    [Fact]
    public void The_panel_is_given_the_chats_kept_for_GitHub_issues()
    {
        var given = false;
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<IYardDirectory>())); // the app's takes them as well, and the panel takes it
        builder.Services.Replace(ServiceDescriptor.Singleton(_ =>
        {
            given = true;
            return new IssueChats(Substitute.For<IEventBus>(), Substitute.For<ISettingsStore>(), NullLogger<IssueChats>.Instance);
        }));
        using var host = builder.Build();

        host.Services.GetRequiredService<RavenPanelViewModel>();

        given.ShouldBeTrue();
    }

    /// <summary>
    /// #507: the ledger is made with the hosted services, and has read its saved entries and told of them before there is a panel to hear it. The user's "fix it", typed into
    /// a chat that was kept for GitHub issues before the app was closed, is known from those alone. In the order App.OnStartup has them made; nothing is started.
    /// </summary>
    [Fact]
    public async Task What_a_chat_was_last_asked_before_a_restart_counts_though_the_ledger_has_told_of_it_before_there_is_a_panel()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("csx-issues-").FullName;
        try
        {
            ChatLedgerEntry Entry(string id, string asked) => new(id, Guid.NewGuid(), LedgerKind.Finished, TimeProvider.System.GetUtcNow().AddMinutes(-5), asked, "it is done", null);
            var store = new FakeLedgerStore();
            store.Stored.AddRange([Entry("s1", "Fix it, and run the tests."), Entry("s2", "Run gh issue view 12 here."), Entry("last", "Mend the footer.")]);
            var settings = Substitute.For<ISettingsStore>();
            settings.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(["s1", "s2"]);
            var builder = WithoutLedgerReads(Builder(new AppPaths(Path.Combine(root, "app"))));
            builder.Services.Replace(ServiceDescriptor.Singleton<IChatLedgerStore>(store));
            builder.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<IWorkspaceStore>())); // the record of the days looks up the entries' projects, in the background
            builder.Services.Replace(ServiceDescriptor.Singleton(settings));
            builder.Services.Replace(ServiceDescriptor.Singleton(new ClaudeCodePaths(Path.Combine(root, "home"))));
            using var host = builder.Build();

            _ = host.Services.GetServices<IHostedService>().ToList(); // the host has them all made before it starts the first
            SpinWait.SpinUntil(() => store.PrunedBefore is not null, TimeSpan.FromSeconds(30)).ShouldBeTrue("the ledger was made with them, and nobody has asked for it here");
            var ledger = host.Services.GetRequiredService<IChatLedger>();
            SpinWait.SpinUntil(() => ledger.Of("last") is not null, TimeSpan.FromSeconds(30)).ShouldBeTrue(); // it tells of one before it takes the next: the first two are over

            _ = host.Services.GetRequiredService<RavenPanelViewModel>();
            var issues = host.Services.GetRequiredService<IssueChats>();
            await issues.LoadAsync(ct); // as the shell does then

            (issues.Has("s1"), issues.Has("s2")).ShouldBe((false, true));
            await issues.PendingSave;
            await settings.Received(1).SetAsync(SettingKeys.RavenIssueChats, Arg.Is<string[]>(ids => ids.SequenceEqual(new[] { "s2" })), Arg.Any<CancellationToken>());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>#507: they hear the prompts that come over the app's own bus, and the host that made them ends that with them.</summary>
    [Fact]
    public void The_chats_kept_for_GitHub_issues_hear_what_the_user_types_until_the_host_is_gone()
    {
        var builder = Builder();
        builder.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<ISettingsStore>()));
        using var host = builder.Build();
        var bus = host.Services.GetRequiredService<IEventBus>();
        var issues = host.Services.GetRequiredService<IssueChats>();
        void Submits(string chat) => bus.Publish(new HookEventReceived(new HookEvent
        {
            SessionId = chat, EventName = "UserPromptSubmit", Signal = SessionSignal.PromptSubmit, At = DateTimeOffset.UnixEpoch, Prompt = "Fix it.",
        }));
        issues.Told("s1", issueJob: true, startedByRaven: true);
        issues.Told("s2", issueJob: true, startedByRaven: true);

        Submits("s1");
        host.Dispose();
        Submits("s2");

        (issues.Has("s1"), issues.Has("s2")).ShouldBe((false, true));
    }

    [Fact]
    public void What_Raven_is_told_to_remember_is_kept_in_its_folder()
    {
        using var host = Builder().Build();
        var paths = host.Services.GetRequiredService<AppPaths>();
        try
        {
            host.Services.GetRequiredService<IRavenNotes>().Add(null, "answer in short sentences", []);

            File.ReadAllText(Path.Combine(paths.RavenDirectory, "notes.json")).ShouldContain("answer in short sentences");
        }
        finally
        {
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    /// <summary>Review of #490: the store's logger is optional too, and without it a damaged file would be silent again: every question goes without the notes in it.</summary>
    [Fact]
    public void Notes_that_cannot_be_read_are_in_the_app_s_log()
    {
        var log = new ListLogger<RavenNotesFile>();
        var builder = Builder();
        builder.Services.AddSingleton<ILogger<RavenNotesFile>>(log);
        using var host = builder.Build();
        var paths = host.Services.GetRequiredService<AppPaths>();
        try
        {
            Directory.CreateDirectory(paths.RavenDirectory);
            File.WriteAllText(Path.Combine(paths.RavenDirectory, "notes.json"), "no JSON at all");

            host.Services.GetRequiredService<IRavenNotes>().Refresh().ShouldNotBeNull();

            log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        }
        finally
        {
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    /// <summary>#522: the Yard asks the database through an optional parameter: without it an old chat open in two windows would silently show on the wrong tile.</summary>
    [Fact]
    public async Task The_app_s_Yard_asks_the_database_which_workspace_an_old_chat_open_in_two_windows_was_in()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = new Track { Name = "General" };
        Workspace[] both = [new() { Name = "Harbor", RootPath = @"c:\repo\harbor", TrackId = track.Id, Number = 1 }, new() { Name = "Quay", RootPath = @"c:\repo\quay", TrackId = track.Id, Number = 2 }];
        var workspaces = Substitute.For<IWorkspaceStore>();
        workspaces.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([track]));
        workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>(both));
        var tabs = Substitute.For<IVsCodeOpenTabs>();
        tabs.Read(Arg.Any<IReadOnlyList<Workspace>>()).Returns(both.ToDictionary(w => w.Id, _ => new OpenChatTabs(TimeProvider.System.GetUtcNow(), [new OpenChatTab("old", "An old chat")])));
        var sessions = Substitute.For<ISessionStore>();
        sessions.GetLastUseByWorkspaceAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>()));
        sessions.GetWorkspacesOfAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, Guid>>(new Dictionary<string, Guid> { ["old"] = both[1].Id }));
        var builder = WithoutLedgerReads(Builder());
        builder.Services.Replace(ServiceDescriptor.Singleton(workspaces));
        builder.Services.Replace(ServiceDescriptor.Singleton(tabs));
        builder.Services.Replace(ServiceDescriptor.Singleton(sessions));
        builder.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<ISettingsStore>()));
        using var host = builder.Build();
        var yard = host.Services.GetRequiredService<YardViewModel>();

        await yard.InitializeAsync(ct);

        yard.Tiles.Where(t => t.Chats.Any(c => c.SessionId == "old")).Select(t => t.Name).ShouldBe(["Quay"]);
    }

    /// <summary>
    /// The Yard takes the settings as an optional parameter: without them the tiles would silently change places with each start. Through the real
    /// database, as the app puts them together.
    /// </summary>
    [Fact]
    public async Task The_app_s_Yard_shows_its_tiles_after_a_restart_in_the_order_they_came_in()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("csx-order-").FullName;
        try
        {
            HostApplicationBuilder AppBuilder()
            {
                var builder = WithoutLedgerReads(Builder(new AppPaths(Path.Combine(root, "app"))));
                builder.Services.Replace(ServiceDescriptor.Singleton(new ClaudeCodePaths(Path.Combine(root, "home"))));
                return builder;
            }

            using (var host = AppBuilder().Build())
            {
                host.Services.GetRequiredService<AppPaths>().EnsureCreated();
                await host.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(ct);
                var store = host.Services.GetRequiredService<IWorkspaceStore>();
                var track = (await store.GetTracksAsync(ct))[0];
                foreach (var name in new[] { "Harbor", "Quay", "Wharf" })
                {
                    await store.AddAsync(new Workspace { Name = name, RootPath = Path.Combine(root, name), TrackId = track.Id }, ct);
                }

                var yard = host.Services.GetRequiredService<YardViewModel>();
                await yard.InitializeAsync(ct);
                var now = TimeProvider.System.GetUtcNow();
                foreach (var name in new[] { "Wharf", "Harbor" })
                {
                    yard.Apply(new SessionSnapshot
                    {
                        SessionId = name, WorkspaceId = yard.Tiles.Single(t => t.Name == name).Id, State = SessionState.Working, StartedAt = now, LastEventAt = now, StateSince = now,
                        LastUseAt = now,
                    });
                }

                yard.Groups[(int)LastUse.Today].Tiles.Select(t => t.Name).ShouldBe(["Wharf", "Harbor"]);
                await yard.CurrentOrderSave;
            }

            using var next = AppBuilder().Build();
            var order = await next.Services.GetRequiredService<ISettingsStore>().GetAsync<Dictionary<LastUse, Guid[]>>(SettingKeys.YardOrder, ct);
            var after = next.Services.GetRequiredService<YardViewModel>();
            next.Services.GetRequiredService<SessionEngine>().Restore([.. order!.ShouldNotBeNull()[LastUse.Today].Reverse().Select(id => new SessionSnapshot
            {
                SessionId = id.ToString(), WorkspaceId = id, State = SessionState.Waiting, StartedAt = TimeProvider.System.GetUtcNow(), LastEventAt = TimeProvider.System.GetUtcNow(),
                StateSince = TimeProvider.System.GetUtcNow(), LastUseAt = TimeProvider.System.GetUtcNow(),
            })]);

            await after.InitializeAsync(ct);

            after.Groups[(int)LastUse.Today].Tiles.Select(t => t.Name).ShouldBe(["Wharf", "Harbor"]);
            after.Groups[(int)LastUse.Older].Tiles.Select(t => t.Name).ShouldBe(["Quay"]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A constructor parameter without a registration otherwise shows up only as "CodeSwitchX failed to start" at the next manual run.</summary>
    [Fact]
    public void Every_registered_service_can_be_built()
    {
        var builder = Builder();
        // Every CodeSwitchX service the root resolves; the pooled DbContext is scoped and is only ever made by its factory.
        var registered = builder.Services.Where(d => d.Lifetime != ServiceLifetime.Scoped).Select(d => d.ServiceType).Distinct()
            .Where(t => t.Namespace?.StartsWith("CodeSwitchX", StringComparison.Ordinal) == true).ToList();
        using var host = builder.Build();

        foreach (var type in registered.Where(t => t != typeof(MainWindow)))
        {
            host.Services.GetRequiredService(type).ShouldNotBeNull(type.Name);
        }

        registered.ShouldContain(typeof(MainWindow), "the window is the only service left out: it needs WPF's XAML runtime");
    }

    private static void StartsBefore<TFirst, TSecond>(List<Type> order, string why)
        where TFirst : IHostedService
        where TSecond : IHostedService
    {
        order.ShouldContain(typeof(TFirst));
        order.ShouldContain(typeof(TSecond));
        order.IndexOf(typeof(TFirst)).ShouldBeLessThan(order.IndexOf(typeof(TSecond)), why);
    }

    /// <summary>The app's builder, validated on build, with the one service that needs a running WPF Application replaced.</summary>
    private static HostApplicationBuilder Builder(AppPaths? paths = null)
    {
        var builder = App.CreateHostBuilder(paths ?? TempPaths());
        // The WPF dispatcher exists only inside a running Application; the flows are the same with a synchronous one.
        builder.Services.Replace(ServiceDescriptor.Singleton<IUiDispatcher>(new ImmediateDispatcher()));
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        return builder;
    }

    /// <summary>
    /// The ledger reads its entries on a pool thread as it is made, and nothing tells when it is done: a test that deletes its folder with the database
    /// in it could find the file open. This one reads none.
    /// </summary>
    private static HostApplicationBuilder WithoutLedgerReads(HostApplicationBuilder builder)
    {
        var store = Substitute.For<IChatLedgerStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns([]);
        builder.Services.Replace(ServiceDescriptor.Singleton(store));
        var days = Substitute.For<IDayRecordStore>(); // the record of the days reads the database in the background too (#536)
        days.LoadAsync(Arg.Any<CancellationToken>()).Returns([]);
        builder.Services.Replace(ServiceDescriptor.Singleton(days));
        var reports = Substitute.For<IDayReportStore>(); // and so do the reports (#537)
        reports.LoadAsync(Arg.Any<CancellationToken>()).Returns([]);
        builder.Services.Replace(ServiceDescriptor.Singleton(reports));
        return builder;
    }

    private static AppPaths TempPaths() => new(Path.Combine(Path.GetTempPath(), "csx-host-" + Guid.NewGuid().ToString("N")));
}
