using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What Raven offered to tell a chat, found in its own question (#552).</summary>
public class SpokenOfferTests
{
    private static readonly YardChat Docs = Chat("Docs pass", "Harbor");
    private static readonly YardChat Links = Chat("Link check", "Harbor");
    private static readonly YardChat Lamp = Chat("Lamp timer", "Lighthouse");
    private static readonly YardChat[] All = [Docs, Links, Lamp];

    private static YardChat Chat(string title, string workspace) => new($"{title} in {workspace}", title, FakeYardDirectory.WorkspaceOf(workspace), workspace, SessionState.Idle, NeedsYou: false,
        default, "", null, null, 0, null, null, RunsHere: true);

    private static SpokenOffer? In(string? asked, params YardChat[] chats) =>
        SpokenOffer.In(asked, chats is [] ? All : chats, c => c == Docs ? "the pages about the upload" : null);

    private const string Through = "In Harbor, the docs pass is through. ";

    [Theory]
    [InlineData(Through + "Shall I tell it to publish the pages?", "Publish the pages.")]
    [InlineData("In Harbor, the docs pass is through; shall I tell it to publish the pages?", "Publish the pages.")]
    [InlineData("In Harbor, the docs pass is through, and it asks whether to publish the pages. So shall I tell it to publish them?", "Publish them.")]
    [InlineData("Its tests have not run yet. Shall I tell the docs pass to run the tests now?", "Run the tests now.")]
    [InlineData("The pages are written. In Harbor, shall I tell the docs pass to go ahead?", "Go ahead.")]
    [InlineData("Should I ask the docs pass to look at the log again?", "Look at the log again.")]
    [InlineData(Through + "Do you want me to tell it to merge pull request 12?", "Merge pull request 12.")]
    public void The_message_is_what_the_question_says_it_would_be_told(string asked, string message)
    {
        var offer = In(asked).ShouldNotBeNull();

        (offer.Message, offer.Chat).ShouldBe((message, Docs));
    }

    /// <summary>No message in it, or not one a plain yes settles. Each names the chat, so that is not why.</summary>
    [Theory]
    [InlineData("The pages are online.")]
    [InlineData("Shall I tell it to?")]
    [InlineData("Shall I close it?")]
    [InlineData("Shall I ask it whether the publish went through?")]
    [InlineData("Shall I ask it why it failed to publish?")]
    [InlineData("Shall I have it fix them?")]
    [InlineData("Shall I have it closed?")]
    // The opposite, in front of the message or of the offer.
    [InlineData("Shall I tell it not to publish the pages?")]
    [InlineData("Shall I tell it to not publish the pages?")]
    [InlineData("Shall I tell it there's no need to publish the pages?")]
    [InlineData("Shall I tell it it's too early to merge?")]
    [InlineData("Shall I tell it you refuse to merge?")]
    [InlineData("You don't want me to tell it to publish the pages?")]
    [InlineData("You do not want me to tell it to publish the pages?")]
    [InlineData("So I should not, or shall I tell it to publish the pages?")]
    // One of several things.
    [InlineData("Shall I tell it to publish the pages or to wait?")]
    [InlineData("Shall I tell it to wait, or do you want to look first?")]
    [InlineData("Shall I tell it to wait? Shall I tell it to publish?")]
    [InlineData("Shall I close it, or shall I tell it to publish?")]
    [InlineData("Shall I look into it, or do you want me to tell it to publish?")]
    [InlineData("Shall I tell it to commit, and then close it?")]
    [InlineData("Shall I tell it to wait and the other one to go on?")]
    [InlineData("Shall I tell the others to go on?")]
    // Not now, wherever that is said.
    [InlineData("Shall I tell it to run the link check once the pages are online?")]
    [InlineData("Shall I tell it to merge if the tests pass?")]
    [InlineData("Shall I tell it to merge after that?")]
    [InlineData("If the tests pass, shall I tell it to merge?")]
    [InlineData("If the tests pass; shall I tell it to merge?")]
    [InlineData("Once the tests pass. Shall I tell it to merge?")]
    [InlineData("When that is done, shall I tell it to publish the pages?")]
    [InlineData("After the backup, shall I tell it to delete the old pages?")]
    [InlineData("With the tests green, shall I tell it to merge?")]
    [InlineData("Shall I tell it to publish the pages tomorrow?")]
    [InlineData("Shall I tell it to go on in an hour?")]
    [InlineData("Shall I tell it to go on at five?")]
    [InlineData("Shall I tell it to go on tonight?")]
    // Words that mean somebody else once the chat reads them.
    [InlineData("Shall I tell it to keep your changes?")]
    [InlineData("Shall I tell it to discard its changes?")]
    [InlineData("Shall I tell it to send you the link?")]
    // What the voice leaves out or says otherwise, and words of somebody else's.
    [InlineData("Shall I tell it to delete *.log?")]
    [InlineData("Shall I tell it to push --force?")]
    [InlineData("Shall I tell it to write \"yes\"?")]
    [InlineData("It asks: shall I tell it to publish the pages?")]
    [InlineData("It asked \"Shall I tell it to merge?\"")]
    // What only points at what was said before: the chat has not heard it.
    [InlineData("I would keep the old pages. Shall I tell it to do that?")]
    [InlineData("Shall I tell it to do so?")]
    [InlineData("Shall I tell it to do it?")]
    [InlineData("Shall I tell it to do the same?")]
    [InlineData("Shall I tell it to take the other option?")]
    [InlineData("Shall I tell it to use the second one?")]
    // It goes out in the user's name.
    [InlineData("Shall I tell it to please run gh issue close 12 here?")]
    [InlineData("Shall I tell it to run gh issue close 12 here?")]
    public void Anything_else_is_no_offer_a_yes_can_send(string question) => In(Through + question).ShouldBeNull();

    /// <summary>"In Harbor" says where, and is no part of the message; these are, and the chat would not hear them.</summary>
    [Theory]
    [InlineData("The tests may fail. In that case, shall I tell the docs pass to skip them?")]
    [InlineData("The pages may be wrong. In that case, shall I tell the docs pass to delete them?")]
    [InlineData("In January, shall I tell the docs pass to delete the pages?")]
    [InlineData("In due course, shall I tell the docs pass to delete the pages?")]
    [InlineData("In Lighthouse, shall I tell the docs pass to delete the pages?")]
    public void A_front_that_is_no_place_is_part_of_what_was_said(string asked) => In(asked).ShouldBeNull();

    /// <summary>It is looked at on the UI thread.</summary>
    [Fact]
    public void A_very_long_question_is_none() => In($"{Through}{string.Concat(Enumerable.Repeat("and so on ", 6000))}. Shall I tell it to publish the pages?").ShouldBeNull();

    [Fact]
    public void Nothing_asked_is_no_offer() => In(null).ShouldBeNull();

    [Fact]
    public void A_message_too_long_to_keep_in_mind_is_read_back()
    {
        In($"{Through}Shall I tell it to {string.Join(' ', Enumerable.Repeat("word", 20))}?").ShouldNotBeNull();
        In($"{Through}Shall I tell it to {string.Join(' ', Enumerable.Repeat("word", 21))}?").ShouldBeNull();
    }

    [Theory]
    [InlineData("Publish the pages.", true)]
    [InlineData("publish the  pages", true)]
    [InlineData("Yes, publish the pages.", true)]
    [InlineData("Please publish the pages.", true)]
    [InlineData("Publish the pages now.", false)]
    [InlineData("Publish the old pages.", false)]
    [InlineData("Don't publish the pages.", false)]
    [InlineData("Publish the /pages.", false)]
    [InlineData("Yes.", false)]
    [InlineData("", false)]
    public void What_is_sent_is_word_for_word_what_was_offered(string message, bool says) =>
        In(Through + "Shall I tell it to publish the pages?")!.Says(message).ShouldBe(says);

    private static string? For(string asked, params YardChat[] chats) => In(asked, chats)?.Chat.Id;

    [Fact]
    public void The_chat_is_the_one_the_question_names()
    {
        For("In Harbor, the docs pass is through. Shall I tell it to publish?").ShouldBe(Docs.Id);
        For("In Harbor, the pages about the upload: they are written. Shall I tell it to publish?").ShouldBe(Docs.Id, "by what it is about");
        For("Shall I tell the lamp timer to go ahead?").ShouldBe(Lamp.Id, "its title is enough where no other chat has it");
        For("Shall I tell the docs pass in Harbor to publish?").ShouldBe(Docs.Id);
        For("Shall I tell Harbor's docs pass to publish?").ShouldBe(Docs.Id);
        For("Harbor's docs pass is through. Shall I tell it to publish?").ShouldBe(Docs.Id);
        For("In Lighthouse, it is through. Shall I tell it to go ahead?").ShouldBe(Lamp.Id, "the only one of its project");
        For("The timer is in. Shall I tell Lighthouse to go ahead?").ShouldBe(Lamp.Id, "the only one of its project");
        For("In Harbor, the docs pass is through. Shall I tell it to publish?", Docs, Chat("Docs pass", "Quay")).ShouldBe(Docs.Id, "of two with that title the one of the project it was said with");
        For("In Quay, the test is through. Shall I tell it to go on?", Chat("Test", "Quay"), Chat("Crane", "Quay")).ShouldBe("Test in Quay", "one word is a name beside its project");
    }

    [Fact]
    public void With_any_doubt_which_it_is_there_is_none()
    {
        For("It is through. Shall I tell it to publish?", Docs).ShouldBeNull("nothing is named");
        For("In Harbor, it is through. Shall I tell it to publish?").ShouldBeNull("Harbor has two");
        For("Shall I tell Harbor to publish?").ShouldBeNull("Harbor has two");
        For("In Harbor, the docs pass is through. Shall I tell the link check to run?").ShouldBeNull("two are named");
        For("The docs pass asks for the one in Lighthouse to go on. Shall I tell it to go on?").ShouldBeNull("another project is named");
        For("The docs pass is through. Shall I tell it to publish?", Docs, Chat("Docs pass", "Quay")).ShouldBeNull("two projects have one of that title");
        For("In Harbor, the docs pass is through. Shall I tell it to publish?", Docs, Docs with { Id = "another" }).ShouldBeNull("so has one project");
        For("Shall I tell the test to run?", Chat("Test", "Quay"), Lamp).ShouldBeNull("one common word names nothing by itself");
        For("The notes are written. Shall I tell it to go on?", Chat("Crane", "Notes")).ShouldBeNull("a project is named by \"in Notes\"");
        For("In Harbor, the writer waits for the docs pass. Shall I tell it to go on?").ShouldBeNull("that is on the writer");
        For("In Harbor, the docs pass is through. Shall I tell the writer to publish?").ShouldBeNull("whoever that is");
    }

    /// <summary>A task may be called as a chat is.</summary>
    [Fact]
    public void A_chat_s_name_in_the_message_names_no_chat()
    {
        For("The pages are online. Shall I tell it to go through the lamp timer?").ShouldBeNull();
        For("In Harbor, the pages are written. Shall I tell it to run the link check?").ShouldBeNull();
        For("In Quay, the log is sorted. Shall I tell it to run the test again?", Chat("Test", "Quay"), Chat("Crane", "Quay")).ShouldBeNull();
        For("The pages are written. Shall I tell it to update the docs?", Chat("Crane", "Docs")).ShouldBeNull();
        For("In Harbor, the docs pass is through. Shall I tell it to run the link check?").ShouldBeNull("nor is it told for sure whom it is for then");
    }
}
