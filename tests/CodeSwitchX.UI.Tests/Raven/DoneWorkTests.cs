using System.IO;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>Which chats may be done, which are, and which were offered to be closed (#539).</summary>
public sealed class DoneWorkTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Atlas = Guid.NewGuid();

    private readonly string _folder = Directory.CreateTempSubdirectory("csx-done-").FullName;
    private readonly FakeTimeProvider _time = new(Now);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static YardChat Lamp() => new("lamp", "Lamp timer", Atlas, "Atlas", SessionState.Idle, NeedsYou: false, Now.AddMinutes(-20), "20m", null, null, 0, null, null,
        LastUsedAt: Now.AddMinutes(-20), RunsHere: true);

    private static ChatLedgerEntry Finished() => new("lamp", Atlas, LedgerKind.Finished, Now.AddMinutes(-20), "fix the lamp", "the lamp no longer flickers", null);

    public static TheoryData<string, YardChat, ChatLedgerEntry?> NotDone => new()
    {
        { "not in CodeSwitchX", Lamp() with { RunsHere = false }, Finished() },
        { "at work", Lamp() with { State = SessionState.Working }, Finished() },
        { "a command of it still runs", Lamp() with { IsBusyHere = true }, Finished() },
        { "waits for the user", Lamp() with { NeedsYou = true, State = SessionState.Waiting }, Finished() },
        { "waits for a job", Lamp() with { State = SessionState.Working, WaitsOnJobs = true }, Finished() },
        { "its last turn failed", Lamp() with { TurnFailed = true }, Finished() },
        { "for GitHub issues", Lamp() with { ForIssues = true }, Finished() },
        { "in front of the user", Lamp() with { OnScreen = true }, Finished() },
        { "a message in it was not sent", Lamp() with { ClosingCosts = "the message is gone" }, Finished() },
        { "nothing known of its last turn", Lamp(), null },
        { "it asked something", Lamp(), Finished() with { Ask = "whether to publish it" } },
        { "it did not finish", Lamp(), Finished() with { Kind = LedgerKind.Failed } },
        { "used since", Lamp() with { LastUsedAt = Now }, Finished() },
    };

    [Theory]
    [MemberData(nameof(NotDone))]
    public void It_may_not_be_done(string why, YardChat chat, ChatLedgerEntry? entry) => DoneWork.MayBeDone(chat, entry).ShouldBeFalse(why);

    [Fact]
    public void One_that_finished_and_asked_nothing_may_be()
    {
        DoneWork.MayBeDone(Lamp(), Finished()).ShouldBeTrue();
        DoneWork.MayBeDone(Lamp() with { State = SessionState.Stale }, Finished()).ShouldBeTrue("lying there for a while changes nothing");
    }

    private string Transcript(params string[] branches)
    {
        var path = Path.Combine(_folder, "lamp.jsonl");
        File.WriteAllLines(path, branches.Select(b => $$"""{"type":"user","cwd":"C:\\Atlas","gitBranch":"{{b}}"}"""));
        return path;
    }

    [Fact]
    public async Task It_is_done_when_all_it_worked_on_is_merged_and_a_no_holds_for_a_while()
    {
        var path = Transcript("main", "feature/lamp");
        List<(string?, string)[]> asked = [];
        List<(string, int)[]> made = [];
        var merged = false;
        var repository = new RepositoryHere(@"C:\Atlas", new GitHubRepo("acme", "atlas"), "amy", "main");
        var work = new DoneWork(id => id == "lamp" ? path : null, (id, _) => Task.FromResult<IReadOnlyList<RepositoryHere>>(id == Atlas ? [repository] : []), (branches, pullRequests, repositories, _) =>
        {
            made.Add([.. pullRequests]);
            repositories.ShouldBe([repository]);
            asked.Add([.. branches]);
            return Task.FromResult(merged);
        }, _time);

        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeFalse();
        merged = true;
        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeFalse("it was asked a moment ago");
        asked.ShouldHaveSingleItem().ShouldBe([(@"C:\Atlas", "main"), (@"C:\Atlas", "feature/lamp")]);

        _time.Advance(DoneWork.NoHolds);
        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeTrue();
        merged = false;
        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeFalse("a yes is asked for anew");
        merged = true;
        Transcript("main", "feature/lamp", "feature/switch");
        File.AppendAllText(path, """{"type":"pr-link","prNumber":12,"prRepository":"acme/atlas"}""");
        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeTrue("something was said in it since the no");
        made[^1].ShouldBe([("acme/atlas", 12)]);
    }

    /// <summary>git and gh that are stopped give no answer, and do not throw: that is no "no", and the user talks into nearly every look.</summary>
    [Fact]
    public async Task A_look_that_was_cut_off_says_nothing_about_the_chat()
    {
        var path = Transcript("feature/lamp");
        using var talks = new CancellationTokenSource();
        var cutOff = true;
        var work = new DoneWork(_ => path, (_, _) => Task.FromResult<IReadOnlyList<RepositoryHere>>([new(@"C:\Atlas", new GitHubRepo("acme", "atlas"), "amy", "main")]), (_, _, _, _) =>
        {
            if (cutOff)
            {
                talks.Cancel();
            }

            return Task.FromResult(!cutOff);
        }, _time);
        await Should.ThrowAsync<OperationCanceledException>(() => work.IsDoneAsync(Lamp(), talks.Token));

        cutOff = false;
        (await work.IsDoneAsync(Lamp(), Ct)).ShouldBeTrue("nothing was found out before");
    }

    [Fact]
    public async Task Without_a_conversation_a_branch_or_a_repository_it_is_not()
    {
        var path = Transcript();
        IReadOnlyList<RepositoryHere> repositories = [new(@"C:\Atlas", new GitHubRepo("acme", "atlas"), "amy", "main")];
        DoneWork Work() => new(id => id == "lamp" ? path : null, (_, _) => Task.FromResult(repositories), (_, _, _, _) => Task.FromResult(true), _time);

        (await Work().IsDoneAsync(Lamp() with { Id = "other" }, Ct)).ShouldBeFalse();
        (await Work().IsDoneAsync(Lamp(), Ct)).ShouldBeFalse("no branch");
        Transcript("feature/lamp");
        (await Work().IsDoneAsync(Lamp(), Ct)).ShouldBeTrue();
        repositories = [];
        (await Work().IsDoneAsync(Lamp(), Ct)).ShouldBeFalse("no repository");
        File.Delete(path);
        (await Work().IsDoneAsync(Lamp(), Ct)).ShouldBeFalse("gone");
    }

    [Fact]
    public async Task What_was_offered_is_known_after_a_restart()
    {
        var file = Path.Combine(_folder, "raven", "offers.json");
        var offers = new OffersFile(file);
        offers.Has("lamp").ShouldBeFalse();

        offers.Add("lamp");
        for (var i = 0; i < OffersFile.Most - 1; i++)
        {
            offers.Add($"chat {i}");
        }

        await offers.FlushAsync();

        new OffersFile(file).Has("lamp").ShouldBeTrue();
        offers.Add("one more");
        offers.Has("lamp").ShouldBeFalse("the oldest go");
        await offers.FlushAsync();
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_begun_anew()
    {
        var file = Path.Combine(_folder, "offers.json");
        await File.WriteAllTextAsync(file, "{ no list", Ct);
        var offers = new OffersFile(file);

        offers.Has("lamp").ShouldBeFalse();
        offers.Add("lamp");
        offers.Has("lamp").ShouldBeTrue();
        await offers.FlushAsync();
        new OffersFile(file).Has("lamp").ShouldBeTrue();
    }
}
