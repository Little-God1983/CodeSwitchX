namespace CodeSwitchX.Chats.Tests;

/// <summary>Which branches a chat worked on (#539).</summary>
public sealed class ConversationBranchesTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"csx-branches-{Guid.NewGuid():N}.jsonl");

    public void Dispose() => File.Delete(_file);

    private IReadOnlyList<WorkedOn>? Of(params string[] lines)
    {
        File.WriteAllLines(_file, lines);
        return ConversationBranches.Of(_file, TestContext.Current.CancellationToken);
    }

    private static string Line(string folder, string branch, string text = "hello") =>
        $$"""{"type":"user","message":{"role":"user","content":{{System.Text.Json.JsonSerializer.Serialize(text)}}},"cwd":{{System.Text.Json.JsonSerializer.Serialize(folder)}},"gitBranch":"{{branch}}"}""";

    [Fact]
    public void Each_folder_and_branch_is_told_once_in_the_order_they_came() =>
        Of(Line(@"C:\Atlas", "main"), Line(@"C:\Atlas", "main"), Line(@"C:\Atlas", "feature/lamp"), Line(@"C:\Atlas-two", "feature/lamp"), Line(@"C:\Atlas", "main"))
            .ShouldBe([new(@"C:\Atlas", "main"), new(@"C:\Atlas", "feature/lamp"), new(@"C:\Atlas-two", "feature/lamp")]);

    [Fact]
    public void Lines_that_say_none_are_passed_over() =>
        Of("""{"type":"summary","summary":"The lamp"}""", """{"type":"user","cwd":"C:\\Atlas","gitBranch":""}""", """{"type":"user","gitBranch":"feature/la""", "", "[1]", """{"type":"user","gitBranch":"feature/lamp"}""")
            .ShouldBe([new(null, "feature/lamp")]);

    [Fact]
    public void What_a_message_or_a_tool_says_of_a_branch_is_none_the_chat_worked_on() =>
        Of("""{"type":"assistant","message":{"content":[{"type":"tool_use","input":{"gitBranch":"feature/other"}}]},"cwd":"C:\\Atlas","gitBranch":"feature/lamp"}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","input":{"gitBranch":"feature/other"}}]}}""",
            Line(@"C:\Atlas", "feature/lamp", "{\"gitBranch\":\"feature/third\"}"))
            .ShouldBe([new(@"C:\Atlas", "feature/lamp")]);

    [Fact]
    public void A_transcript_that_is_not_there_tells_nothing() => ConversationBranches.Of(_file, TestContext.Current.CancellationToken).ShouldBeNull();
}
