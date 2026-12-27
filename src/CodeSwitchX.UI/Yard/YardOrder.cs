using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// Which group of the Yard each window is in, and its place there. A window that comes into a group goes to its end and keeps
/// its place until it leaves the group, whatever its chats do meanwhile: tiles that swap places are hard to find. Saved with
/// each change, so a restart shows the tiles where they were. UI thread.
/// </summary>
internal sealed class YardOrder(ISettingsStore? settings, ILogger logger)
{
    private readonly Dictionary<LastUse, List<Guid>> _windows = Enum.GetValues<LastUse>().ToDictionary(g => g, _ => new List<Guid>());

    /// <summary>The save that runs, or the last one; never faults. Tests await it.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>The group the window is in, null for one that is in none yet.</summary>
    public LastUse? GroupOf(Guid window)
    {
        foreach (var (group, windows) in _windows)
        {
            if (windows.Contains(window))
            {
                return group;
            }
        }

        return null;
    }

    /// <summary>The window's place in its group, -1 for one that is in none yet.</summary>
    public int PlaceOf(Guid window) => GroupOf(window) is { } group ? _windows[group].IndexOf(window) : -1;

    /// <summary>The window comes into the group: out of the one it was in, and to the end of this one.</summary>
    public void PutLast(Guid window, LastUse group)
    {
        Remove(window);
        _windows[group].Add(window);
    }

    public void Remove(Guid window)
    {
        foreach (var windows in _windows.Values)
        {
            windows.Remove(window);
        }
    }

    /// <summary>The places as saved. Unreadable ones leave every window without a place, and it comes into its group by its last use.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (settings is null)
        {
            return;
        }

        try
        {
            if (await settings.GetAsync<Dictionary<LastUse, Guid[]>>(SettingKeys.YardOrder, ct) is { } stored)
            {
                foreach (var (group, windows) in stored)
                {
                    foreach (var window in windows)
                    {
                        PutLast(window, group);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The order of the Yard's tiles could not be read; they go by when they were last used: {Failure}", FailureText.Of(ex));
        }
    }

    /// <summary>Has the places saved as they are now, off the UI thread. Saves run one after another, so an earlier one never lands over a later one.</summary>
    public void Save()
    {
        if (settings is null)
        {
            return;
        }

        var windows = _windows.ToDictionary(g => g.Key, g => g.Value.ToArray());
        var previous = Saving;
        Saving = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try
            {
                await settings.SetAsync(SettingKeys.YardOrder, windows, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning("The order of the Yard's tiles could not be saved; it is known until the app closes: {Failure}", FailureText.Of(ex));
            }
        });
    }
}
