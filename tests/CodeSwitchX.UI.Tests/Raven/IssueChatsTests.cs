using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #507: the chats Raven keeps for GitHub issues, and for nothing else, known by a mark of the app's that outlives it. Which messages the panel tells of:
/// <see cref="RavenPanelViewModelTests"/>.
/// </summary>
public sealed class IssueChatsTests
{
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly ListLogger<IssueChats> _log = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IssueChats Create() => new(_bus, _store, _log);

    private void Stored(params string[]? marked) => _store.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(marked);

    /// <summary>A job for an issue has gone out to a chat that Raven started in this run.</summary>
    private static void Job(IssueChats issues, string id) => issues.Told(id, issueJob: true, startedByRaven: true);

    /// <summary>Something else has gone out to a chat: work, or a word on the issue it has read.</summary>
    private static void Work(IssueChats issues, string id) => issues.Told(id, issueJob: false, startedByRaven: true);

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
    public async Task A_chat_Raven_started_is_one_for_issues_once_it_was_given_a_job_and_is_saved_as_that()
    {
        var saves = Saves();
        var issues = Create();
        issues.Has("s1").ShouldBeFalse();

        Job(issues, "s1");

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
        Job(issues, "s3");
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe(["s1", "s2", "s3"], "those before are kept with it");
    }

    /// <summary>Every job says so of the chat it goes to: only the first is worth a write. After a restart nobody knows any more that Raven started the chat.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_chat_that_is_given_another_job_stays_as_it_is_and_is_not_saved_again(bool startedByRaven)
    {
        Stored("s1");
        var saves = Saves();
        var issues = Create();
        await issues.LoadAsync(Ct);

        issues.Told("s1", issueJob: true, startedByRaven);
        issues.Told("S1", issueJob: true, startedByRaven);

        await issues.PendingSave;
        saves.ShouldBeEmpty();
        issues.Has("s1").ShouldBeTrue();
    }

    /// <summary>
    /// "What is issue 12 about?", "have it fix that": from then on the chat has work in it, and the next issue's job would land in the middle of it. Also of one from
    /// an earlier run.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_chat_that_is_told_anything_else_is_one_for_issues_no_more_and_that_is_saved(bool fromAnEarlierRun)
    {
        Stored(fromAnEarlierRun ? ["s1", "s2"] : ["s2"]);
        var saves = Saves();
        var issues = Create();
        await issues.LoadAsync(Ct);
        if (!fromAnEarlierRun)
        {
            Job(issues, "s1");
        }

        issues.Told("S1", issueJob: false, startedByRaven: !fromAnEarlierRun);

        (issues.Has("s1"), issues.Has("s2")).ShouldBe((false, true));
        await issues.PendingSave;
        saves[^1].ShouldBe(["s2"]);
    }

    /// <summary>
    /// A chat with work in it stays one, whatever it is given after that: "Run gh issue comment 12" to the chat that mends the footer made it the chat for every issue
    /// from then on. In the run that starts a chat this is remembered, and in a later one nobody knows that Raven started it.
    /// </summary>
    [Theory]
    [InlineData("work first")]
    [InlineData("work in between")]
    public async Task A_chat_that_was_told_anything_else_is_not_marked_by_a_job(string order)
    {
        var saves = Saves();
        var issues = Create();
        if (order == "work in between")
        {
            Job(issues, "s1");
        }

        Work(issues, "s1");
        await issues.PendingSave;
        var before = saves.Count;

        Job(issues, "s1");
        Job(issues, "S1");

        issues.Has("s1").ShouldBeFalse();
        await issues.PendingSave;
        saves.Count.ShouldBe(before, "nothing has changed by them");
        Job(issues, "s2");
        issues.Has("s2").ShouldBeTrue("another chat's work is not this one's");
    }

    /// <summary>Told so by mistake, one of the user's own chats would get every job after this one as well.</summary>
    [Fact]
    public async Task A_chat_Raven_did_not_start_is_not_marked_by_a_job()
    {
        var saves = Saves();
        var issues = Create();

        issues.Told("s1", issueJob: true, startedByRaven: false);

        issues.Has("s1").ShouldBeFalse();
        await issues.PendingSave;
        saves.ShouldBeEmpty();
    }

    /// <summary>A message of another session's as the chat's prompt has it.</summary>
    /// <param name="before">What Claude Code puts before it, by where the chat was.</param>
    private static string FromAnotherSession(string message, string before = "Another Claude session sent a message:", string sender = " from=\"uds:x\"") =>
        $"{before}\n<cross-session-message{sender} from-name=\"raven-72\" from-mode=\"prompting\">\n{message}\n</cross-session-message>";

    /// <summary>The prompt is submitted in the chat, and its hook tells the app.</summary>
    private void Submits(string chat, string? prompt, string? agent = null) => _bus.Publish(new HookEventReceived(new HookEvent
    {
        SessionId = chat, EventName = "UserPromptSubmit", Signal = SessionSignal.PromptSubmit, At = DateTimeOffset.UnixEpoch, Prompt = prompt, AgentId = agent,
    }));

