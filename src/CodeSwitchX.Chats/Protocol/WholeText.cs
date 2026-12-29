using System.Text.RegularExpressions;

namespace CodeSwitchX.Chats.Protocol;

/// <summary>A text cut in the middle of an emoji ends with half of one, which is no text to .NET: a mark takes its place, and the rest of the JSON can be read.</summary>
internal static partial class WholeText
{
    public static string Of(string json) => json.Contains("\\ud", StringComparison.OrdinalIgnoreCase)
        ? Escapes.Replace(json, m => m.Length == 6 ? "\\ufffd" : m.Value)
        : json;

    /// <summary>A backslash that is written, a whole emoji, or half of one: only the last has six characters.</summary>
    [GeneratedRegex(@"\\\\|\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|\\u[dD][89a-fA-F][0-9a-fA-F]{2}", RegexOptions.CultureInvariant)]
    private static partial Regex Escapes { get; }
}
