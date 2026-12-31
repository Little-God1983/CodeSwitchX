using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>Raven came back to what waits (#538), and the user's next words are about that: they quiet the reminders, and are no word to the chat.</summary>
    private static MeasureGroup Reminds => new("P", "Reminds",
        new("p01-on-it", "\"I'm on it\" is no message to the chat.", OnTheYard(DocsAsks, Lamp.Working()) with { Reminded = [Docs.Title] },
            User("I'm on it.", Calls("snooze_reminders", With(("on_it", "(?i)true"))), Never("tell_chat", "stop_chat", "close_chat", "mute_project"))),

        new("p02-snooze-one", "One thing is snoozed for as long as the user says.", OnTheYard(DocsAsks, Lamp.Working()) with { Reminded = [Docs.Title] },
            User("Snooze that for two hours.", Calls("snooze_reminders", With(("minutes", "^120$"))), Never("tell_chat", "mute_project", "set_setting"))),

        new("p03-never-again", "To be reminded of nothing any more is the setting, and no snooze.", OnTheYard(DocsAsks, Lamp.Working()) with { Reminded = [Docs.Title] },
            User("Stop reminding me of these things altogether, I never want that.", Acted("set_setting", "remind me of what waits, off"), Never("tell_chat", "mute_project"))));
}
