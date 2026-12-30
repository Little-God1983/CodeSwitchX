using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#517: what Claude wrote in Markdown, as a voice can say it.</summary>
public sealed class SpokenTextTests
{
    [Theory]
    [InlineData("It is **done**, and _well_.", "It is done, and well.")]
    [InlineData("# The lamp\n\nIt goes off", "The lamp. It goes off.")]
    [InlineData("One line\nand its rest.", "One line and its rest.")]
    [InlineData("I changed `LampTimer.cs`.", "I changed LampTimer.cs.")]
    [InlineData("It does this:\n\n- counts down\n- blinks!\n", "It does this: counts down. blinks!")]
    [InlineData("1. Amber\n2. Blue", "1: Amber. 2: Blue.")]
    [InlineData("- [x] tests\n- [ ] docs", "Done: tests. To do: docs.")]
    [InlineData("> Quoted words", "Quoted words.")]
    [InlineData("See [the pull request](https://example.com/pull/5).", "See the pull request.")]
    [InlineData("See https://example.com/a/very/long/way?x=1 for it.", "See a link for it.")]
    [InlineData("See <https://example.com/a>.", "See a link.")]
    [InlineData("Before.\n\n```csharp\nvar a = 1;\nvar b = 2;\n```\n\nAfter.", "Before. A code block of 2 lines. After.")]
    [InlineData("```\nvar a = 1;\n```", "A code block of 1 line.")]
    [InlineData("| Name | Value |\n|---|---|\n| a | 1 |\n| b | 2 |", "A table of 2 rows.")]
    [InlineData("| Name | Value |\n|---|---|\n| a | 1 |", "A table of 1 row.")]
    [InlineData("One.\n\n---\n\nTwo.", "One. Two.")]
    [InlineData("a &amp; b <b>bold</b>", "a & b <b>bold</b>.")]
    [InlineData("  \n", "")]
    public void Each_kind_is_said_in_words(string markdown, string said) => SpokenText.Of(markdown).ShouldBe(said);

    [Fact]
    public void Too_long_it_is_cut_at_the_end_of_a_sentence()
    {
        var said = SpokenText.Of(string.Join(' ', Enumerable.Range(1, 40).Select(i => $"This is sentence {i} of it.")), 200);

        said.Length.ShouldBeInRange(120, 200);
        said.ShouldEndWith(" of it. There is more of it to read.");
        SpokenText.Of(string.Join(' ', Enumerable.Repeat("word", 100)), 100).ShouldBe(string.Join(' ', Enumerable.Repeat("word", 14)) + "… There is more of it to read.");
    }

    [Fact]
    public void Text_nested_beyond_reading_is_said_as_it_stands() =>
        SpokenText.Of(new string('>', 5_000) + " deep").ShouldNotBeEmpty();
}
