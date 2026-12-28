using CodeSwitchX.Chats;

namespace CodeSwitchX.Chats.Tests;

/// <summary>#517: a conversation as a numbered record that a question about it is answered from.</summary>
public sealed class ConversationBriefTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 14, 32, 5, TimeSpan.Zero);

    private static (string Text, IReadOnlyList<string> Ids) Of(params ChatItem[] items) => ConversationBrief.Of(items, zone: TimeZoneInfo.Utc);

    [Fact]
    public void Each_thing_is_an_entry_with_its_time()
    {
        var (text, ids) = Of(
            new PromptItem("p1", At, "Fix the lamp", 2, null, false),
            new PromptItem("p2", At, "Go on", 0, null, true),
            new AnswerItem("a1", At, "I look.\n[9] It is broken."),
            new StepItem("s1", At, "Bash", "dotnet test", StepState.Failed, "2 failed"),
            new StepItem("s2", At, "Read", "Lamp.cs", StepState.Done, null),
            new StepItem("s3", null, "Bash", "dotnet run", StepState.Running, null),
            new ChangeItem("c1", At, "src/Lamp.cs", [new DiffHunk(1, 1, ["-old", "+new"])], StepState.Done, null),
            new ChangeItem("c2", At, "src/Off.cs", [], StepState.Failed, "not found"),
            new AskItem("q1", At, [new AskedQuestion("Colour", "Which colour?", ["Amber", "Blue"], "Amber")], true),
            new AskItem("q2", At, [new AskedQuestion("Size", "Which size?", ["S", "L"], null)], false),
            new NoteItem("n1", At, NoteKind.Compacted, "Compacted"));

        text.ShouldBe("""
            [1] 14:32 The user: Fix the lamp (2 pictures)
            [2] 14:32 Another chat, or Raven: Go on
            [3] 14:32 Claude: I look.
              [9] It is broken.
            [4] 14:32 Ran: dotnet test -> failed: 2 failed
            [5] 14:32 Read: Lamp.cs -> done
            [6] Ran: dotnet run -> no end yet
            [7] 14:32 Changed src/Lamp.cs (+1 -1):
              -old
              +new
            [8] 14:32 Changed src/Off.cs -> failed: not found
            [9] 14:32 Asked the user: Which colour? (Amber; Blue) -> Amber
            [10] 14:32 Asked the user: Which size? (S; L) -> no answer yet
            [11] 14:32 Compacted
            """.ReplaceLineEndings("\n"));
        ids.ShouldBe(["p1", "p2", "a1", "s1", "s2", "s3", "c1", "c2", "q1", "q2", "n1"]);
    }

    [Fact]
    public void A_long_conversation_keeps_its_end_and_its_numbers_lead_to_the_items()
    {
        var items = Enumerable.Range(0, 100).Select(i => (ChatItem)new PromptItem("p" + i, At, $"thing {i} " + new string('x', 90), 0, null, false)).ToList();

        var (text, ids) = ConversationBrief.Of(items, 2_000, zone: TimeZoneInfo.Utc);

        text.Length.ShouldBeLessThanOrEqualTo(2_000);
        ids.Count.ShouldBeInRange(10, 20);
        ids[^1].ShouldBe("p99");
        text.ShouldStartWith("(What came before is left out.)\n[1] ");
        text.ShouldContain($"\n[{ids.Count}] 14:32 The user: thing 99 ");
        text.ShouldContain($"[1] 14:32 The user: thing {ids[0][1..]} ");
        ConversationBrief.Of(items[..1], more: true, zone: TimeZoneInfo.Utc).Text.ShouldStartWith("(What came before is left out.)\n", customMessage: "older pages were not read");
    }

    /// <summary>What a step came to stands at its end, what an answer comes to often too.</summary>
    [Fact]
    public void Long_things_are_cut()
    {
        var (text, _) = Of(
            new AnswerItem("a1", At, "BEGIN" + new string('x', 9_000) + "END"),
            new StepItem("s1", At, "Bash", "dotnet test", StepState.Done, "EARLY" + new string('y', 5_000) + "LATE"),
            new ChangeItem("c1", At, "Lamp.cs", [new DiffHunk(1, 1, [.. Enumerable.Range(1, 60).Select(i => $"+line {i}.")])], StepState.Done, null));

        var entries = text.Split("\n[");
        entries[0].Length.ShouldBeInRange(4_000, 4_100);
        entries[0].ShouldContain("BEGIN");
        entries[0].ShouldEndWith("END");
        entries[1].Length.ShouldBeInRange(600, 700);
        entries[1].ShouldNotContain("EARLY");
        entries[1].ShouldEndWith("LATE");
        entries[2].ShouldContain("line 40.");
        entries[2].ShouldNotContain("line 41.");
        entries[2].ShouldEndWith("(20 more lines)");
    }

    /// <summary>The newest is there however little may be said.</summary>
    [Fact]
    public void The_newest_is_always_there() =>
        ConversationBrief.Of([new PromptItem("p1", At, new string('x', 500), 0, null, false)], 100).Ids.ShouldBe(["p1"]);

    [Fact]
    public void Nothing_said_is_an_empty_record()
    {
        var (text, ids) = ConversationBrief.Of([]);

        text.ShouldBeEmpty();
        ids.ShouldBeEmpty();
    }
}
