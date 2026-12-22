using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Tests.Yard;

public sealed class AskedChatsTests
{
    private const string Chat = "4f0c1b9e-2d3a-4c5b-8e6f-7a8b9c0d1e2f";
    private readonly AskedChats _asked = new();

    [Fact]
    public void A_chat_is_asked_until_as_many_ends_as_begins()
    {
        _asked.Begin(Chat);
        _asked.Begin(Chat);
        _asked.End(Chat);
        _asked.IsAsked(Chat).ShouldBeTrue();
        _asked.IsAsked(Chat.ToUpperInvariant()).ShouldBeTrue("the header is a guid, whatever its case");
        _asked.End(Chat);
        _asked.IsAsked(Chat).ShouldBeFalse();
        _asked.End(Chat); // one too many is nothing
        _asked.IsAsked(Chat).ShouldBeFalse();
    }

    /// <summary>
    /// #489: the turn a report of the app's starts is no question of the user's. A window's brain made anew may answer the user while the one before it is
    /// still at a report: the two are counted apart, and what the user asked is asked whatever else runs.
    /// </summary>
    [Fact]
    public void A_report_s_turn_is_counted_apart_from_the_user_s_question()
    {
        _asked.BeginReport(Chat);
        _asked.IsInReport(Chat.ToUpperInvariant()).ShouldBeTrue();
        _asked.IsAsked(Chat).ShouldBeFalse("nobody asked");

        _asked.Begin(Chat);
        _asked.IsAsked(Chat).ShouldBeTrue("whatever else runs");
        _asked.BeginReport(Chat);
        _asked.EndReport(Chat);
        _asked.IsInReport(Chat).ShouldBeTrue("until as many ends as begins");
        _asked.EndReport(Chat);
        _asked.IsInReport(Chat).ShouldBeFalse();
        _asked.IsAsked(Chat).ShouldBeTrue("a report's end is not the question's");

        _asked.EndReport(Chat); // one too many is nothing
        _asked.End(Chat);
        _asked.IsAsked(Chat).ShouldBeFalse();
    }

    [Fact]
    public void A_chat_is_unverified_until_it_is_not()
    {
        _asked.Unverified(Chat, true);
        _asked.IsUnverified(Chat.ToUpperInvariant()).ShouldBeTrue();
        _asked.Unverified(Chat, false);
        _asked.IsUnverified(Chat).ShouldBeFalse();
    }

    [Fact]
    public void A_warning_is_said_once()
    {
        _asked.FirstTime("NoIds").ShouldBeTrue();
        _asked.FirstTime("NoIds").ShouldBeFalse();
        _asked.FirstTime("other").ShouldBeTrue();
    }
}
