using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// A workspace file, solution or folder dropped on the Yard opens Add workspace with it (the Background is Transparent
/// so the empty board between the tiles takes the drop too).
/// </summary>
public partial class YardView : UserControl
{
    /// <summary>Marks the items <see cref="OnTileContextMenuOpening"/> put in, so the next opening takes them out first.</summary>
    private static readonly object StableBuildItem = new();

    /// <summary>The open tile menu with Build / Run entries and its tile (#425): the entries follow the tile's git rounds until it closes.</summary>
    private (ContextMenu Menu, WorkspaceTileViewModel Tile)? _buildMenu;

    private IDataObject? _dragData;
    private string? _dragPath;

    public YardView()
    {
        InitializeComponent();
        _ = new GitHubPanelFocus(this, GitHubPanel); // lives as long as the two it listens to
    }

    private void OnGitHubShadeClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        (DataContext as YardViewModel)?.GitHubPanel?.CloseCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// A press on a stable row's buttons (#454): a greyed button takes no press, so it, or one between the two, would reach the tile and
    /// open the window. A live button handles its own press already.
    /// </summary>
    private void OnStableButtonsMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

    private void OnBoardMouseMove(object sender, System.Windows.Input.MouseEventArgs e) => (DataContext as YardViewModel)?.HoldOrder();

