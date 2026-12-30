using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>How Raven names a piece of work (#534): the project and what it is about, never "chat", and the more of it the longer ago the user was on it.</summary>
public class WorkNamesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);

    private const string Lamp = "the lamp that flickers at dusk";

    private static WorkName Of(double? hoursAgo, string? subject = Lamp, string? asked = "take the old timer out, it fired twice", bool inMind = true, string project = "Atlas") =>
        WorkNames.Of(project, subject, "Fix the lamp", hoursAgo is { } hours ? Now.AddHours(-hours) : null, Now, inMind, asked);

    /// <summary>The design's table: under 15 minutes, up to 8 hours, longer.</summary>
    [Theory]
    [InlineData(0.2, "The tests pass now.")]
    [InlineData(0.25, "In Atlas, the lamp that flickers at dusk: the tests pass now.")]
    [InlineData(8.0, "In Atlas, the lamp that flickers at dusk: the tests pass now.")]
    [InlineData(8.1, "In Atlas, you were working on the lamp that flickers at dusk. You had asked: take the old timer out, it fired twice. The tests pass now.")]
    [InlineData(null, "In Atlas, the lamp that flickers at dusk: the tests pass now.")] // when is not known
    public void The_longer_ago_the_user_was_on_it_the_more_is_said(double? hoursAgo, string said) => Of(hoursAgo).Came("the tests pass now.").ShouldBe(said);

    /// <summary>It is the morning of 30 December, nine o'clock (#536).</summary>
    [Theory]
    [InlineData(11, "Last night you had asked: take the old timer out.")]
    [InlineData(13, "Yesterday evening you had asked: take the old timer out.")]
    [InlineData(67, "On Sunday afternoon you had asked: take the old timer out.")]
    public void When_it_was_asked_is_said_with_it(double hoursAgo, string said) =>
        WorkNames.Of("Atlas", Lamp, "Fix the lamp", Now.AddHours(-hoursAgo), Now, inMind: false, "take the old timer out", (Now.AddHours(-hoursAgo), TimeZoneInfo.Utc))
            .Came("it is done.").ShouldBe($"In Atlas, you were working on {Lamp}. {said} It is done.");

    [Theory]
    [InlineData(0.1, "It wants to run npm test.")]
    [InlineData(1, "In Atlas, the lamp that flickers at dusk wants to run npm test.")]
    [InlineData(20, "In Atlas, you were working on the lamp that flickers at dusk. It wants to run npm test.")]
    public void What_it_does_is_said_after_its_name(double hoursAgo, string said) => Of(hoursAgo, asked: null).Does("wants to run npm test.").ShouldBe(said);

    [Theory]
    [InlineData(0.1, "Its Explore sub-agent wants to read App.cs.")]
    [InlineData(1, "In Atlas, the lamp that flickers at dusk: its Explore sub-agent wants to read App.cs.")]
    [InlineData(20, "In Atlas, you were working on the lamp that flickers at dusk. Its Explore sub-agent wants to read App.cs.")]
    public void A_sub_agent_is_named_with_the_work_it_is_of(double hoursAgo, string said) =>
        Of(hoursAgo, asked: null).Does("wants to read App.cs.", agent: "Explore").ShouldBe(said);

    /// <summary>The user asked about it a minute ago, and Raven has told of something else since: "it" would be that.</summary>
    [Fact]
    public void It_is_named_however_fresh_once_the_talk_has_moved_on() =>
        Of(0.01, inMind: false).Came("the tests pass now.").ShouldBe("In Atlas, the lamp that flickers at dusk: the tests pass now.");

    [Theory]
    [InlineData("Fix the lamp", "In Atlas, Fix the lamp: the tests pass.")]
    [InlineData("Why does it flicker? Please fix it.", "In Atlas, Why does it flicker, Please fix it: the tests pass.")] // the voice would take a sentence to end in it
    public void Without_a_subject_the_title_stands_in(string title, string said) =>
        WorkNames.Of("Atlas", null, title, null, Now, false, null).Came("the tests pass.").ShouldBe(said);

    [Fact]
    public void Of_no_project_only_the_work_is_named() => Of(1, project: "").Came("the tests pass.").ShouldBe("The lamp that flickers at dusk: the tests pass.");

    /// <summary>What was asked is cut where it is long: it is a reminder, and what came of it is the news.</summary>
    [Fact]
    public void What_was_asked_is_a_short_reminder()
    {
        var said = Of(20, asked: string.Join(' ', Enumerable.Repeat("again", 60))).Came("it is done.");

        said.Split(' ').Length.ShouldBeLessThan(50);
        said.ShouldEndWith("again… It is done.");
    }

    public static TheoryData<string> FixedLines()
    {
        var chat = new YardChat("a", "Docs pass", Guid.NewGuid(), "Harbor", SessionState.Idle, false, Now, "", null, null, 0, null, null);
        var entry = new ChatLedgerEntry("a", chat.WorkspaceId, LedgerKind.Finished, Now, null, "done", "it asks whether to merge");
        ChatNewsLine Line(ChatNewsKind kind, bool unseen = false) => new("a", chat.WorkspaceId, "Harbor", "Docs pass", kind, "log in", null, false) { Unseen = unseen };
        return
        [
            .. Enum.GetValues<ChatNewsKind>().Select(k => RavenPanelViewModel.NewsSentence(Line(k), "the pages are online", WorkNames.Of(Line(k)))),
            RavenPanelViewModel.NewsSentence(Line(ChatNewsKind.Finished, unseen: true), null, WorkNames.Of(Line(ChatNewsKind.Finished))),
            RavenPanelViewModel.NewsSentence(Line(ChatNewsKind.Finished) with { Workspace = "" }, null, WorkNames.Of(Line(ChatNewsKind.Finished) with { Workspace = "" })),
            RavenPanelViewModel.AskedLine([(chat, entry)]),
            RavenPanelViewModel.AskedLine([(chat, entry), (chat, entry)]),
            RavenPanelViewModel.ConfirmedLine(allowed: true),
            RavenPanelViewModel.ConfirmedLine(allowed: false),
            RavenPanelViewModel.NoQuestionsLine,
            RavenPanelViewModel.NotHeardLine,
            RavenPanelViewModel.NothingNewLine,
            SpokenText.Of(string.Join(' ', Enumerable.Repeat("A sentence.", 300))),
        ];
    }

    /// <summary>The user says "chat" when they like; Raven names the work.</summary>
    [Theory]
    [MemberData(nameof(FixedLines))]
    public void No_line_the_app_says_has_the_word_chat(string line)
    {
        line.ShouldNotBeEmpty();
        line.Split(' ', '.', ',', ':', '\'').ShouldNotContain(w => w.Equals("chat", StringComparison.OrdinalIgnoreCase) || w.Equals("chats", StringComparison.OrdinalIgnoreCase));
    }
}
