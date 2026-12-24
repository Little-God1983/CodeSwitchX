using System.Runtime.ExceptionServices;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Tests;

/// <summary>
/// Runs a post on the thread that makes it, as <see cref="ImmediateDispatcher"/> does, but one post at a time and in their order, as the
/// app's UI thread does (#500). A post made while another thread's runs waits its turn, and its poster goes on without it, as with the app's
/// own dispatcher. Those that waited run on a thread of their own: whoever posts is held up by its own post at most, never by another's.
/// <para>With two posts running at once, a post of the Yard's round of git could work out a tile's lines, be overtaken by the one with GitHub's
/// newer pills, and then put its own on the tile. That cannot happen on the UI thread; in a test, whose time stands still and brings no
/// next round, the old lines stayed for good.</para>
/// </summary>
public sealed class OneAtATimeDispatcher : IUiDispatcher
{
    private readonly Lock _gate = new();
    private readonly Queue<Action> _waiting = [];

    /// <summary>Whether a post runs, or one that waited is about to.</summary>
    private bool _busy;

    /// <summary>The thread that runs a post now; none while none does.</summary>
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

    /// <summary>Whether a post runs, or one that waited is about to: one made now would wait.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _busy;
            }
        }
    }

    /// <summary>Whether the calling thread runs a post: in the app, whether it is the UI thread.</summary>
    public bool RunsHere
    {
        get
        {
            lock (_gate)
            {
                return _runner == Environment.CurrentManagedThreadId;
            }
        }
    }

    /// <summary>What the first post threw that had waited: its poster had gone on without it. The app logs such a thing and goes on with the next post.</summary>
    public ExceptionDispatchInfo? Failure { get; private set; }

    public void Post(Action action)
    {
        bool withinAPost;
        lock (_gate)
        {
            // A post made by a post runs within it, unless that would overtake one that waits. The app's own runs it so too while nothing is queued,
            // and behind a post that was.
            withinAPost = _runner == Environment.CurrentManagedThreadId && _waiting.Count == 0;
            if (_busy && !withinAPost)
            {
                _waiting.Enqueue(action);
                return;
            }

            _busy = true;
            _runner = Environment.CurrentManagedThreadId;
        }

        if (withinAPost)
        {
            action();
            return;
        }

        try
        {
            action();
        }
        finally
        {
            HandOver();
        }
    }

    public void Post<T>(Action<T> action, T state) => Post(() => action(state));

    private void HandOver()
    {
        lock (_gate)
        {
            _runner = null;
            _busy = _waiting.Count > 0;
            if (!_busy)
            {
                return;
            }
        }

        new Thread(RunWaiting) { IsBackground = true, Name = "test-ui-posts" }.Start();
    }

    private void RunWaiting()
    {
        while (Next() is { } action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }
    }

    private Action? Next()
    {
        lock (_gate)
        {
            _busy = _waiting.TryDequeue(out var action);
            _runner = _busy ? Environment.CurrentManagedThreadId : null;
            return action;
        }
    }
}
