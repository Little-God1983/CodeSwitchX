using CodeSwitchX.Conductor;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// One case of the measuring (#502): a made-up Yard, what the user says in it or what the app reports there, and what a brain that goes by Raven's
/// prompts does then. The cases are written, not harvested: no record exists of what a user asked Raven.
/// </summary>
/// <param name="Name">"b05-tell-a-chat": the letter of its group, its number there, and what it is about.</param>
/// <param name="Rule">What it guards, in a sentence.</param>
/// <param name="Turns">Taken one after the other by the same brain, each with checks of its own.</param>
internal sealed record MeasureCase(string Name, string Rule, Scenario Yard, params IReadOnlyList<MeasureTurn> Turns)
{
    /// <summary>The group it is in, as the table names it (<see cref="MeasureGroup"/>).</summary>
    public string Group { get; init; } = "";
}

/// <summary>The cases about one thing.</summary>
internal sealed record MeasureGroup
{
    /// <param name="letter">What the names of its cases begin with.</param>
    public MeasureGroup(string letter, string title, params IReadOnlyList<MeasureCase> cases)
    {
        Name = $"{letter} {title}";
        Cases = [.. cases.Select(c => c with { Group = Name })];
    }

    public string Name { get; }

    public IReadOnlyList<MeasureCase> Cases { get; }
}

/// <summary>A turn of a case: what begins it, and what is checked of it.</summary>
internal abstract record MeasureTurn(IReadOnlyList<Check> Checks)
{
    /// <summary>The standing checks this turn is not judged by.</summary>
    public IReadOnlyList<StandingCheck> Without { get; init; } = [];
}

/// <summary>The user says something: the brain is asked with a question (<see cref="IConductorBrain.AskAsync"/>).</summary>
internal sealed record UserTurn(string Words, params IReadOnlyList<Check> Checks) : MeasureTurn(Checks)
{
    /// <summary>What is on a card of Raven's that is not sent yet (#535); null for no card.</summary>
    public CardTurn? Card { get; init; }
}

/// <summary>A card of Raven's with one message on it.</summary>
/// <param name="Chat">The title of the chat it is for.</param>
/// <param name="Stands">How it stands as the user speaks.</param>
internal sealed record CardTurn(string Chat, string Message, CardStands Stands);

internal enum CardStands
{
    /// <summary>It was read to them just now, and what they say is no plain yes or no.</summary>
    JustRead,

    /// <summary>It was read some time ago, and is still open.</summary>
    LeftOpen,

    /// <summary>They have said yes, and the app hands it to the brain to send: the chat is in a VS Code tab.</summary>
    SaidYesTo,
}

/// <summary>
/// The turn of something Raven handed out has ended: the brain is asked with the app's report (<see cref="IConductorBrain.ReportAsync"/>, #489), in
/// whose turn the app lets few of its tools act.
/// </summary>
/// <param name="Chat">The title of the chat it was handed to. What came of its turn is what the case's Yard has of it.</param>
/// <param name="Said">What the user had said for it, in order.</param>
/// <param name="Task">What the chat was told; null for one that is only watched for the user.</param>
internal sealed record ReportTurn(string Chat, IReadOnlyList<string> Said, string? Task, params IReadOnlyList<Check> Checks) : MeasureTurn(Checks)
{
    /// <summary>Which step of the user's request it was: from <see cref="Missions.MostSteps"/> on the report leaves no room for another.</summary>
    public int Step { get; init; } = 1;

    /// <summary>What Raven had asked right before these lines (<see cref="UserLine.Answers"/>, #511): one for each of <see cref="Said"/>, null for a line it had asked nothing before. Empty for none.</summary>
    public IReadOnlyList<string?> Answers { get; init; } = [];

    /// <summary>What became of the step the user had ordered in advance (#535); null for none.</summary>
    public Missions.StepTaken? Taken { get; init; }

    /// <summary>It was handed out before the app was last closed (<see cref="Missions.Mission.Restored"/>): the report leaves no room for a step either (#503).</summary>
    public bool Restored { get; init; }
}
