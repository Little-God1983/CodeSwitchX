using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

public class OrderCardsTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly OrderCards _cards;
    private readonly List<OrderCard> _lapsed = [];

    public OrderCardsTests()
    {
        _cards = new OrderCards(_time, new ImmediateDispatcher());
        _cards.Lapsed += _lapsed.Add;
    }

    private OrderCard Asked()
    {
        var card = _cards.Add([new StopAskingOrder()]);
        _cards.Ask(card);
        return card;
    }

    private OrderCard Heard()
    {
        var card = Asked();
        _cards.MarkHeard(card);
        return card;
    }

    private DateTimeOffset In(int seconds)
    {
        _time.Advance(TimeSpan.FromSeconds(seconds));
        return _time.GetUtcNow();
    }

    [Fact]
    public void Words_said_after_it_was_heard_answer_it()
    {
        var card = Heard();

        card.AwaitsYes.ShouldBeTrue();
        _cards.For(In(5)).ShouldBe(card);
    }

    [Fact]
    public void Words_said_before_it_was_heard_to_its_end_do_not()
    {
        Asked();
        var said = In(2);

        _cards.For(said).ShouldBeNull();
        _cards.MarkHeard(_cards.Standing!);
        _cards.For(said.AddSeconds(-1)).ShouldBeNull();
    }

    [Fact]
    public void After_thirty_seconds_nothing_said_answers_it_and_the_card_stays()
    {
        var card = Heard();

        _cards.For(In(31)).ShouldBeNull();
        _lapsed.ShouldBe([card]);
        card.IsOpen.ShouldBeTrue();
        card.AwaitsYes.ShouldBeFalse();
        _cards.Standing.ShouldBeNull();
        _cards.Open.ShouldBe([card]);
    }

    [Fact]
    public void A_yes_said_in_time_counts_when_its_transcript_comes_late()
    {
        var card = Heard();
        var said = In(29);
        In(3);

        _cards.For(said).ShouldBe(card);
    }

    /// <summary>#539: an offer gives way to a chat's question, and the user may be saying yes to it just then. A yes after that is for the question.</summary>
    [Fact]
    public void One_that_gives_way_takes_only_a_yes_that_was_as_good_as_said()
    {
        var card = Heard();
        In(5);
        _cards.GiveWay(card);
        (card.AwaitsYes, _cards.Standing).ShouldBe((false, null));

        _cards.For(In(1)).ShouldBe(card);
        _cards.For(In(3)).ShouldBeNull();
        _lapsed.ShouldBeEmpty();
    }

    [Fact]
    public void One_let_go_or_closed_is_answered_by_nothing()
    {
        var first = Heard();
        _cards.Release(first);
        _cards.For(In(1)).ShouldBeNull();
        first.IsOpen.ShouldBeTrue();

        var second = Heard();
        _cards.Close(second, "Not sent.");
        _cards.For(In(1)).ShouldBeNull();
        second.IsOpen.ShouldBeFalse();
        second.Outcome.ShouldBe("Not sent.");
        _cards.Open.ShouldBe([first]);
        _lapsed.ShouldBeEmpty();
    }

    [Fact]
    public void Only_one_waits_for_a_yes()
    {
        var first = Heard();
        var second = Asked();

        first.AwaitsYes.ShouldBeFalse();
        first.IsOpen.ShouldBeTrue();
        _cards.Standing.ShouldBe(second);
        _cards.For(In(1)).ShouldBeNull();
        (first.Number, second.Number).ShouldBe((1, 2));
    }

    [Fact]
    public void One_that_lapsed_is_not_answered_once_another_is_read()
    {
        Heard();
        In(31);
        var said = _time.GetUtcNow().AddSeconds(-5);
        Asked();

        _cards.For(said).ShouldBeNull();
    }

    [Fact]
    public void It_may_be_read_again()
    {
        var card = Heard();
        In(31);

        _cards.Ask(card);
        _cards.MarkHeard(card);

        _cards.For(In(5)).ShouldBe(card);
    }
}