    /// <summary>
    /// The pointer left the board. A context menu that opens takes the mouse, which says it left too while it is still
    /// over the board: only a pointer outside the board lets go of the order.
    /// </summary>
    private void OnBoardMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var board = (FrameworkElement)sender;
        var at = e.GetPosition(board);
        if (at.X < 0 || at.Y < 0 || at.X >= board.ActualWidth || at.Y >= board.ActualHeight)
        {
            (DataContext as YardViewModel)?.ReleaseOrder();
        }
    }

    private void OnTileMenuOpening(object sender, ContextMenuEventArgs e) => (DataContext as YardViewModel)?.MenuOpen(true);

    private void OnTileMenuClosing(object sender, ContextMenuEventArgs e) => (DataContext as YardViewModel)?.MenuOpen(false);

    /// <summary>
    /// A tile's menu is about to open (#423): its Build new version / Run entries go in above Unregister, made afresh from the
    /// tile's last git round, and a shortcut written since counts at once. Before the menu shows, so it does not grow on screen.
    /// That round can be up to 30 s old (a branch switched a moment ago): the tile's git is read again now, and the entries follow
    /// what it finds while the menu is open (#425). In code, because the list changes beside fixed items. Not handled: the board
    /// holds the tiles' order on it too.
    /// </summary>
    private void OnTileContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu, DataContext: WorkspaceTileViewModel tile } || OpensAMenuOfItsOwn(e.OriginalSource, sender))
        {
            return;
        }

        StopFollowingBuildMenu();
        var (entries, reads) = tile.OpenBuildMenu();
        PutStableBuildItems(menu, entries);
        // Followed also with no entries yet: the read the menu starts may find scripts added a moment ago (#431).
        if (reads)
        {
            _buildMenu = (menu, tile);
            tile.PropertyChanged += OnBuildMenuTileChanged;
            menu.Closed += OnBuildMenuClosed;
            // A menu that did not open after all (another handler took the right-click) never closes: it is let go of here (#431).
            Dispatcher.BeginInvoke(() =>
            {
                if (_buildMenu is var (followed, _) && ReferenceEquals(followed, menu) && !menu.IsOpen)
                {
                    StopFollowingBuildMenu();
                }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>
    /// The tile of the open menu shows new git lines (#425): its entries are made again. The same headers keep their items, which only
    /// take the new commands and tooltips, so the item under the pointer or the keyboard stays where it is.
    /// </summary>
    private void OnBuildMenuTileChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceTileViewModel.GitLines) || _buildMenu is not var (menu, tile) || !menu.IsOpen)
        {
            return;
        }

        // Made again on every change of the lines, new pills too (#431): a shortcut written meanwhile, by this tile's build or another's,
        // counts at once, and each entry holds the line as shown. It costs a look for each shortcut in the local Start Menu.
        var wanted = Items(tile.StableBuildEntries()).ToList();
        var shown = menu.Items.OfType<MenuItem>().Where(i => i.Tag == StableBuildItem).ToList();
        if (!wanted.Select(w => Header(w.Header)).SequenceEqual(shown.Select(i => i.Header as string)))
        {
            PutStableBuildItems(menu, wanted);
            return;
        }

        foreach (var (item, (_, command, block)) in shown.Zip(wanted))
        {
            item.Command = command;
            item.ToolTip = block;
        }
    }

    private void OnBuildMenuClosed(object sender, RoutedEventArgs e) => StopFollowingBuildMenu();

    private void StopFollowingBuildMenu()
    {
        if (_buildMenu is var (menu, tile))
        {
            tile.PropertyChanged -= OnBuildMenuTileChanged;
            menu.Closed -= OnBuildMenuClosed;
            _buildMenu = null;
        }
    }

    /// <summary>"__" shows a folder's underscore, which a header would otherwise take for an access key.</summary>
    private static string Header(string text) => text.Replace("_", "__");

    /// <summary>The menu items the entries make, in order: each Build, and its Run where it has one.</summary>
    private static IEnumerable<(string Header, System.Windows.Input.ICommand Command, string? Block)> Items(IEnumerable<StableBuildEntry> entries)
    {
        foreach (var entry in entries)
        {
            yield return (entry.BuildHeader, entry.BuildCommand, entry.BuildBlock);
            if (entry.RunHeader is { } run)
            {
                yield return (run, entry.RunCommand, entry.RunBlock);
            }
        }
    }

    private static void PutStableBuildItems(ContextMenu menu, IReadOnlyList<StableBuildEntry> entries) => PutStableBuildItems(menu, Items(entries).ToList());

    /// <summary>The Build / Run items in place of the ones the menu has, none where there are none.</summary>
    private static void PutStableBuildItems(ContextMenu menu, IReadOnlyList<(string Header, System.Windows.Input.ICommand Command, string? Block)> items)
    {
        foreach (var old in menu.Items.OfType<Control>().Where(i => i.Tag == StableBuildItem).ToList())
        {
            menu.Items.Remove(old);
        }

        if (items.Count == 0)
        {
            return;
        }

        // Above the separator that sets Unregister apart; at the end should the menu ever have none.
        var at = menu.Items.OfType<Separator>().LastOrDefault() is { } separator ? menu.Items.IndexOf(separator) : menu.Items.Count;
        menu.Items.Insert(at++, new Separator { Tag = StableBuildItem });
        foreach (var (header, command, block) in items)
        {
            menu.Items.Insert(at++, Item(header, command, block));
        }

        // Enabled or not by the command's CanExecute; the tooltip says why on a greyed one.
        static MenuItem Item(string header, System.Windows.Input.ICommand command, string? block)
        {
            var item = new MenuItem { Header = Header(header), Command = command, ToolTip = block, Tag = StableBuildItem };
            ToolTipService.SetShowOnDisabled(item, true);
            return item;
        }
    }

    /// <summary>
    /// The right-click was on something inside the tile with a menu of its own (a chat row): that menu opens, not the tile's,
    /// so the tile's entries are not made for nothing. The event still bubbles up through the tile.
    /// </summary>
    private static bool OpensAMenuOfItsOwn(object source, object tile)
    {
        for (var node = source as DependencyObject; node is not null && !ReferenceEquals(node, tile); node = Parent(node))
        {
            if (node is FrameworkElement { ContextMenu: not null })
            {
                return true;
            }
        }

        return false;

        static DependencyObject? Parent(DependencyObject node) =>
            node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedPath(e.Data) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var path = DroppedPath(e.Data);
        ForgetDrag();
        if (path is not null && DataContext is YardViewModel yard)
        {
            // Explorer waits in its drag loop until Drop returns; a dialog shown from here would hang it until closed.
            Dispatcher.BeginInvoke(() => yard.AddWorkspaceFrom(path));
        }
    }

    /// <summary>
    /// A cancelled drag ends here, not in Drop: let go of Explorer's data object. It also fires when the mouse crosses
    /// onto a tile inside the Yard, which only costs working the path out again.
    /// </summary>
    private void OnDragLeave(object sender, DragEventArgs e) => ForgetDrag();

    private void ForgetDrag()
    {
        _dragData = null;
        _dragPath = null;
    }

    /// <summary>
    /// The path the drop would add, or null. DragOver repeats while the mouse is held still, so the answer, read from a
    /// data object that may live in Explorer, is kept for the drag it was worked out for.
    /// </summary>
    private string? DroppedPath(IDataObject data)
    {
        if (!ReferenceEquals(data, _dragData))
        {
            _dragData = data;
            _dragPath = YardViewModel.DroppedWorkspacePath(data.GetDataPresent(DataFormats.FileDrop) ? data.GetData(DataFormats.FileDrop) as string[] : null);
        }

        return _dragPath;
    }

    /// <summary>Where the workspace's tile stands, seen from <paramref name="relativeTo"/>; null when it has none, or it is scrolled out of sight (#516).</summary>
    internal Rect? BoundsOf(Guid workspaceId, Visual relativeTo)
    {
        if (TileOf(Board, workspaceId) is not { } tile || !tile.IsDescendantOf(Board) || PresentationSource.FromVisual(relativeTo) is null)
        {
            return null;
        }

        Rect Seen(FrameworkElement element) => element.TransformToVisual(relativeTo).TransformBounds(new Rect(element.RenderSize));
        var place = Seen(tile);
        return place.IntersectsWith(Seen(Board)) ? place : null;
    }

    /// <summary>The tile's frame, the outermost of what is drawn for it.</summary>
    private static Border? TileOf(DependencyObject under, Guid workspaceId)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = VisualTreeHelper.GetChild(under, i);
            if (child is Border { DataContext: WorkspaceTileViewModel tile } border)
            {
                if (tile.Id == workspaceId)
                {
                    return border;
                }

                continue; // no tile stands within another
            }

            if (TileOf(child, workspaceId) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
