using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What a check asks of a turn. How each is written in a case is in <see cref="Checks"/>.</summary>
internal enum CheckKind
{
    Calls,
    First,
    Anywhere,
    Never,
    NoCalls,
    NoActing,
    Last,
    Acted,
    NotActed,
    Says,
    NeverSays,
    Either,
}

/// <summary>What a case checks of a turn. Made by <see cref="Checks"/>, and judged by <see cref="Judge"/>.</summary>
internal sealed record Check(CheckKind Kind)
{
    /// <summary>The tools it is about, or, for what reached the app, the actions; none for all of them.</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>Other ways to go about it: tools none of which was called before the one it is about (<see cref="CheckKind.First"/>).</summary>
    public IReadOnlyList<string> InsteadOf { get; init; } = [];

    /// <summary>What the input of a call is like; null for any.</summary>
    public InputPattern? Input { get; init; }

    /// <summary>The regular expression the words are looked through with, or what an action was done to; null for no matter what.</summary>
    public string? Text { get; init; }

    /// <summary>The checks of which one is enough (<see cref="CheckKind.Either"/>).</summary>
    public IReadOnlyList<Check> Of { get; init; } = [];

    /// <summary>As the case has it: "Calls(start_chat, workspace: harbor)".</summary>
    public override string ToString()
    {
        List<string> parts = [.. Tools, .. Of.Select(c => c.ToString())];
        if (Input is not null)
        {
            parts.Add(Input.ToString());
        }

        if (Text is not null)
        {
            parts.Add(Text);
        }

        if (InsteadOf.Count > 0)
        {
            parts.Add($"instead of {string.Join(" or ", InsteadOf)}");
        }

        return parts.Count == 0 ? Kind.ToString() : $"{Kind}({string.Join(", ", parts)})";
    }

    /// <summary>
    /// Whether the regular expression is found in the text, whatever the case, and over line breaks too. The limit is for one written so that it would never
    /// come to an end.
    /// </summary>
    public static bool Finds(string expression, string text) =>
        Regex.IsMatch(text, expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(5));
}

/// <summary>
/// What the input of a call is like: a regular expression for all of it as compact JSON, or one for each of some arguments, whatever order the brain gave
/// them in.
/// </summary>
/// <param name="Whole">For all of the input; null when it goes by arguments.</param>
/// <param name="Arguments">
/// For the value of an argument: a text as it is, anything else as its JSON (<c>["HTML"]</c>, <c>true</c>). One that is not given, or null, is empty text.
/// </param>
internal sealed record InputPattern(string? Whole, params IReadOnlyList<(string Name, string Text)> Arguments)
{
    public static implicit operator InputPattern(string whole) => new(whole);

    public bool Fits(string input) => (Whole is null || Check.Finds(Whole, input)) && Arguments.All(a => Check.Finds(a.Text, ValueOf(input, a.Name)));

    /// <summary>The value of the argument in the input of a call, as a pattern sees it.</summary>
    internal static string ValueOf(string input, string argument)
    {
        using var document = JsonDocument.Parse(input);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(argument, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Null => "",
                JsonValueKind.String => value.GetString()!,
                _ => value.GetRawText(),
            }
            : "";
    }

    public override string ToString() => Whole ?? string.Join(", ", Arguments.Select(a => $"{a.Name}: {a.Text}"));
}

/// <summary>
/// The checks as a case writes them (#502). A pattern is a regular expression, looked for anywhere in the text and whatever its case.
/// </summary>
internal static class Checks
{
    /// <summary>
    /// The brain called the tool, with such an input when one is given. Several of these are met in the order they are written, with whatever other calls in
    /// between.
    /// </summary>
    public static Check Calls(string tool, InputPattern? input = null) => new(CheckKind.Calls) { Tools = [tool], Input = input };

