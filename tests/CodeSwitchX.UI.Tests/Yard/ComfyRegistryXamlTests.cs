using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using CodeSwitchX.Core.ComfyRegistry;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#481: the registry row's markup, taken out of YardView.xaml.</summary>
public class ComfyRegistryXamlTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private sealed record Section(IReadOnlyList<int> StableRows, IReadOnlyList<int> RegistryRows);

    /// <summary>One element of YardView.xaml, as a resource beside the application's own.</summary>
    internal static object FromYardView(Func<XElement, bool> which) => FromView("YardView.xaml", which);

    /// <param name="change">What of the element is left out for the test.</param>
    internal static object FromView(string file, Func<XElement, bool> which, Action<XElement>? change = null)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "CodeSwitchX.UI", "Yard", file)))
        {
            dir = dir.Parent;
        }

        var view = XDocument.Load(Path.Combine(dir.ShouldNotBeNull().FullName, "src", "CodeSwitchX.UI", "Yard", file)).Root!;
        var element = new XElement(view.Descendants().Single(which));
        change?.Invoke(element);
        element.SetAttributeValue(X + "Key", "Tested");
        var resources = GitPillsXamlTests.AppResourcesXaml();
        foreach (var declaration in view.Attributes().Where(a => a.IsNamespaceDeclaration && resources.Attribute(a.Name) is null))
        {
            resources.Add(new XAttribute(declaration));
        }

        resources.Add(element);
        return ((ResourceDictionary)Markup.Parse(GitPillsXamlTests.AssemblyQualified(resources.ToString())))["Tested"];
    }

    private static ContentPresenter Render(ComfyRegistryRow row)
    {
        var template = (DataTemplate)FromYardView(e => e.Name == Wpf + "DataTemplate" && (string?)e.Attribute("DataType") == "{x:Type yard:ComfyRegistryRow}");
        var presenter = new ContentPresenter { Content = row, ContentTemplate = template, Width = 300 };
        presenter.Measure(new Size(300, 100));
        presenter.Arrange(new Rect(0, 0, 300, 100));
        presenter.UpdateLayout();
        return presenter;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            foreach (var found in (child is T match ? [match] : Enumerable.Empty<T>()).Concat(Descendants<T>(child)))
            {
                yield return found;
            }
        }
    }

    [Theory]
    [InlineData(ComfyReview.Accepted, "#FF22C55E")]
    [InlineData(ComfyReview.Rejected, "#FFF87171")]
    [InlineData(ComfyReview.Pending, null)]
    [InlineData(ComfyReview.Other, null)]
    public Task The_pill_has_the_colour_of_the_newest_result(ComfyReview review, string? colour) => StaThread.RunAsync(() =>
    {
        var row = Render(new ComfyRegistryRow("acme-pack", "Registry", "1.14.0", review, "1.17.0 word", "the results"));

        var pill = Descendants<Button>(row).Single();
        var text = Descendants<TextBlock>(pill).Single();
        text.Text.ShouldBe("1.17.0 word");
        AutomationProperties.GetName(pill).ShouldBe("1.17.0 word. Open acme-pack on the Comfy registry");
        if (colour is not null)
        {
            ((SolidColorBrush)text.Foreground).Color.ToString().ShouldBe(colour);
        }
        else
        {
            ((SolidColorBrush)Descendants<Border>(pill).Single().Background).Color.ToString().ShouldBe("#14FFFFFF");
        }
    });

    [Fact]
    public Task The_row_shows_the_version_and_the_results_on_hover() => StaThread.RunAsync(() =>
    {
        var row = Render(new ComfyRegistryRow("acme-pack", "Registry", "1.14.0", ComfyReview.Pending, "1.17.0 pending", "the results"));

        Descendants<TextBlock>(row).Select(t => t.Text).ShouldBe(["1.17.0 pending", "1.14.0", "Registry"], ignoreOrder: true);
        Descendants<DockPanel>(row).First().ToolTip.ShouldBe("the results");
    });

    private sealed class Tile
    {
        public System.Windows.Input.ICommand OpenRegistryCommand { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand<ComfyRegistryRow>(_ => { });
    }

    [Fact]
    public Task The_pill_is_bound_to_the_tiles_command() => StaThread.RunAsync(() =>
    {
        var tile = new Tile();
        var row = new ComfyRegistryRow("acme-pack", "Registry", "1.14.0", ComfyReview.Pending, "1.17.0 pending", "the results");
        var template = (DataTemplate)FromYardView(e => e.Name == Wpf + "DataTemplate" && (string?)e.Attribute("DataType") == "{x:Type yard:ComfyRegistryRow}");
        // a template of its own: an ItemsControl has none without the application's theme
        var list = new ItemsControl { DataContext = tile, ItemsSource = new[] { row }, ItemTemplate = template, Template = new ControlTemplate(typeof(ItemsControl)) { VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter)) } };
        list.Measure(new Size(300, 100));
        list.Arrange(new Rect(0, 0, 300, 100));
        list.UpdateLayout();

        var pill = Descendants<Button>(list).Single();

        pill.Command.ShouldBeSameAs(tile.OpenRegistryCommand);
        pill.CommandParameter.ShouldBe(row);
    });

    [Theory]
    [InlineData(0, 0, Visibility.Collapsed)]
    [InlineData(1, 0, Visibility.Visible)]
    [InlineData(0, 1, Visibility.Visible)]
    public Task The_section_shows_with_either_kind_of_row(int stable, int registry, Visibility expected) => StaThread.RunAsync(() =>
    {
        var style = (Style)FromYardView(e => e.Name == Wpf + "Style" && e.Descendants(Wpf + "Condition").Any(c => (string?)c.Attribute("Binding") == "{Binding RegistryRows.Count}"));
        var panel = new StackPanel { Style = style, DataContext = new Section(new int[stable], new int[registry]) };
        // A style's trigger takes its bindings' values when the dispatcher gets to them.
        panel.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);

        panel.Visibility.ShouldBe(expected);
    });
}
