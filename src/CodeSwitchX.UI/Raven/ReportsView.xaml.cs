using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CodeSwitchX.UI.Raven;

public partial class ReportsView : UserControl
{
    /// <summary>The report one of whose buttons has the keyboard.</summary>
    private ReportItem? _on;

    public ReportsView()
    {
        InitializeComponent();
        DataContextChanged += OnPageChanged;
        AddHandler(GotFocusEvent, new RoutedEventHandler((_, e) => _on = (e.OriginalSource as FrameworkElement)?.DataContext as ReportItem));
        AddHandler(LostFocusEvent, new RoutedEventHandler((_, _) => _on = null));
    }

    private void OnPageChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ReportsViewModel old)
        {
            old.Items.CollectionChanged -= OnItemsChanged;
        }

        if (e.NewValue is ReportsViewModel page)
        {
            page.Items.CollectionChanged += OnItemsChanged;
        }
    }

    /// <summary>The bin gives way to "Delete" and "Keep", and the other way round: the keyboard goes from the one that is hidden to the one that takes its place.</summary>
    private void OnButtonShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is Button shown && FocusManager.GetFocusScope(shown) is { } scope
            && FocusManager.GetFocusedElement(scope) is Button before && before != shown && before.DataContext == shown.DataContext)
        {
            Focus(shown);
        }
    }

    /// <summary>The report the keyboard was on is gone: it goes to the one that takes its place, or else to the last.</summary>
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Remove || _on is not { } on || e.OldItems?.Contains(on) != true)
        {
            return;
        }

        var at = e.OldStartingIndex;
        _on = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => // once its row is made
        {
            if (_on is null && DataContext is ReportsViewModel { Items: { Count: > 0 } items }
                && Rows.ItemContainerGenerator.ContainerFromItem(items[Math.Min(at, items.Count - 1)]) is { } row && BinIn(row) is { } bin)
            {
                Focus(bin);
            }
        });
    }

    private static void Focus(Button button)
    {
        button.Focus();
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(button), button); // also while the window is not the active one
    }

    private static Button? BinIn(DependencyObject at)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
        {
            var child = VisualTreeHelper.GetChild(at, i);
            if ((child as Button is { Name: "Delete" } bin ? bin : BinIn(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
