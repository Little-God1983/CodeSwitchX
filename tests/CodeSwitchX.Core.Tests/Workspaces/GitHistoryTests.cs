using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.Tests.Workspaces;

/// <summary>The commits behind the Graph tab (#441): what git's output says, and what a real git gives.</summary>
public class GitHistoryTests : RealGitRepos
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_line_becomes_a_commit()
    {
        var commit = GitHistory.Parse("c3\0b2 a1\0HEAD -> refs/heads/main\0Jürgen\01797156691\0Merge: one, two -> three\n").ShouldHaveSingleItem();

        commit.Hash.ShouldBe("c3");
        commit.Parents.ShouldBe(["b2", "a1"]);
        commit.Refs.ShouldBe([new GraphRef("main", GraphRefKind.CurrentBranch)]);
        commit.Author.ShouldBe("Jürgen");
        commit.At.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1797156691));
        commit.Subject.ShouldBe("Merge: one, two -> three");
    }

    [Fact]
    public void A_first_commit_has_no_parents_and_a_line_of_no_known_form_is_left_out()
    {
        var commits = GitHistory.Parse("warning: something\na1\0\0\0Test\012\0\n");

        commits.ShouldHaveSingleItem().Parents.ShouldBeEmpty();
        commits[0].Subject.ShouldBeEmpty();
        commits[0].Refs.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("99999999999999999")]
    [InlineData("-99999999999999999")]
    public void A_commit_from_an_impossible_time_does_not_cost_the_graph(string seconds) =>
        GitHistory.Parse($"a1\0\0\0Test\0{seconds}\0x\n").ShouldHaveSingleItem();

    [Fact]
    public void The_labels_come_in_a_fixed_order_without_the_remotes_own_head()
    {
        GitHistory.Refs("refs/remotes/origin/HEAD, tag: refs/tags/v1, refs/remotes/origin/main, refs/heads/feature/x, HEAD -> refs/heads/main, refs/bisect/bad")
            .ShouldBe([
                new GraphRef("main", GraphRefKind.CurrentBranch),
                new GraphRef("feature/x", GraphRefKind.LocalBranch),
                new GraphRef("origin/main", GraphRefKind.RemoteBranch),
                new GraphRef("v1", GraphRefKind.Tag),
            ]);
        GitHistory.Refs("HEAD, refs/heads/main").ShouldBe([new GraphRef("HEAD", GraphRefKind.DetachedHead), new GraphRef("main", GraphRefKind.LocalBranch)]);
    }

    [Fact]
    public async Task A_git_that_gives_no_answer_is_no_empty_history()
    {
        var git = new GitInspector((_, _, _) => Task.FromResult<string?>(null));

        (await git.HistoryAsync(@"C:\x", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Real_git_gives_every_branch_and_tag_but_no_stash()
    {
        await Arrange();
        await PushToMain(1);
        await Git(Work, "fetch", "-q");
        await Git(Work, "tag", "-a", "v1", "-m", "first", "main");
        await File.WriteAllTextAsync(Path.Combine(Work, "a.txt"), "stashed", Ct);
        await Git(Work, "stash");

        var commits = (await new GitInspector().HistoryAsync(Work, Ct)).ShouldNotBeNull();

        commits.Count.ShouldBe(3);
        commits.Single(c => c.Subject == "f.txt: feature").Refs.ShouldBe([new GraphRef("feature/x", GraphRefKind.CurrentBranch)]);
        commits.Single(c => c.Subject == "b.txt: change 0").Refs.ShouldBe([new GraphRef("origin/main", GraphRefKind.RemoteBranch)]);
        var first = commits[^1];
        first.Parents.ShouldBeEmpty();
        first.Refs.ShouldBe([new GraphRef("main", GraphRefKind.LocalBranch), new GraphRef("v1", GraphRefKind.Tag)]);
        commits.Take(2).ShouldAllBe(c => c.Parents.Single() == first.Hash);
    }

    [Fact]
    public async Task Real_git_gives_the_last_fifty_commits_and_names_as_they_are_written()
    {
        Directory.CreateDirectory(_root);
        await Git(_root, "init", "-q", "-b", "main", Work);
        for (var i = 0; i < GitHistory.MostCommits + 2; i++)
        {
            await Git(Work, "commit", "-q", "--allow-empty", "--author=Jürgen Łuk <j@example.com>", "-m", $"größer {i}");
        }

        var commits = (await new GitInspector().HistoryAsync(Work, Ct)).ShouldNotBeNull();

        commits.Count.ShouldBe(GitHistory.MostCommits);
        commits[0].Subject.ShouldBe("größer 51");
        commits[0].Author.ShouldBe("Jürgen Łuk");
        commits[^1].Parents.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Real_git_gives_an_empty_history_for_a_repository_without_commits_and_a_head_on_no_branch()
    {
        Directory.CreateDirectory(_root);
        await Git(_root, "init", "-q", "-b", "main", Work);
        (await new GitInspector().HistoryAsync(Work, Ct)).ShouldNotBeNull().ShouldBeEmpty();

        await Commit(Work, "a.txt", "one");
        await Commit(Work, "a.txt", "two");
        await Git(Work, "checkout", "-q", "--detach", "HEAD~1");
        await Git(Work, "branch", "-q", "-D", "main");

        // Only HEAD still leads to it.
        (await new GitInspector().HistoryAsync(Work, Ct)).ShouldNotBeNull().ShouldHaveSingleItem().Refs.ShouldBe([new GraphRef("HEAD", GraphRefKind.DetachedHead)]);
    }
}
