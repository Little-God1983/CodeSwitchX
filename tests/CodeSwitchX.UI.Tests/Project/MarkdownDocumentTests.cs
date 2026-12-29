using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>Claude's Markdown as WPF's own text (#516).</summary>
public sealed class MarkdownDocumentTests
{
    private static Task On(string markdown, Action<List<Block>> check) => StaThread.RunAsync(() => check([.. MarkdownDocument.Of(markdown).Blocks]));

    private static string TextOf(TextElement element) => new TextRange(element.ContentStart, element.ContentEnd).Text.Trim();

    private static List<Inline> InlinesOf(Block block) => [.. block.ShouldBeOfType<Paragraph>().Inlines];

    [Fact]
    public Task Paragraphs_keep_their_words_and_a_line_break_within_one_is_a_space() => On("One\ntwo.\n\nThree.", blocks =>
        blocks.Select(TextOf).ShouldBe(["One two.", "Three."]));

    /// <summary>#530: a document has a font of its own by default, a serif one, and a plan's card showed it.</summary>
    [Fact]
    public Task It_is_written_in_the_font_around_it() => StaThread.RunAsync(() =>
    {
        var document = MarkdownDocument.Of("One.");
        using var window = KeyboardFocusCollection.NewWindow(new FlowDocumentScrollViewer { FontFamily = new("Segoe UI"), Document = document });

        document.FontFamily.Source.ShouldBe("Segoe UI");
    });

    [Fact]
    public Task A_heading_is_larger_and_bold() => On("## Result\n\ntext", blocks =>
    {
        var heading = blocks[0].ShouldBeOfType<Paragraph>();
        TextOf(heading).ShouldBe("Result");
        heading.FontWeight.ShouldBe(FontWeights.SemiBold);
        heading.FontSize.ShouldBeGreaterThan(blocks[1].FontSize);
    });

    [Fact]
    public Task Lists_are_lists_with_their_numbers_and_the_lists_within() => On("3. three\n4. four\n   - within", blocks =>
    {
        var list = blocks.ShouldHaveSingleItem().ShouldBeOfType<List>();
        list.MarkerStyle.ShouldBe(TextMarkerStyle.Decimal);
        list.StartIndex.ShouldBe(3);
        list.ListItems.Count.ShouldBe(2);
        list.ListItems.LastListItem.Blocks.OfType<List>().ShouldHaveSingleItem().MarkerStyle.ShouldBe(TextMarkerStyle.Disc);
    });

    [Fact]
    public Task A_table_has_its_rows_and_cells() => On("| A | B |\n|---|--:|\n| 1 | 2 |", blocks =>
    {
        var table = blocks.ShouldHaveSingleItem().ShouldBeOfType<Table>();
        table.Columns.Count.ShouldBe(2);
        var rows = table.RowGroups.SelectMany(g => g.Rows).ToList();
        rows.Select(r => string.Join('/', r.Cells.Select(TextOf))).ShouldBe(["A/B", "1/2"]);
        rows[0].FontWeight.ShouldBe(FontWeights.SemiBold);
        rows[1].Cells[1].TextAlignment.ShouldBe(TextAlignment.Right);
    });

    [Fact]
    public Task A_table_wider_than_twelve_columns_is_shown_as_code()
    {
        var row = "|" + string.Concat(Enumerable.Repeat(" x |", 13));
        return On(row + "\n|" + string.Concat(Enumerable.Repeat("---|", 13)) + "\n" + row, blocks =>
        {
            blocks.ShouldHaveSingleItem().ShouldBeOfType<Section>();
            TextOf(blocks[0]).ShouldContain("| x | x |");
        });
    }

    [Fact]
    public Task Code_is_monospaced_and_can_be_copied() => On("```csharp\nvar a = 1;\n\n  a++;\n```", blocks =>
    {
        var code = blocks.ShouldHaveSingleItem().ShouldBeOfType<Section>();
        code.FontFamily.Source.ShouldContain("Consolas");
        TextOf(code).ShouldContain("  a++;");
        var copy = code.Blocks.OfType<BlockUIContainer>().Select(b => b.Child).OfType<FrameworkElement>().SelectMany(ButtonsIn).ShouldHaveSingleItem();
        copy.Command.ShouldBe(MarkdownDocument.CopyCode);
        copy.CommandParameter.ShouldBe("var a = 1;\n\n  a++;");
    });

    private static IEnumerable<Button> ButtonsIn(FrameworkElement element) => element is Button button
        ? [button]
        : LogicalTreeHelper.GetChildren(element).OfType<FrameworkElement>().SelectMany(ButtonsIn);

    [Fact]
    public Task A_quote_stands_apart() => On("> said", blocks =>
    {
        var quote = blocks.ShouldHaveSingleItem().ShouldBeOfType<Section>();
        TextOf(quote).ShouldBe("said");
        quote.BorderThickness.Left.ShouldBeGreaterThan(0);
    });

    [Fact]
    public Task Bold_italic_and_code_within_a_line() => On("a **b** *c* `d <e>`", blocks =>
    {
        var inlines = InlinesOf(blocks[0]);
        TextOf(inlines.OfType<Span>().Single(s => s.FontWeight == FontWeights.SemiBold)).ShouldBe("b");
        TextOf(inlines.OfType<Span>().Single(s => s.FontStyle == FontStyles.Italic)).ShouldBe("c");
        inlines.OfType<Run>().Single(r => r.FontFamily.Source.Contains("Consolas")).Text.ShouldBe("d <e>");
    });

    [Theory]
    [InlineData("[docs](https://example.com/a)")]
    [InlineData("see https://example.com/a")]
    [InlineData("<https://example.com/a>")]
    public Task A_web_link_can_be_opened(string markdown) => On(markdown, blocks =>
        InlinesOf(blocks[0]).OfType<Hyperlink>().ShouldHaveSingleItem().NavigateUri.AbsoluteUri.ShouldBe("https://example.com/a"));

    [Theory]
    [InlineData("[Lamp.cs](src/Lamp.cs#L4)", "Lamp.cs")]
    [InlineData("[run](file:///C:/Windows/System32/calc.exe)", "run")]
    [InlineData("[run](ms-settings:display)", "run")]
    [InlineData("[run](javascript:alert)", "run")]
    [InlineData("![a lamp](https://example.com/lamp.png)", "a lamp")]
    public Task A_link_that_is_no_web_address_is_text(string markdown, string text) => On(markdown, blocks =>
    {
        InlinesOf(blocks[0]).OfType<Hyperlink>().ShouldBeEmpty();
        TextOf(blocks[0]).ShouldBe(text);
    });

    [Fact]
    public Task Html_is_shown_as_text() => On("<b>x</b>\n\n<div>\ny\n</div>", blocks =>
        string.Join(' ', blocks.Select(TextOf)).ShouldBe("<b>x</b> <div> y </div>"));

    [Theory]
    [InlineData("")]
    [InlineData("---")]
    [InlineData("```\nnot closed")]
    [InlineData("- \n- [ ] open\n- [x] done")]
    [InlineData("| a |\n|---|")]
    public Task Anything_else_is_shown_without_a_fault(string markdown) => On(markdown, _ => { });

    /// <summary>Deeper than a person writes, and what a runaway answer may hold.</summary>
    [Fact]
    public Task Quotes_nested_a_thousand_deep_are_shown_as_text() => On(new string('>', 1000) + " x", blocks => blocks.ShouldNotBeEmpty());

    /// <summary>Each level is an element within the one before: some thousand of them end the app, as nothing can catch a full stack.</summary>
    [Theory]
    [InlineData("*a ", "a* ")]
    [InlineData("~~a ", "a~~ ")]
    [InlineData("![", "](x)")]
    public Task Styles_nested_a_thousand_deep_keep_their_words(string open, string close) => On(
        string.Concat(Enumerable.Repeat(open, 1000)) + "middle" + string.Concat(Enumerable.Repeat(close, 1000)), blocks =>
        {
            TextOf(blocks.ShouldHaveSingleItem()).ShouldContain("middle");
            DepthOf(InlinesOf(blocks[0])).ShouldBeLessThan(40);
        });

    private static int DepthOf(IEnumerable<Inline> inlines) => inlines.Select(i => i is Span span ? 1 + DepthOf(span.Inlines) : 1).DefaultIfEmpty().Max();

    [Fact]
    public Task Words_past_the_deepest_style_come_in_their_order() => On(
        string.Concat(Enumerable.Range(0, 60).Select(i => $"*{i} ")) + "m" + string.Concat(Enumerable.Range(0, 60).Select(i => $" {i}*")), blocks =>
            TextOf(blocks[0]).ShouldBe(string.Join(' ', [.. Enumerable.Range(0, 60).Select(i => $"{i}"), "m", .. Enumerable.Range(0, 60).Select(i => $"{i}")])));

    [Fact]
    public Task A_table_of_more_than_two_hundred_rows_is_shown_as_code() => On("| A |\n|---|\n" + string.Concat(Enumerable.Range(0, 201).Select(i => $"| {i} |\n")), blocks =>
        blocks.ShouldHaveSingleItem().ShouldBeOfType<Section>());

    /// <summary>WPF takes no link within a link, and an answer it refuses would be an empty gap.</summary>
    [Theory]
    [InlineData("[see <https://a.com> now](https://b.com)")]
    [InlineData("[see ![pic <https://a.com>](https://c.com/i.png) now](https://b.com)")]
    [InlineData("[see ![pic [https://a.com](https://a.com)](https://c.com/i.png) now](https://b.com)")]
    public Task A_link_within_a_link_is_only_its_words(string markdown) => On(markdown, blocks =>
    {
        var link = InlinesOf(blocks.ShouldHaveSingleItem()).ShouldHaveSingleItem().ShouldBeOfType<Hyperlink>();
        link.NavigateUri.Host.ShouldBe("b.com");
        TextOf(link).ShouldStartWith("see");
        TextOf(link).ShouldContain("https://a.com");
        TextOf(link).ShouldEndWith("now");
    });
}
