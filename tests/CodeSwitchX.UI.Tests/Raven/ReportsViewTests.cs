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

/// <summary>#537: the page as it is laid out. Off the screen, never activated.</summary>
public sealed class ReportsViewTests
{
    private readonly IDayReports _reports = Substitute.For<IDayReports>();

    private static List<DayReport> Year(int days)
    {
        var first = new DateOnly(2026, 12, 29).AddDays(-days + 1);
        var words = string.Join(' ', Enumerable.Repeat("The pages about the upload are online and found from the front.", 3));
        List<DayReport> all = [];
        for (var i = 0; i < days; i++)
        {
            all.Add(new DayReport(ReportSpan.Day, first.AddDays(i), [.. Enumerable.Range(0, 5).Select(p => new ReportPart("Harbor " + p, words, words, words))], 9, default));
        }

        return all;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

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

    private (ReportsViewModel Page, ReportsView View) Shown(int days)
    {
        var all = Year(days);
        _reports.All.Returns(all);
        var page = new ReportsViewModel(_reports, new ImmediateDispatcher());
        var view = new ReportsView { DataContext = page };
        view.Resources["IconButton"] = new Style(typeof(Button));
        view.Resources["CardButton"] = new Style(typeof(Button));
        return (page, view);
    }

    /// <summary>A year of reports took seconds to open, and again with each one that came: only the rows in view are made.</summary>
    [Fact]
    public Task Only_the_rows_in_view_are_made() => StaThread.RunAsync(() =>
    {
        var (_, view) = Shown(250);

        view.Measure(new Size(340, 800));
        view.Arrange(new Rect(0, 0, 340, 800));
        view.UpdateLayout();

        Of<Border>(view).Count(b => b.Name == "Card").ShouldBeInRange(1, 20);
    });

    /// <summary>Tab to "Delete", Space: the question is asked below, and the keyboard stands on neither of its answers.</summary>
    [Fact]
    public Task The_keyboard_stays_in_the_row_that_asks() => StaThread.RunAsync(() =>
    {
        var (page, view) = Shown(3);
        var window = new Window { Content = view, Width = 340, Height = 600, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            Pump();
            var delete = Of<Button>(view).First(b => b.Name == "Delete" && ((ReportItem)b.DataContext) == page.Items[1]);
            FocusManager.SetFocusedElement(window, delete);
            FocusManager.GetFocusedElement(window).ShouldBe(delete);
            page.Items[1].AskCommand.Execute(null);
            Pump();
            var at = FocusManager.GetFocusedElement(window) as FrameworkElement;
            (at is Button { IsVisible: true } && at.DataContext == page.Items[1]).ShouldBeTrue($"it is on {at?.Name ?? "nothing"}, visible: {at?.IsVisible}");
            ((Button)at!).Content.ShouldBe("Keep"); // the one that does nothing

            page.Items[1].KeepCommand.Execute(null);
            Pump();
            FocusManager.GetFocusedElement(window).ShouldBe(delete);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>A report arrives while the keyboard is on a row's button.</summary>
    [Fact]
    public Task The_keyboard_stays_where_it_is_as_a_report_arrives() => StaThread.RunAsync(() =>
    {
        var (page, view) = Shown(3);
        var window = new Window { Content = view, Width = 340, Height = 600, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            Pump();
            var item = page.Items[1];
            var delete = Of<Button>(view).First(b => b.Name == "Delete" && b.DataContext == item);
            FocusManager.SetFocusedElement(window, delete);
            var all = _reports.All;
            _reports.All.Returns([.. all, new DayReport(ReportSpan.Day, new(2026, 12, 30), [new("Harbor", "The pages.", "", "")], 1, default)]);
            _reports.Changed += Raise.Event<Action>();
            Pump();

            delete.IsVisible.ShouldBeTrue("the button the keyboard was on is no longer on the page");
        }
        finally
        {
            window.Close();
        }
    });
}
