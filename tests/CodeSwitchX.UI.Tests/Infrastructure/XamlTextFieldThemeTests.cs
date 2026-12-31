using System.Xml.Linq;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Infrastructure;

/// <summary>
/// #540: a text field with a style of its own that is neither based on another nor brings a template loses the dark theme,
/// and stands white on the page. The field of the phone's address did.
/// </summary>
public sealed class XamlTextFieldThemeTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void No_text_field_has_a_style_that_drops_the_dark_theme()
    {
        var ui = XamlResourceOrderTests.SourceOfUi();
        var views = Directory.EnumerateFiles(ui, "*.xaml", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(ui, f).Split(Path.DirectorySeparatorChar) is not ["bin" or "obj", ..])
            .ToList();
        views.ShouldNotBeEmpty();

        var white = views.SelectMany(view => White(File.ReadAllText(view)).Select(style => $"{Path.GetFileName(view)}: {style}")).ToList();

        white.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<Style x:Key=\"Field\" TargetType=\"TextBox\"><Setter Property=\"FontSize\" Value=\"14\" /></Style>", "Field")]
    [InlineData("<Style TargetType=\"{x:Type TextBox}\"><Setter Property=\"FontSize\" Value=\"14\" /></Style>", "(no key)")]
    [InlineData("<Style x:Key=\"Field\" TargetType=\"TextBox\" BasedOn=\"{StaticResource Words}\" />", null)]
    [InlineData("<Style x:Key=\"Field\" TargetType=\"TextBox\"><Setter Property=\"Template\" Value=\"{x:Null}\" /></Style>", null)]
    [InlineData("<Style x:Key=\"Dim\" TargetType=\"TextBlock\"><Setter Property=\"FontSize\" Value=\"14\" /></Style>", null)]
    public void A_style_without_a_base_and_a_template_is_found(string style, string? found)
    {
        var white = White($"<Grid xmlns=\"{Wpf}\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">{style}</Grid>");

        white.ShouldBe(found is null ? [] : [found]);
    }

    private static List<string> White(string xaml) =>
        [.. XDocument.Parse(xaml).Descendants(Wpf + "Style")
            .Where(s => (string?)s.Attribute("TargetType") is "TextBox" or "TextBoxBase" or "{x:Type TextBox}" or "{x:Type TextBoxBase}")
            .Where(s => s.Attribute("BasedOn") is null && !s.Elements(Wpf + "Setter").Any(e => (string?)e.Attribute("Property") == "Template"))
            .Select(s => (string?)s.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) ?? "(no key)")];
}
