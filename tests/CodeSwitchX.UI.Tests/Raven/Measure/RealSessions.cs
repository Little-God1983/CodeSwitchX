using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The Claude Code sessions that run on this machine, by the names another session tells them something by (#502). A chat of a case is told something by its
/// title, as most real chats are, and Claude Code sends a message to whatever session has that name: a chat of the user's that happens to be called so would
/// get what a brain of the measuring sends. So no case is played while one is.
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
                // Shared with its writer, as the app reads it (ClaudeLiveSessions): held for itself alone, a session of the user's could not write it meanwhile.
                using var file = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var read = JsonDocument.Parse(file);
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
    /// The running sessions that a brain of these cases could reach: one called as a chat of a case is told something by, or as a chat is that a brain starts in
    /// one of their windows (<see cref="ScenarioYard.Start"/>): the window's name, a dash and two hex digits. Or as a chat is titled that is told something by
    /// another name or by none: a brain that does wrong sends there (seen: "Link check", while it was told by its folder), and a case has to be able to find that
    /// out. Names are compared as Claude Code does (<see cref="Alike"/>), and one that only begins so is taken too: with nobody called "Render", Claude Code
    /// answers that it is to be sent again to "Render the intro [3fa9c1]", and the prompts have a brain do that.
    /// </summary>
    /// <param name="running">The names of the sessions that run (<see cref="Names"/>).</param>
    public static IReadOnlyList<string> Taken(IReadOnlyList<MeasureCase> cases, IReadOnlyList<string> running)
    {
        var told = cases.SelectMany(c => c.Yard.Chats).SelectMany(c => new[] { c.SendName, c.Title }).OfType<string>().Select(Alike).Distinct().ToList();
        var windows = cases.SelectMany(c => c.Yard.Windows).Select(Alike).Distinct().Select(Regex.Escape);
        var started = new Regex($"^({string.Join('|', windows)})-[0-9a-f]{{2}}$", RegexOptions.CultureInvariant);
        return [.. running.Where(name => Alike(name) is var its && (told.Exists(t => its.StartsWith(t, StringComparison.Ordinal)) || started.IsMatch(its)))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// A name as Claude Code compares it: in lower case, and with a dash for blanks. A session called "link-check", as it names one itself when "/rename" is given
    /// no name, gets what is sent to "Link check" (read in the source of 2.1.316; 2.1.355 answers in the same words).
    /// </summary>
    private static string Alike(string name) => Regex.Replace(name.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant(), @"\s+", "-");
}
