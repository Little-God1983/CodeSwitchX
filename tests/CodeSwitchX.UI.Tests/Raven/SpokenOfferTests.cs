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

    private static YardChat Chat(string title, string workspace) => new(title, title, new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(workspace))),
        workspace, SessionState.Idle, NeedsYou: false, default, "", null, null, 0, null, null, RunsHere: true);

    [Theory]
    [InlineData("In Harbor, the docs pass is through. Shall I tell it to publish the pages?", "Publish the pages.")]
    [InlineData("In Harbor, the docs pass is through; shall I tell it to publish the pages?", "Publish the pages.")]
    [InlineData("Shall I tell the docs pass to run the link check again?", "Run the link check again.")]
    [InlineData("Should I ask it to look at the log?", "Look at the log.")]
    [InlineData("It found two errors. Shall I have it fix them?", "Fix them.")]
    [InlineData("Do you want me to tell it to go ahead?", "Go ahead.")]
    public void The_message_is_what_the_question_says_it_would_be_told(string asked, string message) => SpokenOffer.In(asked).ShouldNotBeNull().Message.ShouldBe(message);

    /// <summary>No message in it, or not one a plain yes settles.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("The pages are online.")]
    [InlineData("It asks whether to publish the pages. Shall I tell it to?")]
    [InlineData("Shall I close it?")]
    [InlineData("Shall I look into why it failed?")]
    [InlineData("Shall I ask the docs pass whether the publish went through?")]
    [InlineData("Shall I ask it why it failed to publish?")]
    [InlineData("Shall I tell it not to publish the pages?")]
    [InlineData("Shall I tell it to publish the pages or to wait?")]
    [InlineData("Shall I tell it to wait, or do you want to look first?")]
    [InlineData("Shall I tell it to publish? Or shall I tell it to wait?")]
    [InlineData("Shall I tell it to wait? Shall I tell it to publish?")]
    [InlineData("Shall I tell it to run the link check once the pages are online?")]
    [InlineData("Shall I tell it to run the link check when that is done?")]
    [InlineData("Shall I tell it to merge if the tests pass?")]
    [InlineData("Shall I tell it to merge after that?")]
    [InlineData("Shall I close the docs pass, or shall I tell it to publish?")]
    [InlineData("Shall I look into it, or do you want me to tell it to publish?")]
    [InlineData("Shall I close the docs pass and tell the lamp timer to go on?")]
    [InlineData("It asked: \"Shall I tell it to merge?\"")]
    public void Anything_else_is_no_offer_a_yes_can_send(string? asked) => SpokenOffer.In(asked).ShouldBeNull();

    [Theory]
    [InlineData("Publish the pages.", true)]
    [InlineData("publish the  pages", true)]
    [InlineData("Yes, publish the pages.", true)]
    [InlineData("Please publish the pages.", true)]
    [InlineData("Publish the pages now.", false)]
    [InlineData("Publish the old pages.", false)]
    [InlineData("Don't publish the pages.", false)]
    [InlineData("Yes.", false)]
    [InlineData("", false)]
    public void What_is_sent_is_word_for_word_what_was_offered(string message, bool says) =>
        SpokenOffer.In("Shall I tell it to publish the pages?")!.Says(message).ShouldBe(says);

    /// <summary>What is written and not said counts too: nobody hears a star.</summary>
    [Theory]
    [InlineData("Delete *.log.", false)]
    [InlineData("Delete .log.", true)]
    public void A_sign_within_a_word_makes_it_another_one(string message, bool says) => SpokenOffer.In("Shall I tell it to delete .log?")!.Says(message).ShouldBe(says);

    private static string? For(string asked, params YardChat[] chats) => SpokenOffer.ChatIn(asked, chats, c => c == Docs ? "the pages about the upload" : null)?.Title;

    [Fact]
    public void The_chat_is_the_one_the_question_names()
    {
        For("In Harbor, the docs pass is through. Shall I tell it to publish?", Docs, Links, Lamp).ShouldBe("Docs pass");
        For("In Harbor, the pages about the upload: they are written. Shall I tell it to publish?", Docs, Links, Lamp).ShouldBe("Docs pass", "by what it is about");
        For("Shall I tell the lamp timer to go ahead?", Docs, Links, Lamp).ShouldBe("Lamp timer", "its title is enough where no other chat has it");
        For("In Lighthouse, it is through. Shall I tell it to go ahead?", Docs, Links, Lamp).ShouldBe("Lamp timer", "the only one of its project");
    }

    [Fact]
    public void With_any_doubt_which_it_is_there_is_none()
    {
        For("It is through. Shall I tell it to publish?", Docs).ShouldBeNull("nothing is named");
        For("In Harbor, it is through. Shall I tell it to publish?", Docs, Links, Lamp).ShouldBeNull("Harbor has two");
        For("In Harbor, the docs pass is through. Shall I tell the link check to run?", Docs, Links, Lamp).ShouldBeNull("two are named");
        For("The docs pass asks for the one in Lighthouse to go on. Shall I tell it to go on?", Docs, Links, Lamp).ShouldBeNull("another project is named");
        For("The docs pass is through. Shall I tell it to publish?", Docs, Chat("Docs pass", "Quay")).ShouldBeNull("two projects have one of that title");
        For("Shall I tell the test to run?", Chat("Test", "Quay"), Lamp).ShouldBeNull("one common word names nothing by itself");
    }

    /// <summary>One word that the talk is full of anyway is a name only beside its project.</summary>
    [Fact]
    public void A_title_of_one_word_counts_beside_its_project() => For("In Quay, the test is through. Shall I tell it to run again?", Chat("Test", "Quay"), Chat("Crane", "Quay")).ShouldBe("Test");
}
