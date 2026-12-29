using CodeSwitchX.Chats;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>A chat's conversation as it is shown (#516).</summary>
public sealed class ChatViewModelTests : IDisposable
{
    private const string RavensSocket = @"\\.\pipe\LOCAL\cc-msg-raven";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "csx-chat-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-27T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly string _path;

    public ChatViewModelTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "s1.jsonl");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ChatViewModel Chat(int pageBytes = 4 * 1024 * 1024) => new("s1", new ConversationFile(_path, pageBytes), socket => socket == RavensSocket,
        new OneAtATimeDispatcher(), _time, NullLogger<ChatViewModel>.Instance);

    private void Write(params string[] lines) => File.AppendAllLines(_path, lines);

    private static IEnumerable<string> Many(int from, int count) => Enumerable.Range(from, count).Select(i => Lines.Prompt("line " + i, "u" + i));

    private static string[] TextsOf(ChatViewModel chat) => [.. chat.Items.Select(i => i.Text)];

    /// <summary>A tick after another until it holds: one is passed over while the last still reads.</summary>
    private Task TickUntilAsync(Func<bool> condition) => Patience.Shared.UntilAsync(() =>
    {
        _time.Advance(ChatViewModel.LookInterval);
        return condition();
    });

    [Fact]
    public async Task The_newest_page_is_shown_and_older_ones_on_demand()
    {
        Write([.. Many(0, 200)]);
        using var chat = Chat(pageBytes: 8 * 1024);

        await chat.LoadAsync(CancellationToken.None);

        chat.IsLoading.ShouldBeFalse();
        chat.HasOlder.ShouldBeTrue();
        TextsOf(chat)[^1].ShouldBe("line 199");
        var shown = chat.Items.Count;
        shown.ShouldBeLessThan(200);

        await chat.LoadOlderAsync();

        chat.Items.Count.ShouldBeGreaterThan(shown);
        TextsOf(chat).ShouldBe([.. Enumerable.Range(200 - chat.Items.Count, chat.Items.Count).Select(i => "line " + i)], "in the order of the conversation");

        while (chat.HasOlder)
        {
            await chat.LoadOlderAsync();
        }

        chat.Items.Count.ShouldBe(200);
        await chat.LoadOlderAsync();
        chat.Items.Count.ShouldBe(200);
    }

    [Fact]
    public async Task The_mark_of_what_came_while_closed_stands_before_the_first_of_it()
    {
        var closed = _time.GetUtcNow() - TimeSpan.FromHours(1);
        // One line a second, the app closed before the 50th and started again before the 150th.
        Write([.. Enumerable.Range(0, 200).Select(i => Lines.Prompt("line " + i, "u" + i, at: closed.AddSeconds(i)))]);
        using var chat = Chat(pageBytes: 8 * 1024);
        chat.MarkClosed(closed.AddSeconds(49.5), closed.AddSeconds(149.5));

        await chat.LoadAsync(CancellationToken.None);
        while (chat.HasOlder)
        {
            chat.Items.Count(i => i.IsFirstWhileClosed).ShouldBeLessThanOrEqualTo(1);
            await chat.LoadOlderAsync();
        }

        chat.Items.Single(i => i.IsFirstWhileClosed).Text.ShouldBe("line 50");
    }

    [Fact]
    public async Task Nothing_written_meanwhile_has_no_mark()
    {
        Write(Lines.Prompt("before", "u1", at: _time.GetUtcNow() - TimeSpan.FromHours(3)));
        using var chat = Chat();
        chat.MarkClosed(_time.GetUtcNow() - TimeSpan.FromHours(1), _time.GetUtcNow());
        await chat.LoadAsync(CancellationToken.None);

        Write(Lines.Prompt("after", "u2", at: _time.GetUtcNow() + TimeSpan.FromSeconds(5)));
        await TickUntilAsync(() => chat.Items.Count == 2);

        chat.Items.ShouldAllBe(i => !i.IsFirstWhileClosed);
    }

    [Fact]
    public async Task What_the_chat_writes_on_comes_within_a_tick()
    {
        Write(Lines.Prompt("Fix the lamp"));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);

        Write(Lines.Answer("It is on."));
        await TickUntilAsync(() => chat.Items.Count == 2);

        TextsOf(chat).ShouldBe(["Fix the lamp", "It is on."]);
    }

    [Fact]
    public async Task A_step_done_changes_in_place()
    {
        Write(Lines.Bash("t1", "dotnet build", "Build it"), Lines.Answer("Meanwhile."));
        using var chat = Chat();
        chat.IsAtWork = true;
        await chat.LoadAsync(CancellationToken.None);
        var step = chat.Items[0];
        step.State.ShouldBe(StepState.Running);
        step.IsExpanded = true;

        Write(Lines.Result("t1", "0 errors"));
        await TickUntilAsync(() => step.State == StepState.Done);

        chat.Items.Count.ShouldBe(2);
        chat.Items[0].ShouldBeSameAs(step);
        step.Result.ShouldBe("0 errors");
        step.IsExpanded.ShouldBeTrue("what the user opened stays open");
    }

    /// <summary>A chat stopped in the middle of a step never writes its end.</summary>
    [Fact]
    public async Task A_step_without_an_end_runs_only_while_its_chat_is_at_work()
    {
        Write(Lines.Bash("t1", "dotnet build"));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        chat.Items[0].State.ShouldBeNull();

        chat.IsAtWork = true;
        chat.Items[0].State.ShouldBe(StepState.Running);

        chat.IsAtWork = false;
        chat.Items[0].State.ShouldBeNull();
    }

    [Fact]
    public async Task A_cut_file_is_shown_as_it_is_now()
    {
        Write(Lines.Prompt("one", "u1"), Lines.Prompt("two", "u2"), Lines.Prompt("three", "u3"));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        var first = chat.Items[0];

        File.WriteAllLines(_path, [Lines.Prompt("one", "u1"), Lines.Prompt("other", "u4")]);
        await TickUntilAsync(() => chat.Items.Count == 2);

        TextsOf(chat).ShouldBe(["one", "other"]);
        chat.Items[0].ShouldBeSameAs(first);
    }

    [Fact]
    public async Task A_chat_with_no_conversation_says_so_until_it_has_one()
    {
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        chat.Problem.ShouldBe("This chat has no conversation yet.");

        Write(Lines.Prompt("Hello"));
        await TickUntilAsync(() => chat.Items.Count == 1);

        chat.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_said_and_tried_again()
    {
        Write(Lines.Prompt("Hello"));
        using var chat = Chat();
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await chat.LoadAsync(CancellationToken.None);
            chat.Problem.ShouldNotBeNull().ShouldStartWith("The conversation could not be read");
            chat.IsLoading.ShouldBeFalse();
        }

        await TickUntilAsync(() => chat.Items.Count == 1);
        chat.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task Closed_while_it_loads_it_shows_nothing()
    {
        Write(Lines.Prompt("Hello"));
        var ui = new HeldDispatcher();
        var chat = new ChatViewModel("s1", new ConversationFile(_path), _ => false, ui, _time, NullLogger<ChatViewModel>.Instance);

        var loading = chat.LoadAsync(CancellationToken.None);
        await Patience.Shared.UntilAsync(() => ui.Held > 0);
        chat.Dispose();
        ui.Release();
        await Patience.Shared.WithinAsync(loading);

        chat.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Ravens_messages_are_named_as_Ravens()
    {
        Write(Lines.Prompt("mine"), Lines.FromOther("from Raven", RavensSocket, "p1"), Lines.FromOther("from a chat", id: "p2"));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);

        chat.Items.Select(i => i.Sender).ShouldBe(["You", "Raven", "Another chat"]);
        chat.Items.Select(i => i.IsMine).ShouldBe([true, false, false]);
    }

    [Fact]
    public async Task A_change_shows_twelve_lines_of_its_diff_and_all_on_a_click()
    {
        Write(Lines.Tool("t1", "Edit", new { file_path = @"C:\repo\Lamp.cs", old_string = "a", new_string = "b" }),
            Lines.Result("t1", "done", toolUseResult: new
            {
                filePath = @"C:\repo\Lamp.cs",
                structuredPatch = new[] { new { oldStart = 1, oldLines = 20, newStart = 1, newLines = 20, lines = Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? "+" : "-") + i).ToArray() } },
            }));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        var change = chat.Items.ShouldHaveSingleItem();

        change.FileName.ShouldBe("Lamp.cs");
        change.Counts.ShouldBe("+10 −10");
        change.DiffLines.Count.ShouldBe(12);
        change.MoreLines.ShouldBe("Show all 20 lines");

        change.ToggleCommand.Execute(null);

        change.DiffLines.Count.ShouldBe(20);
        change.MoreLines.ShouldBe("Show less");
    }

    /// <summary>A minified file, or a log pasted whole: laid out in full, each would hold the app for seconds.</summary>
    [Fact]
    public async Task Very_long_texts_are_cut_and_say_so()
    {
        Write(Lines.Prompt(new string('p', 60_000)), Lines.Tool("t1", "Write", new { file_path = @"C:\repo\lamp.min.js", content = "x" }),
            Lines.Result("t1", "done", toolUseResult: new { content = new string('m', 100_000), structuredPatch = Array.Empty<object>() }));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);

        chat.Items[0].Text.Length.ShouldBeLessThan(50_100);
        chat.Items[0].Text.ShouldEndWith("⋯ 10,000 more characters");
        var line = chat.Items[1].DiffLines.ShouldHaveSingleItem();
        line.Text.Length.ShouldBeLessThan(2_100);
        line.Text.ShouldEndWith("⋯ 98,001 more characters");
        line.Kind.ShouldBe('+');
    }

    /// <summary>Many long lines are as much to lay out as one that is too long.</summary>
    [Fact]
    public async Task A_change_of_many_long_lines_is_cut_too()
    {
        Write(Lines.Tool("t1", "Write", new { file_path = @"C:\repo\data.csv", content = "x" }),
            Lines.Result("t1", "done", toolUseResult: new { content = string.Join('\n', Enumerable.Repeat(new string('d', 999), 1000)), structuredPatch = Array.Empty<object>() }));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        var change = chat.Items.ShouldHaveSingleItem();

        change.ToggleCommand.Execute(null);

        change.DiffLines.Count.ShouldBe(201);
        change.DiffLines[^1].Text.ShouldBe("⋯ 800 more lines");
        change.Counts.ShouldBe("+1000 −0");
    }

    /// <summary>Keeps what is posted until it is let go.</summary>
    private sealed class HeldDispatcher : CodeSwitchX.UI.Infrastructure.IUiDispatcher
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _held = new();

        public int Held => _held.Count;

        public void Post(Action action) => _held.Enqueue(action);

        public void Post<T>(Action<T> action, T state) => _held.Enqueue(() => action(state));

        public void Release()
        {
            while (_held.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    [Fact]
    public async Task Pointing_loads_older_pages_until_the_item_is_there()
    {
        Write([.. Many(0, 400)]);
        using var chat = Chat(pageBytes: 8 * 1024);
        await chat.LoadAsync(CancellationToken.None);
        var id = "";
        using (var all = Chat())
        {
            await all.LoadAsync(CancellationToken.None);
            id = all.Items[200].Id;
        }

        chat.Items.ShouldNotContain(i => i.Id == id);
        var older = chat.LoadOlderAsync(); // the view fetches at the same time

        (await Patience.Shared.WithinAsync(chat.PointAtAsync(id, CancellationToken.None))).ShouldBeTrue();
        await older;

        chat.Items.Where(i => i.IsPointedAt).ShouldHaveSingleItem().Text.ShouldBe("line 200");
        _time.Advance(ChatViewModel.PointedFor);
        await Patience.Shared.UntilAsync(() => !chat.Items.Any(i => i.IsPointedAt)); // it may stand behind a look, on another thread
    }

    [Fact]
    public async Task What_is_not_in_the_chat_cannot_be_pointed_at()
    {
        Write([.. Many(0, 200)]);
        using var chat = Chat(pageBytes: 8 * 1024);
        await chat.LoadAsync(CancellationToken.None);

        (await Patience.Shared.WithinAsync(chat.PointAtAsync("gone", CancellationToken.None))).ShouldBeFalse();
        chat.Dispose();
        (await Patience.Shared.WithinAsync(chat.PointAtAsync(chat.Items[^1].Id, CancellationToken.None))).ShouldBeFalse("nobody looks at it");
    }

    /// <summary>Pointed at as soon as it is opened: the first page is on its way.</summary>
    [Fact]
    public async Task Pointing_waits_for_the_first_page_and_for_a_file_that_is_not_there_it_ends()
    {
        Write(Lines.Prompt("one"), Lines.Bash("t1", "dotnet test"), Lines.Result("t1", "2 failed", error: true));
        using var chat = Chat();
        var pointing = chat.PointAtAsync("t1", CancellationToken.None);
        pointing.IsCompleted.ShouldBeFalse();

        await chat.LoadAsync(CancellationToken.None);

        (await Patience.Shared.WithinAsync(pointing)).ShouldBeTrue();
        chat.Items[1].IsExpanded.ShouldBeTrue("a step is shown with what came of it");
        File.Delete(_path);
        using var none = Chat();
        await none.LoadAsync(CancellationToken.None);
        (await Patience.Shared.WithinAsync(none.PointAtAsync("t1", CancellationToken.None))).ShouldBeFalse();
    }

    [Fact]
    public async Task Of_two_places_pointed_at_the_last_has_the_frame_for_its_whole_time()
    {
        Write(Lines.Prompt("one", "u1"), Lines.Prompt("two", "u2"));
        using var chat = Chat();
        await chat.LoadAsync(CancellationToken.None);
        await chat.PointAtAsync(chat.Items[0].Id, CancellationToken.None);
        _time.Advance(ChatViewModel.PointedFor / 2);

        await chat.PointAtAsync(chat.Items[1].Id, CancellationToken.None);
        chat.Items[0].IsPointedAt.ShouldBeFalse();
        _time.Advance(ChatViewModel.PointedFor * 0.75);
        chat.Items[1].IsPointedAt.ShouldBeTrue();

        _time.Advance(ChatViewModel.PointedFor);
        chat.Items[1].IsPointedAt.ShouldBeFalse();
    }

    /// <summary>A place taken back meanwhile stands nowhere: a transcript of hundreds of MB is not loaded into the window to find that out.</summary>
    [Fact]
    public async Task What_is_not_found_in_the_newest_pages_is_not_looked_for_in_all_of_them()
    {
        Write([.. Many(0, 2_000)]);
        using var chat = Chat(pageBytes: 8 * 1024);
        await chat.LoadAsync(CancellationToken.None);
        var page = chat.Items.Count;

        (await Patience.Shared.WithinAsync(chat.PointAtAsync("gone", CancellationToken.None))).ShouldBeFalse();

        chat.HasOlder.ShouldBeTrue();
        chat.Items.Count.ShouldBeInRange(page * 4, page * 8);
    }

    [Fact]
    public async Task Nothing_is_pointed_at_for_somebody_who_waits_no_longer()
    {
        Write(Lines.Prompt("one", "u1"));
        using var chat = Chat();
        using var given = new CancellationTokenSource();
        var pointing = chat.PointAtAsync("u1", given.Token);
        given.Cancel();

        await chat.LoadAsync(CancellationToken.None);

        await Should.ThrowAsync<OperationCanceledException>(() => Patience.Shared.WithinAsync(pointing));
        chat.Items.ShouldNotContain(i => i.IsPointedAt);
    }

    /// <summary>The window was busy when it was asked for, and by the time it gets to it Raven has said that it did not work.</summary>
    [Fact]
    public async Task Given_up_before_the_window_gets_to_it_nothing_is_pointed_at()
    {
        Write(Lines.Prompt("one", "u1"));
        var window = new HeldDispatcher();
        using var chat = new ChatViewModel("s1", new ConversationFile(_path), _ => false, window, _time, NullLogger<ChatViewModel>.Instance);
        var loading = chat.LoadAsync(CancellationToken.None);
        await Patience.Shared.UntilAsync(() =>
        {
            window.Release();
            return loading.IsCompleted;
        });
        using var given = new CancellationTokenSource();
        var pointing = chat.PointAtAsync(chat.Items[0].Id, given.Token);
        await Patience.Shared.UntilAsync(() => window.Held > 0);
        given.Cancel();

        window.Release();

        await Should.ThrowAsync<OperationCanceledException>(() => Patience.Shared.WithinAsync(pointing));
        chat.Items.ShouldNotContain(i => i.IsPointedAt);
    }
}
