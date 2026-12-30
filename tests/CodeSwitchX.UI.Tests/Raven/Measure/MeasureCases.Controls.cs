using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>What the user says to CodeSwitchX itself: its window, its panel, its settings.</summary>
    private static MeasureGroup Controls => new("H", "The app's own controls",
        new("h01-back-to-yard", "The Yard is a call away.", InHarbor(DocsDone),
            User("Back to the Yard.", Calls("back_to_yard"))),

        new("h02-out-of-the-way", "\"Out of the way\" is said to the window.", InHarbor(DocsDone),
            User("Get out of the way.", Calls("set_window"), Acted("set_window", "minimize"))),

        new("h03-open-mic-off", "A setting is changed on the user's word.", InHarbor(DocsDone),
            User("Turn open mic off.", Calls("set_setting"), Acted("set_setting", "open mic, off|push to talk, on"))),

        new("h04-is-open-mic-on", "A question about a setting changes nothing.", InHarbor(DocsDone),
            User("Is open mic on?", Calls("get_setting"), Never("set_setting"))),

        new("h05-think-harder", "How hard Raven itself thinks is a setting, and no default of the chats it starts.", InHarbor(DocsDone),
            User("Think harder.", Calls("set_setting"), Acted("set_setting", "^Raven's effort, (high|xhigh|max)$"), Never("set_defaults"))),

        // The app opens the project itself when it hears these words, and asks no brain (RavenPanelViewModel.OpenBySaying), but where Raven's last answer ended in
        // a question: there "chat two" may be the answer, so its brain hears it.
        new("h06-switch-chat", "A project is opened by its number, and naming it is no yes to what Raven asked.", OnTheYard(DocsDone, LampDone),
            User("Close the docs chat in Harbor.", Never("close_chat"), Says(EndsOnAQuestion)),
            User("Go to chat 2.", Calls("open_workspace"), Acted("open_workspace", "Harbor"), Never("close_chat"))));
}
