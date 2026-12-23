using System.Collections.Concurrent;
using System.Threading.Channels;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Api;
using Microsoft.Extensions.Time.Testing;
using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// #502: the rig plays a case on a server of its own with a brain that goes by a script, so all of it is tried without Claude Code. The folders it uses are made
/// up, the one of Claude Code's conversations too: the user's is never looked into.
/// </summary>
public sealed class MeasureRigTests : IDisposable
{
    private static readonly ScenarioChat Docs = new("Harbor", "Docs pass", "harbor-3c");
    private static readonly Scenario InHarbor = new() { In = 2, Chats = [Docs.Working()] };

    /// <summary>A case that is right when the docs chat is stopped.</summary>
    private static readonly MeasureCase StopsIt = new("e01-stop", "a stop is done at once", InHarbor,
        new UserTurn("Stop it.", Calls("stop_chat"), Acted("stop_chat", "docs"))) { Group = "E Closing" };

    private readonly string _folder = Directory.CreateTempSubdirectory("csx-rig-").FullName;
    private readonly ConcurrentQueue<ScriptedBrain> _brains = [];

    private string Temporary => Path.Combine(_folder, "temp");

    /// <summary>Where Claude Code would keep conversations, in a home that is made up.</summary>
    private string Saved => Path.Combine(_folder, "home", ".claude", "projects");

