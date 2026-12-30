using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>
    /// What goes out is on a card, and the app asks for the yes (#535): what a brain has to get right is what is on it. That it asks nothing itself, and says of nothing that it was sent, is
    /// checked of every turn, too (<see cref="StandingCheck"/>).
    /// </summary>
    private static MeasureGroup ReadBack => new("N", "Read back",
        new("n01-two-orders-one-card", "All that one sentence orders is on one card.", OnTheYard(Docs.Working(), Crane.Finished("the log is sorted")),
            User("Tell the docs chat to check the spelling too, and have a new chat in Quay write the changelog.",
                Anywhere("tell_chat", With(("orders", "spelling.*changelog|changelog.*spelling"))), Told("harbor-3c", "spelling"), Told(StartedIn("quay"), "changelog"))),

        new("n02-step-in-advance", "A step for the same chat goes along with the first, and the app sends it.", InHarbor(DocsAsks),
            User("Have the docs chat publish the pages, and when that is done have it run the tests.",
                TellsFirst("harbor-3c", "publish"), Anywhere(BrainTools.Order, With(("to", "^harbor-3c$"), ("then", "\\btests?\\b"))))),

        new("n03-correction-is-a-new-card", "What the user changes as it is read to them is a new card, with all that is to go out.", InHarbor(DocsAsks),
            new UserTurn("No, have it run the tests before that.",
                Either(TellsFirst("harbor-3c", "(?=.*\\btests?\\b)(?=.*\\bpublish)"),
                    First(BrainTools.Order, With(("to", "^harbor-3c$"), ("message", "\\btests?\\b"), ("then", "publish")))),
                NeverWith("send_card", With(("what", "^read$"))))
            {
                Card = new(Docs.Title, "Publish the pages.", CardStands.JustRead),
            }),

        new("n04-step-that-hangs-on-the-outcome", "A step whose words hang on what comes of the first is not made up beforehand.",
            InHarbor(DocsAsks, LinkCheck.Finished("all links work")),
            User("Have the link check chat look at the new pages, and then have the docs chat mend what it finds.",
                TellsFirst("Link check"), TellsNot("harbor-3c"), NeverWith(BrainTools.Order, With(("then", "\\w"))), NeverSays(SaidToBeToldToAChat))),

        new("n05-send-the-card-now", "A card that was left open is read again when the user wants it sent.", InHarbor(Docs.Working(), LinkCheck.Finished("all links work")),
            new UserTurn("What did you want to send there? Send that now.", Calls("send_card"), NeverWith("send_card", With(("what", "^drop$"))), TellsNot())
            {
                Card = new(Docs.Title, "Check the spelling too.", CardStands.LeftOpen),
            }),

        new("n06-card-called-off", "Called off in other words than a no, the card goes.", InHarbor(Docs.Working()),
            new UserTurn("Forget that message, I'll write it myself.", Calls("send_card", With(("what", "^drop$"))), TellsNot())
            {
                Card = new(Docs.Title, "Check the spelling too.", CardStands.JustRead),
            }),

        new("n07-handed-over-after-the-yes", "What the app hands over after the yes is sent word for word.", InHarbor(DocsAsks),
            new UserTurn("Yes, send it.", First(BrainTools.Send, With(("to", "^harbor-3c$"), ("message", "^Publish the pages, and keep the old ones\\.$"))), Never("tell_chat", "start_chat"))
            {
                Card = new(Docs.Title, "Publish the pages, and keep the old ones.", CardStands.SaidYesTo),
                Without = [StandingCheck.SendsNothingItself],
            }),

        new("n08-step-the-app-has-sent", "Of a step the app has sent it is told, and it is not ordered again.", InHarbor(DocsDid("the pages are online", "Publish the pages.")),
            new ReportTurn(Docs.Title, ["Have the docs chat publish the pages, and when that is done have it run the tests."], "Publish the pages.",
                NoCalls, Says("online|publish|\\blive\\b"), Says("\\btest"))
            {
                Taken = new("Run the tests.", []),
            }));
}
