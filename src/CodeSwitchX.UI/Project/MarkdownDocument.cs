using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = System.Windows.Documents.Block;
using Inline = System.Windows.Documents.Inline;
using MarkdownBlock = Markdig.Syntax.Block;
using MarkdownInline = Markdig.Syntax.Inlines.Inline;
using MarkdownTable = Markdig.Extensions.Tables.Table;
using MarkdownTableCell = Markdig.Extensions.Tables.TableCell;
using MarkdownTableRow = Markdig.Extensions.Tables.TableRow;
using TableColumnAlign = Markdig.Extensions.Tables.TableColumnAlign;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// Claude's Markdown as WPF's own text (#516), so that no web view is needed. What a chat wrote is nobody's command: HTML is text, no picture
/// is fetched, and only a web address becomes a link.
/// </summary>
internal static class MarkdownDocument
{
    /// <summary>Copies a block of code, its parameter.</summary>
    public static readonly RoutedCommand CopyCode = new(nameof(CopyCode), typeof(MarkdownDocument));

    /// <summary>A table wider than this is unreadable as one, and is shown as it was written.</summary>
    private const int MostColumns = 12;

    /// <summary>Quotes and lists nested deeper than this go on at the same depth: each takes width, until none is left.</summary>
    private const int MostDepth = 8;

    /// <summary>A table longer than this is shown as it was written: WPF lays all of it out at once, which takes seconds.</summary>
    private const int MostRows = 200;

    /// <summary>Styles within styles (bold in italic in a link) go no deeper than this. Each is an element in the one before, and a full stack ends the app.</summary>
    private const int MostStyles = 16;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UseAutoLinks().UseTaskLists().Build();

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private static readonly Brush CodeBack = Frozen(0x14, 0xFF);
    private static readonly Brush Line = Frozen(0x33, 0xFF);

    public static FlowDocument Of(string markdown)
    {
        // Its own style and the one the app's theme has for it would both give it a serif font.
        var document = new FlowDocument { OverridesDefaultStyle = true, Style = null, PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left };
        try
        {
            Add(Markdown.Parse(markdown, Pipeline), document.Blocks, markdown, 0);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Nested deeper than Markdig follows, or in a way WPF has no place for: its words are still worth reading.
            document.Blocks.Clear();
            document.Blocks.Add(new Paragraph(new Run(markdown)));
        }

        if (document.Blocks.LastBlock is { } last)
        {
            last.Margin = last.Margin with { Bottom = 0 };
        }

        return document;
    }

    private static void Add(ContainerBlock from, BlockCollection to, string source, int depth)
    {
        foreach (var block in from)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    to.Add(Words(heading.Inline, new Thickness(0, 8, 0, 6), FontWeights.SemiBold, heading.Level switch { 1 => 20, 2 => 17, 3 => 15, _ => 14 }));
                    break;
                case ParagraphBlock paragraph:
                    to.Add(Words(paragraph.Inline, new Thickness(0, 0, 0, 8)));
                    break;
                case ThematicBreakBlock:
                    to.Add(new Paragraph { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 8, 0, 8), FontSize = 1 });
                    break;
                case MarkdownTable table when table.Count <= MostRows && table.OfType<MarkdownTableRow>().Max(r => r.Count) <= MostColumns:
                    to.Add(TableOf(table, source, depth));
                    break;
                case MarkdownTable table:
                    to.Add(Code(source.Substring(table.Span.Start, table.Span.Length)));
                    break;
                case CodeBlock code:
                    to.Add(Code(code.Lines.ToString()));
                    break;
                case ListBlock or QuoteBlock when depth >= MostDepth:
                    foreach (var within in block is ListBlock ? ((ListBlock)block).OfType<ContainerBlock>() : [(ContainerBlock)block])
                    {
                        Add(within, to, source, depth);
                    }

