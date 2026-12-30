using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Tests.Infrastructure;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#537: many uneven rows, of which only those in view are made, and where the keyboard goes. Off the screen, never activated.</summary>
public sealed class ReportsViewRowsTests
{
    private readonly IDayReports _reports = Substitute.For<IDayReports>();

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static IEnumerable<T> Of<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var below in Of<T>(child))
            {
                yield return below;
            }
        }
    }

    private static List<DayReport> Uneven(int days)
    {
        var random = new Random(5);
        var first = new DateOnly(2026, 12, 29).AddDays(-days + 1);
        List<DayReport> all = [];
        for (var i = 0; i < days; i++)
        {
            all.Add(new DayReport(ReportSpan.Day, first.AddDays(i), [.. Enumerable.Range(0, random.Next(1, 8)).Select(p => new ReportPart("Harbor " + p,
                string.Join(' ', Enumerable.Repeat("The pages are online.", random.Next(1, 25))), p % 2 == 0 ? "" : "The banner stays.", ""))], 9, default));
        }

        return all;
    }

    private async Task WithAsync(int days, Action<ReportsViewModel, ReportsView, Window, List<DayReport>> what) => await StaThread.RunAsync(() =>
    {
        var all = Uneven(days);
        _reports.All.Returns(_ => [.. all]);
        var page = new ReportsViewModel(_reports, new ImmediateDispatcher());
        var view = new ReportsView { DataContext = page };
        view.Resources["IconButton"] = new Style(typeof(Button));
        view.Resources["CardButton"] = new Style(typeof(Button));
        var window = new Window { Content = view, Width = 340, Height = 600, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            Pump();
            what(page, view, window, all);
        }
        finally
        {
            window.Close();
        }
    });

    private static List<(ReportItem Item, double Top, double Bottom)> Cards(ReportsView view) =>
        [.. Of<Border>(view).Where(b => b.Name == "Card" && b.IsVisible && b.DataContext is ReportItem)
            .Select(b => ((ReportItem)b.DataContext, b.TranslatePoint(new Point(0, 0), view).Y, b.TranslatePoint(new Point(0, b.ActualHeight), view).Y)).OrderBy(c => c.Item2)];

    private static void InOrder(ReportsViewModel page, ReportsView view)
    {
        var cards = Cards(view).Where(c => c.Bottom > 0 && c.Top < 600).ToList(); // others are kept a while out of view
        cards.ShouldNotBeEmpty();
        for (var i = 1; i < cards.Count; i++)
        {
            page.Items.IndexOf(cards[i].Item).ShouldBe(page.Items.IndexOf(cards[i - 1].Item) + 1, string.Join(" ", cards.Select(c => $"{page.Items.IndexOf(c.Item)}:{c.Top:0}-{c.Bottom:0}")));
            (cards[i].Top - cards[i - 1].Bottom).ShouldBe(10, 0.6);
        }
    }

    [Fact]
    public Task Scrolled_through_and_asked_and_deleted_the_rows_stand_in_order() => WithAsync(300, (page, view, _, all) =>
    {
        var scroller = Of<ScrollViewer>(view).First();
        HashSet<ReportItem> seen = [];
        for (var i = 0; i < 2000 && scroller.VerticalOffset < scroller.ScrollableHeight - 0.5; i++)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 400);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            InOrder(page, view);
            seen.UnionWith(Cards(view).Where(c => c.Bottom > 0 && c.Top < 600).Select(c => c.Item));
            if (i % 10 == 3)
            {
                var item = Cards(view).First(c => c.Bottom > 0).Item;
                item.AskCommand.Execute(null);
                Pump();
                InOrder(page, view);
                if (i % 20 == 3)
                {
                    all.Remove(item.Report);
                    _reports.Changed += Raise.Event<Action>();
                    Pump();
                    InOrder(page, view);
                    seen.Remove(item);
                }
            }
        }

        page.Items.Except(seen).Count().ShouldBeLessThan(3);
        Cards(view)[^1].Item.ShouldBe(page.Items[^1]);
        scroller.ScrollToTop();
        Pump();
        InOrder(page, view);
        Cards(view).First(c => c.Bottom > 0).Item.ShouldBe(page.Items[0]);
    });

    [Fact]
    public Task Tab_goes_on_past_the_rows_in_view() => WithAsync(60, (page, view, window, _) =>
    {
        var delete = Of<Button>(view).First(b => b.Name == "Delete" && b.DataContext == page.Items[0]);
        FocusManager.SetFocusedElement(window, delete);
        UIElement at = delete;
        for (var i = 1; i < 40; i++)
        {
            at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Pump();
            at = (UIElement)FocusManager.GetFocusedElement(window);
            ((at as FrameworkElement)?.DataContext).ShouldBe(page.Items[i], $"step {i}");
        }
    });

    [Fact]
    public Task Once_a_day_is_deleted_the_keyboard_is_still_on_the_page() => WithAsync(20, (page, view, window, all) =>
    {
        var delete = Of<Button>(view).First(b => b.Name == "Delete" && b.DataContext == page.Items[1]);
        FocusManager.SetFocusedElement(window, delete);
        page.Items[1].AskCommand.Execute(null);
        Pump();
        all.Remove(page.Items[1].Report);
        _reports.Changed += Raise.Event<Action>();
        Pump();
        var at = FocusManager.GetFocusedElement(window) as FrameworkElement;
        (at is { IsVisible: true } && at.DataContext is ReportItem).ShouldBeTrue($"it is on {at?.ToString() ?? "nothing"} visible {at?.IsVisible}, of {at?.DataContext}");
    });
}
