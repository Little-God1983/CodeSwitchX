using CodeSwitchX.Core.Persistence;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Shell;

/// <summary>When the app was closed, and what of the app's own view was on screen then (#530).</summary>
/// <param name="WorkspaceId">The project shown; null when none was.</param>
public sealed record LastVisit(DateTimeOffset At, Guid? WorkspaceId, string? Chat);

/// <summary>Keeps the last visit over the time the app is closed. Never throws: without it the app opens at the Yard.</summary>
public sealed class LastVisits(ISettingsStore settings, TimeProvider time, ILogger<LastVisits> logger)
{
    /// <summary>A rebuild takes minutes: a start within this time goes on where the user was.</summary>
    public static readonly TimeSpan ComesBackWithin = TimeSpan.FromMinutes(10);

    private bool _taken;

    /// <summary>The last visit, once: after a crash an old one must not come back.</summary>
    public async Task<LastVisit?> TakeAsync(CancellationToken ct)
    {
        try
        {
            var last = await settings.GetAsync<LastVisit>(SettingKeys.ProjectLast, ct);
            _taken = true;
            if (last is not null)
            {
                await settings.SetAsync<LastVisit?>(SettingKeys.ProjectLast, null, ct);
            }

            return last;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _taken = true;
            logger.LogWarning(ex, "Where the app was closed could not be read");
            return null;
        }
    }

    /// <summary>Nothing is kept by an app that did not get as far as to take the last one.</summary>
    public async Task KeepAsync(Guid? workspaceId, string? chat, CancellationToken ct)
    {
        if (!_taken)
        {
            return;
        }

        try
        {
            await settings.SetAsync<LastVisit?>(SettingKeys.ProjectLast, new LastVisit(time.GetUtcNow(), workspaceId, chat), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Where the app was closed could not be kept");
        }
    }

    public DateTimeOffset Now => time.GetUtcNow();
}