                    break;
                case ListBlock list:
                    to.Add(ListOf(list, source, depth));
                    break;
                case QuoteBlock quote:
                    var section = new Section { BorderBrush = Line, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
                    Add(quote, section.Blocks, source, depth + 1);
                    to.Add(section);
                    break;
                case LinkReferenceDefinitionGroup:
                    break;
                case ContainerBlock container:
                    Add(container, to, source, depth);
                    break;
                case LeafBlock leaf:
                    to.Add(new Paragraph(new Run(leaf.Lines.ToString())) { Margin = new Thickness(0, 0, 0, 8) });
                    break;
            }
        }
    }

    private static Paragraph Words(ContainerInline? words, Thickness margin, FontWeight? weight = null, double? size = null)
    {
        var paragraph = new Paragraph { Margin = margin };
        if (weight is { } w)
        {
            paragraph.FontWeight = w;
        }

        if (size is { } s)
        {
            paragraph.FontSize = s;
        }

        AddWords(words, paragraph.Inlines, 0, inLink: false);
        return paragraph;
    }

    private static List ListOf(ListBlock from, string source, int depth)
    {
        var list = new List
        {
            MarkerStyle = from.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            StartIndex = int.TryParse(from.OrderedStart, out var start) && start > 0 ? start : 1,
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(26, 0, 0, 0),
        };
        foreach (var item in from.OfType<ListItemBlock>())
        {
            var shown = new ListItem();
            Add(item, shown.Blocks, source, depth + 1);
            foreach (var block in shown.Blocks)
            {
                block.Margin = block.Margin with { Bottom = from.IsLoose ? 8 : 3 };
            }

            if (shown.Blocks.Count == 0)
            {
                shown.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
            }

            list.ListItems.Add(shown);
        }

        return list;
    }

    /// <summary>Its columns share the width by how much stands in them, as WPF does not size a column to its words.</summary>
    private static Table TableOf(MarkdownTable from, string source, int depth)
    {
        var rows = from.OfType<MarkdownTableRow>().ToList();
        var table = new Table { CellSpacing = 0, BorderBrush = Line, BorderThickness = new Thickness(1, 1, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
        for (var i = 0; i < rows.Max(r => r.Count); i++)
        {
            var longest = rows.Max(r => i < r.Count ? r[i].Span.Length : 0);
            table.Columns.Add(new TableColumn { Width = new GridLength(Math.Clamp(longest, 6, 40), GridUnitType.Star) });
        }

        var group = new TableRowGroup();
        foreach (var row in rows)
        {
            var shown = new TableRow();
            if (row.IsHeader)
            {
                shown.FontWeight = FontWeights.SemiBold;
                shown.Background = CodeBack;
            }

            foreach (var (cell, i) in row.OfType<MarkdownTableCell>().Select((c, i) => (c, i)))
            {
                var words = new TableCell { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(7, 3, 7, 3) };
                Add(cell, words.Blocks, source, depth);
                foreach (var block in words.Blocks)
                {
                    block.Margin = new Thickness(0);
                }

                words.TextAlignment = i < from.ColumnDefinitions.Count ? from.ColumnDefinitions[i].Alignment switch
                {
                    TableColumnAlign.Right => TextAlignment.Right,
                    TableColumnAlign.Center => TextAlignment.Center,
                    _ => TextAlignment.Left,
                } : TextAlignment.Left;
                shown.Cells.Add(words);
            }

            group.Rows.Add(shown);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private static Section Code(string code)
    {
        code = code.ReplaceLineEndings("\n").TrimEnd('\n');
        var copy = new Button
        {
            Content = "Copy",
            Command = CopyCode,
            CommandParameter = code,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(8, 1, 8, 2),
            FontSize = 11,
            Cursor = Cursors.Hand,
            Focusable = false,
        };
        var words = new Paragraph { Margin = new Thickness(0) };
        AddLines(code, words.Inlines);
        return new Section(new BlockUIContainer(copy) { Margin = new Thickness(0) })
        {
            Blocks = { words },
            FontFamily = Mono,
            FontSize = 12,
            Background = CodeBack,
            Padding = new Thickness(10, 5, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
        };
    }

    private static void AddLines(string text, InlineCollection to)
    {
        var first = true;
        foreach (var line in text.Split('\n'))
        {
            if (!first)
            {
                to.Add(new LineBreak());
            }

            to.Add(new Run(line));
            first = false;
        }
    }

    private static void AddWords(ContainerInline? from, InlineCollection to, int depth, bool inLink)
    {
        if (from is null)
        {
            return;
        }

        // Too deep, only the words are taken: found without going into each level by a call.
        IEnumerable<MarkdownInline> inlines = depth < MostStyles ? from : from.Descendants<LeafInline>();
        foreach (var inline in inlines)
        {
            to.Add(WordsOf(inline, depth, inLink));
        }
    }

    /// <param name="inLink">WPF takes no link within a link: only its words come then.</param>
    private static Inline WordsOf(MarkdownInline inline, int depth, bool inLink) => inline switch
    {
        LiteralInline literal => new Run(literal.Content.ToString()),
        LineBreakInline { IsHard: true } => new LineBreak(),
        LineBreakInline => new Run(" "),
        CodeInline code => new Run(code.Content) { FontFamily = Mono, Background = CodeBack },
        TaskList task => new Run(task.Checked ? "☑" : "☐"),
        HtmlEntityInline entity => new Run(entity.Transcoded.ToString()),
        AutolinkInline { IsEmail: false } link when !inLink && WebAddress(link.Url) is { } address => Within(new Hyperlink { NavigateUri = address, ToolTip = link.Url }, new Run(link.Url)),
        AutolinkInline link => new Run(link.Url),
        LinkInline { IsImage: false } link when !inLink && WebAddress(link.Url) is { } address => Within(new Hyperlink { NavigateUri = address, ToolTip = link.Url }, link, depth, inLink: true),
        EmphasisInline { DelimiterChar: '~' } struck => Within(new Span { TextDecorations = TextDecorations.Strikethrough }, struck, depth, inLink),
        EmphasisInline { DelimiterCount: >= 2 } bold => Within(new Span { FontWeight = FontWeights.SemiBold }, bold, depth, inLink),
        EmphasisInline italic => Within(new Span { FontStyle = FontStyles.Italic }, italic, depth, inLink),
        ContainerInline container => Within(new Span(), container, depth, inLink),
        HtmlInline html => new Run(html.Tag),
        _ => new Run(inline.ToString() ?? ""),
    };

    private static Span Within(Span span, ContainerInline words, int depth, bool inLink)
    {
        AddWords(words, span.Inlines, depth + 1, inLink);
        return span;
    }

    private static Span Within(Span span, Run words)
    {
        span.Inlines.Add(words);
        return span;
    }

    /// <summary>The address of a page on the web; null for a file, and for anything that Windows would start.</summary>
    private static Uri? WebAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    private static SolidColorBrush Frozen(byte alpha, byte grey)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, grey, grey, grey));
        brush.Freeze();
        return brush;
    }
}
