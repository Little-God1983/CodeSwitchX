using CodeSwitchX.Chats;

namespace CodeSwitchX.Chats.Tests;

/// <summary>#517: "show me the last change to the parser": the place in a conversation that is meant.</summary>
public sealed class ChatPartsTests
{
    private static readonly IReadOnlyList<ChatItem> Talk =
    [
        new PromptItem("p1", null, "Fix the lamp", 0, null, false),
        new AnswerItem("a1", null, "I look at the timer\nfirst."),
        new ChangeItem("c1", null, @"C:\repo\src\Parser.cs", [new DiffHunk(1, 1, ["+int depth;"])], StepState.Done, null),
        new ChangeItem("c2", null, "src/Lamp.cs", [new DiffHunk(1, 1, ["-old", "+new"])], StepState.Done, null),
        new ChangeItem("c4", null, "src/Waiting.cs", [], StepState.Running, null),
        new ChangeItem("c3", null, "src/Broken.cs", [], StepState.Failed, "String to replace not found"),
        new StepItem("s1", null, "Bash", "dotnet test", StepState.Failed, "2 tests failed: Timer_counts_down"),
        new StepItem("s2", null, "Bash", "dotnet build", StepState.Done, "0 errors"),
        new AskItem("q1", null, [new AskedQuestion("Colour", "Which colour?", ["Amber", "Blue"], "Amber")], true),
        new PromptItem("p2", null, "Go on", 0, @"\\.\pipe\x", true),
        new AnswerItem("a2", null, "All tests pass."),
        new NoteItem("n1", null, NoteKind.Compacted, "Compacted"),
    ];

    [Theory]
    [InlineData(ChatPart.LastAnswer, "a2")]
    [InlineData(ChatPart.LastRequest, "p2")] // whoever asked it: Raven's messages are the user's requests too
    [InlineData(ChatPart.LastChange, "c2")] // one that failed changed nothing, nor has one that waits for a permission
    [InlineData(ChatPart.LastFailure, "s1")]
    [InlineData(ChatPart.LastQuestion, "q1")]
    public void The_newest_of_its_kind_is_found(ChatPart part, string id) => ChatParts.Find(Talk, part).ShouldNotBeNull().Id.ShouldBe(id);

    [Theory]
    [InlineData("parser")]
    [InlineData("Parser.cs")]
    [InlineData("src/parser")]
    [InlineData(@"src\Parser.cs")]
    [InlineData(" pars ")]
    public void A_file_is_found_by_part_of_its_name(string file) => ChatParts.Find(Talk, ChatPart.LastChange, file).ShouldNotBeNull().Id.ShouldBe("c1");

    [Theory]
    [InlineData("broken", "c3")]
    [InlineData("dotnet test", "s1")] // a step says what it is about
    public void A_failure_is_found_by_its_file_too(string file, string id) => ChatParts.Find(Talk, ChatPart.LastFailure, file).ShouldNotBeNull().Id.ShouldBe(id);

    [Theory]
    [InlineData("the TIMER first", "a1")] // over a line's end
    [InlineData("lamp fix", "p1")] // in no order, when nobody said it so
    [InlineData("counts_down", "s1")]
    [InlineData("int depth", "c1")]
    [InlineData("which colour", "q1")]
    [InlineData("tests", "a2")]
    public void Words_are_found_wherever_they_stand(string words, string id) => ChatParts.Find(Talk, ChatPart.Words, words: words).ShouldNotBeNull().Id.ShouldBe(id);

    [Fact]
    public void Nothing_that_fits_is_null()
    {
        ChatParts.Find([], ChatPart.LastAnswer).ShouldBeNull();
        ChatParts.Find(Talk, ChatPart.LastChange, "repo").ShouldBeNull("a folder is no file");
        ChatParts.Find(Talk, ChatPart.Words, words: "giraffe").ShouldBeNull();
        ChatParts.Find(Talk, ChatPart.Words, words: "  ").ShouldBeNull();
        ChatParts.Find(Talk, ChatPart.Words).ShouldBeNull();
    }
}
