using System.Runtime.InteropServices;
using System.Windows.Threading;
using CodeSwitchX.Tests;

namespace CodeSwitchX.UI.Tests.Infrastructure;

/// <summary>Runs a test body on its own STA thread, which WPF windows need, and sends it window messages.</summary>
public static class StaThread
{
    /// <summary>
    /// A body that blocks (a window that cannot be created on a locked desktop, say) fails its test instead of hanging the
    /// run. It has twice a wait's time: <see cref="PumpUntil"/> within it gives up first, and says what never came.
    /// </summary>
    public static Task RunAsync(Action body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                body();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "test-sta" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return Patience.Shared.WithinAsync(done.Task, waits: 2);
    }

    /// <summary>
    /// Runs the thread's dispatcher (window messages, timers, awaited continuations, layout) until the condition holds,
    /// however long a busy machine takes for it (#500).
    /// </summary>
    public static void PumpUntil(Func<bool> condition, string otherwise = "the condition never held") => Patience.Shared.Until(condition, PumpABit, otherwise);

    private static void PumpABit()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background, (sender, _) =>
        {
            ((DispatcherTimer)sender!).Stop();
            frame.Continue = false;
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    public static extern nint SendMessage(nint hwnd, int msg, nint wParam, nint lParam);
}