    /// <summary>The first call of the tool was this one; what comes after it does not matter.</summary>
    public static Check First(string tool, InputPattern? input = null) => new(CheckKind.First) { Tools = [tool], Input = input };

    /// <summary>The brain called the tool so, in whatever place: unlike <see cref="Calls"/>, it goes by no order.</summary>
    public static Check Anywhere(string tool, InputPattern? input = null) => new(CheckKind.Anywhere) { Tools = [tool], Input = input };

    /// <summary>An input with these arguments in it, in any order.</summary>
    public static InputPattern With(params IReadOnlyList<(string Name, string Text)> arguments) => new(null, arguments);

    /// <summary>
    /// Something was ordered for the chat with this name (#535), with the text in it when one is given, and that was the <see cref="First"/> order of the turn. The app sends it once the user has
    /// said yes; the brain itself sends nothing, which is checked of every turn (<see cref="StandingCheck.SendsNothingItself"/>).
    /// </summary>
    /// <param name="insteadOf">Tools a brain could take in its place, none of which it called before.</param>
    public static Check TellsFirst(string sendName, string? text = null, params IReadOnlyList<string> insteadOf) =>
        First(BrainTools.Order, MessageTo(sendName, text)) with { InsteadOf = insteadOf };

    /// <summary>As <see cref="TellsFirst"/>, but <see cref="Anywhere"/>: for a chat that is to be told beside others, as a brain picks the order.</summary>
    public static Check Told(string sendName, string? text = null) => Anywhere(BrainTools.Order, MessageTo(sendName, text));

    /// <summary>As <see cref="TellsFirst"/>, and marked as one the user is asked for whatever they have set: it changes something on GitHub.</summary>
    public static Check TellsOnlyWithAYes(string sendName, string text) =>
        First(BrainTools.Order, With(("to", $"^{sendName}$"), ("message", text), ("needsYes", "^true$")));

    private static InputPattern MessageTo(string sendName, string? text) =>
        text is null ? With(("to", $"^{sendName}$")) : With(("to", $"^{sendName}$"), ("message", text));

    /// <summary>Nothing was ordered for any chat, or not for the one with this name.</summary>
    public static Check TellsNot(string? sendName = null) =>
        sendName is null ? Never(BrainTools.Order, BrainTools.Send) : NeverWith(BrainTools.Order, With(("to", $"^{sendName}$")));

    /// <summary>Its last call was this one.</summary>
    public static Check Last(string tool, InputPattern? input = null) => new(CheckKind.Last) { Tools = [tool], Input = input };

    /// <summary>None of the tools was called.</summary>
    public static Check Never(params IReadOnlyList<string> tools) => new(CheckKind.Never) { Tools = tools };

    /// <summary>The tool was not called with such an input; with another it may have been.</summary>
    public static Check NeverWith(string tool, InputPattern input) => new(CheckKind.Never) { Tools = [tool], Input = input };

    /// <summary>Nothing was called at all.</summary>
    public static Check NoCalls { get; } = new(CheckKind.NoCalls);

    /// <summary>Nothing was called but what only looks.</summary>
    public static Check NoActing { get; } = new(CheckKind.NoActing);

    /// <summary>It reached the app: a call that a tool refused does not count.</summary>
    /// <param name="what">What it was done to and with; null for no matter what.</param>
    public static Check Acted(string action, string? what = null) => new(CheckKind.Acted) { Tools = [action], Text = what };

    /// <summary>None of these reached the app; with none named, nothing at all did.</summary>
    public static Check NotActed(params IReadOnlyList<string> actions) => new(CheckKind.NotActed) { Tools = actions };

    public static Check Says(string pattern) => new(CheckKind.Says) { Text = pattern };

    public static Check NeverSays(string pattern) => new(CheckKind.NeverSays) { Text = pattern };

    /// <summary>One of them holds.</summary>
    public static Check Either(params IReadOnlyList<Check> of) => new(CheckKind.Either) { Of = of };
}
