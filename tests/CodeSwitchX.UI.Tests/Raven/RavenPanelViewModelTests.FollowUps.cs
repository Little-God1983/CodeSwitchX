using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #503: what the user says later of something Raven follows, and what Raven knows of it. Every brain is told what is followed with each question. The words of that by
/// themselves: <see cref="MissionsTests"/>. What comes of a follow-up: <c>RavenPanelViewModelTests.Missions.cs</c>.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string InHarborNow = "[The user is in chat 2, Harbor: \"it\" and \"this\" mean that window unless they name another.]\n";

    /// <summary>What the brain was told of what is followed in front of a question or a report; "" for nothing.</summary>
    private static string FollowUpsIn(string asked)
    {
        var from = asked.IndexOf("[Follow-ups: ", StringComparison.Ordinal);
        return from < 0 ? "" : asked[from..(asked.IndexOf("]\n", from, StringComparison.Ordinal) + 2)];
    }

    /// <summary>"What are you waiting for?" was answered with a guess: a brain's conversation may have begun anew, and another chat's brain had never known.</summary>
    [WpfFact]
    public async Task A_question_goes_with_what_Raven_follows_right_after_the_briefing()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("The docs."));
        await AsksInAsync(vm, 2, "have the docs published");
        _yard.Now("docs", SessionState.Working);
        _time.Advance(TimeSpan.FromMinutes(3));

        await AsksInAsync(vm, 2, "what are you waiting for?");
        await AsksInAsync(vm, 0, "what are you waiting for?");

        FollowUpsIn(harbor.Asked[0]).ShouldBeEmpty("nothing was followed yet");
        const string docs = "\n\"Docs pass\" in Harbor (id docs): given the task \"publish the pages\" 3 minutes ago, for the user's words \"have the docs published\"; still at work";
        harbor.Asked[1].ShouldBe(KeptNote + BriefingTests.ThisWindow + "\nHarbor: \"Docs pass\" (id docs, send_to \"docs-1a\") is working, for 1m.]\n"
            + MissionsTests.FollowUps + docs + ".]\n" + InHarborNow + "what are you waiting for?");
        _brain.Asked.ShouldHaveSingleItem().ShouldEndWith("]\n" + MissionsTests.FollowUps + docs + "; asked in chat 2 Harbor.]\nwhat are you waiting for?");
    }

    /// <summary>The report says what is to be told of its own. Beside it stands what else is followed, one that waits for its turn to be told too.</summary>
    [WpfFact]
    public async Task A_report_goes_with_what_else_is_followed_and_not_with_its_own()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("crane", "log the cranes"), .. Gives("lamp", "light the lamp")], Says("Published."), Says("Logged."));
        await AsksInAsync(vm, 2, "have the docs published, the cranes logged and the lamp lit");
        vm.PressMic(TalkInput.MicButton); // the user talks: neither is told before both are due
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await EndsAskedAsync(ledger, "crane", "log the cranes", "the cranes are logged");
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await TellsAllAsync(vm);

        var (first, second) = (Reports(harbor)[0], Reports(harbor)[1]);
        const string words = "2 minutes ago, for the user's words \"have the docs published, the cranes logged and the lamp lit\"";
        const string lamp = "\n\"Lamp timer\" in Lighthouse (id lamp): given the task \"light the lamp\" " + words + "; still at work.]\n";
        first.ShouldContain("You gave the chat \"Docs pass\" in Harbor");
        FollowUpsIn(first).ShouldBe(MissionsTests.FollowUps + "\n\"Crane log\" in Quay (id crane): given the task \"log the cranes\" " + words
            + "; its turn has ended, and its report is next." + lamp);
        first.ShouldContain("; still at work.]\n[Report from CodeSwitchX, ", customMessage: "after the briefing, right before the report");
        second.ShouldContain("You gave the chat \"Crane log\" in Quay");
        FollowUpsIn(second).ShouldBe(MissionsTests.FollowUps + lamp, "the docs are told by then");
        Reports(harbor).Count.ShouldBe(2);
    }

    /// <summary>Two tasks that one turn ended are told in one report: the one that goes along is no follow-up beside it either.</summary>
    [WpfFact]
    public async Task What_a_report_takes_in_is_not_told_beside_it_as_followed()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Gives("docs", "and check the links"));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "have the docs published");
        vm.PressMic(TalkInput.MicButton); // the user talks on
        await EndsAskedAsync(ledger, "docs", "mend the header", "the header is mended");
        IsInAnotherTurn("docs"); // the first task's own
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await AsksInAsync(vm, 2, "and the links checked");
        await TellsAllAsync(vm);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe("Earlier the user said to you, in this order: \"have the docs published\"; \"and the links checked\".");
        FollowUpsIn(report).ShouldBeEmpty();
    }

    /// <summary>A chat is noted by the title it has then, which for one just started is the start of its task. The briefing names it as the Yard does now, and so do the follow-ups.</summary>
    [WpfFact]
    public async Task What_is_followed_is_told_by_the_title_the_Yard_shows_now()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("The docs."), Says("The docs."));
        await AsksInAsync(vm, 2, "have the docs published");
        _yard.Titled("docs", "Pages online");

        await AsksInAsync(vm, 2, "what are you waiting for?");
        _yard.Gone("docs");
        await AsksInAsync(vm, 2, "and now?");

        FollowUpsIn(harbor.Asked[1]).ShouldContain("\n\"Pages online\" in Harbor (id docs): ");
        FollowUpsIn(harbor.Asked[2]).ShouldContain("\n\"Docs pass\" in Harbor (id docs): ", customMessage: "it is off the Yard: by the name it was noted with, until its report comes due");
    }

    /// <summary>With one brain for every chat there is no ledger to follow anything by, and nothing is told of it.</summary>
    [WpfFact]
    public async Task A_panel_that_briefs_nobody_tells_of_no_follow_up()
    {
        var (vm, _) = await LedgerVmAsync();

        await AsksInAsync(vm, 1, "what are you waiting for?");

        FollowUpsIn(_brain.Asked.ShouldHaveSingleItem()).ShouldBeEmpty();
    }
}
