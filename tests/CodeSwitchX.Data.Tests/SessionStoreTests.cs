using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Data.Tests;

public class SessionStoreTests : IAsyncLifetime
{
    private readonly SqliteFixture _db = new();
    private ISessionStore _store = null!;
    private readonly DateTimeOffset _now = new(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync()
    {
        await _db.InitializeAsync();
        _store = _db.Get<ISessionStore>();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private SessionSnapshot Snapshot(string id, SessionState state, DateTimeOffset lastEvent) => new()
    {
        SessionId = id,
        State = state,
        StartedAt = lastEvent.AddMinutes(-10),
        LastEventAt = lastEvent,
        StateSince = lastEvent,
        Title = "Title " + id,
        Model = "claude-sonnet-5",
        LatestContext = new TokenUsage(1, 2, 3, 4, 0),
    };

    [Fact]
    public async Task Upsert_inserts_then_updates_by_session_id()
    {
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Working, _now))], TestContext.Current.CancellationToken);
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now.AddMinutes(1)))], TestContext.Current.CancellationToken);

        var records = await _store.GetActiveSinceAsync(_now.AddHours(-1), TestContext.Current.CancellationToken);

        var record = records.ShouldHaveSingleItem();
        record.State.ShouldBe(SessionState.Idle);
        record.LastEventAt.ShouldBe(_now.AddMinutes(1));
        record.ToSnapshot().LatestContext.ShouldBe(new TokenUsage(1, 2, 3, 4, 0));
    }

    /// <summary>A chat quiet for longer than the restore window is not restored, so when it becomes active again the engine starts it over.</summary>
    private SessionSnapshot FreshStart(string id, string? title) => new()
    {
        SessionId = id,
        State = SessionState.Working,
        StartedAt = _now,
        LastEventAt = _now,
        StateSince = _now,
        Title = title,
    };

    [Fact]
    public async Task Upsert_keeps_a_renamed_title_and_the_first_start_when_the_chat_comes_back_as_a_fresh_snapshot()
    {
        var renamed = Snapshot("s1", SessionState.Idle, _now.AddDays(-2)) with { Title = "Auth refactor", TitleLocked = true };
        await _store.UpsertAsync([SessionRecord.FromSnapshot(renamed)], TestContext.Current.CancellationToken);

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", "fix the login bug"))], TestContext.Current.CancellationToken);

        var record = (await _store.GetActiveSinceAsync(_now.AddHours(-1), TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        record.Title.ShouldBe("Auth refactor");
        record.TitleLocked.ShouldBeTrue();
        record.StartedAt.ShouldBe(renamed.StartedAt);
        record.State.ShouldBe(SessionState.Working, "the rest of the row still follows the live chat");
        record.LastEventAt.ShouldBe(_now);
    }

    [Fact]
    public async Task Upsert_keeps_the_stored_title_when_a_fresh_snapshot_has_none_yet()
    {
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now.AddDays(-2)))], TestContext.Current.CancellationToken);

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null))], TestContext.Current.CancellationToken);

        (await _store.GetActiveSinceAsync(_now.AddHours(-1), TestContext.Current.CancellationToken)).ShouldHaveSingleItem().Title.ShouldBe("Title s1");
    }

    [Fact]
    public async Task Upsert_takes_a_newer_title_unless_only_the_stored_one_is_a_rename()
    {
        await _store.UpsertAsync([
            SessionRecord.FromSnapshot(Snapshot("auto", SessionState.Idle, _now)),
            SessionRecord.FromSnapshot(Snapshot("renamed", SessionState.Idle, _now) with { Title = "Old name", TitleLocked = true }),
        ], TestContext.Current.CancellationToken);

        await _store.UpsertAsync([
            SessionRecord.FromSnapshot(Snapshot("auto", SessionState.Idle, _now) with { Title = "Newer summary" }),
            SessionRecord.FromSnapshot(Snapshot("renamed", SessionState.Idle, _now) with { Title = "New name", TitleLocked = true }),
        ], TestContext.Current.CancellationToken);

        var titles = (await _store.GetActiveSinceAsync(_now.AddHours(-1), TestContext.Current.CancellationToken)).ToDictionary(r => r.Id, r => r.Title);
        titles["auto"].ShouldBe("Newer summary");
        titles["renamed"].ShouldBe("New name");
    }

    [Fact]
    public async Task GetActiveSince_filters_on_last_event_time()
    {
        await _store.UpsertAsync([
            SessionRecord.FromSnapshot(Snapshot("old", SessionState.Ended, _now.AddDays(-3))),
            SessionRecord.FromSnapshot(Snapshot("new", SessionState.Idle, _now)),
        ], TestContext.Current.CancellationToken);

        (await _store.GetActiveSinceAsync(_now.AddDays(-1), TestContext.Current.CancellationToken)).Select(r => r.Id).ShouldBe(["new"]);
    }

    /// <summary>
    /// #276/#278: a window's last use is the latest stored use of its chats, the one the Yard sees live. A chat without one
    /// (only started, reloaded or ended) and a session that never held a conversation tell none.
    /// </summary>
    [Fact]
    public async Task Last_use_by_workspace_is_the_latest_stored_use_of_its_chats()
    {
        Guid app = Guid.NewGuid(), shop = Guid.NewGuid(), ghostly = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;
        await _store.UpsertAsync([
            // Used three hours ago, its window reloaded just now.
            SessionRecord.FromSnapshot(Snapshot("a1", SessionState.Idle, _now) with { WorkspaceId = app, LastUseAt = _now.AddHours(-3) }),
            SessionRecord.FromSnapshot(Snapshot("a2", SessionState.Idle, _now.AddDays(-5)) with { WorkspaceId = app, LastUseAt = _now.AddDays(-5) }),
            // Only started.
            SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now) with { WorkspaceId = shop }),
            SessionRecord.FromSnapshot(Snapshot("g1", SessionState.Ended, _now) with { WorkspaceId = ghostly, LastUseAt = _now, Title = null, LatestContext = TokenUsage.Zero }),
        ], ct);

        var lastUse = await _store.GetLastUseByWorkspaceAsync(ct);

        lastUse.ShouldBe(new Dictionary<Guid, DateTimeOffset> { [app] = _now.AddHours(-3) });
    }

    /// <summary>#522: a chat too old to be restored is still known by the workspace it was in.</summary>
    [Fact]
    public async Task Workspaces_of_chats_are_those_they_were_stored_with()
    {
        Guid app = Guid.NewGuid(), shop = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;
        await _store.UpsertAsync([
            SessionRecord.FromSnapshot(Snapshot("old", SessionState.Stale, _now.AddDays(-9)) with { WorkspaceId = app }),
            SessionRecord.FromSnapshot(Snapshot("new", SessionState.Idle, _now) with { WorkspaceId = shop }),
            SessionRecord.FromSnapshot(Snapshot("nowhere", SessionState.Idle, _now)),
            SessionRecord.FromSnapshot(Snapshot("not asked for", SessionState.Idle, _now) with { WorkspaceId = shop }),
        ], ct);

        var workspaces = await _store.GetWorkspacesOfAsync(["old", "new", "nowhere", "never stored"], ct);

        workspaces.ShouldBe(new Dictionary<string, Guid> { ["old"] = app, ["new"] = shop }, ignoreOrder: true);
    }

    [Fact]
    public async Task The_conversations_of_a_workspace_are_its_chats_in_which_something_was_said_the_latest_used_first()
    {
        var ct = TestContext.Current.CancellationToken;
        var (app, shop) = (Guid.NewGuid(), Guid.NewGuid());
        SessionSnapshot In(Guid? workspace, string id, int daysAgo) =>
            Snapshot(id, SessionState.Ended, _now.AddDays(-daysAgo)) with { WorkspaceId = workspace, TranscriptPath = $@"c:\chats\{id}.jsonl", LastUseAt = _now.AddDays(-daysAgo) };
        await _store.UpsertAsync([.. new[]
        {
            In(app, "old", 40),
            In(app, "new", 1),
            In(app, "no use known", 0) with { LastEventAt = _now.AddDays(-3), LastUseAt = null },
            In(app, "opened again, not used", 0) with { LastUseAt = _now.AddDays(-5) },
            In(shop, "another's", 1),
            In(null, "nowhere", 1),
            In(app, "without a title", 1) with { Title = null },
            In(app, "without a file", 1) with { TranscriptPath = null },
        }.Select(SessionRecord.FromSnapshot)], ct);

        (await _store.FindAsync("old", ct)).ShouldNotBeNull().TranscriptPath.ShouldBe(@"c:\chats\old.jsonl");
        (await _store.FindAsync("never stored", ct)).ShouldBeNull();
        var chats = await _store.GetConversationsOfAsync(app, ct);

        chats.Select(c => c.Id).ShouldBe(["new", "no use known", "opened again, not used", "old"]);
        chats[0].ShouldBe(new EarlierChat("new", "Title new", app, _now.AddDays(-1), @"c:\chats\new.jsonl"));
        chats[1].LastUsedAt.ShouldBe(_now.AddDays(-3));
    }

    [Fact]
    public async Task Upsert_keeps_the_later_last_use_when_the_chat_comes_back_as_a_fresh_snapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now.AddDays(-2)) with { LastUseAt = _now.AddDays(-2) })], ct);

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { State = SessionState.Idle })], ct);
        (await _store.GetActiveSinceAsync(_now.AddHours(-1), ct)).ShouldHaveSingleItem().LastUseAt.ShouldBe(_now.AddDays(-2), "a reload is no use");

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { LastUseAt = _now })], ct);
        (await _store.GetActiveSinceAsync(_now.AddHours(-1), ct)).ShouldHaveSingleItem().LastUseAt.ShouldBe(_now);
    }

    [Fact]
    public async Task Upsert_keeps_the_later_last_request_when_the_chat_comes_back_as_a_fresh_snapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now.AddMinutes(-30)) with { LastRequestAt = _now.AddMinutes(-30) })], ct);

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { State = SessionState.Idle })], ct);
        (await _store.GetActiveSinceAsync(_now.AddHours(-1), ct)).ShouldHaveSingleItem().LastRequestAt.ShouldBe(_now.AddMinutes(-30), "a reload asks nothing of the cache");

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { LastRequestAt = _now })], ct);
        (await _store.GetActiveSinceAsync(_now.AddHours(-1), ct)).ShouldHaveSingleItem().LastRequestAt.ShouldBe(_now);
    }

    /// <summary>#499: a turn no hook told of is known by it alone, and was forgotten at the next start.</summary>
    [Fact]
    public async Task Upsert_keeps_the_later_last_request_that_was_a_use_when_the_chat_comes_back_as_a_fresh_snapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        async Task<DateTimeOffset?> StoredAsync() => (await _store.GetActiveSinceAsync(_now.AddHours(-1), ct)).ShouldHaveSingleItem().ToSnapshot().LastUseRequestAt;
        await _store.UpsertAsync([SessionRecord.FromSnapshot(Snapshot("s1", SessionState.Idle, _now.AddMinutes(-30)) with { LastUseRequestAt = _now.AddMinutes(-30) })], ct);
        (await StoredAsync()).ShouldBe(_now.AddMinutes(-30));

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { State = SessionState.Idle })], ct);
        (await StoredAsync()).ShouldBe(_now.AddMinutes(-30), "a reload is no use");

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { LastUseRequestAt = _now.AddMinutes(-40) })], ct);
        (await StoredAsync()).ShouldBe(_now.AddMinutes(-30), "lines read late move nothing back");

        await _store.UpsertAsync([SessionRecord.FromSnapshot(FreshStart("s1", title: null) with { LastUseRequestAt = _now })], ct);
        (await StoredAsync()).ShouldBe(_now);
    }

    [Fact]
    public async Task Events_append_query_newest_first_and_prune()
    {
        await _store.AppendEventsAsync([
            new SessionEventRecord { SessionId = "s1", Kind = "PreToolUse", ToolName = "Bash", At = _now.AddDays(-20) },
            new SessionEventRecord { SessionId = "s1", Kind = "Stop", At = _now },
            new SessionEventRecord { SessionId = "s2", Kind = "Stop", At = _now },
        ], TestContext.Current.CancellationToken);

        var events = await _store.GetEventsAsync("s1", limit: 10, ct: TestContext.Current.CancellationToken);
        events.Select(e => e.Kind).ShouldBe(["Stop", "PreToolUse"]);

        (await _store.PruneEventsAsync(_now.AddDays(-14), TestContext.Current.CancellationToken)).ShouldBe(1);
        (await _store.GetEventsAsync("s1", limit: 10, ct: TestContext.Current.CancellationToken)).Count.ShouldBe(1);
    }
}
