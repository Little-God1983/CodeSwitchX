using System.Text.RegularExpressions;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The folder one run of a case has for itself (#502), its server's, its brain's and its notes': nothing of the CodeSwitchX the user runs is read or written.
/// Afterwards it goes, and with it what Claude Code keeps elsewhere for a brain that ran in it: its conversation.
/// </summary>
/// <param name="temporary">Where it is made.</param>
/// <param name="saved">
/// Where Claude Code keeps conversations, a folder for each folder it ran in: that one's path, with a dash for all that is no letter or digit.
/// </param>
internal sealed partial class CaseFolder(string temporary, string saved)
{
    /// <summary>A process that was just ended lets go of its folder a moment later.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    private const int MostTries = 40;

    /// <summary>
    /// How old a folder is that only a run can have left that was killed (<see cref="RemoveLeft"/>). Nothing says whose one is, and two runs at once are not
    /// prevented: a younger one may be played in right now. A case lives for minutes, and no run takes so long.
    /// </summary>
    internal static readonly TimeSpan LeftAfter = TimeSpan.FromHours(6);

    /// <summary>The <see cref="Name"/> of any case, wherever it stands in a folder's.</summary>
    [GeneratedRegex("csx-measure-[0-9a-f]{32}(?![0-9a-f])", RegexOptions.CultureInvariant)]
    private static partial Regex NameOfACase();

    /// <summary>Nothing else is called so, here or among Claude Code's folders: the one of this case has the whole of it in its name.</summary>
    public string Name { get; } = $"csx-measure-{Guid.NewGuid():N}";

    public string Root => Path.Combine(temporary, Name);

    /// <summary>
    /// Deletes the folder and the conversations. The folder first: it can go only once the brain's process has, which runs in it, and then nothing more is saved.
    /// </summary>
    /// <returns>What could not be deleted.</returns>
    public async Task<IReadOnlyList<string>> DeleteAsync(TimeProvider time)
    {
        List<string> left = [];
        if (!await DeletedAsync(Root, time))
        {
            left.Add(Root);
        }

        foreach (var conversations in Conversations())
        {
            if (!await DeletedAsync(conversations, time))
            {
                left.Add(conversations);
            }
        }

        return left;
    }

    /// <summary>
    /// Deletes what runs left that were killed, and so came to no <see cref="DeleteAsync"/> (#507): the folders of their cases and Claude Code's for them, once they
    /// are older than <see cref="LeftAfter"/>. Each is tried once: something that still holds one after so long will not let go of it in a moment.
    /// </summary>
    /// <param name="temporary">Where the cases have their folders.</param>
    /// <param name="saved">Where Claude Code keeps conversations: the user's own too, of which none is looked into.</param>
    /// <returns>What could not be deleted.</returns>
    public static IReadOnlyList<string> RemoveLeft(string temporary, string saved, DateTimeOffset now)
    {
        var folders = FoldersIn(temporary).Where(f => NameOfACase().Match(Path.GetFileName(f)).Length == Path.GetFileName(f).Length)
            .Concat(FoldersIn(saved).Where(f => NameOfACase().IsMatch(Path.GetFileName(f))));
        return [.. folders.Where(f => now - Directory.GetCreationTimeUtc(f) > LeftAfter).ToList().Where(f => !IsDeleted(f))];
    }

    /// <summary>Claude Code's folders for this case, directly below where it keeps them. No other is ever looked into.</summary>
    private List<string> Conversations() => [.. FoldersIn(saved).Where(f => Path.GetFileName(f).Contains(Name, StringComparison.Ordinal))];

    /// <summary>The folders directly in this one; none where there is no such folder.</summary>
    private static IEnumerable<string> FoldersIn(string folder) => Directory.Exists(folder) ? Directory.EnumerateDirectories(folder) : [];

    private static async Task<bool> DeletedAsync(string folder, TimeProvider time)
    {
        for (var tries = 1; !IsDeleted(folder); tries++)
        {
            if (tries == MostTries)
            {
                return false;
            }

            await Task.Delay(Pause, time);
        }

        return true;
    }

    /// <summary>Deletes the folder with all that is in it; false while something of that is held.</summary>
    private static bool IsDeleted(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
