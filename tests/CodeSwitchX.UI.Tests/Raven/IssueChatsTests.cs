using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#507: the chats Raven keeps for GitHub issues, known by a mark of the app's that outlives it. Which chat is marked: <see cref="RavenPanelViewModelTests"/>.</summary>
public sealed class IssueChatsTests
{
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly ListLogger<IssueChats> _log = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IssueChats Create() => new(_store, _log);

    private void Stored(params string[]? marked) => _store.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(marked);

    /// <summary>Every list that is saved, in order; the first save waits for <paramref name="first"/> when one is given.</summary>
    private List<string[]> Saves(Task? first = null)
    {
        List<string[]> saves = [];
        _store.SetAsync(SettingKeys.RavenIssueChats, Arg.Any<string[]>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            lock (saves)
            {
                saves.Add([.. call.Arg<string[]>()]);
                return saves.Count == 1 && first is not null ? first : Task.CompletedTask;
            }
        });
        return saves;
    }

    [Fact]
    public async Task A_chat_is_one_for_issues_once_it_is_marked_and_is_saved_as_that()
    {
        var saves = Saves();
        var issues = Create();
        issues.Has("s1").ShouldBeFalse();

        issues.Mark("s1");

        issues.Has("s1").ShouldBeTrue();
        issues.Has("S1").ShouldBeTrue("an id is the same in either case, as everywhere in the app");
        issues.Has("s2").ShouldBeFalse();
        await issues.PendingSave; // not awaited by the caller: a look before it ends fails on a busy machine
        saves.ShouldHaveSingleItem().ShouldBe(["s1"]);
    }

    /// <summary>That is what it is for: who started a chat is forgotten with the app, and by its title it was hardly ever found again.</summary>
    [Fact]
    public async Task A_marked_chat_is_known_after_a_restart()
    {
        Stored("s1", "s2");
        var saves = Saves();
        var issues = Create();

        await issues.LoadAsync(Ct);

        (issues.Has("s1"), issues.Has("s2"), issues.Has("s3")).ShouldBe((true, true, false));
        issues.Mark("s3");
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe(["s1", "s2", "s3"], "those before are kept with it");
    }

    /// <summary>Every job marks the chat it goes to: only the first is worth a write.</summary>
    [Fact]
    public async Task A_chat_marked_again_stays_as_it_is_and_is_not_saved_again()
    {
        Stored("s1");
        var saves = Saves();
        var issues = Create();
        await issues.LoadAsync(Ct);

        issues.Mark("s1");
        issues.Mark("S1");

        await issues.PendingSave;
        saves.ShouldBeEmpty();
        issues.Has("s1").ShouldBeTrue();
    }

    /// <summary>Nobody says that a chat is gone for good, so the list would grow for as long as the app is used.</summary>
    [Fact]
    public async Task Of_more_than_a_hundred_the_one_marked_first_is_dropped()
    {
        string[] hundred = [.. Enumerable.Range(1, 100).Select(n => $"s{n}")];
        Stored(hundred);
        var saves = Saves();
        var issues = Create();
        await issues.LoadAsync(Ct);
        hundred.ShouldAllBe(id => issues.Has(id));

        issues.Mark("one more");

        (issues.Has("s1"), issues.Has("s2"), issues.Has("s100"), issues.Has("one more")).ShouldBe((false, true, true, true));
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe([.. hundred[1..], "one more"]);
    }

    /// <summary>A chat marked before the saved ones were read, or as they are, is not lost to them, and is the newest.</summary>
    [Fact]
    public async Task What_was_marked_before_the_saved_ones_are_read_stays()
    {
        Stored([.. Enumerable.Range(1, 100).Select(n => $"s{n}")]);
        var saves = Saves();
        var issues = Create();
        issues.Mark("early");
        issues.Mark("s2");

        await issues.LoadAsync(Ct);

        (issues.Has("early"), issues.Has("s2"), issues.Has("s1"), issues.Has("s3")).ShouldBe((true, true, false, true));
        issues.Mark("late");
        await issues.PendingSave;
        saves[^1].ShouldBe([.. Enumerable.Range(4, 97).Select(n => $"s{n}"), "early", "s2", "late"], "the oldest first, and none twice");
    }

    [Fact]
    public async Task With_nothing_saved_no_chat_is_marked()
    {
        Stored(null);
        var issues = Create();

        await issues.LoadAsync(Ct);

        issues.Has("s1").ShouldBeFalse();
        _log.Entries.ShouldBeEmpty();
    }

    /// <summary>The app starts all the same, and the next issue starts a chat, as it did before.</summary>
    [Fact]
    public async Task Marks_that_cannot_be_read_are_none_and_that_is_logged()
    {
        _store.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns<Task<string[]?>>(_ => throw new InvalidOperationException("broken"));
        var issues = Create();

        await issues.LoadAsync(Ct);

        issues.Has("s1").ShouldBeFalse();
        var entry = _log.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldStartWith("The chats kept for GitHub issues could not be read");
        issues.Mark("s1");
        issues.Has("s1").ShouldBeTrue();
    }

    [Fact]
    public async Task A_mark_that_cannot_be_saved_holds_until_the_app_closes_and_that_is_logged()
    {
        _store.SetAsync(SettingKeys.RavenIssueChats, Arg.Any<string[]>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new IOException("disk full"));
        var issues = Create();

        Should.NotThrow(() => issues.Mark("s1"));
        await issues.PendingSave;

        issues.Has("s1").ShouldBeTrue();
        _log.Entries.Single(e => e.Level == LogLevel.Warning).Message.ShouldStartWith("The chats kept for GitHub issues could not be saved");
    }

    /// <summary>On threads of their own an earlier list could land over a later one, and a chat's mark would be gone after a restart.</summary>
    [Fact]
    public async Task Saves_run_one_after_another_and_the_last_has_every_mark()
    {
        var first = new TaskCompletionSource();
        var saves = Saves(first.Task);
        var issues = Create();

        issues.Mark("s1");
        issues.Mark("s2");
        SpinWait.SpinUntil(() => { lock (saves) { return saves.Count > 0; } }, TimeSpan.FromSeconds(30)).ShouldBeTrue();
        await Task.Delay(50, Ct);
        lock (saves)
        {
            saves.Count.ShouldBe(1, "the second save waits for the first");
        }

        first.SetResult();
        await issues.PendingSave;
        saves[^1].ShouldBe(["s1", "s2"]);
    }

    /// <summary>The mark hangs on how a brain words the job, which nothing but its prompt says: worded otherwise there, no chat would ever be marked.</summary>
    [Fact]
    public void Both_brains_are_told_to_begin_a_job_as_it_is_known_by()
    {
        foreach (var prompt in new[] { BrainSettings.SystemPrompt, BrainSettings.OverviewPrompt })
        {
            prompt.ShouldContain($"Send it the job with SendMessage, beginning with \"{IssueChats.JobStart}\"");
        }
    }

    [Theory]
    [InlineData("Run gh issue view 233 here and tell me in two sentences what it is about.", true)]
    [InlineData("Run gh issue list --search hotkey here and name what you find.", true)]
    [InlineData("\r\n  run GH Issue close 231 here and confirm in one sentence.", true)]
    [InlineData("Please run gh issue view 233 here.", false)]
    [InlineData("Run gh pr view 41 here.", false)]
    [InlineData("Run gh", false)]
    [InlineData("Fix issue 233.", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_job_for_an_issue_is_known_by_how_it_begins(string? message, bool isJob) => IssueChats.IsJob(message).ShouldBe(isJob);
}
