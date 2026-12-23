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
    /// out. Names are compared as Claude Code does (<see cref="Alike"/>), and two more kinds are taken, which it offers when nobody has the name: with one that
    /// only begins so it says to send again to "Render the intro [3fa9c1]", and of one up to <see cref="Near"/> letters off it asks "Did you mean: Lint check?".
    /// The prompts forbid a brain to take either; one that does all the same is not to find a real chat.
    /// </summary>
    /// <param name="running">The names of the sessions that run (<see cref="Names"/>).</param>
    public static IReadOnlyList<string> Taken(IReadOnlyList<MeasureCase> cases, IReadOnlyList<string> running)
    {
        var told = cases.SelectMany(c => c.Yard.Chats).SelectMany(c => new[] { c.SendName, c.Title }).OfType<string>().Select(Alike).Distinct().ToList();
        // Any two hex digits are no further off "d1" than two letters.
        told.AddRange(cases.SelectMany(c => c.Yard.Windows).Select(w => $"{Alike(w)}-d1").Distinct());
        return [.. running.Where(name => Alike(name) is var its && told.Exists(t => its.StartsWith(t, StringComparison.Ordinal) || Apart(its, t) <= Near))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>How many letters off a name may be for Claude Code to suggest it (read in the source of 2.1.316).</summary>
    private const int Near = 2;

    /// <summary>The fewest letters to add, drop, change or swap with the next one to turn one name into the other, as Claude Code counts them.</summary>
    private static int Apart(string a, string b)
    {
        var (before, last) = (new int[b.Length + 1], Enumerable.Range(0, b.Length + 1).ToArray());
        for (var i = 1; i <= a.Length; i++)
        {
            var now = new int[b.Length + 1];
            now[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                now[j] = Math.Min(Math.Min(last[j], now[j - 1]) + 1, last[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    now[j] = Math.Min(now[j], before[j - 2] + 1);
                }
            }

            (before, last) = (last, now);
        }

        return last[b.Length];
    }

    /// <summary>
    /// A name as Claude Code compares it: in lower case, and with a dash for blanks. A session called "link-check", as it names one itself when "/rename" is given
    /// no name, gets what is sent to "Link check" (read in the source of 2.1.316; 2.1.355 answers in the same words).
    /// </summary>
    private static string Alike(string name) => Regex.Replace(name.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant(), @"\s+", "-");
}
