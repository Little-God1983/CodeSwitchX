using System.Xml.Linq;
using CodeSwitchX.UI.Tests.Infrastructure;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Settings;

/// <summary>
/// #540: a list that shows all of its rows on a page that scrolls has no scroller of its own. That one takes the mouse wheel and scrolls nothing: the settings stood still while the
/// pointer was over Raven's voices.
/// </summary>
public sealed class SettingsListsXamlTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XName Key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");

    [Theory]
    [InlineData("PlainList")]
    [InlineData("Segmented")]
    public void A_list_on_a_settings_page_leaves_the_wheel_to_the_page(string style)
    {
        var view = XDocument.Load(Path.Combine(XamlResourceOrderTests.SourceOfUi(), "Settings", "SettingsView.xaml"));

        var template = view.Descendants(Wpf + "Style").Single(s => (string?)s.Attribute(Key) == style)
            .Elements(Wpf + "Setter").SingleOrDefault(s => (string?)s.Attribute("Property") == "Template");

        template.ShouldNotBeNull().Descendants(Wpf + "ItemsPresenter").ShouldHaveSingleItem();
        template.Descendants(Wpf + "ScrollViewer").ShouldBeEmpty();
    }
}
