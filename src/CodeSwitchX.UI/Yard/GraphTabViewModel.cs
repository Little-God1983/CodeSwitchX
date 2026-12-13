using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// The panel's Graph tab (#441): the last 50 commits of the checkout with the lanes of their branches. Local git alone, so the remote branches
/// are where the last fetch or pull left them. Reading is the panel's to ask for (<see cref="ReadAsync"/>); the rows stay while they are
/// read again.
/// </summary>
public sealed partial class GraphTabViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<GraphCommit>?>> _read;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private IReadOnlyList<GraphCommit> _commits = [];
    // Counts the reads asked for, and the one whose answer was taken last: an older read that ends after it changes nothing.
    private int _asked;
    private int _taken;

    /// <summary>One row per commit, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private IReadOnlyList<GraphCommitRow> _rows = [];

    /// <summary>The tab is in front.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAutomationName))]
    private bool _isShown;

    /// <summary>No read has ended yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingMessage), nameof(EmptyText))]
    private bool _isLoading = true;

    /// <summary>Why there are no rows, or that they are not the latest; null after a read that went well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? _failureMessage;

    /// <param name="read">Reads the checkout's newest commits: null when git gave no answer, empty for a repository without any.</param>
    public GraphTabViewModel(Func<CancellationToken, Task<IReadOnlyList<GraphCommit>?>> read, IUiDispatcher ui, TimeProvider time, ILogger logger)
    {
        _read = read;
        _ui = ui;
        _time = time;
        _logger = logger;
    }

    public string TabName => "Graph";

    public string TabAutomationName => $"{TabName}, {(IsShown ? "shown" : "not shown")}";

    /// <summary>What the rows are, above them. The Yard never fetches by itself (#426), so it says how old the remote branches are.</summary>
    public string NoteText => "The last 50 commits. Remote branches are as of the last fetch or pull.";

    public string? LoadingMessage => IsLoading ? "Reading the commits..." : null;

    public string? EmptyText => !IsLoading && Rows.Count == 0 && FailureMessage is null ? "No commits yet." : null;

    /// <summary>Reads the commits and shows them. From any thread; git runs off the caller's. Of two reads, the one asked for later is the one shown.</summary>
    public async Task ReadAsync(CancellationToken ct)
    {
        var mine = Interlocked.Increment(ref _asked);
        IReadOnlyList<GraphCommit>? commits;
        try
        {
            // Off the caller's thread: starting git in a folder on an offline share blocks for about 20 s.
            commits = await Task.Run(() => _read(ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // The type only: a message could carry a path or a branch.
            _logger.LogWarning("Reading the commits for the graph failed: {ExceptionType}", ex.GetType().Name);
            commits = null;
        }

        if (ct.IsCancellationRequested)
        {
            return; // a git that was killed as the panel closed answers with nothing, which is no failure
        }

        _ui.Post(() =>
        {
            if (mine > _taken)
            {
                _taken = mine;
                Take(commits);
            }
        });
    }

    private void Take(IReadOnlyList<GraphCommit>? commits)
    {
        if (commits is null)
        {
            FailureMessage = Rows.Count == 0 ? "Couldn't read the commits: git gave no answer." : "Couldn't read the latest commits. Showing what was last read.";
        }
        else
        {
            FailureMessage = null;
            // The same commits again keep the rows, and with them where the list is scrolled to.
            if (commits.Count != _commits.Count || !commits.Zip(_commits).All(pair => pair.First.ShowsSameAs(pair.Second)))
            {
                _commits = commits;
                var graph = GraphLayout.Of(commits);
                var lanes = GraphLayout.LaneCount(graph);
                Rows = [.. graph.Select(row => new GraphCommitRow(row, lanes, _time.LocalTimeZone))];
            }
        }

        IsLoading = false;
    }
}
