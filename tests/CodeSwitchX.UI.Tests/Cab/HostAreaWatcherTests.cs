using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CodeSwitchX.Hosting.Win32;
using CodeSwitchX.UI.Cab;
using CodeSwitchX.UI.Tests.Infrastructure;

namespace CodeSwitchX.UI.Tests.Cab;

/// <summary>The Cab's host area on a real window, minimized the way the title bar's button does it (#462).</summary>
public class HostAreaWatcherTests
{
    private const int WmSysCommand = 0x0112;
    private const int ScMinimize = 0xF020;
    private const int SwShowNoActivate = 4;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hwnd, int command);

    /// <summary>
    /// Shows a window with a host area in it and runs the body on its thread. Off every screen, and see-through: without
    /// a taskbar button Windows minimizes it to a title bar at the primary screen's bottom left, which nobody should see.
    /// </summary>
    /// <param name="body">Gets the window, its handle, and what was told: the rectangle, whether the window was minimized then, and how many state changes it had announced by then.</param>
    private static Task OnWindowAsync(Action<Window, nint, List<(ScreenRect Rect, bool Minimized, int StateChanges)>> body) => StaThread.RunAsync(() =>
    {
        var area = new Border();
        var window = new Window
        {
            Content = area, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000, Width = 600, Height = 400, WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0,
        };
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var told = new List<(ScreenRect Rect, bool Minimized, int StateChanges)>();
        var stateChanges = 0;
        window.StateChanged += (_, _) => stateChanges++; // before the watcher's own handler, which is added as the window loads
        var watcher = new HostAreaWatcher(area, area);
        watcher.RectChanged += rect => told.Add((rect, IsIconic(hwnd), stateChanges));
        window.Show();
        try
        {
            PumpThrough(() => told.Count > 0, "shown, the area is told");
            body(window, hwnd, told);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// Until the condition holds, and then through what the dispatcher holds: whoever counts next what was told also sees
    /// what is told once too often, after the telling that made the condition true.
    /// </summary>
    private static void PumpThrough(Func<bool> condition, string otherwise)
    {
        StaThread.PumpUntil(condition, otherwise);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    /// <summary>
    /// Minimizes as the title bar's button does: Windows moves the window to its minimized place and says so before WPF's
    /// WindowState follows.
    /// </summary>
    private static void Minimize(Window window, nint hwnd)
    {
        StaThread.SendMessage(hwnd, WmSysCommand, ScMinimize, 0);
        PumpThrough(() => IsIconic(hwnd) && window.WindowState == WindowState.Minimized, "the window goes down");
    }

    [Fact]
    public Task The_area_of_a_window_on_its_way_down_is_not_told() => OnWindowAsync((window, hwnd, told) =>
    {
        told.Count.ShouldBe(1, "shown, the area is told once");

        Minimize(window, hwnd);

        told.Count(t => t.Minimized).ShouldBe(0, "the shell, minimized, stands off screen: VS Code docked there is lost to the user");
        told.Count.ShouldBe(1);
    });

    [Fact]
    public Task Back_up_somewhere_else_the_area_is_told_there() => OnWindowAsync((window, hwnd, told) =>
    {
        var before = told.ShouldHaveSingleItem().Rect;
        Minimize(window, hwnd);

        window.Left += 40; // it comes back somewhere else (Windows also pulls a place off every screen onto one)
        ShowWindow(hwnd, SwShowNoActivate); // back up, without taking the foreground from whoever runs the tests
        PumpThrough(() => window.WindowState == WindowState.Normal && told.Count > 1, "back up, the area is told");

        IsIconic(hwnd).ShouldBeFalse();
        told.Count.ShouldBe(2);
        told[1].Minimized.ShouldBeFalse();
        var now = ((Border)window.Content).PointToScreen(new Point(0, 0));
        (told[1].Rect.Left, told[1].Rect.Top).ShouldBe(((int)Math.Round(now.X), (int)Math.Round(now.Y)));
        (told[1].Rect.Left, told[1].Rect.Top).ShouldNotBe((before.Left, before.Top));
        (told[1].Rect.Width, told[1].Rect.Height).ShouldBe((before.Width, before.Height));
        told[1].StateChanges.ShouldBe(1, "told as the window moves back, before it says it is up: the shell keeps it for the restore");
    });
}
