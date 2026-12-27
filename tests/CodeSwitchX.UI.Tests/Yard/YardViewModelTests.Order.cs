using System.Collections.Concurrent;
using System.Text.Json;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>
/// The order of the tiles: one that comes into a group goes to its end and stays there until it leaves the group, whatever its
/// chats do meanwhile. A restart shows them where they were.
/// </summary>
public partial class YardViewModelTests
{
    private readonly KeptSettings _settings = new();

    /// <summary>The settings as the database keeps them, as JSON: what cannot be written and read back shows here.</summary>
    private sealed class KeptSettings : ISettingsStore
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        private readonly ConcurrentDictionary<string, string> _json = [];

        public Exception? Fails { get; set; }
        public string? this[string key]
        {
            get => _json.GetValueOrDefault(key);
            set => _json[key] = value!;
        }

        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) =>
            Fails is { } failure ? Task.FromException<T?>(failure)
            : Task.FromResult(_json.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json, Web) : default);

        public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
        {
            if (Fails is { } failure)
            {
                return Task.FromException(failure);
            }

            _json[key] = JsonSerializer.Serialize(value, Web);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<PricingRule>> GetPricingAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PricingRule>>([]);

        public Task UpsertPricingAsync(IReadOnlyCollection<PricingRule> rules, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static IReadOnlyList<string> Names(YardViewModel yard, LastUse group) => yard.Groups[(int)group].Tiles.Select(t => t.Name).ToList();

    /// <summary>The workspaces App, Shop, Cli and Zed, as the store has them.</summary>
    private (Workspace Cli, Workspace Zed) FourWorkspaces()
    {
        var cli = new Workspace { Name = "Cli", RootPath = @"c:\repo\cli", TrackId = _general.Id };
        var zed = new Workspace { Name = "Zed", RootPath = @"c:\repo\zed", TrackId = _general.Id };
        _store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_app, _shop, cli, zed]));
        return (cli, zed);
    }

    /// <summary>
    /// The app closes, and starts again <paramref name="closedFor"/> later: a new Yard over the same settings, which are written by then, and
    /// what the store says of the last use, as how long ago at that start.
    /// </summary>
    private async Task<YardViewModel> RestartAsync(YardViewModel before, TimeSpan closedFor, params (Workspace Workspace, TimeSpan Ago)[] lastUse)
    {
        await before.CurrentOrderSave;
        before.Dispose();
        _time.Advance(closedFor);
        var now = _time.GetUtcNow();
        var yard = Yard(NoGit, storedLastUse: _ => Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(lastUse.ToDictionary(u => u.Workspace.Id, u => now - u.Ago)), settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        return yard;
    }

    [Fact]
    public async Task A_tile_that_comes_into_a_group_goes_to_its_end()
    {
        var (cli, _) = FourWorkspaces();
        await _yard.InitializeAsync(CancellationToken.None);

        Used("z", _shop.Id);
        Used("a", _app.Id);
        _bus.Publish(new SessionChanged(null, Snapshot("c", cli.Id, SessionState.Working)));

        Names(LastUse.Today).ShouldBe(["Shop", "App", "Cli"], "in the order they came, a working one too");
        Names(LastUse.Older).ShouldBe(["Zed"]);
    }

    [Theory]
    [InlineData(SessionState.Working)]
    [InlineData(SessionState.Waiting)]
    [InlineData(SessionState.Idle)]
    public async Task A_tile_used_again_keeps_its_place_in_its_group(SessionState state)
    {
        FourWorkspaces();
        await _yard.InitializeAsync(CancellationToken.None);
        Used("s", _shop.Id);
        Used("a", _app.Id);
        _time.Advance(TimeSpan.FromHours(1));

        Used("a", _app.Id);
        _bus.Publish(new SessionChanged(null, Snapshot("a", _app.Id, state)));
        _yard.Tick(_time.GetUtcNow());

        Names(LastUse.Today).ShouldBe(["Shop", "App"]);
    }

    [Fact]
    public async Task A_tile_that_left_its_group_comes_back_to_the_end_of_it()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Used("a", _app.Id, _time.GetUtcNow() - TimeSpan.FromHours(23.99));
        Used("s", _shop.Id);
        Names(LastUse.Today).ShouldBe(["App", "Shop"]);
        _time.Advance(TimeSpan.FromMinutes(1));
        _yard.Tick(_time.GetUtcNow());
        Names(LastUse.ThisWeek).ShouldBe(["App"]);

        Used("a", _app.Id);

        Names(LastUse.Today).ShouldBe(["Shop", "App"]);
    }

    [Fact]
    public async Task Tiles_that_grow_old_go_to_the_end_of_the_next_group_too()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        var now = _time.GetUtcNow();
        Used("a", _app.Id, now - TimeSpan.FromHours(24) + TimeSpan.FromMinutes(2));
        Used("s", _shop.Id, now - TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        Names(LastUse.Today).ShouldBe(["App", "Shop"]);

        _time.Advance(TimeSpan.FromMinutes(1));
        _yard.Tick(_time.GetUtcNow());
        Names(LastUse.ThisWeek).ShouldBe(["Shop"]);

        _time.Advance(TimeSpan.FromMinutes(1));
        _yard.Tick(_time.GetUtcNow());
        Names(LastUse.ThisWeek).ShouldBe(["Shop", "App"]);
    }

    /// <summary>The pointer held the order meanwhile, or the PC slept: the ticks that would have moved them one by one did not run.</summary>
    [Fact]
    public async Task Tiles_that_change_groups_at_once_go_in_as_they_were_used_the_longest_ago_first()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        _yard.MenuOpen(true);
        Used("s", _shop.Id);
        _time.Advance(TimeSpan.FromMinutes(5));
        Used("a", _app.Id);

        _yard.MenuOpen(false);
        _yard.ReleaseOrder();

        Names(LastUse.Today).ShouldBe(["Shop", "App"]);
    }

    /// <summary>The ping that keeps a chat warm (#386) is the app's own turn: nobody used the window.</summary>
    [Fact]
    public async Task A_ping_that_keeps_a_chat_warm_moves_no_tile_and_a_prompt_after_it_does()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        var days = _time.GetUtcNow() - TimeSpan.FromDays(3);
        Used("s", _shop.Id, days);
        Used("a", _app.Id, days);
        var ping = Snapshot("s", _shop.Id, SessionState.Working) with { LastUseAt = days, KeepAliveTurn = true, TurnStartedAt = _time.GetUtcNow() };

        _bus.Publish(new SessionChanged(null, ping));
        Names(LastUse.ThisWeek).ShouldBe(["Shop", "App"]);
        _bus.Publish(new SessionChanged(ping, ping with { State = SessionState.Idle }));
        Names(LastUse.ThisWeek).ShouldBe(["Shop", "App"]);

        _bus.Publish(new SessionChanged(null, Snapshot("s", _shop.Id, SessionState.Working) with { LastUseAt = days }));
        Names(LastUse.Today).ShouldBe(["Shop"], "work that is no ping's counts before its use is known");
    }

    [Fact]
    public async Task A_new_workspace_goes_to_the_end_of_its_group()
    {
        await _yard.InitializeAsync(CancellationToken.None);

        _bus.Publish(new WorkspaceRegistered(new Workspace { Name = "Aaa", RootPath = @"c:\repo\aaa", TrackId = _general.Id }));

        Names(LastUse.Older).ShouldBe(["App", "Shop", "Aaa"]);
    }

    [Fact]
    public async Task With_needs_me_first_a_waiting_tile_leads_and_a_working_one_keeps_its_place()
    {
        var (cli, _) = FourWorkspaces();
        await _yard.InitializeAsync(CancellationToken.None);
        Used("a", _app.Id);
        Used("s", _shop.Id);
        Used("c", cli.Id);
        _yard.NeedsMeFirst = true;

        _bus.Publish(new SessionChanged(null, Snapshot("s", _shop.Id, SessionState.Working)));
        Names(LastUse.Today).ShouldBe(["App", "Shop", "Cli"]);

        _bus.Publish(new SessionChanged(null, Snapshot("c", cli.Id, SessionState.Waiting)));
        Names(LastUse.Today).ShouldBe(["Cli", "App", "Shop"]);

        _bus.Publish(new SessionChanged(null, Snapshot("c", cli.Id, SessionState.Working)));
        Names(LastUse.Today).ShouldBe(["App", "Shop", "Cli"], "answered, it goes back to its place");
    }

    [Fact]
    public async Task A_tile_needs_me_first_lifted_out_of_its_group_goes_back_to_its_place_in_it()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        var days = _time.GetUtcNow() - TimeSpan.FromDays(3);
        _bus.Publish(new SessionChanged(null, Snapshot("s", _shop.Id, SessionState.Waiting) with { LastUseAt = days }));
        _bus.Publish(new SessionChanged(null, Snapshot("a", _app.Id, SessionState.Idle) with { LastUseAt = days }));
        Names(LastUse.ThisWeek).ShouldBe(["Shop", "App"]);

        _yard.NeedsMeFirst = true;
        Names(LastUse.Today).ShouldBe(["Shop"]);
        Names(LastUse.ThisWeek).ShouldBe(["App"]);

        _yard.NeedsMeFirst = false;
        Names(LastUse.ThisWeek).ShouldBe(["Shop", "App"]);
    }

    [Fact]
    public async Task A_restart_shows_the_tiles_where_they_were()
    {
        var (cli, zed) = FourWorkspaces();
        var yard = Yard(NoGit, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        Used("z", zed.Id);
        Used("s", _shop.Id);
        Used("a", _app.Id);
        _time.Advance(TimeSpan.FromHours(1));
        Used("z", zed.Id);

        var after = await RestartAsync(yard, TimeSpan.Zero, (zed, TimeSpan.Zero), (_app, TimeSpan.FromHours(1)), (_shop, TimeSpan.FromHours(1)));

        Names(after, LastUse.Today).ShouldBe(["Zed", "Shop", "App"], "Zed was used last, and came first");
        Names(after, LastUse.Older).ShouldBe([cli.Name]);
    }

    [Fact]
    public async Task A_tile_that_changed_groups_while_the_app_was_closed_is_at_the_end_after_the_start()
    {
        var (cli, zed) = FourWorkspaces();
        var yard = Yard(NoGit, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        Used("a", _app.Id);
        Used("s", _shop.Id, _time.GetUtcNow() - TimeSpan.FromDays(2));
        Used("z", zed.Id);
        Used("c", cli.Id);

        var after = await RestartAsync(yard, TimeSpan.FromDays(2), (_app, TimeSpan.FromDays(2)), (_shop, TimeSpan.FromDays(4)), (zed, TimeSpan.Zero), (cli, TimeSpan.Zero));

        Names(after, LastUse.Today).ShouldBe(["Zed", "Cli"], "used meanwhile too, they never left it");
        Names(after, LastUse.ThisWeek).ShouldBe(["Shop", "App"], "App came into this week while the app was closed");
    }

    /// <summary>The engine's chats come in after the stored last use: a tile known by them alone must not lose its place meanwhile.</summary>
    [Fact]
    public async Task A_restart_keeps_the_places_of_tiles_only_the_engine_knows_the_use_of()
    {
        var yard = Yard(NoGit, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        Used("s", _shop.Id);
        Used("a", _app.Id);
        _engine.Restore([Snapshot("a", _app.Id, SessionState.Waiting), Snapshot("s", _shop.Id, SessionState.Waiting)]);

        var after = await RestartAsync(yard, TimeSpan.Zero);

        Names(after, LastUse.Today).ShouldBe(["Shop", "App"]);
    }

    [Fact]
    public async Task What_needs_me_first_lifted_is_not_what_a_restart_shows()
    {
        var yard = Yard(NoGit, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        yard.NeedsMeFirst = true;
        Used("s", _shop.Id);
        _bus.Publish(new SessionChanged(null, Snapshot("a", _app.Id, SessionState.Waiting)));
        Names(yard, LastUse.Today).ShouldBe(["App", "Shop"]);

        var after = await RestartAsync(yard, TimeSpan.Zero, (_app, TimeSpan.Zero), (_shop, TimeSpan.Zero));

        Names(after, LastUse.Today).ShouldBe(["Shop", "App"]);
    }

    [Fact]
    public async Task A_workspace_taken_off_the_board_is_saved_no_more()
    {
        var yard = Yard(NoGit, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        await yard.CurrentOrderSave;
        _settings[SettingKeys.YardOrder].ShouldNotBeNull().ShouldContain(_shop.Id.ToString());

        _bus.Publish(new WorkspaceUnregistered(_shop.Id));
        await yard.CurrentOrderSave;

        _settings[SettingKeys.YardOrder].ShouldNotBeNull().ShouldNotContain(_shop.Id.ToString());
    }

    [Fact]
    public async Task An_order_that_cannot_be_read_is_logged_and_the_tiles_go_by_their_last_use()
    {
        var log = new ListLogger<YardViewModel>();
        _settings[SettingKeys.YardOrder] = "[not what it was";
        var now = _time.GetUtcNow();
        var yard = Yard(NoGit, log, settings: _settings, storedLastUse: _ => Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(
            new Dictionary<Guid, DateTimeOffset> { [_app.Id] = now, [_shop.Id] = now - TimeSpan.FromHours(3) }));

        await yard.InitializeAsync(CancellationToken.None);

        Names(yard, LastUse.Today).ShouldBe(["Shop", "App"], "the one used last is at the end, as if it had come in last");
        log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task An_order_that_cannot_be_saved_is_logged_and_the_tiles_go_on()
    {
        var log = new ListLogger<YardViewModel>();
        var yard = Yard(NoGit, log, settings: _settings);
        await yard.InitializeAsync(CancellationToken.None);
        _settings.Fails = new IOException("database is locked");

        Used("s", _shop.Id);
        await yard.CurrentOrderSave;

        Names(yard, LastUse.Today).ShouldBe(["Shop"]);
        log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }
}
