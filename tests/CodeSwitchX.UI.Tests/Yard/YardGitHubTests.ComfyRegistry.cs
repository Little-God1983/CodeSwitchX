using System.Diagnostics;
using CodeSwitchX.Core.ComfyRegistry;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#481: the Yard reads the Comfy registry for the packs on its tiles, in rounds of its own.</summary>
public partial class YardGitHubTests
{
    private ComfyRegistryActivity? _comfy;
    private readonly List<string> _comfyReads = [];

    /// <summary>What the registry answers; null is a read that fails.</summary>
    private ComfyRegistryStatus? _onRegistry = OnRegistry("1.0.0");

    private static ComfyRegistryStatus OnRegistry(string accepted) => new([new ComfyPackVersion(accepted, ComfyReview.Accepted, "accepted")]);

    private int ComfyReads
    {
        get
        {
            lock (_comfyReads)
            {
                return _comfyReads.Count;
            }
        }
    }

    /// <summary>A repository with a pack, and a Yard that reads the registry and not GitHub.</summary>
    private (YardViewModel Yard, Workspace Pack) ComfyYard(params Workspace[] others)
    {
        _comfy = new ComfyRegistryActivity((name, _) =>
        {
            lock (_comfyReads)
            {
                _comfyReads.Add(name);
            }

            return Task.FromResult(_onRegistry);
        }, NullLogger<ComfyRegistryActivity>.Instance);
        var root = Repo("pack");
        File.WriteAllText(Path.Combine(root, "pyproject.toml"), "[project]\nname = \"acme-pack\"\nversion = \"1.0.0\"\n[tool.comfy]\n");
        var pack = Add("Pack", root);
        return (Yard(false, [pack, .. others]), pack);
    }

    private async Task ComfyReadsReach(int count)
    {
        await Eventually(() => ComfyReads >= count);
        await Task.Delay(100, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_packs_tile_shows_its_registry_row_and_other_tiles_do_not()
    {
        var app = Add("App", Repo("app"));
        var (yard, pack) = ComfyYard(app);

        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        yard.FindTile(pack.Id)!.RegistryRows.ShouldHaveSingleItem().Version.ShouldBe("1.0.0");
        yard.FindTile(app.Id)!.RegistryRows.ShouldBeEmpty();
        _comfyReads.ShouldBe(["acme-pack"]);
    }

    [Fact]
    public async Task The_registry_row_shows_however_soon_the_first_read_of_the_registry_is_over()
    {
        var (yard, pack) = ComfyYard();
        using var read = new ManualResetEventSlim();
        _comfy!.Changed += (_, _) => read.Set();
        TheYardStartsNoSoonerThan(read);

        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
    }

    [Fact]
    public async Task The_registry_is_read_in_its_own_rounds_not_with_every_look_at_git()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);

        await yard.RefreshGitAsync(CancellationToken.None);
        await yard.RefreshGitAsync(CancellationToken.None);
        await ComfyReadsReach(1);
        ComfyReads.ShouldBe(1);

        _onRegistry = OnRegistry("1.1.0");
        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Single().Version == "1.1.0");
    }

    [Fact]
    public async Task The_refresh_button_reads_the_registry()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        await Quiet(yard);
        _onRegistry = OnRegistry("1.1.0");

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.FindTile(pack.Id)!.RegistryRows.Single().Version.ShouldBe("1.1.0");
    }

    [Fact]
    public async Task A_failed_read_keeps_the_row_and_the_list()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        var shown = yard.FindTile(pack.Id)!.RegistryRows;
        _onRegistry = null;

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.FindTile(pack.Id)!.RegistryRows.ShouldBeSameAs(shown);
    }

    [Fact]
    public async Task A_first_read_that_fails_waits_for_the_next_regular_round()
    {
        var (yard, pack) = ComfyYard();
        _onRegistry = null;
        await yard.InitializeAsync(CancellationToken.None);
        await ComfyReadsReach(1);

        await yard.RefreshGitAsync(CancellationToken.None);
        await ComfyReadsReach(1);
        ComfyReads.ShouldBe(1);
        yard.FindTile(pack.Id)!.RegistryRows.ShouldBeEmpty();

        _onRegistry = OnRegistry("1.0.0");
        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
    }

    [Fact]
    public async Task A_folder_that_stops_being_a_pack_loses_its_row()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        await Quiet(yard);
        File.Delete(Path.Combine(pack.RootPath, "pyproject.toml"));

        await yard.RefreshGitAsync(CancellationToken.None);

        yard.FindTile(pack.Id)!.RegistryRows.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_pack_whose_workspace_comes_back_is_read_again_at_once()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        await Quiet(yard);
        _onRegistry = OnRegistry("1.1.0");

        _bus.Publish(new WorkspaceUnregistered(pack.Id));
        _comfy!.For("acme-pack").ShouldBeNull("nothing on the tiles needs it");
        _bus.Publish(new WorkspaceRegistered(pack));
        await yard.RefreshGitAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows is [{ Version: "1.1.0" }]);
    }

    [Fact]
    public async Task A_pack_whose_tile_goes_while_git_looks_at_it_is_not_asked_about()
    {
        var (yard, pack) = ComfyYard();
        _gitRunner = _ =>
        {
            _bus.Publish(new WorkspaceUnregistered(pack.Id));
            return string.Empty;
        };

        await yard.InitializeAsync(CancellationToken.None);
        await yard.CurrentGitRefresh;

        yard.FindTile(pack.Id).ShouldBeNull();
        _comfy!.TakeUnasked(["acme-pack"]).ShouldBe(["acme-pack"], "nobody asked, so it is read at once when it comes back");
    }

    [Fact]
    public async Task A_pack_that_left_its_folder_is_let_go_by_the_next_look_at_git()
    {
        var (yard, pack) = ComfyYard();
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        await Quiet(yard);
        File.Delete(Path.Combine(pack.RootPath, "pyproject.toml"));

        await yard.RefreshGitAsync(CancellationToken.None);
        await yard.RefreshGitAsync(CancellationToken.None);

        _comfy!.For("acme-pack").ShouldBeNull();
    }

    [Fact]
    public async Task The_pill_opens_the_packs_page()
    {
        var (yard, pack) = ComfyYard();
        ProcessStartInfo? started = null;
        yard.Start = info =>
        {
            started = info;
            return true;
        };
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(pack.Id)!.RegistryRows.Count > 0);
        var tile = yard.FindTile(pack.Id)!;

        tile.OpenRegistryCommand.Execute(tile.RegistryRows[0]);

        started.ShouldNotBeNull().FileName.ShouldBe("https://registry.comfy.org/nodes/acme-pack");
    }
}
