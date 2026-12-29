using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// A conversation that scrolls (#516): it follows its end while the user is there, and otherwise what they read stays where it is, whatever
/// comes above or below. Only the items in view are built, so the height of the others is a guess of WPF's that changes as they are met:
/// a place is kept by its item, never by its distance from the top.
/// </summary>
public partial class ChatView : UserControl
{
    /// <summary>Older items are fetched this far before the user reaches the first.</summary>
    private const double Ahead = 900;

    /// <summary>How often a place is set again: what is laid out on the way to it changes what WPF guessed.</summary>
    private const int MostTries = 8;

    private readonly WpfTextClipboard _clipboard = new();
    private ChatViewModel? _chat;
    private bool _follows = true;
    private bool _placing;
    private bool _keeping;

    public ChatView()
    {
        InitializeComponent();
        List.ApplyTemplate();
        Scroller = (ScrollViewer)List.Template.FindName("Scroller", List);
        Scroller.ScrollChanged += OnScrolled;
        // What the user does says that they leave the end: scrolled up, the distance from the top may well grow, as taller items come than WPF guessed.
        Scroller.AddHandler(MouseWheelEvent, new MouseWheelEventHandler((_, e) => GoesUp(e.Delta > 0)), handledEventsToo: true);
        Scroller.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler(OnBar), handledEventsToo: true);
        Scroller.PreviewKeyDown += (_, e) => GoesUp((e.KeyboardDevice.Modifiers, e.Key) is (ModifierKeys.None, Key.Up or Key.PageUp) or (ModifierKeys.Control, Key.Home));
        List.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnClick), handledEventsToo: true);
        CommandBindings.Add(new CommandBinding(MarkdownDocument.CopyCode, (_, e) => _clipboard.TrySetText((string)e.Parameter)));
        DataContextChanged += (_, e) => Show(e.NewValue as ChatViewModel);
    }

    internal ScrollViewer Scroller { get; }

    /// <summary>Off, nothing older is fetched as the user nears the top; for tests.</summary>
    internal bool LoadsOlder { get; set; } = true;

    private bool IsAtEnd => Scroller.VerticalOffset >= Scroller.ScrollableHeight - 2;

    /// <summary>At the top there is no way up: a chat that fits the view is at its end whatever is pressed.</summary>
    private void GoesUp(bool up) => _follows &= !up || Scroller.VerticalOffset <= 0;

    private void OnBar(object sender, ScrollEventArgs e)
    {
        switch (e.ScrollEventType)
        {
            case ScrollEventType.EndScroll:
                _follows = IsAtEnd; // let go of: where it was drawn to counts
                break;
            case ScrollEventType.SmallIncrement or ScrollEventType.LargeIncrement or ScrollEventType.Last:
                break;
            default:
                GoesUp(true);
                break;
        }
    }

    /// <summary>
    /// The user opens or closes an item: they read that one now, so it stays where it is, though they stood at the end. Closed from its foot, far below its
    /// beginning, it goes to the top of the view, else they would be left somewhere behind it.
    /// </summary>
    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not ButtonBase { DataContext: ChatItemViewModel item } button || button.Command != item.ToggleCommand
            || List.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement shown)
        {
            return;
        }

        var top = item.IsExpanded ? Math.Max(0, TopOf(shown)) : TopOf(shown);
        _follows = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Keep(item, top)); // the command runs after the click
    }

    private void Show(ChatViewModel? chat)
    {
        if (_chat is not null)
        {
            _chat.Items.CollectionChanged -= OnItemsChanged;
            _chat.PropertyChanged -= OnChatChanged;
            _chat.EndWanted -= GoToEnd;
        }

        _chat = chat;
        if (_chat is not null)
        {
            _chat.Items.CollectionChanged += OnItemsChanged;
            _chat.PropertyChanged += OnChatChanged;
            _chat.EndWanted += GoToEnd;
        }

        NewMessages.Visibility = Visibility.Collapsed;
        GoToEnd();
        GoToPointed();
    }

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatViewModel.Pointed))
        {
            GoToPointed();
        }
    }

    /// <summary>
    /// Brings the item Raven points at to the middle, one taller than the view with its beginning at the top (#517). It stays there: the user looks at it now, so
    /// the end is not followed until they go to it, though the item may be near it.
    /// </summary>
    private void GoToPointed()
    {
        if (_chat?.Pointed is not { } item)
        {
            return;
        }

        _follows = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Place(item, shown => Math.Max(0, (Scroller.ViewportHeight - shown.ActualHeight) / 2)));
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_follows)
        {
            GoToEnd();
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == _chat!.Items.Count - 1)
        {
            NewMessages.Visibility = Visibility.Visible;
        }
        else if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            GoToEnd(); // the file was written anew: the place may be gone
        }
        else if (!_keeping && FirstInView() is var (item, top))
        {
            // Before the layout knows of the change, and set again right after all of it: nothing is drawn in between.
            _keeping = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                _keeping = false;
                Keep(item, top);
            });
        }
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != Scroller || _placing)
        {
            return;
        }

        var atEnd = FollowsAtEnd();
        // A view that grew, as a prompt's card went, is moved up by WPF and by nobody else.
        if (!atEnd && e is { VerticalChange: < 0, ViewportHeightChange: 0 })
        {
            _follows = false;
        }
        else if (!atEnd && _follows)
        {
            GoToEnd(); // it grew, or turned out taller than WPF guessed
        }

        if (LoadsOlder && _chat is { HasOlder: true } chat && Scroller.VerticalOffset < Ahead)
        {
            _ = chat.LoadOlderAsync();
        }
    }

    /// <summary>At the end the user has seen all there is, and follows it from there.</summary>
    private bool FollowsAtEnd()
    {
        if (!IsAtEnd)
        {
            return false;
        }

        _follows = true;
        NewMessages.Visibility = Visibility.Collapsed;
        return true;
    }

    /// <summary>Goes to the end, and stays there as the chat writes on.</summary>
    private void GoToEnd()
    {
        _follows = true;
        if (_placing)
        {
            return;
        }

        _placing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            try
            {
                for (var i = 0; i < MostTries; i++)
                {
                    Scroller.ScrollToEnd();
                    UpdateLayout();
                    if (IsAtEnd)
                    {
                        break;
                    }
                }
            }
            finally
            {
                _placing = false;
            }

            if (_follows)
            {
                FollowsAtEnd(); // no scrolling need come after it that would say so
            }

            if (LoadsOlder && _chat is { HasOlder: true } chat && Scroller.VerticalOffset < Ahead)
            {
                _ = chat.LoadOlderAsync(); // the page does not fill the view
            }
        });
    }

    /// <summary>Puts the item back to where it stood.</summary>
    private void Keep(ChatItemViewModel item, double top)
    {
        Place(item, _ => top);
        FollowsAtEnd(); // what was closed may have left them there
    }

    /// <summary>Scrolls until the item stands as far from the view's top as <paramref name="top"/> says once it is built.</summary>
    private void Place(ChatItemViewModel item, Func<FrameworkElement, double> top)
    {
        if (_chat is null || _chat.Items.IndexOf(item) is not (>= 0 and var index))
        {
            return;
        }

        _placing = true;
        try
        {
            for (var i = 0; i < MostTries; i++)
            {
                UpdateLayout();
                if (List.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement shown && shown.IsDescendantOf(Scroller))
                {
                    var off = TopOf(shown) - top(shown);
                    if (Math.Abs(off) < 0.5)
                    {
                        break;
                    }

                    Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + off);
                }
                else
                {
                    Panel?.BringIndexIntoViewPublic(index);
                }
            }
        }
        finally
        {
            _placing = false;
        }
    }

    private VirtualizingPanel? Panel => FirstChild(Scroller, o => o as VirtualizingPanel);

    private (ChatItemViewModel Item, double Top)? FirstInView()
    {
        if (Panel is not { } panel)
        {
            return null;
        }

        // The panel's children are the few that are built, some of them just outside the view or kept for another item.
        var first = InternalChildren(panel).Where(c => c.IsVisible && List.ItemContainerGenerator.ItemFromContainer(c) is ChatItemViewModel)
            .Select(c => (Shown: c, Top: TopOf(c))).Where(c => c.Top + c.Shown.ActualHeight > 0).OrderBy(c => c.Top).FirstOrDefault();
        return first.Shown is null ? null : ((ChatItemViewModel)List.ItemContainerGenerator.ItemFromContainer(first.Shown), first.Top);
    }

    private double TopOf(FrameworkElement shown) => shown.TransformToAncestor(Scroller).Transform(default).Y;

    private static IEnumerable<FrameworkElement> InternalChildren(Panel panel) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(panel)).Select(i => VisualTreeHelper.GetChild(panel, i)).OfType<FrameworkElement>();

    private static T? FirstChild<T>(DependencyObject under, Func<DependencyObject, T?> find)
        where T : class
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = VisualTreeHelper.GetChild(under, i);
            if ((find(child) ?? FirstChild(child, find)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void OnNewMessages(object sender, RoutedEventArgs e) => GoToEnd();

    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        ShellStart.TryStart(new ProcessStartInfo(e.Uri.AbsoluteUri)); // a web address: MarkdownDocument makes no other link
    }
}
