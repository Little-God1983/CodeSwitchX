using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using CodeSwitchX.Hosting.Win32;

namespace CodeSwitchX.UI.Cab;

/// <summary>
/// Tells the screen rectangle (physical pixels) of the Cab's host area, where VS Code is docked, whenever it changes:
/// as the view shows, as the area is resized, as the window moves or changes its state. Never that of a minimised window.
/// </summary>
internal sealed class HostAreaWatcher
{
    private readonly FrameworkElement _view;
    private readonly FrameworkElement _area;
    private ScreenRect? _lastRect;
    private Window? _window;

    /// <param name="view">The Cab view: the area is told while it shows.</param>
    /// <param name="area">The part of it VS Code is docked over.</param>
    public HostAreaWatcher(FrameworkElement view, FrameworkElement area)
    {
        _view = view;
        _area = area;
        view.Loaded += (_, _) => Attach();
        view.Unloaded += (_, _) => Detach();
        view.IsVisibleChanged += (_, _) => Publish();
        // The Raven panel sits left of the host area in the same row, so its folding, unfolding or resizing changes the
        // host area's width and raises this; the panel needs no hook of its own. No per-frame LayoutUpdated hook: that ran
        // Publish on every layout pass in the window, an animation's included.
        area.SizeChanged += (_, _) => Publish();
    }

    /// <summary>Screen rectangle (physical pixels) of the host area, raised whenever it changes.</summary>
    public event Action<ScreenRect>? RectChanged;

    private void Attach()
    {
        _window = Window.GetWindow(_view);
        if (_window is not null)
        {
            _window.LocationChanged += OnWindowMoved;
            _window.StateChanged += OnWindowMoved;
        }

        Publish();
    }

    private void Detach()
    {
        if (_window is not null)
        {
            _window.LocationChanged -= OnWindowMoved;
            _window.StateChanged -= OnWindowMoved;
            _window = null;
        }
    }

    private void OnWindowMoved(object? sender, EventArgs e) => Publish();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hwnd);

    private void Publish()
    {
        if (!_view.IsVisible || _area.ActualWidth <= 0 || _area.ActualHeight <= 0
            || PresentationSource.FromVisual(_area) is not HwndSource source || IsIconic(source.Handle))
        {
            // A minimised window stands off screen, at (-32000, -32000); the shell hides VS Code instead. Windows is asked,
            // not WindowState: the title bar's button moves the window there and WPF tells that move while its state still
            // says Normal. That rectangle went out as the Cab's, and VS Code was shown there once the window was back (#462).
            return;
        }

        var scale = source.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var topLeft = _area.PointToScreen(new Point(0, 0));
        var rect = ScreenRect.FromSize(
            (int)Math.Round(topLeft.X),
            (int)Math.Round(topLeft.Y),
            (int)Math.Round(_area.ActualWidth * scale.M11),
            (int)Math.Round(_area.ActualHeight * scale.M22));

        if (rect != _lastRect)
        {
            _lastRect = rect;
            RectChanged?.Invoke(rect);
        }
    }
}
