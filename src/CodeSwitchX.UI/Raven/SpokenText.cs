using System.Text;
using CodeSwitchX.Core;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace CodeSwitchX.UI.Raven;

/// <summary>What Claude wrote in Markdown, as a voice can say it (#517): the words without their marks, and of code and tables only that they are there.</summary>
internal static class SpokenText
{
    private const string TheRest = " There is more of it to read.";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UseAutoLinks().UseTaskLists().Build();

    /// <summary>On one line, each heading, paragraph and list item a sentence of its own. Empty when there is nothing to say.</summary>
    /// <param name="maxChars">Longer, it ends with the last sentence that fits, and says that there is more.</param>
    public static string Of(string markdown, int maxChars = 1_500)
    {
        List<string> said = [];
        try
        {
            Add(Markdown.Parse(markdown, Pipeline), said);
        }
        catch (ArgumentException)
        {
            said = [TextCut.OneLine(markdown)]; // nested deeper than Markdig follows
        }

        var text = string.Join(' ', said);
        if (text.Length <= maxChars)
        {
            return text;
        }

        var room = maxChars - TheRest.Length;
        var end = Enumerable.Range(0, room).LastOrDefault(i => text[i] is '.' or '!' or '?' && text[i + 1] == ' ');
        return (end > room / 2 ? text[..(end + 1)] : TextCut.CutAtWord(text, room)) + TheRest;
    }

    private static void Add(ContainerBlock from, List<string> to)
    {
        foreach (var block in from)
        {
            switch (block)
            {
                case Table table:
                    to.Add(Counted("A table", table.OfType<TableRow>().Count(r => !r.IsHeader), "row"));
                    break;
                case CodeBlock code:
                    to.Add(Counted("A code block", code.Lines.Count, "line"));
                    break;
                case ListItemBlock { Parent: ListBlock { IsOrdered: true } } item:
                    var first = to.Count;
                    Add(item, to);
                    if (to.Count > first)
                    {
                        to[first] = $"{item.Order}: {to[first]}";
                    }

                    break;
                case ContainerBlock container:
                    Add(container, to);
                    break;
                case LeafBlock { Inline: { } words } when TextCut.OneLine(Words(words)) is { Length: > 0 } sentence:
                    to.Add(sentence[^1] is '.' or '!' or '?' or ':' or '…' ? sentence : sentence + ".");
                    break;
            }
        }
    }

    private static string Counted(string what, int count, string of) => $"{what} of {count} {of}{(count == 1 ? "" : "s")}.";

    private static string Words(ContainerInline from)
    {
        var words = new StringBuilder();
        foreach (var inline in from.Descendants<LeafInline>())
        {
            words.Append(inline switch
            {
                AutolinkInline or { Parent: LinkInline { IsAutoLink: true } } => "a link", // nobody wants an address spelled out
                LiteralInline literal => literal.Content.ToString(),
                CodeInline code => code.Content,
                TaskList task => task.Checked ? "Done:" : "To do:",
                HtmlEntityInline entity => entity.Transcoded.ToString(),
                LineBreakInline => " ",
                _ => "",
            });
        }

        return words.ToString();
    }
}
