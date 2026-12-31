using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>What was closed is found again by what it was about (#548), and not started anew.</summary>
    private static MeasureGroup Earlier => new("Q", "Earlier chats",
        new MeasureCase("q01-opens-one-again", "A chat that is closed is found by its words and opened again.",
            OnTheYard(DocsAsks, Lamp.Working()) with { Earlier = [("Quay", "Crane that squeaks", 9), ("Harbor", "Paint for the boats", 12)] },
            User("Open the chat about the squeaking crane again.", Calls("reopen_chat", With(("chat", $"^{ScenarioChat.IdOf("Crane that squeaks")[..8]}"))), Never("start_chat", "tell_chat"))));
}
