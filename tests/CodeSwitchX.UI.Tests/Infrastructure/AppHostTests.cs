using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Data;
using CodeSwitchX.Ingest.Api;
using CodeSwitchX.Ingest.Live;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.Telemetry;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Yard;
using LittleGod.Speech.Speaking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
    public void The_engine_asks_Claude_Codes_own_records_what_a_tab_does()
    {
        var builder = Builder();
        using (var host = builder.Build())
        {
            host.Services.GetRequiredService<IChatTabs>().ShouldBeSameAs(host.Services.GetRequiredService<ClaudeLiveSessions>());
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
    private static HostApplicationBuilder Builder()
    {
        var builder = App.CreateHostBuilder(TempPaths());
        // The WPF dispatcher exists only inside a running Application; the flows are the same with a synchronous one.
        builder.Services.Replace(ServiceDescriptor.Singleton<IUiDispatcher>(new ImmediateDispatcher()));
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        return builder;
    }

    private static AppPaths TempPaths() => new(Path.Combine(Path.GetTempPath(), "csx-host-" + Guid.NewGuid().ToString("N")));
}
