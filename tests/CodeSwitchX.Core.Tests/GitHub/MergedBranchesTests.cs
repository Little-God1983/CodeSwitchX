using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.Tests.GitHub;

/// <summary>Whether all a chat worked on is merged (#539). Git is a real one, in a folder of the test's own; GitHub is played.</summary>
public sealed class MergedBranchesTests : IDisposable
{
    private static readonly GitHubRepo Atlas = new("acme", "atlas");
    private static readonly GitHubRepo Boats = new("acme", "boats");

    private readonly string _folder = Directory.CreateTempSubdirectory("csx-merged-").FullName;
    private readonly GitInspector _git = new();
    private readonly PullRequests _gh = new();
    private GitHubRepo? _repoOfFolder = Atlas;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git writes its objects read-only
        }

        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>gh with the pull requests of each branch, as <c>gh pr list</c> gives them, the newest last.</summary>
    private sealed class PullRequests : IGhCli
    {
        public Dictionary<string, string> Of { get; } = [];

        /// <summary>The branch of each pull request.</summary>
        public Dictionary<int, string> HeadOf { get; } = [];

        public bool Fails { get; set; }

        public List<IReadOnlyList<string>> Commands { get; } = [];

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct) => throw new NotSupportedException("a single read, with a single read's time");

        public Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            login.ShouldBe("amy");
            Commands.Add(arguments);
            if (arguments[1] == "view")
            {
                return Task.FromResult(new GhAnswer(!Fails && HeadOf.TryGetValue(int.Parse(arguments[2]), out var head) ? $$"""{"headRefName":"{{head}}","isCrossRepository":{{(head == "fork" ? "true" : "false")}}}""" : null));
            }

            var (repo, branch) = (arguments[arguments.ToList().IndexOf("--repo") + 1], arguments[arguments.ToList().IndexOf("--head") + 1]);
            return Task.FromResult(new GhAnswer(Fails ? null : $"[{Of.GetValueOrDefault($"{repo} {branch}") ?? ""}]"));
        }
    }

    private static string PullRequest(string state, string head, int day = 1, bool fork = false, string into = "main") =>
        $$"""{"number":{{day}},"state":"{{state}}","headRefOid":"{{head}}","createdAt":"2026-12-{{day:00}}T10:00:00Z","isCrossRepository":{{(fork ? "true" : "false")}},"baseRefName":"{{into}}","mergedAt":{{(state == "MERGED" ? $"\"2026-12-{day:00}T12:00:00Z\"" : "null")}}}""";

    private async Task<string> GitAsync(string arguments) => (await GitInspector.RunGitAsync(_folder, "-c user.name=Amy -c user.email=amy@example.invalid " + arguments, Ct)).ShouldNotBeNull(arguments).Trim();

    private async Task<string> CommitAsync(string text)
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "lamp.txt"), text, Ct);
        await GitAsync("add .");
        await GitAsync($"commit -m \"{text}\"");
        return await GitAsync("rev-parse HEAD");
    }

    /// <summary>A repository on feature/lamp, one commit after main. Returns that commit.</summary>
    private async Task<string> LampAsync()
    {
        await GitAsync("init -b main");
        await CommitAsync("first");
        await GitAsync("update-ref refs/remotes/origin/main HEAD");
        await GitAsync("checkout -b feature/lamp");
        return await CommitAsync("the lamp");
    }

    private RepositoryHere Here(string? defaultBranch = "main") => new(_folder, Atlas, "amy", defaultBranch);

    private readonly List<(string, int)> _made = [];
    private readonly List<string> _elsewhere = [];

    private Task<bool> AskAsync(IReadOnlyList<RepositoryHere>? repositories = null, params (string? Folder, string Branch)[] branches) =>
        new MergedBranches(new GitHubReader(_gh), _git, (_, _) => Task.FromResult(_repoOfFolder), Directory.Exists, _ => Task.FromResult<IReadOnlyList<string>>(_elsewhere))
            .AreAllMergedAsync(branches.Length > 0 ? branches : [(_folder, "main"), (_folder, "feature/lamp")], _made, repositories ?? [Here()], Ct);

    [Fact]
    public async Task All_is_merged_when_the_newest_pull_request_of_each_branch_is()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("CLOSED", "0123", 1) + "," + PullRequest("MERGED", head, 2);

        (await AskAsync()).ShouldBeTrue();
        _gh.Commands.ShouldHaveSingleItem("the default branch is asked for nothing")
            .ShouldBe(["pr", "list", "--repo", "acme/atlas", "--head", "feature/lamp", "--state", "all", "--limit", "20", "--json", "number,state,headRefOid,createdAt,isCrossRepository,baseRefName,mergedAt"]);
    }

    [Theory]
    [InlineData("MERGED 1,OPEN 2")]
    [InlineData("OPEN 1,MERGED 2")] // one work is still under way there
    [InlineData("MERGED 1,CLOSED 2")]
    [InlineData("CLOSED 1")]
    [InlineData("")]
    public async Task It_is_not_with_one_open_or_the_newest_closed_or_none(string has)
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = string.Join(",", has.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(h => PullRequest(h.Split(' ')[0], head, int.Parse(h.Split(' ')[1]))));

        (await AskAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task A_pull_request_of_a_fork_is_another_one_s_work()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head, 1, fork: true);
        (await AskAsync()).ShouldBeFalse();

        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head, 1) + "," + PullRequest("OPEN", "0123", 2, fork: true);
        (await AskAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task What_nobody_can_tell_is_a_no()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);

        (await AskAsync([Here(defaultBranch: null)])).ShouldBeFalse("which branch does not count is not known");
        (await AskAsync([])).ShouldBeFalse("the project has no repository");
        (await AskAsync(null, (_folder, "feature/lamp"), (_folder, "HEAD"))).ShouldBeFalse("it worked on no branch once");
        (await AskAsync(null, (_folder, "feature/lamp"), (_folder, "feature/\" --exec"))).ShouldBeFalse("no name git takes");
        _repoOfFolder = Boats;
        (await AskAsync()).ShouldBeFalse("it worked in a repository that is not the project's");
        _repoOfFolder = Atlas;
        _gh.Fails = true;
        (await AskAsync()).ShouldBeFalse("GitHub gave no answer");
        _gh.Fails = false;
        (await AskAsync()).ShouldBeTrue("nothing else was the matter");
    }

    [Fact]
    public async Task One_that_worked_on_the_default_branch_alone_is_not_known_to_be_done()
    {
        await LampAsync();

        (await AskAsync(null, (_folder, "main"))).ShouldBeFalse();
        (await AskAsync(null, [])).ShouldBeFalse();
    }

    [Fact]
    public async Task One_branch_of_two_is_not_all()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        _gh.Of["acme/atlas feature/switch"] = PullRequest("OPEN", "0123");

        (await AskAsync(null, (_folder, "feature/lamp"), (_folder, "feature/switch"))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_commit_made_after_the_merge_is_left_behind()
    {
        var merged = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", merged);
        var after = await CommitAsync("one more");
        (await AskAsync()).ShouldBeFalse();

        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", after);
        await GitAsync($"reset --hard {merged}");
        (await AskAsync()).ShouldBeTrue("the checkout is only behind what was merged");

        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", new string('a', 40));
        (await AskAsync()).ShouldBeFalse("the commit that was merged is not here to compare with");
    }

    [Fact]
    public async Task Changes_that_were_not_committed_are_left_behind_only_where_the_branch_is_checked_out()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        await File.WriteAllTextAsync(Path.Combine(_folder, "note.txt"), "not committed", Ct);
        (await AskAsync()).ShouldBeFalse();

        await GitAsync("checkout main");
        (await AskAsync(null, (_folder, "feature/lamp"))).ShouldBeTrue("the folder is at something else by now");
        (await AskAsync()).ShouldBeFalse("it worked on main too, and the change is there now");

        File.Delete(Path.Combine(_folder, "note.txt"));
        (await AskAsync()).ShouldBeTrue();
        await CommitAsync("straight on main");
        (await AskAsync()).ShouldBeFalse("nobody has pushed that");
        await GitAsync("update-ref refs/remotes/origin/main HEAD");
        (await AskAsync()).ShouldBeTrue();
        await GitAsync("update-ref -d refs/remotes/origin/main");
        (await AskAsync()).ShouldBeFalse("nobody can tell what was pushed");
    }

    /// <summary>A chat that stays in the main folder and works in a worktree beside it: only the branch is known, not where it is.</summary>
    [Fact]
    public async Task Changes_in_a_worktree_nobody_named_are_left_behind_too()
    {
        var head = await LampAsync();
        await GitAsync("checkout main");
        var beside = Path.Combine(_folder, ".git", "beside");
        await GitAsync($"worktree add \"{beside}\" feature/lamp");
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        (await AskAsync(null, (_folder, "main"), (null, "feature/lamp"))).ShouldBeTrue();

        await File.WriteAllTextAsync(Path.Combine(beside, "note.txt"), "not committed", Ct);
        (await AskAsync(null, (_folder, "main"), (null, "feature/lamp"))).ShouldBeFalse();
        (await AskAsync(null, (_folder, "main"), (_folder, "feature/lamp"))).ShouldBeFalse("the folder is on main by now, and the branch elsewhere");
    }

    [Fact]
    public async Task What_was_merged_into_another_branch_is_merged_once_that_one_is()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head, into: "feature/house");
        _gh.Of["acme/atlas feature/house"] = PullRequest("OPEN", head);
        (await AskAsync()).ShouldBeFalse();

        _gh.Of["acme/atlas feature/house"] = PullRequest("MERGED", head);
        (await AskAsync()).ShouldBeTrue();
        _gh.Of["acme/atlas feature/house"] = PullRequest("MERGED", head, into: "feature/lamp");
        (await AskAsync()).ShouldBeFalse("a ring of two never came to main");
    }

    /// <summary>Two pull requests on top of each other, merged from below: the upper one went into a branch that was done with, and is in no release.</summary>
    [Fact]
    public async Task What_was_merged_into_another_branch_after_that_one_was_merged_is_not()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/house"] = PullRequest("MERGED", head, day: 2);
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head, day: 3, into: "feature/house");
        (await AskAsync()).ShouldBeFalse();

        _gh.Of["acme/atlas feature/house"] = PullRequest("MERGED", head, day: 2) + "," + PullRequest("MERGED", head, day: 4);
        (await AskAsync()).ShouldBeTrue("the house was brought to main once more");
    }

    [Fact]
    public async Task GitHub_is_asked_for_a_branch_once_however_many_folders_were_on_it()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);

        (await AskAsync(null, (_folder, "feature/lamp"), (Path.Combine(_folder, "gone"), "feature/lamp"), (null, "feature/lamp"))).ShouldBeTrue();

        _gh.Commands.Count.ShouldBe(1);
    }

    /// <summary>A command names many a branch: one of a try in a folder of its own, one a reviewer made up. What neither git here nor GitHub has is no work left behind.</summary>
    [Fact]
    public async Task A_branch_only_a_command_named_counts_only_if_it_is_anywhere()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "fix-a"))).ShouldBeTrue();
        (await AskAsync(null, (null, "fix-a"))).ShouldBeFalse("nothing says then that anything was done");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "$BRANCH"))).ShouldBeFalse("which one it was nobody can tell");

        await GitAsync($"update-ref refs/remotes/origin/fix-a {head}");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "fix-a"))).ShouldBeFalse("it was pushed, and never merged");
        await GitAsync("update-ref -d refs/remotes/origin/fix-a");
        await GitAsync("branch fix-a");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "fix-a"))).ShouldBeFalse("it is here");
    }

    /// <summary>A chat of this project that made a branch in the repository of another one: its work there is not merged by what is merged here.</summary>
    [Fact]
    public async Task A_branch_only_a_command_named_counts_too_if_another_repository_on_this_PC_has_it()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        var boats = Directory.CreateDirectory(Path.Combine(_folder, ".git", "boats")).FullName;
        await GitAsync($"init -b main \"{boats}\"");
        await GitAsync($"-C \"{boats}\" commit --allow-empty -m first");
        _elsewhere.Add(boats);
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "feature/sail"))).ShouldBeTrue("no repository has it");

        await GitAsync($"-C \"{boats}\" update-ref refs/remotes/origin/feature/sail HEAD");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "feature/sail"))).ShouldBeFalse("it was pushed there");
        await GitAsync($"-C \"{boats}\" update-ref -d refs/remotes/origin/feature/sail");
        await GitAsync($"-C \"{boats}\" branch feature/sail");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "feature/sail"))).ShouldBeFalse("it was made there");
        (await AskAsync(null, (_folder, "feature/lamp"))).ShouldBeTrue();

        _elsewhere[0] = Path.Combine(_folder, "gone");
        (await AskAsync(null, (_folder, "feature/lamp"), (null, "feature/sail"))).ShouldBeFalse("what is there nobody can tell");
    }

    /// <summary>A project may be a folder that only holds repositories: Claude Code writes "HEAD" there.</summary>
    [Fact]
    public async Task A_folder_in_no_repository_was_on_no_branch()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        var above = Directory.CreateTempSubdirectory("csx-above-").FullName;
        try
        {
            (await AskAsync(null, (above, "HEAD"), (_folder, "feature/lamp"))).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(above);
        }

        (await AskAsync(null, (above, "HEAD"), (_folder, "feature/lamp"))).ShouldBeFalse("it is gone, and may have been one");
    }

    [Fact]
    public async Task Each_pull_request_it_made_must_be_merged()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        _gh.Of["acme/atlas feature/switch"] = PullRequest("OPEN", head);
        (_gh.HeadOf[12], _gh.HeadOf[14], _gh.HeadOf[15]) = ("feature/lamp", "feature/switch", "fork");
        await GitAsync("checkout main");
        _made.Add(("Acme/Atlas", 12));
        (await AskAsync(null, (_folder, "main"))).ShouldBeTrue("the transcript says nothing but main");

        _made.Add(("acme/atlas", 14));
        (await AskAsync(null, (_folder, "main"))).ShouldBeFalse("one is open");
        _gh.Of["acme/atlas feature/switch"] = PullRequest("MERGED", head);
        (await AskAsync(null, (_folder, "main"))).ShouldBeTrue();

        foreach (var (repository, number, why) in new[] { ("acme/atlas", 15, "a fork's"), ("acme/atlas", 16, "GitHub knows none"), ("acme/other", 12, "no repository of the project") })
        {
            _made.Add((repository, number));
            (await AskAsync(null, (_folder, "main"))).ShouldBeFalse(why);
            _made.RemoveAt(2);
        }
    }

    [Fact]
    public async Task A_branch_that_was_taken_away_after_its_merge_has_nothing_left()
    {
        var head = await LampAsync();
        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        await GitAsync("checkout main");
        await GitAsync("branch -D feature/lamp");

        (await AskAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task For_a_worktree_that_is_gone_one_repository_of_the_project_must_know_the_branch()
    {
        var head = await LampAsync();
        var gone = Path.Combine(_folder, "gone");
        List<RepositoryHere> both = [Here(), new(_folder, Boats, "amy", "develop")];
        (await AskAsync(both, (gone, "feature/lamp"))).ShouldBeFalse("neither knows it");

        _gh.Of["acme/atlas feature/lamp"] = PullRequest("MERGED", head);
        (await AskAsync(both, (gone, "develop"), (null, "feature/lamp"), (gone, "feature/lamp"))).ShouldBeTrue();

        _gh.Of["acme/boats feature/lamp"] = PullRequest("MERGED", head);
        (await AskAsync(both, (gone, "feature/lamp"))).ShouldBeFalse("which of the two it was nobody can tell");
    }
}
