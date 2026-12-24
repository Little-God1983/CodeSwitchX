namespace CodeSwitchX.Core.Tests;

/// <summary>One cut for every line, button and sentence that shortens text (review round 2 of #112).</summary>
public sealed class TextCutTests
{
    [Fact]
    public void Text_that_fits_is_kept_as_it_is()
    {
        TextCut.Cut("npm test", 8).ShouldBe("npm test");
    }

    [Fact]
    public void Longer_text_keeps_one_character_fewer_than_the_limit_and_takes_the_suffix()
    {
        TextCut.Cut("abcdefghij", 6).ShouldBe("abcde…");
        TextCut.Cut("abcd efghij", 6, " (more)").ShouldBe("abcd (more)", "the kept part is trimmed");
    }

    [Fact]
    public void A_cut_never_splits_an_emoji()
    {
        TextCut.Cut("abcd😀efgh", 6).ShouldBe("abcd…");
        TextCut.Cut("abc😀defgh", 6).ShouldBe("abc😀…");
    }

    /// <summary>#487: text cut for someone to read ends with a whole word, unless one long word (a path, a link) is most of what fits.</summary>
    [Theory]
    [InlineData("keep the old settings", 21, "keep the old settings")]
    [InlineData("keep the old settings", 20, "keep the old…")]
    [InlineData("keep the old settings", 13, "keep the old…")]
    [InlineData("keep the old settings", 12, "keep the…")]
    [InlineData("see C:/Repos/Lighthouse/docs/pages/index.md now", 30, "see C:/Repos/Lighthouse/docs/…")]
    [InlineData("abc😀defgh", 6, "abc😀…")]
    public void Text_cut_at_a_word_ends_with_a_whole_one(string text, int max, string cut)
    {
        TextCut.CutAtWord(text, max).ShouldBe(cut);
        cut.Length.ShouldBeLessThanOrEqualTo(max);
    }

    /// <summary>#511: a question is at its end what it is about, so that is what is kept of a long one.</summary>
    [Theory]
    [InlineData("keep the old settings", 21, "keep the old settings")]
    [InlineData("keep the old settings", 20, "…the old settings")]
    [InlineData("keep the old settings", 17, "…the old settings")]
    [InlineData("keep the old settings", 16, "…old settings")]
    [InlineData("now see C:/Repos/Lighthouse/docs/pages/index.md", 30, "…ighthouse/docs/pages/index.md")]
    [InlineData("see C:/Repos/Lighthouse/docs/pages/index.md now", 30, "…house/docs/pages/index.md now")]
    [InlineData("abcd😀efgh", 6, "…efgh")]
    [InlineData("abcd😀efg", 6, "…😀efg")]
    public void Text_cut_at_its_beginning_begins_with_a_whole_word_and_keeps_its_end(string text, int max, string cut)
    {
        TextCut.CutStartAtWord(text, max).ShouldBe(cut);
        cut.Length.ShouldBeLessThanOrEqualTo(max);
    }

    [Fact]
    public void One_line_makes_every_run_of_white_space_one_space()
    {
        TextCut.OneLine("  a\n\n b\tc  ").ShouldBe("a b c");
        TextCut.OneLine(null).ShouldBe("");
    }
}
