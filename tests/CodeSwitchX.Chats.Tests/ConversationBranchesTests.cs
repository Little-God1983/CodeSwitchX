namespace CodeSwitchX.Chats.Tests;

/// <summary>Which branches a chat worked on (#539).</summary>
public sealed class ConversationBranchesTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"csx-branches-{Guid.NewGuid():N}.jsonl");

    public void Dispose()
    {
        File.Delete(_file);
        if (Directory.Exists(Beside))
        {
            Directory.Delete(Beside, recursive: true);
        }
    }

    /// <summary>The folder of what belongs to the conversation: its subagents.</summary>
    private string Beside => Path.ChangeExtension(_file, null);

    private ConversationWork WorkOf(params string[] lines)
    {
        File.WriteAllLines(_file, lines);
        return ConversationBranches.Of(_file, TestContext.Current.CancellationToken).ShouldNotBeNull();
    }

    private IReadOnlyList<WorkedOn> Of(params string[] lines) => WorkOf(lines).Branches;

    private static string Command(string command, string tool = "Bash") =>
        $$$"""{"type":"assistant","message":{"content":[{"type":"text","text":"git switch no-command"},{"type":"tool_use","id":"t1","name":"{{{tool}}}","input":{"command":{{{System.Text.Json.JsonSerializer.Serialize(command)}}}}}]},"cwd":"C:\\Atlas","gitBranch":"main"}""";

    /// <summary>The user's own big sessions stay in the main folder and work in worktrees beside it: their transcript says "main" from end to end.</summary>
    [Theory]
    [InlineData("git worktree add -b feature/lamp ../Atlas-lamp main", "feature/lamp")]
    [InlineData("git worktree add -q ../Atlas-lamp feature/lamp && cd ../Atlas-lamp", "feature/lamp")]
    [InlineData("git worktree add ../lamp", "lamp")]
    [InlineData("cd /e/Repos/Atlas; git checkout -b \"feature/lamp\"", "feature/lamp")]
    [InlineData("git -C E:/Repos/Atlas-lamp -c user.name=Amy switch --create feature/lamp origin/main", "feature/lamp")]
    [InlineData("git switch feature/lamp", "feature/lamp")]
    [InlineData("git checkout -q feature/lamp", "feature/lamp")]
    [InlineData("git add -A && git commit -m \"x\" && git push -q -u origin feature/lamp 2>&1 | tail -2", "feature/lamp")]
    [InlineData("git push origin HEAD:refs/heads/feature/lamp", "feature/lamp")]
    [InlineData("GIT_EDITOR=true git push origin +feature/lamp feature/switch\ngit status", "feature/lamp feature/switch")]
    [InlineData("git push -u origin $BRANCH", "$BRANCH")]
    [InlineData("git worktree add -qb feature/lamp ../wt origin/main", "feature/lamp")]
    [InlineData("git checkout -qb feature/lamp origin/main", "feature/lamp")]
    [InlineData("git push -u origin feature/lamp   # the advice of git", "feature/lamp")]
    [InlineData("# don't squash\ngit push -u origin feature/lamp", "feature/lamp")]
    [InlineData("cat > a.md <<'EOF'\nThe week's bar\nEOF\ngit push -u origin feature/lamp", "feature/lamp")]
    [InlineData("gh pr comment 1 --body @'\nthe chat's name\n'@\ngit push -u origin feature/lamp", "feature/lamp")]
    [InlineData("git push -u origin \\\n  feature/lamp", "feature/lamp")]
    [InlineData("git push origin feature/a#1", "feature/a#1")]
    [InlineData("git push", "")]
    [InlineData("git push -u origin HEAD", "")]
    [InlineData("git push origin --delete feature/lamp", "")]
    [InlineData("git push origin --tags", "")]
    [InlineData("git checkout -- src/lamp.cs", "")]
    [InlineData("git checkout src/lamp.cs", "")]
    [InlineData("git checkout main src/lamp", "")]
    [InlineData("git checkout 1a2b3c4d5e", "")]
    [InlineData("git checkout HEAD~2", "")]
    [InlineData("git checkout --detach feature/lamp", "")]
    [InlineData("git switch -", "")]
    [InlineData("git log feature/lamp; git worktree list; git branch -d feature/lamp", "")]
    [InlineData("grep -rn \"checkout\" src", "")]
    public void The_branches_its_commands_name_are_ones_it_worked_on(string command, string branches)
    {
        var expected = branches.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => new WorkedOn(null, b));
        foreach (var tool in new[] { "Bash", "PowerShell" })
        {
            Of(Command(command, tool)).ShouldBe([new WorkedOn(@"C:\Atlas", "main"), .. expected]);
        }
    }

    [Fact]
    public void One_a_folder_was_on_is_not_told_again_without_it_and_what_is_no_command_names_none() =>
        Of(Command("git switch feature/lamp"), Line(@"C:\Atlas", "feature/lamp", "git switch feature/other"), Command("git switch feature/third", "Write"))
            .ShouldBe([new(@"C:\Atlas", "main"), new(@"C:\Atlas", "feature/lamp")]);

    [Fact]
    public void A_folder_of_the_chat_s_own_that_was_put_back_is_no_branch()
    {
        Directory.CreateDirectory(Path.Combine(Beside, "src"));
        var here = Command("git checkout src; git checkout lamp").Replace(@"C:\\Atlas", System.Text.Json.JsonEncodedText.Encode(Beside).ToString());

        Of(here).ShouldBe([new(Beside, "main"), new(null, "lamp")]);
    }

    [Fact]
    public void The_pull_requests_it_made_are_told_once()
    {
        static string Link(int number) => $$"""{"type":"pr-link","sessionId":"a","prNumber":{{number}},"prUrl":"https://github.com/acme/atlas/pull/{{number}}","prRepository":"acme/atlas","timestamp":"2026-12-31T02:06:16.188Z"}""";
        var work = WorkOf(Line(@"C:\Atlas", "main", "{\"type\":\"pr-link\",\"prNumber\":9}"), Link(12), Link(14), Link(12), """{"type":"pr-link","prNumber":"x"}""", """{"type":"pr-link","pr""");

        work.PullRequests.ShouldBe([new("acme/atlas", 12), new("acme/atlas", 14)]);
        work.Branches.ShouldBe([new(@"C:\Atlas", "main")]);
    }

    [Fact]
    public void What_its_subagents_worked_on_is_its_work_too()
    {
        Directory.CreateDirectory(Path.Combine(Beside, "subagents"));
        File.WriteAllLines(Path.Combine(Beside, "subagents", "agent-1.jsonl"), [Line(@"C:\Atlas-one", "feature/switch"), Command("git push origin feature/lamp")]);
        File.WriteAllText(Path.Combine(Beside, "subagents", "agent-1.meta.json"), "{}");

        Of(Line(@"C:\Atlas", "main")).ShouldBe([new(@"C:\Atlas", "main"), new(@"C:\Atlas-one", "feature/switch"), new(null, "feature/lamp")]);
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