    public static TheoryData<string, string?, string?, bool> Prompts() => new()
    {
        { "the user's work", "Fix it, and run the tests.", null, false },
        { "with a file open in VS Code", "<ide_opened_file>The user opened the file a.cs in the IDE. This may or may not be related to the current task.</ide_opened_file>\nFix it.", null, false },
        { "pasted", "<pasted_content id=\"a1\">\nthe export forgets the last page\n</pasted_content id=\"a1\">\nfix this", null, false },
        { "a command of their own", "/fix-issue 12", null, false },
        { "a job for an issue that they type", "run gh issue view 13 here", null, true },
        { "one with a file open", "<ide_opened_file>The user opened the file a.cs in the IDE.</ide_opened_file>\nRun gh issue view 13 here.", null, true },
        { "a file open, and no words", "<ide_opened_file>The user opened the file a.cs in the IDE.</ide_opened_file>", null, true },
        { "Raven's job", FromAnotherSession("Run gh issue view 12 here and tell me in two sentences what it is about."), null, true },
        { "Raven's work, which the panel tells of as it goes out", FromAnotherSession("Fix it."), null, true },
        { "another chat's message, which has no sender", FromAnotherSession("Fix it.", sender: ""), null, true },
        { "one that came while the chat worked", FromAnotherSession("Fix it.", before: "Another Claude session sent a message while you were working:"), null, true },
        { "a keep-alive ping", FromAnotherSession(KeepAlive.Text), null, true },
        { "a background job's end", "<task-notification>\n<task-id>b1</task-id>\n<status>completed</status>\n</task-notification>", null, true },
        { "a sub-agent's prompt", "Fix it.", "agent-1", true },
        { "a picture alone", null, null, true },
    };

    /// <summary>
    /// The ledger has the prompt of a turn's last reply alone, so work that began a background job, or was compacted on the way, left the mark. Its hook tells of a
    /// prompt as it is sent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Prompts))]
    public async Task What_the_user_types_into_a_chat_takes_its_mark_away_as_they_send_it(string what, string? prompt, string? agent, bool kept)
    {
        Stored("s1", "s2");
        var saves = Saves();
        using var issues = Create();
        await issues.LoadAsync(Ct);

        Submits("S1", prompt, agent);

        (issues.Has("s1"), issues.Has("s2")).ShouldBe((kept, true), what);
        await issues.PendingSave;
        saves.Count.ShouldBe(kept ? 0 : 1);
    }

    /// <summary>And a job that Raven gives the chat after that marks it no more.</summary>
    [Fact]
    public void A_chat_the_user_has_typed_work_into_is_not_marked_by_a_job()
    {
        using var issues = Create();
        Submits("s1", "Mend the footer.");

        Job(issues, "s1");

        issues.Has("s1").ShouldBeFalse();
    }

    [Fact]
    public void With_the_end_of_the_app_no_prompt_is_heard_any_more()
    {
        var issues = Create();
        Job(issues, "s1");

        issues.Dispose();
        Submits("s1", "Fix it.");

        issues.Has("s1").ShouldBeTrue();
    }

    /// <summary>Most messages go to chats that never were for issues: nothing is written for them.</summary>
    [Fact]
    public async Task Work_for_a_chat_that_is_not_marked_saves_nothing()
    {
        Stored("s1");
        var saves = Saves();
        var issues = Create();
        await issues.LoadAsync(Ct);

        Work(issues, "s2");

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

        Job(issues, "one more");

        (issues.Has("s1"), issues.Has("s2"), issues.Has("s100"), issues.Has("one more")).ShouldBe((false, true, true, true));
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe([.. hundred[1..], "one more"]);
    }

    /// <summary>
    /// What each chat was last asked before this run the panel takes from the ledger as it is made, which is before the shell has the saved marks read. A chat that was
    /// asked for work is not marked by them then, and is saved without its mark. Until they are read nothing is saved: that would take the marks of all the others.
    /// That a job is told before them cannot be: it takes a question of the user's, and the shell reads them before its window shows.
    /// </summary>
    [Fact]
    public async Task A_chat_known_to_have_work_in_it_before_the_saved_marks_are_read_is_not_marked_by_them()
    {
        Stored("s1", "s2", "s3");
        var saves = Saves();
        var issues = Create();
        Work(issues, "S2");
        Work(issues, "s4");
        await issues.PendingSave;
        saves.ShouldBeEmpty();

        await issues.LoadAsync(Ct);

        (issues.Has("s1"), issues.Has("s2"), issues.Has("s3")).ShouldBe((true, false, true));
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe(["s1", "s3"]);
    }

    /// <summary>So is one that is given work while they are being read: what counts is what is known when they are there, and not when the read began.</summary>
    [Fact]
    public async Task A_chat_that_is_given_work_while_the_saved_marks_are_read_is_not_marked_by_them()
    {
        var read = new TaskCompletionSource<string[]?>();
        _store.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(read.Task);
        var saves = Saves();
        using var issues = Create();
        var loading = issues.LoadAsync(Ct);
        Work(issues, "s2");

        read.SetResult(["s1", "s2"]);
        await loading;

        (issues.Has("s1"), issues.Has("s2")).ShouldBe((true, false));
        await issues.PendingSave;
        saves.ShouldHaveSingleItem().ShouldBe(["s1"]);
    }

    /// <summary>Most starts are so: what the ledger tells is of chats that were never marked, and nothing is written for them.</summary>
    [Fact]
    public async Task Marks_that_are_read_as_they_were_saved_are_not_saved_again()
    {
        Stored("s1", "s2");
        var saves = Saves();
        var issues = Create();
        Work(issues, "s4");

        await issues.LoadAsync(Ct);

        await issues.PendingSave;
        saves.ShouldBeEmpty();
        (issues.Has("s1"), issues.Has("s2")).ShouldBe((true, true));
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
        Job(issues, "s1");
        issues.Has("s1").ShouldBeTrue();
    }

    [Fact]
    public async Task A_mark_that_cannot_be_saved_holds_until_the_app_closes_and_that_is_logged()
    {
        _store.SetAsync(SettingKeys.RavenIssueChats, Arg.Any<string[]>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new IOException("disk full"));
        var issues = Create();

        Should.NotThrow(() => Job(issues, "s1"));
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

        Job(issues, "s1");
        Job(issues, "s2");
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
            prompt.ShouldContain($"Send it the job, in the way it is told something, beginning with \"{IssueChats.JobStart}\"");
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
