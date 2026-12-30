using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.Win32;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Workspaces;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI;

public partial class MainWindow : Window, IShellWindow
{
    private readonly ShellViewModel _shell;
    private readonly HotkeyService _hotkeys;
    private readonly TrayIconService _tray;
    private readonly HostManager _host;
    private readonly AddWorkspaceLauncher _addWorkspace;
    private readonly ILogger<WindowLocationWatcher> _watcherLogger;
    private WindowLocationWatcher? _locationWatcher;
    private MouseBackButtonHook? _backButtonHook;
    private System.Windows.Threading.DispatcherTimer? _livenessTimer;
    private System.Windows.Threading.DispatcherTimer? _focusOnRelease;
    private System.Windows.Threading.DispatcherTimer? _settleUnderHosted;
    private nint _hwnd;
    private const int WmWindowPosChanging = 0x0046;
    private const int WmWindowPosChanged = 0x0047;
    private readonly FrontPairKeeper _frontPair = new();
    private bool _closed;
    private bool _minimized;

    /// <summary>Back up from minimized, the Cab's VS Code has not been given the foreground yet.</summary>
    private bool _handOverOwed;

    public MainWindow(ShellViewModel shell, HotkeyService hotkeys, TrayIconService tray, HostManager host,
        Func<AddWorkspaceViewModel> addWorkspaceFactory, ILogger<AddWorkspaceLauncher> addWorkspaceLogger, ILogger<WindowLocationWatcher> watcherLogger)
    {
        InitializeComponent();
        _shell = shell;
        _hotkeys = hotkeys;
        _tray = tray;
        _host = host;
        _addWorkspace = new AddWorkspaceLauncher(addWorkspaceFactory, ShowAddWorkspaceDialog, addWorkspaceLogger);
        _watcherLogger = watcherLogger;
        DataContext = shell;
        CabView.HostRectChanged += rect => _shell.UpdateCabRect(rect);
        // A tile grows into its project (#516). Told a moment later, but before anything is drawn: the bindings have shown and hidden the views by then.
        var transition = new ProjectTransition(ProjectView, ProjectView.Body, YardView, id => YardView.BoundsOf(id, ProjectView), () => SystemParameters.ClientAreaAnimation);
        void Moved() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, () =>
        {
            var opened = shell.Mode == ShellMode.Project && !ProjectView.IsKeyboardFocusWithin;
            transition.Show(shell.Mode, shell.Project.Tile);
            if (opened && IsActive && !RavenPanel.IsKeyboardFocusWithin)
            {
                ProjectView.TakeKeyboard();
            }
        });
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Mode))
            {
                Moved();
            }
        };
        shell.Project.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectViewModel.Tile))
            {
                Moved();
            }
        };
        shell.Yard.AddWorkspaceRequested += path => _ = _addWorkspace.OpenAsync(path);
        // What Raven opens by voice comes to the front with the keyboard, past Windows' foreground lock (#224).
        shell.ForwardRequested += BringForwardAsAsked;
        shell.AskBeforeRemove = (workspace, cards) => Task.FromResult(RemoveWorkspaceWindow.Ask(this, workspace, cards));
        shell.AskBeforeExit = (question, detail) => ExitWindow.Ask(this, question, detail);
        shell.AskAboutChats = (question, detail) => ExitWindow.AskAboutChats(this, question, detail);
        // The first use of the Raven panel: open at the start, Settings → Voice opens once the window shows.
        ContentRendered += (_, _) => shell.OfferVoiceSetup();
    }

    ShellWindowState IShellWindow.State => WindowState switch
    {
        WindowState.Minimized => ShellWindowState.Minimized,
        WindowState.Maximized => ShellWindowState.Maximized,
        _ => ShellWindowState.Normal,
    };

    ShellWindowState IShellWindow.Restored => _restored;

    /// <summary>The state before the last minimize, kept as the window changes: "bring it back" returns a maximized window maximized.</summary>
    private ShellWindowState _restored = ShellWindowState.Normal;

    /// <summary>It, a dialog of it (Add workspace), or the VS Code window its Cab shows, which holds the focus there.</summary>
    bool IShellWindow.IsInFront => Win32WindowEnumerator.Foreground() is var front && (CabHasKeyboard(front) || IsOwnWindow(front));

    /// <summary>Whether <paramref name="front"/> is the Cab's VS Code, or a dialog of it (Open Folder, Save changes?).</summary>
    private bool CabHasKeyboard(nint front) => ZOrder.IsOf(front, _host.ShownInCab);

    /// <summary>Whether <paramref name="hwnd"/> is a window of the app's own: the shell, a dialog of it.</summary>
    private static bool IsOwnWindow(nint hwnd) =>
        hwnd != 0 && Application.Current.Windows.OfType<Window>().Any(w => new WindowInteropHelper(w).Handle == hwnd);

    /// <summary>As the title bar's button: StateChanged tells the shell, which hides the Cab's VS Code window with it.</summary>
    void IShellWindow.Minimize() => WindowState = WindowState.Minimized;

    void IShellWindow.Show(ShellWindowState state)
    {
        WindowState = state == ShellWindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        BringForwardAsAsked();
    }

    /// <summary>Never throws: what Raven says of the open or the page, which comes after, must not be lost to it.</summary>
    private void BringForwardAsAsked()
    {
        try
        {
            WindowActivation.BringUp(this);
            TakeForegroundAsAsked();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _watcherLogger.LogWarning(ex, "CodeSwitchX could not come to the front"); // closing, say
        }
    }

    /// <summary>
    /// Asked by voice (set_window, and what Raven opens), the request is no input to this process, and Windows' foreground
    /// lock keeps the app in front where it is: the user asked for CodeSwitchX, so it takes the foreground past it, keyboard
    /// and all (#222, #224). Not while a mouse button is held: the activation would be read as a click on the shell; nor
    /// while a modifier is, whose release would land here and leave it held in the other app. Not while the Cab's VS Code
    /// has the focus either: CodeSwitchX is in front then, the VS Code asked for once a workspace is open, and taking it
    /// would move the keyboard off VS Code. The shell still goes right under that VS Code, over whatever covered it, so VS
    /// Code does not stand alone over the app the user was in. Settings call this once their page hid the Cab's VS Code.
    /// </summary>
    private void TakeForegroundAsAsked()
    {
        var front = Win32WindowEnumerator.Foreground();
        if (IsOwnWindow(front))
        {
            return; // a window of its own has the keyboard already
        }

        if (CabHasKeyboard(front))
        {
            // Takes no keyboard, so also while a key or button is held.
            if (_host.ShownInCab is var shown and not 0 && !ZOrder.IsFrontPair(shown, _hwnd))
            {
                _frontPair.TuckUnder(_hwnd, shown);
            }

            return;
        }

        if (!WindowActivation.AnyMouseButtonDown() && !WindowActivation.AnyModifierDown())
        {
            ForegroundLock.Take(_hwnd);
        }
    }

    nint IShellWindow.Dialog =>
        OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible) is { } dialog ? new WindowInteropHelper(dialog).Handle : 0;

    /// <summary>Shows the Add workspace dialog over the shell until it is closed.</summary>
    private Task ShowAddWorkspaceDialog(AddWorkspaceViewModel viewModel)
    {
        var dialog = new AddWorkspaceWindow(viewModel) { Owner = this };
        if (viewModel.InputPath.Length > 0)
        {
            // A dropped path: the drag came from another window, Explorer say, which still has the focus.
            Activate();
        }

        dialog.ShowDialog();
        return Task.CompletedTask;
    }

    /// <summary>Mouse "back" button (XButton1) returns to the Yard, as the spec asks.</summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1 && _shell.ShowsProject)
        {
            _shell.BackToYard();
            e.Handled = true;
        }

        base.OnPreviewMouseDown(e);
    }

    /// <summary>Escape goes back from the project view (#516), unless something in it, or in Raven's panel, has a use for the key.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && _shell.Mode == ShellMode.Project && !RavenPanel.IsKeyboardFocusWithin)
        {
            _shell.BackToYard();
            e.Handled = true;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwnd = hwnd;
        _shell.Window = this; // Raven minimizes and maximizes it by voice (#117), once it is a window
        HwndSource.FromHwnd(hwnd)?.AddHook(TimeZoneRefresh.WndProc);
        HwndSource.FromHwnd(hwnd)?.AddHook(StayUnderHostedWindow);
        _hotkeys.Attach(hwnd, _shell);
        foreach (var binding in _hotkeys.FailedBindings)
        {
            if (HotkeyService.RavenFailureNote(binding) is { } note)
            {
                _shell.Raven.Note(note);
            }
        }

        _tray.Attach(this, _shell);
        _locationWatcher = new WindowLocationWatcher(_watcherLogger);
        _locationWatcher.Moved += movedHwnd => _host.SnapBack(movedHwnd);
        _locationWatcher.MoveSizeStarted += draggedHwnd => _host.RefuseMoveSize(draggedHwnd);
        _locationWatcher.Destroyed += destroyedHwnd => _host.WindowDestroyed(destroyedHwnd);
        _locationWatcher.Appeared += newHwnd => _host.WindowAppeared(newHwnd);
        _backButtonHook = new MouseBackButtonHook(_host.IsShownInCab,
            () => Dispatcher.BeginInvoke(() => { if (_shell.Mode == ShellMode.Cab) { _shell.BackToYard(); } }), _watcherLogger);
        // Only while the Cab shows a window: the rest of the time the hook would hold every mouse event for nothing.
        _host.ShownInCabChanged += shownHwnd => _backButtonHook?.SetActive(shownHwnd != 0);
        _livenessTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(2), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => _host.PollLiveness(), Dispatcher);
        _livenessTimer.Start();
        Activated += OnActivated;
        // Raven does not remind of the project in front of the user (#538).
        Activated += (_, _) => _shell.Raven.IsWindowActive = true;
        Deactivated += (_, _) => _shell.Raven.IsWindowActive = false;
        // The content's width, not the window's: what folds on a narrow window is reckoned from the room inside it (#162).
        if (Content is FrameworkElement content)
        {
            content.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged)
                {
                    _shell.SetWidth(e.NewSize.Width);
                }
            };

            // Laid out already, its first change is past.
            if (content.ActualWidth > 0)
            {
                _shell.SetWidth(content.ActualWidth);
            }
        }

        StateChanged += (_, _) =>
        {
            var minimized = WindowState == WindowState.Minimized;
            if (!minimized)
            {
                _restored = ((IShellWindow)this).State;
            }

            _shell.SetShellMinimized(minimized);
            if (minimized)
            {
                _handOverOwed = false;
            }
            else if (_minimized)
            {
                // Back up: the shell showed the Cab's VS Code without the foreground, which it gets once the restore, still
                // running here, is done (#462, ShellViewModel.SetShellMinimized).
                _handOverOwed = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, HandForegroundAfterRestore);
            }

            _minimized = minimized;
        };
    }

    /// <summary>
    /// An activation of the shell does not lift it over the VS Code window its Cab shows, while the two are the front
    /// windows (<see cref="ZOrder.KeepUnder"/>): VS Code vanished for a moment on every click on the shell (#82). From
    /// behind another app's window the shell does go over VS Code, and puts itself back under it as soon as the move is
    /// done, in the same message rather than a dispatcher pass later; that window is lowered under both
    /// (<see cref="ZOrder.TuckUnder"/>). Raising VS Code instead left it buried: Windows ignores that raise (#213).
    /// </summary>
    private nint StayUnderHostedWindow(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmWindowPosChanging)
        {
            _frontPair.Moving(lParam, hwnd, _host.ShownInCab);
        }
        else if (msg == WmWindowPosChanged && _frontPair.Moved(hwnd, _host.ShownInCab))
        {
            // Come forward from behind another window. An activation that follows hands VS Code the foreground or keeps it
            // (OnActivated) and says so again. None follows while the shell still counts as active on its own thread, as it
            // did the first time after a restore until #462, and without this look the shell stayed behind a window that
            // did not give way (#460).
            SettleUnderHostedWindow(keepsForeground: true);
        }

        return 0;
    }

    /// <summary>
    /// Activating the shell from behind other windows raises it above the docked VS Code window; put VS Code back on top
    /// while in Cab mode. Activated by the keyboard (Alt+Tab, the tray), VS Code takes the foreground too. A click that
    /// activated the shell must keep the foreground until it is released: VS Code, given the foreground while the button
    /// was still down, took the mouse from the shell's button, which then never clicked (← Yard did nothing while VS Code
    /// had the focus). So the shell goes back under VS Code at once and keeps the foreground (VS Code itself cannot be
    /// raised over it then, #213), and sees that the two end at the front although a window over them does not give way
    /// (#460, <see cref="SettleUnderHostedWindow"/>). A click on the shell's content keeps the foreground in the shell:
    /// the Raven panel's controls need the keyboard, and a list opened by the click would close again as the shell lost
    /// it (#82). A click on the title bar, a drag of it included, hands it to VS Code on the release, unless the click
    /// left the Cab.
    /// </summary>
    private void OnActivated(object? sender, EventArgs e)
    {
        if (!WindowActivation.AnyMouseButtonDown())
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, HandForegroundToHostedWindow);
            return;
        }

        var onContent = ZOrder.CursorInClientArea(_hwnd);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (ZOrder.IsFrontPair(_host.ShownInCab, _hwnd))
            {
                return;
            }

            // A Cab whose VS Code is not shown yet shows it first, without the foreground; that raise leaves it under the shell.
            if (_host.ShownInCab == 0)
            {
                _shell.RaiseHostedWindow(focus: false);
            }

            if (_host.ShownInCab is var shown and not 0)
            {
                _frontPair.TuckUnder(_hwnd, shown);
                SettleUnderHostedWindow(keepsForeground: true);
            }
        });
        if (onContent)
        {
            return;
        }

        HandForegroundOnRelease();
    }

    /// <summary>
    /// The hand-over a restore owes, unless the activation that came with the restore has made it already (from the
    /// taskbar, by a hotkey): a second one could take the keyboard from a click on the shell's content that came in
    /// between. Brought back under a held button, by a drag that hovers over the taskbar button, on the release: as after
    /// a click (<see cref="OnActivated"/>).
    /// </summary>
    private void HandForegroundAfterRestore()
    {
        if (!_handOverOwed)
        {
            return;
        }

        if (WindowActivation.AnyMouseButtonDown())
        {
            HandForegroundOnRelease();
        }
        else
        {
            HandForegroundToHostedWindow();
        }
    }

    /// <summary>Gives the Cab's VS Code the foreground once no mouse button is held any more.</summary>
    private void HandForegroundOnRelease()
    {
        if (_closed)
        {
            return; // queued before the window closed: its timer was stopped for good
        }

        if (_focusOnRelease is null)
        {
            _focusOnRelease = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(30),
            };
            _focusOnRelease.Tick += FocusOnRelease;
        }

        _focusOnRelease.Start();
    }

    /// <summary>Background priority: the release's own click, queued as input, has run by the time this does.</summary>
    private void FocusOnRelease(object? sender, EventArgs e)
    {
        if (WindowActivation.AnyMouseButtonDown())
        {
            return;
        }

        _focusOnRelease!.Stop();
        HandForegroundToHostedWindow();
    }

    /// <summary>Gives the Cab's VS Code the foreground and sees that the shell ends right under it.</summary>
    private void HandForegroundToHostedWindow()
    {
        if (_closed)
        {
            return; // queued before the window closed: its VS Code windows were given back to the desktop
        }

        _handOverOwed = false;
        _shell.RaiseHostedWindow();
        SettleUnderHostedWindow(keepsForeground: false);
    }

    /// <summary>
    /// Sees that the shell, come forward, ends right under the Cab's VS Code with the two at the front. From behind another
    /// program's window the shell went under a VS Code that was still under that window, and a window whose program is busy
    /// does not go below when asked: VS Code then came to the front alone, and the shell only at a second click on its
    /// taskbar button; after a click on the shell neither came (#460, <see cref="FrontPairKeeper.Settle"/>). VS Code
    /// takes the foreground on its own thread, and the window in front gets a moment to give way, so the shell looks again
    /// every 30 ms until the two stand together, for two seconds at most.
    /// </summary>
    /// <param name="keepsForeground">Whether the shell keeps the foreground: a click on it; false once VS Code was given it.</param>
    private void SettleUnderHostedWindow(bool keepsForeground)
    {
        if (_closed)
        {
            return; // queued before the window closed: its timer was stopped for good
        }

        _frontPair.CameForward(keepsForeground);
        if (!_frontPair.Settle(_hwnd, _host.ShownInCab, ((IShellWindow)this).Dialog))
        {
            _settleUnderHosted?.Stop();
            return;
        }

        if (_settleUnderHosted is null)
        {
            _settleUnderHosted = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(30),
            };
            _settleUnderHosted.Tick += (_, _) =>
            {
                if (!_frontPair.Settle(_hwnd, _host.ShownInCab, ((IShellWindow)this).Dialog))
                {
                    _settleUnderHosted.Stop();
                }
            };
        }

        _settleUnderHosted.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _livenessTimer?.Stop();
        _closed = true;
        _focusOnRelease?.Stop();
        _settleUnderHosted?.Stop();
        _locationWatcher?.Dispose();
        _backButtonHook?.Dispose();
        _hotkeys.Detach();
        _tray.Detach();
        // DWM cloaking outlives this process: give every hosted VS Code window back to the desktop.
        _host.ReleaseAll();
        base.OnClosed(e);
    }
}
