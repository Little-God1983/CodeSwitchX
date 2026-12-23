namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// The folder one run of a case has for itself (#502), its server's, its brain's and its notes': nothing of the CodeSwitchX the user runs is read or written.
/// Afterwards it goes, and with it what Claude Code keeps elsewhere for a brain that ran in it: its conversation.
/// </summary>
/// <param name="temporary">Where it is made.</param>
/// <param name="saved">
/// Where Claude Code keeps conversations, a folder for each folder it ran in: that one's path, with a dash for all that is no letter or digit.
/// </param>
internal sealed class CaseFolder(string temporary, string saved)
{
    /// <summary>A process that was just ended lets go of its folder a moment later.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    private const int MostTries = 40;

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

    /// <summary>Claude Code's folders for this case, directly below where it keeps them. No other is ever looked into.</summary>
    private List<string> Conversations() => !Directory.Exists(saved) ? []
        : [.. Directory.EnumerateDirectories(saved).Where(f => Path.GetFileName(f).Contains(Name, StringComparison.Ordinal))];

    private static async Task<bool> DeletedAsync(string folder, TimeProvider time)
    {
        for (var tries = 1; ; tries++)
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
                if (tries == MostTries)
                {
                    return false;
                }
            }

            await Task.Delay(Pause, time);
        }
    }
}
