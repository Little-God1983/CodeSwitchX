using System.Windows.Interop;
using System.Windows.Media;

namespace CodeSwitchX.UI.Tests.Infrastructure;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class KeyboardFocusCollection
{
    /// <summary>Tests that read where the keyboard is: another test's window taking the activation would take it from theirs.</summary>
    public const string Name = "Keyboard focus";

    private const int WmKillFocus = 0x0008;

    /// <summary>
    /// The window such a test puts <paramref name="root"/> in. No collection keeps another program from activating a window of
    /// its own, a second test run say, or whatever the user works in: Windows then takes the keyboard from this window, and WPF
    /// forgets which element had it (#500). So WPF does not hear of a loss to another program. A move of the keyboard within
    /// the test is WPF's own, and goes on as in the app.
    /// </summary>
    internal static HwndSource NewWindow(Visual root)
    {
        var window = new HwndSource(new HwndSourceParameters("test") { WindowStyle = 0 });
        window.AddHook((nint _, int message, nint receiver, nint _, ref bool handled) =>
        {
            handled |= message == WmKillFocus && receiver == 0;
            return 0;
        });
        window.RootVisual = root;
        return window;
    }
}
