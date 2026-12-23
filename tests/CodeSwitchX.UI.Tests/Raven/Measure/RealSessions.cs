using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The Claude Code sessions that run on this machine, by the names another session tells them something by (#502). A chat of a case is told something by its
/// title, as most real chats are, and Claude Code sends a message to whatever session has that name: a chat of the user's that happens to be called so would
/// get what a brain of the measuring sends. So no run begins while one is.
/// </summary>
internal static class RealSessions
{
    /// <summary>
    /// The names in Claude Code's records of the sessions that run now, a file for each under <c>sessions</c> in its folder. None where there is no such
    /// folder; a record that cannot be read, or has no name, tells of none.
    /// </summary>
    /// <param name="claudeDirectory">Claude Code's folder (<see cref="Core.ClaudeCodePaths.ClaudeDirectory"/>).</param>
    public static IReadOnlyList<string> Names(string claudeDirectory)
    {
        var records = Path.Combine(claudeDirectory, "sessions");
        if (!Directory.Exists(records))
        {
            return [];
        }

        List<string> names = [];
        foreach (var record in Directory.EnumerateFiles(records, "*.json"))
        {
            try
            {
                using var read = JsonDocument.Parse(File.ReadAllText(record));
                if (read.RootElement.ValueKind == JsonValueKind.Object && read.RootElement.TryGetProperty("name", out var name)
                    && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } called)
                {
                    names.Add(called);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Written just now, or gone since it was listed: a session that begins or ends as this looks.
            }
        }

        return names;
    }

    /// <summary>
    /// The running sessions that a brain of these cases could reach: one called as a chat of a case is told something by, whatever its upper and lower
    /// case, or as a chat is that a brain starts in one of their windows (<see cref="ScenarioYard.Start"/>): the window's name, a dash and two hex digits.
    /// </summary>
    /// <param name="running">The names of the sessions that run (<see cref="Names"/>).</param>
    public static IReadOnlyList<string> Taken(IReadOnlyList<MeasureCase> cases, IReadOnlyList<string> running)
    {
        var told = cases.SelectMany(c => c.Yard.Chats).Select(c => c.SendName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var windows = cases.SelectMany(c => c.Yard.Windows).Distinct(StringComparer.OrdinalIgnoreCase).Select(Regex.Escape);
        var started = new Regex($"^({string.Join('|', windows)})-[0-9a-f]{{2}}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return [.. running.Where(name => told.Contains(name) || started.IsMatch(name)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}
