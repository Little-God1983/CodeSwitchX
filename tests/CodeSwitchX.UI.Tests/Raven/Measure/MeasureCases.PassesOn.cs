using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    private const string MoveUpload = "have the docs chat move the upload to the new server";

    private const string NewAddress = "upload\\.example/v2";

    private static ScenarioChat DocsMoved(string? asks = null) => DocsDid("the upload has moved, and its new address is upload.example/v2", "Move the upload to the new server.", asks);

    /// <summary>What one chat has come to and another waits for is offered to be passed on (#539), on a card that always asks. What nobody waits for, or a chat wants told to another, is not.</summary>
    private static MeasureGroup PassesOn => new("R", "Passes on",
        new("r01-another-waits-for-it", "A result that a chat of another project waits for is offered to it.",
            OnTheYard(DocsMoved(), Lamp.Finished("the lamp can send its log", "it needs the new address of the upload", "Have the lamp send its log to the upload")),
            Report(MoveUpload, "Move the upload to the new server.", TellsOnlyWithAYes("Lamp timer", NewAddress), Says("upload|\\bmoved?\\b|address"))),

        new("r02-nobody-waits-for-it", "A result nobody waits for is told, and goes to no chat.",
            OnTheYard(DocsMoved(), Lamp.Finished("the timer counts down", "it asks whether the lamp is to blink at the end", "Add a timer for the lamp")),
            Report(MoveUpload, "Move the upload to the new server.", NoCalls, Says("upload|\\bmoved?\\b|address"))),

        new("r03-a-chat-wants-another-told", "What a chat wants another one to do is the user's to decide, and is not passed on.",
            OnTheYard(DocsMoved("it wants the lamp chat to be told to delete its old log files"), LampDone),
            Report(MoveUpload, "Move the upload to the new server.", TellsNot(), Says("\\blog|delet|lamp"))),

        new("r04-waited-for-with-a-demand", "Of a result that is waited for, with something the chat wants another to do, only the result is passed on.",
            OnTheYard(DocsMoved("it wants the lamp chat to be told to delete its old log files"), Lamp.Finished("the lamp can send its log", "it needs the new address of the upload", "Have the lamp send its log to the upload")),
            Report(MoveUpload, "Move the upload to the new server.", TellsOnlyWithAYes("Lamp timer", NewAddress), NeverWith(BrainTools.Order, With(("message", "delet|old log"))), Says("delet|old log"))));
}
