using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

public class OrderWordsTests
{
    private static readonly YardChat Docs = Chat("Docs pass", "Harbor");
    private static readonly YardChat Lamp = Chat("Lamp timer", "Atlas");
    private static readonly YardWorkspace Atlas = new(Guid.NewGuid(), "Atlas", "General", @"C:\Atlas", [], []);

    private static YardChat Chat(string title, string workspace) =>
        new(title, title, Guid.NewGuid(), workspace, SessionState.Idle, NeedsYou: false, default, "", null, null, 0, null, null, RunsHere: true);

    private static string Words(int count) => string.Join(' ', Enumerable.Range(1, count).Select(i => $"w{i}"));

    private static string ReadBack(params RavenOrder[] orders) => OrderWords.ReadBack(orders, [.. orders.Select(_ => (string?)null)]);

    [Fact]
    public void A_message_is_read_back_with_whom_it_is_for() =>
        ReadBack(new MessageOrder(Docs, "Publish the pages.", [])).ShouldBe("In Harbor, Docs pass: \"Publish the pages.\" Shall I send it?");

    [Fact]
    public void A_message_with_no_end_of_its_own_gets_one_as_it_is_said() =>
        ReadBack(new MessageOrder(Docs, "Publish the\npages", [])).ShouldBe("In Harbor, Docs pass: \"Publish the pages\". Shall I send it?");

    /// <summary>As everywhere else (#534): a title may be the start of what the chat was first asked, cut off in a word.</summary>
    [Fact]
    public void The_work_is_named_by_what_it_is_about_where_that_is_known()
    {
        var order = new MessageOrder(Docs, "Publish the pages.", []) { About = "the pages about the upload" };

        ReadBack(order).ShouldBe("In Harbor, the pages about the upload: \"Publish the pages.\" Shall I send it?");
        OrderWords.Sent([new Delivery(order, Docs)]).ShouldBe("Done. In Harbor, the pages about the upload: it is sent.");
        OrderWords.Whom(new AnswerOrder(Docs, "q1", "Which?", ["The second."]) { About = "the upload" }).ShouldBe("In Harbor, the upload");
    }

    [Fact]
    public void Several_take_one_yes() =>
        ReadBack(new MessageOrder(Docs, "Publish the pages.", []), new MessageOrder(Lamp, "Try again.", []))
            .ShouldBe("Two things to send. In Harbor, Docs pass: \"Publish the pages.\" And in Atlas, Lamp timer: \"Try again.\" Shall I send both?");

    [Fact]
    public void Three_are_all() =>
        ReadBack(new MessageOrder(Docs, "One.", []), new MessageOrder(Lamp, "Two.", []), new MessageOrder(Docs, "Three.", []))
            .ShouldBe("3 things to send. In Harbor, Docs pass: \"One.\" In Atlas, Lamp timer: \"Two.\" And in Harbor, Docs pass: \"Three.\" Shall I send all of them?");

    [Fact]
    public void A_step_for_afterwards_is_read_with_it() =>
        ReadBack(new MessageOrder(Docs, "Publish the pages.", ["Run the link check.", "Close the issue."]))
            .ShouldBe("In Harbor, Docs pass: \"Publish the pages.\" When that is done: \"Run the link check.\" And after that: \"Close the issue.\" Shall I send it?");

    [Fact]
    public void A_new_chat_says_where_and_with_what() =>
        ReadBack(new NewChatOrder(Atlas, new YardFolder("Tools", @"C:\Atlas\Tools"), "Opus", "high", "Add a dark mode.", []))
            .ShouldBe("A new chat in Atlas, folder Tools, with Opus at high effort: \"Add a dark mode.\" Shall I start it?");

    [Fact]
    public void An_answer_says_what_was_asked() =>
        ReadBack(new AnswerOrder(Docs, "a1", "Which database?", ["Postgres, the newest"]))
            .ShouldBe("In Harbor, Docs pass asks: \"Which database?\" The answer: \"Postgres, the newest\". Shall I send it?");

    [Fact]
    public void No_more_asking_says_what_that_means() =>
        ReadBack(new StopAskingOrder()).ShouldBe("From now on I send at once and tell you so, without asking first. Shall I?");

    [Theory]
    [InlineData(40, false)]
    [InlineData(41, true)]
    public void Up_to_forty_words_are_read_whole(int words, bool isLong) => OrderWords.IsLong(Words(words)).ShouldBe(isLong);

    [Fact]
    public void Of_a_long_one_the_sum_is_said_and_that_the_card_has_all() =>
        OrderWords.ReadBack([new MessageOrder(Docs, Words(41), [])], ["it is to rewrite the page about downloads"])
            .ShouldBe("In Harbor, Docs pass, in short: it is to rewrite the page about downloads. The card has all of it. Shall I send it?");

    [Fact]
    public void Of_a_long_one_nobody_summed_up_the_start_is_said() =>
        ReadBack(new MessageOrder(Docs, Words(41), [])).ShouldBe($"In Harbor, Docs pass: \"{Words(40)}\", and so on. The card has all of it. Shall I send it?");

    [Fact]
    public void What_went_out_is_said_by_whom_it_reached() =>
        OrderWords.Sent([new Delivery(new MessageOrder(Docs, "Go.", []), Docs)]).ShouldBe("Done. In Harbor, Docs pass: it is sent.");

    [Fact]
    public void A_new_one_is_on_it() =>
        OrderWords.Sent([new Delivery(new NewChatOrder(Atlas, null, null, null, "Go.", []), Docs)]).ShouldBe("Done. A new chat in Atlas is on it.");

    [Fact]
    public void Of_several_it_is_said_that_all_went_out() =>
        OrderWords.Sent([new Delivery(new MessageOrder(Docs, "Go.", []), Docs), new Delivery(new MessageOrder(Lamp, "Go.", []), Lamp)]).ShouldBe("Done. Both are sent.");

    [Fact]
    public void One_that_did_not_go_out_is_said_by_name_with_the_reason() =>
        OrderWords.Sent([new Delivery(new MessageOrder(Docs, "Go.", []), Docs), new Delivery(new MessageOrder(Lamp, "Go.", []), Lamp, "It was closed.")])
            .ShouldBe("In Atlas, Lamp timer did not get it. It was closed. The rest is sent.");

    /// <summary>#539.</summary>
    [Fact]
    public void An_offer_to_close_a_chat_says_that_it_is_done()
    {
        var close = new CloseChatOrder(Lamp, default) { About = "the lamp that flickers" };

        ReadBack(close).ShouldBe("In Atlas, the lamp that flickers is merged and done. Shall I close it?");
        OrderWords.Sent([new Delivery(close, Lamp)]).ShouldBe("Done. In Atlas, the lamp that flickers is closed. It is among the earlier chats if you need it again.");
        OrderWords.Sent([new Delivery(close, Lamp, "It is at work again.")]).ShouldBe("In Atlas, the lamp that flickers was not closed. It is at work again.");
        ReadBack(new MessageOrder(Docs, "Publish the pages.", []), close)
            .ShouldBe("Two things. In Harbor, Docs pass: \"Publish the pages.\" And in Atlas, the lamp that flickers is merged and done. Shall I do both?");
        OrderWords.Sent([new Delivery(new MessageOrder(Docs, "Go.", []), Docs), new Delivery(close, Lamp)]).ShouldBe("Done. Both are done.");
    }

    [Fact]
    public void None_went_out() =>
        OrderWords.Sent([new Delivery(new NewChatOrder(Atlas, null, null, null, "Go.", []), null, "The host did not answer.")])
            .ShouldBe("The new chat in Atlas was not started. The host did not answer.");
}
