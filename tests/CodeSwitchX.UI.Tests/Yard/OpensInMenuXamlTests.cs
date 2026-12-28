using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>"Opens in" of a tile's menu (#520), taken out of YardView.xaml: the tick stands at the place that holds, whatever is clicked.</summary>
public sealed class OpensInMenuXamlTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static YardViewModel Yard()
    {
        var store = Substitute.For<IWorkspaceStore>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var resolver = new WorkspaceResolver();
        var time = new FakeTimeProvider();
        return new YardViewModel(store, new WorkspaceRegistry(store, resolver, bus), new SessionEngine(bus, resolver, time, NullLogger<SessionEngine>.Instance),
            Substitute.For<IPricingProvider>(), new GitInspector((_, _, _) => Task.FromResult<string?>(null)), bus, new ImmediateDispatcher(), time, NullLogger<YardViewModel>.Instance);
    }

    private static void Click(MenuItem item)
    {
        ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
        item.Dispatcher.Invoke(() => { }, DispatcherPriority.Background); // the command runs after the click
    }

    [Fact]
    public Task The_tick_stands_at_the_place_that_holds_also_when_it_is_clicked_again() => StaThread.RunAsync(() =>
    {
        var workspace = new Workspace { Name = "Shop" };
        var yard = Yard();
        var tile = new WorkspaceTileViewModel(workspace, yard);
        ProjectPlace? own = null;
        yard.PlaceChosen += (id, place) =>
        {
            id.ShouldBe(workspace.Id);
            own = place; // Settings, which tell nothing when nothing changed
        };
        var menu = (MenuItem)ComfyRegistryXamlTests.FromView("YardView.xaml", e => e.Name == Wpf + "MenuItem" && (string?)e.Attribute("Header") == "Opens in");
        menu.DataContext = tile;
        var items = menu.Items.OfType<MenuItem>().ToList();
        items.Count.ShouldBe(3);
        items.ShouldAllBe(i => i.IsCheckable, "the dark style shows a tick on no other");
        void Ticked(int at) => items.Select(i => i.IsChecked).ShouldBe([at == 0, at == 1, at == 2]);

        foreach (var (at, place) in new (int, ProjectPlace?)[] { (0, null), (2, ProjectPlace.CodeSwitchX), (2, ProjectPlace.CodeSwitchX), (1, ProjectPlace.VsCode), (0, null), (0, null) })
        {
            Click(items[at]);
            own.ShouldBe(place);
            var changed = yard.OwnPlaceOf(workspace.Id) != own;
            if (changed)
            {
                yard.ShowPlaces(ProjectPlace.VsCode, own is { } p ? new Dictionary<Guid, ProjectPlace> { [workspace.Id] = p } : []);
                tile.PlacesChanged(); // the tile is on no board here
            }

            Ticked(at);
        }
    });
}
