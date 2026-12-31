using System.Runtime.ExceptionServices;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The project on screen: which of its chats is read, and what the line below it offers (#516).</summary>
public sealed class ProjectViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "csx-project-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new();
    private readonly ChatAsks _asks;
    private readonly OneAtATimeDispatcher _ui = new();
    private readonly FakeHostedChats _hosted = new();
    private readonly IVsCodeChats _vsCode = Substitute.For<IVsCodeChats>();
    private volatile bool _inTerminal;
    private readonly List<ChatViewModel> _opened = [];
    private readonly WorkspaceTileViewModel _tile = new(new Workspace { Name = "Shop", RootPath = @"c:\repo\shop" }, null!);
    private readonly ProjectViewModel _project;

    public ProjectViewModelTests()
    {
        Directory.CreateDirectory(_folder);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        _asks = new ChatAsks(bus, _time) { Takes = _ => true };
        _project = new ProjectViewModel(Open, _asks, _ui, _hosted, TestPrompts.Of(_hosted, bus, _time), _time,
            new ChatMove(_vsCode, _hosted, _ => new ConversationStart(Listed: true, @"C:\shop"), _ => _inTerminal, _ => null, NullLogger<ChatMove>.Instance, _ => true)) { IsOnScreen = true };
    }

    public void Dispose()
    {
        Act(() => _project.Clear());
        _asks.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private ChatViewModel Open(string id)
    {
        var chat = new ChatViewModel(id, new ConversationFile(PathOf(id)), _ => false, _ui, _time, NullLogger<ChatViewModel>.Instance);
        _opened.Add(chat);
        return chat;
    }

    /// <summary>
    /// Something done on screen. It takes turns with what was read of a chat, as on the app's one UI thread: done beside it, the chat's
    /// items were gone through while one was added (#522).
    /// </summary>
    private void Act(Action step)
    {
        using var done = new ManualResetEventSlim();
        ExceptionDispatchInfo? failure = null;
        _ui.Post(() =>
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                done.Set();
            }
        });
        Patience.Shared.Within(done.Wait, "the step never got its turn");

        // What the step posted itself runs behind it, and on another thread when a read of a chat has the turn: that is waited for too.
        using var after = new ManualResetEventSlim();
        _ui.Post(after.Set);
        Patience.Shared.Within(after.Wait, "what the step posted never got its turn");
        failure?.Throw();
    }

    private string PathOf(string id) => Path.Combine(_folder, id + ".jsonl");

    private ChatRowViewModel Row(string id, SessionState state = SessionState.Idle)
    {
        File.WriteAllLines(PathOf(id), [Lines.Prompt("in " + id, "u-" + id), Lines.Bash("t-" + id, "dotnet build")]);
        var row = new ChatRowViewModel(id) { State = state };
        Act(() => _tile.Chats.Add(row));
        return row;
    }

    private static Task ReadsAsync(ChatViewModel? chat) => Patience.Shared.UntilAsync(() => chat is { Items.Count: 2 });

    private HookEvent Prompt(string id) => new()
    {
        EventName = "PreToolUse", SessionId = id, Cwd = @"c:\repo\shop", At = _time.GetUtcNow(), ToolName = "AskUserQuestion", ToolUseId = "tu-" + id,
    };

    [Fact]
    public async Task Choosing_a_chat_shows_its_conversation_and_closes_the_one_before()
    {
        Row("one");
        Row("two");
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);

        Act(() => _project.SelectedChat = _tile.Chats[1]);
        await ReadsAsync(_project.Chat);

        _project.ChatId.ShouldBe("two");
        _project.Chat.ShouldNotBeNull().SessionId.ShouldBe("two");
        _project.Chat.Items[0].Text.ShouldBe("in two");

        File.AppendAllLines(PathOf("one"), [Lines.Answer("more")]);
        File.AppendAllLines(PathOf("two"), [Lines.Answer("more")]);
        await Patience.Shared.UntilAsync(() =>
        {
            _time.Advance(ChatViewModel.LookInterval);
            return _opened[1].Items.Count == 3;
        });
        _opened[0].Items.Count.ShouldBe(2, "nobody reads on in it");
    }

    [Fact]
    public async Task Chosen_quickly_only_the_last_chat_is_loaded()
    {
        Row("one");
        Row("two");
        Row("three");

        Act(() => _project.Show(_tile, "one"));
        Act(() => _project.SelectedChat = _tile.Chats[1]);
        Act(() => _project.SelectedChat = _tile.Chats[2]);
        await ReadsAsync(_project.Chat);

        _project.Chat!.SessionId.ShouldBe("three");
        _opened.Count.ShouldBe(3);
        _opened[..2].ShouldAllBe(c => c.IsClosed);
    }

    [Fact]
    public async Task Shown_again_the_chat_on_screen_is_not_read_anew()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);

        Act(() => _project.Show(_tile, "one"));

        _opened.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Off_the_screen_nothing_is_read_and_back_on_it_the_chat_is_there()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);

        Act(() => _project.IsOnScreen = false);
        _opened[0].IsClosed.ShouldBeTrue();
        _project.Chat.ShouldNotBeNull().Items.Count.ShouldBe(2, "its words stand while the view shrinks into its tile");

        Act(() => _project.IsOnScreen = true);
        await ReadsAsync(_project.Chat);
        _project.ChatId.ShouldBe("one");
        _project.Chat!.IsClosed.ShouldBeFalse();
    }

    [Fact]
    public async Task A_chat_that_leaves_the_tile_while_shown_stays_readable_until_another_is_chosen()
    {
        var one = Row("one");
        Row("two");
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);

        Act(() => _tile.Chats.Remove(one));

        _project.SelectedChat.ShouldBeNull();
        _project.ChatId.ShouldBe("one");
        _project.Chat!.Items.Count.ShouldBe(2);
        _opened.ShouldHaveSingleItem().IsClosed.ShouldBeFalse();

        Act(() => _tile.Chats.Add(one));
        _project.SelectedChat.ShouldBe(one, "it came back");
        _opened.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_first_chat_of_a_project_without_one_is_shown_as_it_comes()
    {
        Act(() => _project.Show(_tile, null));
        _project.Chat.ShouldBeNull();
        _project.Footer.ShouldBe("No chat is open in this project.");

        Row("one");
        await ReadsAsync(_project.Chat);

        _project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task A_step_runs_as_long_as_its_chat_is_at_work()
    {
        var one = Row("one", SessionState.Working);
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);
        _project.Chat!.Items[1].State.ShouldBe(StepState.Running);

        Act(() => one.State = SessionState.Waiting);
        _project.Chat.Items[1].State.ShouldBe(StepState.Running);

        Act(() => one.State = SessionState.Idle);
        _project.Chat.Items[1].State.ShouldBeNull();
    }

    [Fact]
    public void A_chat_at_rest_can_be_continued_here()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));

        _project.Footer.ShouldBe("To write here, continue this chat in CodeSwitchX. Its tab in VS Code closes.");
        (_project.CanContinueHere, _project.CanOpenThere, _project.CanAnswerHere).ShouldBe((true, true, false));
        _project.WhyNotHere.ShouldBeNull();
    }

    [Theory]
    [InlineData(SessionState.Working, false)]
    [InlineData(SessionState.Idle, true)]
    public void A_chat_at_work_can_be_continued_once_it_is_done(SessionState state, bool job)
    {
        var one = Row("one", state);
        one.HasOpenJobs = job;
        Act(() => _project.Show(_tile, "one"));

        _project.Footer.ShouldBe("This chat is at work in VS Code. You can continue it here once it is done.");
        (_project.CanContinueHere, _project.CanOpenThere).ShouldBe((false, true));

        Act(() => (one.State, one.HasOpenJobs) = (SessionState.Idle, false));
        _project.CanContinueHere.ShouldBeTrue();
    }

    [Fact]
    public async Task A_chat_in_a_terminal_is_closed_there_first()
    {
        _inTerminal = true;
        Row("one");
        Act(() => _project.Show(_tile, "one"));

        await Patience.Shared.UntilAsync(() => _project.Footer == "This chat runs in a terminal. Close it there to continue it here.");
        (_project.CanContinueHere, _project.CanOpenThere).ShouldBe((false, false));

        _inTerminal = false;
        await Patience.Shared.UntilAsync(() =>
        {
            _time.Advance(ProjectViewModel.LookElsewhereEvery);
            return _project.CanContinueHere;
        });
    }

    [Fact]
    public async Task Continued_here_the_chat_gets_its_box()
    {
        var closes = new TaskCompletionSource();
        _vsCode.CloseAsync(default!, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(closes.Task);
        Row("one");
        Act(() => _project.Show(_tile, "one"));

        Act(() => _project.ContinueHereCommand.Execute(null));
        _project.IsMovingHere.ShouldBeTrue();
        _project.Footer.ShouldBe("Moving the chat here…");
        (_project.CanContinueHere, _project.CanOpenThere).ShouldBe((false, false));

        closes.SetResult();
        await Patience.Shared.UntilAsync(() => _project is { Writer: not null, IsMovingHere: false });
        _project.Writer!.SessionId.ShouldBe("one");
    }

    [Fact]
    public async Task What_fails_is_said_in_the_line_of_that_chat()
    {
        _vsCode.CloseAsync(default!, default, TestContext.Current.CancellationToken).ThrowsAsyncForAnyArgs(new YardActionException("VS Code did not close the chat: no."));
        Row("one");
        Row("two");
        Act(() => _project.Show(_tile, "one"));

        Act(() => _project.ContinueHereCommand.Execute(null));

        await Patience.Shared.UntilAsync(() => _project.Footer == "VS Code did not close the chat: no.");
        (_project.CanContinueHere, _project.CanOpenThere).ShouldBe((true, true));
        Act(() => _project.SelectedChat = _tile.Chats[1]);
        _project.Footer.ShouldStartWith("To write here");
    }

    [Fact]
    public async Task When_only_the_start_fails_the_next_message_tries_again()
    {
        _hosted.On = what =>
        {
            if (what.StartsWith("continue", StringComparison.Ordinal))
            {
                Host("one"); // on the list, as the real one has it
                throw new YardActionException("Claude Code was not found on this PC.");
            }

            return Task.CompletedTask;
        };
        Row("one");
        Act(() => _project.Show(_tile, "one"));

        Act(() => _project.ContinueHereCommand.Execute(null));

        await Patience.Shared.UntilAsync(() => _project.Writer?.Problem == "Claude Code was not found on this PC. The next message tries again.");
    }

    [Fact]
    public void The_VS_Code_button_does_not_open_a_hosted_chat_there()
    {
        List<string?> opened = [];
        _project.VsCodeRequested += (_, chat) => opened.Add(chat);
        Row("one");
        Row("two");
        Host("two");

        Act(() => _project.Show(_tile, "one"));
        Act(() => _project.OpenInVsCodeCommand.Execute(null));
        Act(() => _project.Show(_tile, "two"));
        Act(() => _project.OpenInVsCodeCommand.Execute(null));

        opened.ShouldBe(["one", null]);
    }

    [Fact]
    public async Task A_prompt_Raven_holds_is_answered_in_its_panel_and_one_let_go_in_VS_Code()
    {
        var one = Row("one");
        Act(() => _project.Show(_tile, "one"));
        using var gone = new CancellationTokenSource();
        var held = _asks.HoldAsync(new ChatAsk("a1", Prompt("one"), [new ChatQuestion("Which?", null, [new ChatQuestionOption("Red", null)], false)]), gone.Token);
        Act(() => one.State = SessionState.Waiting);

        _project.Footer.ShouldBe("This chat waits for your answer.");
        _project.CanAnswerHere.ShouldBeTrue();

        _asks.ToVsCode("a1");
        await Patience.Shared.WithinAsync(held);

        _project.Footer.ShouldBe("This chat waits for your answer in VS Code.");
        _project.CanAnswerHere.ShouldBeFalse();
    }

    [Fact]
    public void The_footer_is_told_anew_as_the_chat_begins_to_wait()
    {
        var one = Row("one", SessionState.Working);
        Act(() => _project.Show(_tile, "one"));
        List<string?> told = [];
        _project.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        Act(() => one.State = SessionState.Waiting);

        told.ShouldContain(nameof(ProjectViewModel.Footer));
        told.ShouldContain(nameof(ProjectViewModel.CanAnswerHere));
    }

    [Fact]
    public void A_chat_of_VS_Codes_has_no_box_and_a_hosted_one_has()
    {
        Row("one");
        Row("two");
        Host("two");

        Act(() => _project.Show(_tile, "one"));
        _project.Writer.ShouldBeNull();

        Act(() => _project.SelectedChat = _tile.Chats[1]);
        var writer = _project.Writer.ShouldNotBeNull();
        writer.SessionId.ShouldBe("two");
        writer.Text = "Brigh";

        Act(() => _project.SelectedChat = _tile.Chats[0]);
        _project.Writer.ShouldBeNull();
        _hosted.DraftOf("two").ShouldBe("Brigh", "what is written stays when the chat is left");
    }

    [Fact]
    public void The_box_comes_and_goes_as_the_chat_on_screen_does()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));

        Act(() => Host("one")); // continued here
        var writer = _project.Writer.ShouldNotBeNull();
        Act(() => Host("one"));
        _project.Writer.ShouldBeSameAs(writer);

        Act(() => _project.IsOnScreen = false);
        _project.Writer.ShouldBeNull();
        Act(() => _project.IsOnScreen = true);
        _project.Writer.ShouldNotBeNull();

        Act(() => _hosted.Take("one"));
        _project.Writer.ShouldBeNull();
    }

    [Fact]
    public async Task What_is_written_is_kept_as_the_app_ends()
    {
        Row("one");
        Host("one");
        Act(() => _project.Show(_tile, "one"));
        Act(() => _project.Writer!.Text = "Brigh");

        await _project.FlushAsync();

        _hosted.DraftOf("one").ShouldBe("Brigh");
    }

    private string NewChat(YardFolder? folder = null)
    {
        Act(() => _project.NewChatCommand.Execute(folder));
        return _hosted.LastNew.ShouldNotBeNull();
    }

    [Fact]
    public void A_new_chat_is_shown_at_once_and_takes_a_message()
    {
        Act(() => _project.Show(_tile, null));
        _project.HasNoChat.ShouldBeTrue();
        _project.IsReadOnly.ShouldBeFalse("there is nothing to read");
        var starts = new TaskCompletionSource();
        _hosted.On = what => what.StartsWith("wake", StringComparison.Ordinal) ? starts.Task : Task.CompletedTask;

        var id = NewChat();

        _hosted.Asked.ShouldBe([$@"new c:\repo\shop []", $"wake {id}"]);
        (_project.ChatId, _project.HasNoChat).ShouldBe((id, false));
        var writer = _project.Writer.ShouldNotBeNull();
        writer.Text = "Make a lamp";
        writer.SendCommand.Execute(null);
        _hosted.Asked[^1].ShouldBe($"send {id}: Make a lamp");
        starts.SetResult();
    }

    [Fact]
    public void A_new_chat_that_does_not_start_says_why()
    {
        Act(() => _project.Show(_tile, null));
        _hosted.On = what => what.StartsWith("wake", StringComparison.Ordinal) ? throw new YardActionException("Claude Code was not found on this PC.") : Task.CompletedTask;

        NewChat();

        _project.Writer!.Problem.ShouldBe("Claude Code was not found on this PC.");
    }

    [Fact]
    public void It_starts_in_the_folder_chosen_with_the_others_along()
    {
        var file = Path.Combine(_folder, "shop.code-workspace");
        File.WriteAllText(file, """{"folders":[{"path":"c:\\repo\\shop","name":"Shop"},{"path":"c:\\repo\\shelf"},{"path":"c:\\repo\\till"}]}""");
        var tile = new WorkspaceTileViewModel(new Workspace { Name = "Shop", RootPath = @"c:\repo\shop", WorkspaceFile = file }, null!);
        Act(() => _project.Show(tile, null));
        _project.Folders.Select(f => f.Name).ShouldBe(["Shop", "shelf", "till"]);
        _project.HasSeveralFolders.ShouldBeTrue();

        NewChat(_project.Folders[1]);
        NewChat();

        _hosted.Asked.Where(a => a.StartsWith("new", StringComparison.Ordinal)).ShouldBe([@"new c:\repo\shelf [c:\repo\shop, c:\repo\till]", @"new c:\repo\shop [c:\repo\shelf, c:\repo\till]"]);

        Act(() => _project.Show(_tile, null));
        _project.HasSeveralFolders.ShouldBeFalse();
    }

    [Fact]
    public void A_chat_nobody_wrote_in_goes_when_another_is_chosen()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));
        var id = NewChat();
        Act(() => _project.Show(_tile, id));
        _hosted.Has(id).ShouldBeTrue("it is still the one shown");

        Act(() => _project.SelectedChat = _tile.Chats[0]);

        _hosted.Has(id).ShouldBeFalse();
    }

    [Fact]
    public void A_chat_nobody_wrote_in_does_not_go_with_a_draft()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));
        var id = NewChat();
        Act(() => _project.Writer!.Text = "Make");

        Act(() => _project.SelectedChat = _tile.Chats[0]);

        _hosted.Has(id).ShouldBeTrue();
    }

    [Fact]
    public async Task A_new_chat_closed_unused_gives_way_to_the_next()
    {
        Act(() => _project.Show(_tile, null));
        var id = NewChat();
        var row = new ChatRowViewModel(id); // without a transcript: nothing was said in it
        Act(() => _tile.Chats.Add(row));
        Row("one");
        await Patience.Shared.UntilAsync(() => _project.Chat is { IsLoading: false });

        Act(() => _hosted.Take(id));

        _project.ChatId.ShouldBe("one", "its own row may still be there");
        Act(() => _tile.Chats.Remove(row));
        _project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task A_new_chat_closed_unused_leaves_none_when_it_was_the_only_one()
    {
        Act(() => _project.Show(_tile, null));
        var id = NewChat();
        await Patience.Shared.UntilAsync(() => _project.Chat is { IsLoading: false });

        Act(() => _hosted.Take(id));

        _project.HasNoChat.ShouldBeTrue();
    }

    [Fact]
    public async Task A_chat_closed_here_says_so_and_can_be_taken_up_again()
    {
        Row("one");
        Row("two");
        Host("one");
        Act(() => _project.Show(_tile, "one"));
        await ReadsAsync(_project.Chat);

        Act(() => _hosted.Take("one"));

        _project.ChatId.ShouldBe("one", "the user may still be reading it");
        _project.Footer.ShouldBe("This chat is closed. Continue it here to write again.");
        _project.CanContinueHere.ShouldBeTrue();
        Act(() => _project.SelectedChat = _tile.Chats[1]);
        _project.Footer.ShouldStartWith("To write here");
    }

    [Fact]
    public void Without_a_project_there_is_nowhere_to_start_a_chat() => _project.NewChatCommand.CanExecute(null).ShouldBeFalse();

    private HostedPrompt Asks(string question) =>
        new(question, "", $$$"""{"tool_name":"AskUserQuestion","input":{"questions":[{"question":"{{{question}}}"}]}}""", _time.GetUtcNow());

    [Fact]
    public void A_prompt_of_the_chat_on_screen_stands_above_the_box_until_it_is_gone()
    {
        Row("one");
        Row("two");
        Host("one");
        Host("two");
        Act(() => _hosted.Ask("two", Asks("Other?")));
        Act(() => _project.Show(_tile, "one"));
        _project.Prompt.ShouldBeNull("another chat asks");

        Act(() => _hosted.Ask("one", Asks("First?"), Asks("Second?")));
        var first = _project.Prompt.ShouldNotBeNull();
        (first.Card.Questions[0].Text, first.Behind).ShouldBe(("First?", "1 more waits after this one."));
        first.Card.Questions[0].OwnWords = "Bec";

        Act(() => _hosted.Ask("one", Asks("First?"), Asks("Second?"), Asks("Third?")));
        _project.Prompt.ShouldBeSameAs(first, "what is being typed stays");
        first.Behind.ShouldBe("2 more wait after this one.");

        Act(() => _hosted.Ask("one", Asks("Second?")));
        (_project.Prompt!.Card.Questions[0].Text, _project.Prompt.Behind).ShouldBe(("Second?", (string?)null));

        Act(() => _project.SelectedChat = _tile.Chats[1]);
        _project.Prompt.Card.Questions[0].Text.ShouldBe("Other?");

        Act(() => _hosted.Ask("two"));
        _project.Prompt.ShouldBeNull();
    }

    /// <summary>The second click of a double click lands on the card that took the first one's place, which nobody has read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_card_that_takes_the_place_of_another_is_answered_only_after_a_moment(bool emptyBetween)
    {
        Row("one");
        Host("one");
        Act(() => _project.Show(_tile, "one"));
        Act(() => _hosted.Ask("one", Asks("First?"), Asks("Second?")));
        _project.Prompt.ShouldNotBeNull().Card.IsOpen.ShouldBeTrue("nothing stood there before");

        if (emptyBetween)
        {
            Act(() => _hosted.Ask("one"));
        }

        Act(() => _hosted.Ask("one", Asks("Second?")));
        var second = _project.Prompt.ShouldNotBeNull();
        second.Card.IsOpen.ShouldBeFalse();
        Act(() => _time.Advance(ChatPromptViewModel.Unread));
        second.Card.IsOpen.ShouldBeTrue();
    }

    [Fact]
    public void Only_a_chat_that_runs_elsewhere_says_where_to_answer()
    {
        Row("one");
        Act(() => _project.Show(_tile, "one"));
        _project.Chat!.IsHosted.ShouldBeFalse();

        Act(() => Host("one"));
        _project.Chat.IsHosted.ShouldBeTrue();

        Act(() => _hosted.Take("one"));
        _project.Chat.IsHosted.ShouldBeFalse();
    }

    private void Host(string id) => _hosted.Put(new HostedChat(id, _tile.Id, _folder, _time.GetUtcNow(), FakeHostedChats.Status(id)));

    [Fact]
    public async Task Only_the_chat_on_screen_is_pointed_at()
    {
        Row("one");
        Row("two");
        Act(() => _project.Show(_tile, "one"));

        (await _project.PointAtAsync("ONE", "t-one", CancellationToken.None)).ShouldBeTrue();
        (await _project.PointAtAsync("two", "t-two", CancellationToken.None)).ShouldBeFalse();

        _project.Chat!.Items.Single(i => i.IsPointedAt).Id.ShouldBe("t-one");
    }
}
