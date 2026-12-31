namespace CodeSwitchX.Conductor.Tests;

/// <summary>#97, #226: closing or compacting a chat cuts off what it is doing, so each waits for the user's yes, and for one more when the chat is at work.</summary>
public class BrainPromptClosingTests
{
    /// <summary>
    /// #502: as the prompts were written anew, the second yes to a compaction was lost: the brain was to ask "Compact it anyway?" and then call the tool again.
    /// </summary>
    [Fact]
    public void A_chat_is_closed_or_compacted_on_a_yes_and_one_at_work_only_on_a_second()
    {
        var prompt = BrainSettings.SystemPrompt;

        prompt.ShouldContain("name it and ask (\"In Harbor, close the docs pass?\"), and call close_chat only when the user's next words are a yes; anything else closes nothing. If close_chat refuses (the chat is "
            + "still working, or something written in it was not sent), tell the user what closing it costs and ask \"Close it anyway?\"; only after a yes call close_chat again with anyway true. ");
        prompt.ShouldContain("A chat whose work is all merged the app itself offers to close: you do not.");
        prompt.ShouldContain("goes the same way with compact_chat: ask (\"In Harbor, compact the docs pass?\"), call it only after a yes, and for a chat that is still working ask \"Compact it "
            + "anyway?\" and call it again with anyway true only after a yes. ");
    }
}
