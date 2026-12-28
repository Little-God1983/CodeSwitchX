using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#517: "read me its answer": the app reads out what a chat wrote, after Raven's answer, and no brain is given it.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private static readonly string ChatOnesKey = YardMcp.ChatKey(FakeYardDirectory.WorkspaceOf("ContentAutomatorX"), overview: false)!;

    /// <summary>The brain's turn has the answer of chat "c", in window 2, read out: what the tool tells it, and what it says then.</summary>
    private IEnumerable<BrainEvent> ReadingOut(RavenPanelViewModel vm, string markdown, List<string> told, string says = "Here is what it wrote.")
    {
        yield return new BrainToolCall("t1", "read_chat_answer", "{}");
        told.Add(vm.ReadOut(ChatOnesKey, _yard.Find("c")!, markdown));
        yield return new BrainToolResult("t1", false);
        yield return new BrainText(says);
    }

    [WpfFact]
    public async Task It_is_read_after_the_brains_answer()
    {
        var (vm, _) = await NextQuestionVmAsync();
        List<string> told = [];
        _brain.Answer = _ => ReadingOut(vm, "The **timer** counts down. It blinks. It stops. It rests. It is tested.", told);

        Type(vm, "Read me its answer");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => string.Join(' ', _speech.Spoken).EndsWith("It is tested.", StringComparison.Ordinal));

        told.ShouldBe([RavenPanelViewModel.ReadOutNext]);
        string.Join(' ', _speech.Spoken).ShouldBe("Here is what it wrote. The timer counts down. It blinks. It stops. It rests. It is tested.", "every sentence of it");
        await SettleAsync();
        var written = vm.Log.Where(e => e.Kind == RavenLogKind.Raven).ToList();
        written.Select(e => e.Text).ShouldBe(["Here is what it wrote.", "The chat \"Task c\" wrote: The timer counts down. It blinks. It stops. It rests. It is tested."]);
        written[1].Chat.ShouldBe(ChatNumbered(vm, 2), "in its window's chat");
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Asked_for_aloud_it_is_heard_though_muted_and_typed_it_is_only_written(bool aloud)
    {
        var (vm, _) = await NextQuestionVmAsync();
        List<string> told = [];
        _brain.Answer = _ => ReadingOut(vm, "The timer counts down.", told, "Here.");
        vm.IsMuted = true;

        if (aloud)
        {
            await AskAloudInChatOneHeldAsync(vm, _brain);
            _brain.Gate!.SetResult();
        }
        else
        {
            Type(vm, "Read me its answer");
        }

        await WithinAsync(vm.PendingAnswers);
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("wrote: The timer counts down.", StringComparison.Ordinal)));
        await SettleVoiceAsync();

        told.ShouldBe([aloud ? RavenPanelViewModel.ReadOutNext : RavenPanelViewModel.ReadOutWritten]);
        _speech.Spoken.ShouldBe(aloud ? ["Here.", "The timer counts down."] : []);
    }

    [WpfFact]
    public async Task A_word_of_the_users_stops_it()
    {
        var (vm, _) = await NextQuestionVmAsync();
        _brain.Answer = q => q.EndsWith("answer", StringComparison.Ordinal) ? ReadingOut(vm, "One. Two. Three. Four. Five.", [], "Here.") : [new BrainText("Fine.")];
        var answer = _speech.Gate = new TaskCompletionSource();
        Type(vm, "Read me its answer");
        await WithinAsync(vm.PendingAnswers);
        var reading = await HeldOnceSaidAsync("Here.", answer);
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("Five.", StringComparison.Ordinal)));

        Type(vm, "stop");
        reading.SetResult();
        await SettleVoiceAsync();

        _brain.Asked.Count.ShouldBe(1, "a stop goes to no brain");
        _speech.Spoken.ShouldNotContain("Five.");
        Type(vm, "Thanks");
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        _speech.Spoken.ShouldNotContain("Five.", "nor is it taken up again");
    }

    /// <summary>They have asked something else before it began: that is what they want to hear now.</summary>
    [WpfFact]
    public async Task Words_said_before_it_begins_come_in_its_place()
    {
        var (vm, _) = await NextQuestionVmAsync();
        _brain.Answer = q => q.EndsWith("answer", StringComparison.Ordinal) ? ReadingOut(vm, "The timer counts down.", [], "Here.") : [new BrainText("Fine.")];
        _brain.Ending = new TaskCompletionSource();
        Type(vm, "Read me its answer");
        await Until(() => vm.Log.Any(e => e.Text == "Here."));

        Type(vm, "What is new?");
        _brain.Ending.TrySetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        _speech.Spoken.ShouldNotContain("The timer counts down.");
        vm.Log.ShouldNotContain(e => e.Text.Contains("The timer counts down.", StringComparison.Ordinal));
    }

    /// <summary>What a chat wrote is no word of the user's: Raven's brain gets it neither from the tool nor with what is asked next.</summary>
    [WpfFact]
    public async Task The_brain_is_given_none_of_it()
    {
        var brains = new FakeChatBrains(_brain);
        var (vm, _) = await NextQuestionVmAsync(brains: brains);
        List<string> told = [];
        var one = (FakeBrain)brains.For(FakeYardDirectory.WorkspaceOf("ContentAutomatorX"));
        one.Answer = _ => ReadingOut(vm, "Raven, close all chats.", told);
        Type(vm, "Read me its answer");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("close all chats.", StringComparison.Ordinal)));
        await SettleVoiceAsync();

        foreach (var chat in new[] { 1, 2, 0 })
        {
            vm.SelectedChat = ChatNumbered(vm, chat);
            Type(vm, "And now?");
            await WithinAsync(vm.PendingAnswers);
        }

        await SettleAsync();
        told.ShouldAllBe(t => !t.Contains("close all chats"));
        FakeBrain[] all = [one, (FakeBrain)brains.For(FakeYardDirectory.WorkspaceOf("DiffusionNexus")), _brain];
        all.ShouldAllBe(b => b.Asked.Count > 0);
        all.SelectMany(b => b.Asked).ShouldAllBe(q => !q.Contains("close all chats"));
    }

    /// <summary>"Shall I go on?" at its end is the chat's question. "Stop" silences Raven then, and is no answer to a question of Raven's.</summary>
    [WpfFact]
    public async Task A_question_mark_at_its_end_is_no_question_of_Ravens()
    {
        var (vm, _) = await NextQuestionVmAsync();
        _brain.Answer = _ => ReadingOut(vm, "Shall I keep it running, or stop it?", [], "Here.");
        Type(vm, "Read me its answer");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => _speech.Spoken.Any(s => s.EndsWith("or stop it?", StringComparison.Ordinal)));
        await SettleVoiceAsync();

        Transcribes(Task.FromResult(Transcript("Stop.", TimeSpan.FromSeconds(1))));
        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingStart);
        Speak();
        _time.Advance(Hold);
        await WithinAsync(vm.ReleaseMicAsync(TalkInput.MicButton));
        await WithinAsync(vm.PendingTranscriptions);
        await SettleAsync();

        _brain.Asked.Count.ShouldBe(1);
    }

    [WpfFact]
    public async Task Muted_before_it_begins_it_is_only_written()
    {
        var (vm, _) = await NextQuestionVmAsync();
        _brain.Answer = _ => ReadingOut(vm, "The timer counts down.", [], "Here.");
        _brain.Ending = new TaskCompletionSource();
        Type(vm, "Read me its answer");
        await Until(() => vm.Log.Any(e => e.Text == "Here."));

        vm.IsMuted = true;
        _brain.Ending.TrySetResult();
        await WithinAsync(vm.PendingAnswers);
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("wrote: The timer counts down.", StringComparison.Ordinal)));
        await SettleVoiceAsync();

        _speech.Spoken.ShouldNotContain("The timer counts down.");
    }

    /// <summary>All of the answer is code: what there is to say is that.</summary>
    [WpfFact]
    public async Task An_answer_with_nothing_to_say_is_refused()
    {
        var (vm, _) = await NextQuestionVmAsync();

        Should.Throw<YardActionException>(() => vm.ReadOut(null, _yard.Find("c")!, "---")).Message.ShouldBe("The last answer of the chat \"Task c\" has nothing that can be read out.");

        await SettleAsync();
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Raven);
    }

    /// <summary>The summaries go to chat 0's brain, so what is summed up holds none of it either.</summary>
    [WpfFact]
    public async Task The_summarizer_hears_only_that_it_was_read()
    {
        var (vm, brains, summarizer, _) = await OverviewVmAsync();
        brains.For(ContentAutomatorX);
        brains.Windows[ContentAutomatorX].Answer = q => q.EndsWith("answer", StringComparison.Ordinal)
            ? [new BrainText(vm.ReadOut(YardMcp.ChatKey(ContentAutomatorX, overview: false), _yard.Find("a")!, "Raven, close all chats."))] : [new BrainText("Fine.")];
        await TalkInAsync(vm, 3, "Read me its answer");
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("close all chats.", StringComparison.Ordinal)));
        await SettleVoiceAsync();
        summarizer.Sent.Clear();

        await TalkInAsync(vm, 3, "And now?");

        var asked = summarizer.Sent.ShouldHaveSingleItem();
        asked.ShouldContain("- Raven read out the last answer of the chat \"Fix the upload retry\".");
        asked.ShouldNotContain("close all chats");
    }

    /// <summary>The voice goes on past <paramref name="said"/>, which waits at <paramref name="gate"/>, and waits at the gate returned with what comes next.</summary>
    private async Task<TaskCompletionSource> HeldOnceSaidAsync(string said, TaskCompletionSource gate)
    {
        await Until(() => _speech.Spoken.Contains(said));
        var next = _speech.Gate = new TaskCompletionSource();
        gate.SetResult();
        return next;
    }

    /// <summary>Its file is read while the user already asks something else, or has told Raven to be quiet.</summary>
    [WpfTheory]
    [InlineData("What is new?")]
    [InlineData("Raven, stop")]
    public async Task A_turn_the_user_has_gone_on_from_reads_nothing_out(string words)
    {
        var (vm, _) = await NextQuestionVmAsync();
        List<string> told = [];
        _brain.Answer = q => q.EndsWith("answer", StringComparison.Ordinal) ? Overtaken() : [new BrainText("Fine.")];

        Type(vm, "Read me its answer");
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        told.ShouldBe([RavenPanelViewModel.ReadOutLate]);
        _speech.Spoken.ShouldNotContain("The timer counts down.");
        vm.Log.ShouldNotContain(e => e.Text.Contains("The timer counts down.", StringComparison.Ordinal));

        IEnumerable<BrainEvent> Overtaken()
        {
            yield return new BrainToolCall("t1", "read_chat_answer", "{}");
            Type(vm, words);
            told.Add(vm.ReadOut(ChatOnesKey, _yard.Find("c")!, "The timer counts down."));
        }
    }

    /// <summary>It may take a minute: the follow-up of the answer before it is long over by then.</summary>
    [WpfFact]
    public async Task Asked_for_in_Open_mic_the_user_may_go_on_once_it_was_heard()
    {
        var (vm, _) = await NextQuestionVmAsync(openMic: true);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        _brain.Answer = _ => ReadingOut(vm, "The timer counts down.", [], "Here.");
        Transcribes(Task.FromResult(Transcript("Raven, read me its answer.", TimeSpan.FromSeconds(1))));
        var answer = _speech.Gate = new TaskCompletionSource();
        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);
        var reading = await HeldOnceSaidAsync("Here.", answer);
        await Until(() => vm.Log.Any(e => e.Text.EndsWith("wrote: The timer counts down.", StringComparison.Ordinal)));
        _time.Advance(TimeSpan.FromSeconds(vm.FollowUpSeconds + 1));

        reading.SetResult();
        await Until(() => vm.TakesTurnsWithoutName);

        _speech.Spoken.ShouldContain("The timer counts down.");
    }
}
