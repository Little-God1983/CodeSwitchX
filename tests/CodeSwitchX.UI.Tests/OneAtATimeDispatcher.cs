using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Tests;

/// <summary>
/// Runs a post on the thread that makes it, as <see cref="ImmediateDispatcher"/> does, but one post at a time and in their order, as the
/// app's UI thread does (#500). A post made while another thread's runs waits its turn, and its poster goes on without it, as with the app's
/// own dispatcher.
/// <para>With two posts running at once, a post of the Yard's round of git could work out a tile's lines, be overtaken by the one with GitHub's
/// newer pills, and then put its own on the tile. That cannot happen on the UI thread; in a test, whose time stands still and brings no
/// next round, the old lines stayed for good.</para>
/// </summary>
public sealed class OneAtATimeDispatcher : IUiDispatcher
{
    private readonly Lock _gate = new();
    private readonly Queue<Action> _waiting = [];

    /// <summary>The thread that runs the posts now; none while there are none.</summary>
    private int? _runner;

    /// <summary>Whether a post waits for its turn: asked by one that runs, whether another was made meanwhile.</summary>
    public bool HasWaiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count > 0;
            }
        }
    }

    public void Post(Action action)
    {
        lock (_gate)
        {
            // A post made by a post runs within it, unless that would overtake one that waits. The app's own runs it so too while nothing is queued,
            // and behind a post that was.
            if (_runner != Environment.CurrentManagedThreadId || _waiting.Count > 0)
            {
                _waiting.Enqueue(action);
                if (_runner is not null)
                {
                    return;
                }

                _runner = Environment.CurrentManagedThreadId;
                action = RunWaiting;
            }
        }

        action();
    }

    public void Post<T>(Action<T> action, T state) => Post(() => action(state));

    private void RunWaiting()
    {
        try
        {
            while (Next() is { } action)
            {
                action();
            }
        }
        catch
        {
            // The next post runs what still waits; the failure is this poster's.
            lock (_gate)
            {
                _runner = null;
            }

            throw;
        }
    }

    private Action? Next()
    {
        lock (_gate)
        {
            if (_waiting.TryDequeue(out var action))
            {
                return action;
            }

            _runner = null;
            return null;
        }
    }
}