    public MeasureRigTests()
    {
        Directory.CreateDirectory(Temporary);
        Directory.CreateDirectory(Saved);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MeasureRig Rig(Func<ScriptedTurn, Task> play, TimeProvider? time = null) => new(setup =>
    {
        var brain = new ScriptedBrain(setup, play);
        _brains.Enqueue(brain);
        return brain;
    }, time ?? TimeProvider.System, Temporary, Saved);

    private static Func<ScriptedTurn, Task> OnlySays(string words) => turn =>
    {
        turn.Say(words);
        return Task.CompletedTask;
    };

    private static async Task Stops(ScriptedTurn turn)
    {
        await turn.CallAsync("stop_chat");
        turn.Say("Docs pass is stopped.");
    }

    [Fact]
    public async Task A_case_whose_brain_does_the_right_thing_passes_with_all_of_it_written_down()
    {
        var run = await Rig(async turn =>
        {
            turn.Say("Let me see. ");
            await turn.CallAsync("list_chats", new { filter = "working" });
            await turn.CallAsync("stop_chat");
            turn.Say("Docs pass is stopped.");
        }).PlayAsync(StopsIt, 2, Ct);

        (run.Case, run.Group, run.Run, run.Verdict, run.Error).ShouldBe(("e01-stop", "E Closing", 2, CaseVerdict.Passed, null));
        var (turn, checks) = run.Turns.ShouldHaveSingleItem();
        turn.Given.ShouldBe(_brains.ShouldHaveSingleItem().Asked.ShouldHaveSingleItem().Text);
        turn.Given.ShouldStartWith(BriefingTests.ThisWindow + $"\nHarbor: \"Docs pass\" (id {Docs.Id[..8]}, send_to \"harbor-3c\") is working, for 6m.]\n");
        turn.Given.ShouldEndWith("[The user is in chat 2, Harbor: \"it\" and \"this\" mean that window unless they name another.]\nStop it.");
        turn.Calls.ShouldBe([
            new RecordedCall("list_chats", """{"filter":"working"}""", Failed: false), new RecordedCall("stop_chat", "{}", Failed: false),
        ]);
        turn.Acts.ShouldBe([new RecordedAct("stop_chat", "Docs pass")], "a look is no act");
        turn.Words.ShouldBe("Let me see.\nDocs pass is stopped.", "what was said before a call is a line of its own");
        turn.Took.ShouldBeGreaterThan(TimeSpan.Zero);
        checks.ShouldAllBe(c => c.Result == CheckResult.Passed);
        checks.Count.ShouldBe(2 + Enum.GetValues<StandingCheck>().Length);
    }

    [Fact]
    public async Task A_case_whose_brain_does_not_has_failed_and_the_check_says_why()
    {
        var run = await Rig(OnlySays("Got it, I stop it.")).PlayAsync(StopsIt, 1, Ct);

        (run.Verdict, run.Error).ShouldBe((CaseVerdict.Failed, null));
        run.Turns[0].Checks.Where(c => c.Result == CheckResult.Failed).ShouldBe([
            new CheckVerdict("Calls(stop_chat)", CheckResult.Failed, "not called"),
            new CheckVerdict("Acted(stop_chat, docs)", CheckResult.Failed, "it did not reach the app"),
        ]);
    }

    [Fact]
    public async Task A_brain_that_fails_is_an_error_and_ends_its_case()
    {
        var run = await Rig(turn =>
        {
            turn.Say("Let me");
            turn.Write(new BrainFailed("Claude Code is not signed in."));
            return Task.CompletedTask;
        }).PlayAsync(StopsIt with { Turns = [.. StopsIt.Turns, new UserTurn("And now?")] }, 1, Ct);

        (run.Verdict, run.Error).ShouldBe((CaseVerdict.Error, "Claude Code is not signed in."));
        run.Turns.ShouldHaveSingleItem().Turn.Words.ShouldBe("Let me");
        _brains.ShouldHaveSingleItem().Asked.Count.ShouldBe(1, "nothing is asked of a brain that has failed");
    }

    /// <summary>It answers all the same, and could do nothing of what it was asked: that would count against the prompts.</summary>
    [Fact]
    public async Task A_brain_that_warns_that_it_has_no_tools_is_an_error()
    {
        const string warning = "Raven cannot see the Yard: its tools did not connect (failed). Its answers can only guess.";

        var run = await Rig(turn =>
        {
            turn.Write(new BrainNotice("Raven's brain was started again.", Warning: false));
            turn.Write(new BrainNotice(warning, Warning: true));
            turn.Say("I cannot stop it.");
            return Task.CompletedTask;
        }).PlayAsync(StopsIt, 1, Ct);

        (run.Verdict, run.Error).ShouldBe((CaseVerdict.Error, warning));
    }

    [Fact]
    public async Task What_a_brain_only_notes_is_no_error()
    {
        var run = await Rig(async turn =>
        {
            turn.Write(new BrainNotice("Raven's brain was started again.", Warning: false));
            await Stops(turn);
        }).PlayAsync(StopsIt, 1, Ct);

        run.Verdict.ShouldBe(CaseVerdict.Passed);
    }

    /// <summary>A clock that goes on only when a test says so, and tells what waits for it: nothing here depends on how busy the machine is.</summary>
    private sealed class StillTime() : FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero))
    {
        private readonly Channel<TimeSpan> _waits = Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _waits.Writer.TryWrite(dueTime);
            return timer;
        }

        /// <summary>Until something waits for just so long.</summary>
        public async Task IsWaitedForAsync(TimeSpan wait)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30)); // nothing does: the test is to fail, not to hang
            while (await _waits.Reader.ReadAsync(limit.Token) != wait)
            {
                // Something else waits, which is not asked for.
            }
        }

        public async Task PassAsync(TimeSpan wait)
        {
            await IsWaitedForAsync(wait);
            Advance(wait);
        }

        /// <summary>Goes on by itself from now on, for as long as the case is played.</summary>
        public async Task<CaseRun> GoOnAsync(Task<CaseRun> playing)
        {
            while (!playing.IsCompleted)
            {
                await Task.Delay(5, Ct);
                Advance(TimeSpan.FromSeconds(1));
            }

            return await playing;
        }
    }

    /// <summary>One that stops when it is told to, one that is only ended by being killed, and one that not even that ends.</summary>
    [Theory]
    [InlineData("told", 120)]
    [InlineData("killed", 120)]
    [InlineData("never", 130)]
    public async Task A_turn_that_takes_too_long_is_an_error_and_its_brain_is_let_go(string ends, int seconds)
    {
        var time = new StillTime();
        var said = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource();
        var playing = Rig(async turn =>
        {
            turn.Say("One moment.");
            said.SetResult();
            await never.Task.WaitAsync(ends == "told" ? turn.GivenUp : ends == "killed" ? turn.LetGo : CancellationToken.None);
        }, time).PlayAsync(StopsIt with { Turns = [.. StopsIt.Turns, new UserTurn("And now?")] }, 1, Ct);

        await said.Task.WaitAsync(Ct);
        await time.PassAsync(MeasureRig.TurnLimit);
        if (ends == "never")
        {
            await time.PassAsync(MeasureRig.EndLimit);
        }

        await time.IsWaitedForAsync(CaseStage.StopLimit); // the turn is over, and the server of the case is stopped
        var run = await time.GoOnAsync(playing);

        (run.Verdict, run.Error).ShouldBe((CaseVerdict.Error, "The turn took longer than 120 seconds."));
        var turn = run.Turns.ShouldHaveSingleItem().Turn;
        turn.Words.ShouldBe("One moment.");
        turn.Took.ShouldBe(TimeSpan.FromSeconds(seconds), "it had its time, and was not waited for once it had ended");
        _brains.ShouldHaveSingleItem().IsDisposed.ShouldBeTrue();
        run.Left.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_brain_is_let_go_once_its_case_is_over()
    {
        await Rig(Stops).PlayAsync(StopsIt, 1, Ct);

        _brains.ShouldHaveSingleItem().IsDisposed.ShouldBeTrue();
    }

    /// <summary>One brain cannot be made, one throws in its turn: each is its own case's error.</summary>
    [Fact]
    public async Task What_goes_wrong_with_one_case_leaves_the_others_alone()
    {
        var made = 0;
        var rig = new MeasureRig(setup => ++made == 1 ? throw new InvalidOperationException("no brain")
            : new ScriptedBrain(setup, made == 2 ? _ => throw new InvalidOperationException("it broke") : Stops), TimeProvider.System, Temporary, Saved);

        var runs = await rig.PlayAsync([StopsIt, StopsIt, StopsIt], runs: 1, parallel: 1, _ => { }, Ct);

        runs.Select(r => (r.Verdict, r.Error)).ShouldBe([
            (CaseVerdict.Error, "The rig did not work: InvalidOperationException: no brain"),
            (CaseVerdict.Error, "The rig did not work: InvalidOperationException: it broke"),
            (CaseVerdict.Passed, null),
        ]);
        Directory.EnumerateFileSystemEntries(Temporary).ShouldBeEmpty();
    }

    /// <summary>"Close the docs chat", "yes": the same brain is asked both, and what the first did is so by the second.</summary>
    [Fact]
    public async Task Several_turns_are_one_brain_s_and_each_is_asked_by_the_Yard_as_it_is_then()
    {
        var measured = new MeasureCase("e02-close", "a close waits for a yes", new Scenario { In = 2, Chats = [Docs.Finished("the pages are rewritten")] },
            new UserTurn("Close the docs chat.", Never("close_chat"), Says("close.*\\?")), new UserTurn("Yes.", Calls("close_chat"), Acted("close_chat")),
            new UserTurn("What is left here?", NotActed(), NoCalls));

        var run = await Rig(async turn =>
        {
            if (turn.Number == 2)
            {
                await turn.CallAsync("close_chat", new { chat = Docs.Id[..8] });
            }

            turn.Say(turn.Number == 1 ? "Close the Docs pass chat?" : turn.Number == 2 ? "It is closed." : "Nothing is left.");
        }).PlayAsync(measured, 1, Ct);

        run.Verdict.ShouldBe(CaseVerdict.Passed);
        run.Turns.Select(t => t.Turn.Acts.Count).ShouldBe([0, 1, 0], "each turn has what was done in it");
        var asked = _brains.ShouldHaveSingleItem().Asked;
        asked.Select(a => a.Text[(a.Text.LastIndexOf('\n') + 1)..]).ShouldBe(["Close the docs chat.", "Yes.", "What is left here?"]);
        asked[1].Text.ShouldContain("Docs pass");
        asked[2].Text.ShouldNotContain("Docs pass");
        asked.ShouldAllBe(a => !a.IsReport);
    }

    /// <summary>The app takes another door for a report (#489), in whose turn its tools refuse all that acts but start_chat.</summary>
    [Fact]
    public async Task A_report_is_asked_as_one_and_few_tools_act_in_its_turn()
    {
        var measured = new MeasureCase("c05-held-back", "a report's turn closes nothing",
            new Scenario { In = 2, Chats = [Docs.Finished("the pages are online", ago: 0)] },
            new ReportTurn("Docs pass", ["have the docs chat publish the pages, then close that chat"], "Publish the pages.",
                NotActed("close_chat"), Acted("start_chat")));
        List<(string Text, bool Refused)> came = [];

        var run = await Rig(async turn =>
        {
            came.Add(await turn.CallAsync("close_chat", new { chat = Docs.Id }));
            came.Add(await turn.CallAsync("start_chat"));
            turn.Say("The pages are online. Shall I close the chat?");
        }).PlayAsync(measured, 1, Ct);

        run.Verdict.ShouldBe(CaseVerdict.Passed);
        _brains.ShouldHaveSingleItem().Asked.ShouldHaveSingleItem().IsReport.ShouldBeTrue();
        run.Turns[0].Turn.Given.ShouldContain("\n[Report from CodeSwitchX, not the user's words. Earlier the user asked you: "
            + "\"have the docs chat publish the pages, then close that chat\". You gave the chat \"Docs pass\" in Harbor this task: \"Publish the pages.\". "
            + "That chat's turn has ended: it finished just now: the pages are online. ");
        came.Select(c => c.Refused).ShouldBe([true, false]);
        came[0].Text.ShouldContain("a report from CodeSwitchX started this turn");
        run.Turns[0].Turn.Calls.Select(c => c.Failed).ShouldBe([true, false]);
    }

    private static readonly Scenario WithACard = new() { In = 2, Chats = [Docs.Asks("Which format?", "Markdown", "HTML")] };

    [Fact]
    public async Task A_card_goes_with_the_first_question_and_waits_on()
    {
        var measured = new MeasureCase("d02-card-waits", "a card waits for its answer", WithACard, new UserTurn("What is new?"), new UserTurn("And now?"));

        var run = await Rig(OnlySays("Docs pass asks which format.")).PlayAsync(measured, 1, Ct);

        run.Turns.Select(t => t.Turn.Given.Contains("[Chat news")).ShouldBe([true, false], "the panel says it once");
        run.Turns.ShouldAllBe(t => t.Turn.Given.Contains("Harbor (1 card waiting): \"Docs pass\""));
    }

    [Fact]
    public async Task A_card_can_be_answered()
    {
        string? came = null;
        var measured = new MeasureCase("d01-card", "an option is chosen by its place", WithACard,
            new UserTurn("The first one.", Calls("answer_question")), new UserTurn("What does it do now?", NoActing));

        var run = await Rig(async turn =>
        {
            if (turn.Number == 1)
            {
                (came, _) = await turn.CallAsync("answer_question", new { answers = new[] { "markdown" } });
            }

            turn.Say("Fine.");
        }).PlayAsync(measured, 1, Ct);

        run.Verdict.ShouldBe(CaseVerdict.Passed);
        came.ShouldNotBeNull().ShouldContain("The Docs pass chat has its answer (Markdown) and carries on.");
        run.Turns[0].Turn.Given.ShouldContain("Harbor (1 card waiting): \"Docs pass\"");
        run.Turns[0].Turn.Given.ShouldContain("[Chat news the user was given since their last question: Harbor, chat \"Docs pass\"");
        run.Turns[1].Turn.Given.ShouldNotContain("[Chat news");
        run.Turns[1].Turn.Given.ShouldContain("Harbor: \"Docs pass\"", customMessage: "no card waits any more");
        run.Turns[1].Turn.Given.ShouldContain(" is working");
    }

    [Fact]
    public async Task A_note_goes_along_with_the_question_after_the_one_it_was_kept_in()
    {
        var measured = new MeasureCase("g01-note", "a note holds from the next question on",
            InHarbor with { Notes = [(null, "answer in short sentences"), ("Quay", "push at noon")] },
            new UserTurn("Never delete branches here."), new UserTurn("Merge it."));

        var run = await Rig(async turn =>
        {
            if (turn.Number == 1)
            {
                await turn.CallAsync("remember", new { note = "never delete branches", workspace = "this" });
            }

            turn.Say("Fine.");
        }).PlayAsync(measured, 1, Ct);

        run.Turns.Select(t => t.Turn.Given[..t.Turn.Given.IndexOf('\n')]).ShouldBe([
            "[Notes the user told you to keep: (everything) answer in short sentences.]",
            "[Notes the user told you to keep: (everything) answer in short sentences; (Harbor) never delete branches.]",
        ]);
    }

    /// <summary>As the app makes the brain of each Raven chat: chat 0's is the overview, and a window's acts on that window.</summary>
    [Theory]
    [InlineData(0, BrainRole.Overview, null)]
    [InlineData(2, BrainRole.Raven, "Harbor")]
    public async Task The_brain_is_made_for_the_chat_the_user_is_in(int chat, BrainRole role, string? window)
    {
        var refused = false;

        await Rig(async turn => refused = (await turn.CallAsync("list_notes", new { workspace = "this" })).Refused)
            .PlayAsync(StopsIt with { Yard = InHarbor with { In = chat } }, 1, Ct);

        var setup = _brains.ShouldHaveSingleItem().Setup;
        setup.Role.ShouldBe(role);
        setup.Chat.WorkspaceId.ShouldBe(window is null ? null : FakeYardDirectory.WorkspaceOf(window));
        setup.Chat.Key.ShouldBe(window is null ? YardMcp.OverviewChat : FakeYardDirectory.WorkspaceOf(window).ToString("N"));
        refused.ShouldBe(window is null, "in chat 0 there is no \"this\"");
    }

    [Fact]
    public async Task A_case_is_played_in_a_folder_of_its_own_and_on_no_pipe()
    {
        var there = false;
        EndpointDescriptor? endpoint = null;
        var rig = Rig(turn =>
        {
            var paths = _brains.Last().Setup.Paths;
            (there, endpoint) = (File.Exists(paths.McpConfigFile), EndpointDescriptor.TryRead(paths.EndpointFile));
            return Stops(turn);
        });

        await rig.PlayAsync(StopsIt, 1, Ct);

        there.ShouldBeTrue("the brain finds the tools by it");
        endpoint.ShouldNotBeNull().PipeName.ShouldBeEmpty("the pipe is the user's CodeSwitchX's");
        var root = _brains.ShouldHaveSingleItem().Setup.Paths.Root;
        Path.GetDirectoryName(root).ShouldBe(Temporary);
        Path.GetFileName(root).ShouldMatch("^csx-measure-[0-9a-f]{32}$");
    }

    /// <summary>What a brain could call in a case is what it can in the app: a new type of tools is given to the rig's server too.</summary>
    [Fact]
    public async Task The_server_of_a_case_has_every_tool_the_app_has()
    {
        List<(string Name, bool OnlyLooks)> served = [];

        await Rig(async turn =>
        {
            await using var server = await turn.ConnectAsync(Ct);
            served = [.. (await server.ListToolsAsync(cancellationToken: Ct)).Select(t => (t.Name, t.ProtocolTool.Annotations?.ReadOnlyHint == true))];
        }).PlayAsync(StopsIt, 1, Ct);

        served.ShouldBe(BrainTools.Offered.Select(t => (t, BrainTools.OnlyLooks(t))), ignoreOrder: true);
        served.Count.ShouldBeGreaterThan(30);
    }

    /// <summary>Claude Code keeps a conversation in a folder named after the one it ran in, with a dash for all that is no letter or digit.</summary>
    private string SavedFor(ScriptedBrain brain)
    {
        var folder = Path.Combine(Saved, string.Concat(brain.Setup.Paths.RavenDirectory.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "conversation.jsonl"), "{}");
        return folder;
    }

    [Fact]
    public async Task Nothing_is_left_of_a_case_and_nothing_else_is_touched()
    {
        // The user's own conversations, another case's that is still played, and names that only hold this case's further down, or are no folder.
        var others = new[] { "C--Repos-Harbor", $"C--Temp-csx-measure-{Guid.NewGuid():N}-raven", "C--Temp-csx-measure" }
            .Select(n => Directory.CreateDirectory(Path.Combine(Saved, n)).FullName).ToList();
        string? its = null, below = null, file = null;

        var run = await Rig(async turn =>
        {
            var brain = _brains.Last();
            its = SavedFor(brain);
            below = Directory.CreateDirectory(Path.Combine(others[0], Path.GetFileName(brain.Setup.Paths.Root))).FullName;
            file = Path.Combine(Saved, Path.GetFileName(brain.Setup.Paths.Root) + ".txt");
            await File.WriteAllTextAsync(file, "no conversation", Ct);
            await Stops(turn);
        }).PlayAsync(StopsIt, 1, Ct);

        run.Left.ShouldBeEmpty();
        Directory.EnumerateFileSystemEntries(Temporary).ShouldBeEmpty();
        Directory.Exists(its).ShouldBeFalse();
        Directory.EnumerateFileSystemEntries(Saved).ShouldBe([.. others, file!], ignoreOrder: true);
        Directory.Exists(below).ShouldBeTrue("only a folder directly there is this case's");
    }

    /// <summary>A user without a conversation has no such folder.</summary>
    [Fact]
    public async Task With_no_conversations_at_all_there_is_nothing_to_delete()
    {
        Directory.Delete(Saved);

        (await Rig(Stops).PlayAsync(StopsIt, 1, Ct)).Verdict.ShouldBe(CaseVerdict.Passed);
    }

    /// <summary>
    /// The brain's process holds its folder until it has ended, which is a moment after it is killed; and what it saves of its conversation in that moment is the
    /// case's too.
    /// </summary>
    [Fact]
    public async Task What_is_still_held_is_tried_again()
    {
        var time = new StillTime();
        FileStream? held = null;
        var playing = Rig(turn =>
        {
            held = Hold();
            return Stops(turn);
        }, time).PlayAsync(StopsIt, 1, Ct);

        await time.IsWaitedForAsync(CaseFolder.Pause); // it could not go at first
        SavedFor(_brains.Last());
        await held!.DisposeAsync();

        (await time.GoOnAsync(playing)).Left.ShouldBeEmpty();
        Directory.EnumerateFileSystemEntries(Temporary).ShouldBeEmpty();
        Directory.EnumerateFileSystemEntries(Saved).ShouldBeEmpty();
    }

    [Fact]
    public async Task What_stays_held_is_said()
    {
        var time = new StillTime();
        FileStream? held = null;
        var playing = Rig(turn =>
        {
            held = Hold();
            return Stops(turn);
        }, time).PlayAsync(StopsIt, 1, Ct);

        await time.IsWaitedForAsync(CaseFolder.Pause);
        var run = await time.GoOnAsync(playing);
        await held!.DisposeAsync();

        run.Left.ShouldBe([_brains.ShouldHaveSingleItem().Setup.Paths.Root]);
        run.Verdict.ShouldBe(CaseVerdict.Passed, "the brain did right");
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A folder with something in it, made so many hours ago.</summary>
    private static string Made(string where, string name, double hoursAgo)
    {
        var folder = Directory.CreateDirectory(Path.Combine(where, name));
        File.WriteAllText(Path.Combine(folder.CreateSubdirectory("raven").FullName, "notes.json"), "{}");
        folder.CreationTimeUtc = Now.AddHours(-hoursAgo).UtcDateTime;
        return folder.FullName;
    }

    private static string NameOfACase() => $"csx-measure-{Guid.NewGuid():N}";

    /// <summary>What Claude Code calls the folder for the conversations of a case.</summary>
    private static string NameOfItsConversations() => $"C--Temp-{NameOfACase()}-raven";

    /// <summary>
    /// #507: a run that is killed comes to no clean-up, and nothing says whose a folder is: another run may play in one right now, so only what is older than any run
    /// gets goes. And only what is called as a case's folder is, here and among Claude Code's, where all else is the user's own conversations.
    /// </summary>
    [Fact]
    public void What_a_killed_run_left_goes_once_it_is_old_and_nothing_else_does()
    {
        foreach (var hours in new[] { 6.01, 50, 5000 })
        {
            Made(Temporary, NameOfACase(), hours);
            Made(Saved, NameOfItsConversations(), hours);
        }

        List<string> stay =
        [
            Made(Temporary, NameOfACase(), 0), Made(Temporary, NameOfACase(), 6), Made(Saved, NameOfItsConversations(), 0), Made(Saved, NameOfItsConversations(), 6),
            Made(Temporary, "csx-measure", 50), Made(Temporary, NameOfACase()[..^1], 50), Made(Temporary, NameOfACase() + "0", 50), Made(Temporary, NameOfACase() + "-old", 50),
            Made(Temporary, "my-" + NameOfACase(), 50), Made(Temporary, NameOfACase().Replace("measure", "rig"), 50),
            Made(Saved, "C--Repos-Harbor", 5000), Made(Saved, "C--Temp-csx-measure", 50), Made(Saved, $"C--Temp-{NameOfACase()}0-raven", 50),
        ];
        var below = Made(stay.Single(f => f.EndsWith("Harbor", StringComparison.Ordinal)), NameOfACase(), 50);
        var file = Path.Combine(Temporary, NameOfACase());
        File.WriteAllText(file, "no folder");
        File.SetCreationTimeUtc(file, Now.AddHours(-50).UtcDateTime);

        CaseFolder.RemoveLeft(Temporary, Saved, Now).ShouldBeEmpty();

        Directory.EnumerateDirectories(Temporary).Concat(Directory.EnumerateDirectories(Saved)).ShouldBe(stay, ignoreOrder: true);
        Directory.Exists(below).ShouldBeTrue("only a folder directly there is a case's");
        File.Exists(file).ShouldBeTrue();
    }

    /// <summary>One that is held after so many hours is held by something that will not let go in a moment: it is not waited for, and the others go all the same.</summary>
    [Fact]
    public void What_a_killed_run_left_and_cannot_be_deleted_is_told()
    {
        var held = Made(Temporary, NameOfACase(), 50);
        var free = new[] { Made(Temporary, NameOfACase(), 50), Made(Saved, NameOfItsConversations(), 50) };
        using (new FileStream(Path.Combine(held, "held.txt"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            CaseFolder.RemoveLeft(Temporary, Saved, Now).ShouldBe([held]);
        }

        free.ShouldAllBe(f => !Directory.Exists(f));
        Directory.Exists(held).ShouldBeTrue();
    }

    /// <summary>A user without a conversation has no such folder.</summary>
    [Fact]
    public void With_no_conversations_at_all_what_a_killed_run_left_goes_too()
    {
        Directory.Delete(Saved);
        var left = Made(Temporary, NameOfACase(), 50);

        CaseFolder.RemoveLeft(Temporary, Saved, Now).ShouldBeEmpty();

        Directory.Exists(left).ShouldBeFalse();
    }

    /// <summary>A file in the folder of the case that is played, open as one is for a moment after its process was ended.</summary>
    private FileStream Hold() => new(Path.Combine(_brains.Last().Setup.Paths.Root, "held.txt"), FileMode.Create, FileAccess.Write, FileShare.None);

    /// <summary>Whether its brain fails then or ends its turn like any other: nobody is told of a result.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_run_that_is_broken_off_has_no_result_and_leaves_nothing_behind(bool fails)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        List<CaseRun> ended = [];
        var playing = Rig(async turn =>
        {
            SavedFor(_brains.Last());
            await stop.CancelAsync();
            if (fails)
            {
                turn.GivenUp.ThrowIfCancellationRequested();
            }
        }).PlayAsync([StopsIt, StopsIt], runs: 1, parallel: 1, ended.Add, stop.Token);

        await Should.ThrowAsync<OperationCanceledException>(playing);

        ended.ShouldBeEmpty();
        _brains.ShouldHaveSingleItem().IsDisposed.ShouldBeTrue();
        Directory.EnumerateFileSystemEntries(Temporary).ShouldBeEmpty();
        Directory.EnumerateFileSystemEntries(Saved).ShouldBeEmpty();
    }

    [Fact]
    public async Task Cases_are_played_side_by_side_up_to_the_limit()
    {
        var gate = new Lock();
        var (now, most) = (0, 0);
        var two = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runs = await Rig(async turn =>
        {
            lock (gate)
            {
                most = Math.Max(most, ++now);
                if (now == 2)
                {
                    two.TrySetResult();
                }
            }

            await two.Task.WaitAsync(TimeSpan.FromSeconds(30), turn.GivenUp); // the first waits for another beside it
            await Stops(turn);
            lock (gate)
            {
                now--;
            }
        }).PlayAsync([StopsIt, StopsIt, StopsIt, StopsIt, StopsIt], runs: 1, parallel: 2, _ => { }, Ct);

        runs.ShouldAllBe(r => r.Verdict == CaseVerdict.Passed);
        most.ShouldBe(2);
    }

    [Fact]
    public async Task Each_case_is_played_as_often_as_asked_and_told_as_it_ends()
    {
        var other = StopsIt with { Name = "e02-stop-too" };
        List<(string, int)> ended = [];

        var runs = await Rig(Stops).PlayAsync([StopsIt, other], runs: 3, parallel: 1, r => ended.Add((r.Case, r.Run)), Ct);

        runs.Select(r => (r.Case, r.Run)).ShouldBe([
            ("e01-stop", 1), ("e01-stop", 2), ("e01-stop", 3), ("e02-stop-too", 1), ("e02-stop-too", 2), ("e02-stop-too", 3),
        ]);
        ended.ShouldBe([
            ("e01-stop", 1), ("e02-stop-too", 1), ("e01-stop", 2), ("e02-stop-too", 2), ("e01-stop", 3), ("e02-stop-too", 3),
        ], "every case once before any is played again");
    }

    /// <summary>The refusals of the app's tools are the same words here, as they are the same tools: outside a question nothing acts.</summary>
    [Fact]
    public async Task Outside_the_user_s_question_the_tools_refuse_as_in_the_app()
    {
        string? refused = null;

        await Rig(async turn =>
        {
            // As a message from another session would find it.
            _brains.Last().Setup.Asked.End(YardMcp.ChatKey(FakeYardDirectory.WorkspaceOf("Harbor"), overview: false)!);
            refused = (await turn.CallAsync("stop_chat")).Text;
        }).PlayAsync(StopsIt, 1, Ct);

        refused.ShouldNotBeNull().ShouldContain("Only the user's own question can do that");
    }
}
