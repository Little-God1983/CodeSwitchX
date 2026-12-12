using System.Windows.Threading;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// The Raven panel tests' dispatcher: the panel's UI work runs on one thread, the test's own ("the panel thread"), as it
/// runs on the UI thread in the app (#468). Its code after a <c>ConfigureAwait(false)</c> still runs on the pool and comes
/// back through a post, as in the app. With <see cref="ImmediateDispatcher"/> it ran on several threads at once: a
/// post ran on whichever thread made it (a pool thread of the voice or of a timer), the panel's code after an
/// <c>await</c> went on on the pool, and the test called the panel from its own thread. So the tests failed now and
/// then, a different one each time.
/// <para>On the panel thread a post runs at once. From any other thread the poster waits until the panel thread has run
/// it. The app's own dispatcher only queues such a post, but the tests' fake voice speaks in no time on a pool thread:
/// queued, the voice would be done before the panel reacts, and tests miss the states in between. In the app speech
/// lasts seconds and the panel reacts in milliseconds; "the poster waits" models that (#468).</para>
/// <para>Such a post takes its turn behind what the panel thread has queued already (the rest of the panel's code after
/// an <c>await</c>), in the order the app's dispatcher keeps: it is not let in ahead.</para>
/// <para>A post made after the test's thread has ended throws <see cref="TaskCanceledException"/> at the poster and is
/// dropped: Xunit.StaFact shuts the test's dispatcher down.</para>
/// </summary>
internal sealed class PanelThreadDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public PanelThreadDispatcher()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
        {
            throw new InvalidOperationException(
                "The Raven panel runs on one thread in its tests: the test must carry [WpfFact] or [WpfTheory] (#468).");
        }

        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.Invoke(action, DispatcherPriority.Normal); // the poster waits; an exception of the action reaches it
        }
    }

    public void Post<T>(Action<T> action, T state)
    {
        if (_dispatcher.CheckAccess())
        {
            action(state);
        }
        else
        {
            _dispatcher.Invoke(() => action(state), DispatcherPriority.Normal);
        }
    }
}
