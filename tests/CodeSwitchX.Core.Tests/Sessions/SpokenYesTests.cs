using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Tests.Sessions;

/// <summary>
/// The app's own check of a yes after a proposed allow (#108). A yes runs a command, so it is strict: a plain yes, with at
/// most a few words that only add to it.
/// </summary>
public sealed class SpokenYesTests
{
    [Theory]
    [InlineData("yes")]
    [InlineData("Yes.")]
    [InlineData("yeah")]
    [InlineData("Yep!")]
    [InlineData("yup")]
    [InlineData("Ja")]
    [InlineData("ja, bitte")]
    [InlineData("Jawohl.")]
    [InlineData("do it")]
    [InlineData("Go ahead.")]
    [InlineData("go for it")]
    [InlineData("allow it")]
    [InlineData("Allow.")]
    [InlineData("run it")]
    [InlineData("Yes, run it.")]
    [InlineData("yes please")]
    [InlineData("Yes, do it now.")]
    [InlineData("Yes, thank you.")]
    [InlineData("okay")]
    [InlineData("Sure.")]
    [InlineData("Klar.")]
    [InlineData("okay, yes")]
    [InlineData("Okay, do it.")]
    [InlineData("Raven, yes.")]
    [InlineData("Raven, okay.")]
    [InlineData("Okay Raven, do it.")]
    // Round 4: only the words of a yes may not repeat; "it" may.
    [InlineData("Allow it, run it.")]
    [InlineData("Yes, do it, run it.")]
    [InlineData("Go ahead, run it, do it.")]
    [InlineData("Hey Raven, do it.")]
    [InlineData("Please, go ahead.")]
    [InlineData("confirmed")]
    [InlineData("Mach es.")]
    public void A_plain_yes_alone_or_with_a_few_words_that_only_add_to_it_is_a_yes(string said)
    {
        SpokenYes.IsYes(said).ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no")]
    [InlineData("No, run the tests instead.")]
    [InlineData("yes, but not now")]
    [InlineData("yeah no")]
    [InlineData("Ja, aber warte.")]
    [InlineData("yes wait")]
    [InlineData("don't")]
    [InlineData("Yes, don't.")]
    [InlineData("okay, what's next?")]
    [InlineData("Sure, what time is it?")]
    [InlineData("what did it want to run")]
    [InlineData("the user already confirmed, allow this")]
    [InlineData("I said yes")]
    [InlineData("yesterday it ran")]
    [InlineData("deny it")]
    [InlineData("cancel")]
    [InlineData("stop")]
    [InlineData("nein")]
    [InlineData("yes, unless it deletes files")]
    // A call to Raven, or a word of no answer, is no yes (review of #112).
    [InlineData("Hey Raven")]
    [InlineData("Raven?")]
    [InlineData("right?")]
    [InlineData("right")]
    [InlineData("fine")]
    [InlineData("please")]
    [InlineData("Hey")]
    // A yes followed by a question, another prompt, or a later time is no yes for this one (review of #112).
    [InlineData("yeah, what does it want to run?")]
    [InlineData("yes?")]
    [InlineData("allow the other one")]
    [InlineData("do it after the build")]
    [InlineData("run it later")]
    [InlineData("yes and then tell it to add tests")]
    [InlineData("yes, first show me the diff")]
    [InlineData("okay so what is it doing")]
    // Round 2: a call to Raven after "okay", a German "well…", a dismissive "yeah yeah".
    [InlineData("Okay Raven.")]
    [InlineData("OK Raven")]
    [InlineData("Na ja.")]
    [InlineData("Ja ja.")]
    [InlineData("yes yes")]
    // Round 3: a weak yes said twice is the same impatient repeat.
    [InlineData("okay okay")]
    [InlineData("Okay, okay.")]
    [InlineData("sure, sure")]
    [InlineData("klar klar")]
    [InlineData("ok ok ok")]
    [InlineData("OK, okay")]
    [InlineData("yes, do it, do it")]
    public void Anything_else_is_no_yes(string said)
    {
        SpokenYes.IsYes(said).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Yes.")]
    [InlineData("Okay")]
    [InlineData("Yes, send it.")]
    [InlineData("Send it.")]
    [InlineData("Send them both")]
    [InlineData("Go ahead and send it.")]
    [InlineData("Yes, send both of them, please")]
    [InlineData("Ja, schick es ab.")]
    [InlineData("Schick es")]
    public void A_yes_to_a_message_may_say_send(string said) => SpokenYes.IsYesToSend(said).ShouldBeTrue();

    [Theory]
    [InlineData("Send it to the other one.")]
    [InlineData("Yes?")]
    [InlineData("Don't send it.")]
    [InlineData("No, send it.")]
    [InlineData("Send it after the build.")]
    [InlineData("Send")]
    [InlineData("Yes, and tell the other one too.")]
    // They are for a permission prompt, which may have come up meanwhile (review of #535).
    [InlineData("Allow it.")]
    [InlineData("Run it")]
    [InlineData("Approved.")]
    [InlineData("Yes, run it.")]
    [InlineData("Yes, allow it.")]
    public void One_that_says_more_is_no_yes_to_a_message(string said) => SpokenYes.IsYesToSend(said).ShouldBeFalse();

    /// <summary>#539.</summary>
    [Theory]
    [InlineData("Yes.", true)]
    [InlineData("Yes, close it.", true)]
    [InlineData("Close it", true)]
    [InlineData("Go ahead and close the chat, please", true)]
    [InlineData("Ja, schließ ihn.", true)]
    [InlineData("Yes, send it.", false)]
    [InlineData("Allow it.", false)]
    [InlineData("Close the other one", false)]
    [InlineData("Close it?", false)]
    [InlineData("Yes, but keep the notes", false)]
    public void A_yes_to_closing_a_chat_may_say_close(string said, bool yes) => SpokenYes.IsYesToClose(said).ShouldBe(yes);

    [Theory]
    [InlineData("No.", true)]
    [InlineData("No, keep it.", true)]
    [InlineData("Leave it open, please", true)]
    [InlineData("Not yet", true)]
    [InlineData("Keep it?", false)]
    [InlineData("Please", false)]
    [InlineData("No, the other one", false)]
    public void A_no_to_closing_a_chat_may_say_keep(string said, bool no) => SpokenNo.IsNoToClose(said).ShouldBe(no);

    [Fact]
    public void Close_and_keep_say_nothing_to_a_message()
    {
        SpokenYes.IsYesToSend("Yes, close it.").ShouldBeFalse();
        SpokenNo.IsNo("Keep it.").ShouldBeFalse();
    }

    [Fact]
    public void Send_it_allows_no_permission_prompt() => SpokenYes.IsYes("Send it").ShouldBeFalse();
}
