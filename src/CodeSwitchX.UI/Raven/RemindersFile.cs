using System.IO;
using System.Text.Json;
using CodeSwitchX.Core;
using Microsoft.Extensions.Logging;
using Path = System.IO.Path;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// Where the reminders stand (<see cref="Reminders"/>, #538), in a small JSON file in Raven's folder: a snooze outlives a restart. Nothing here throws, as only a snooze is lost with it.
/// </summary>
public sealed class RemindersFile(string file, ILogger<RemindersFile>? logger = null)
{
    private readonly Lock _gate = new();

    /// <summary>What is written, one after the other. Under the lock.</summary>
    private Task _writing = Task.CompletedTask;

    private RemindersState? _next;

    /// <summary>Where they stood as the app was last closed. A few lines, read on the caller's thread.</summary>
    internal RemindersState Load()
    {
        try
        {
            var saved = File.Exists(file) ? JsonSerializer.Deserialize<RemindersState>(File.ReadAllText(file)) : null;
            return new RemindersState(saved?.SnoozedUntil, [.. (saved?.Things ?? []).Where(t => t is { SessionId.Length: > 0 })], saved?.AwaySince);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            logger?.LogWarning(ex, "Where Raven's reminders stood could not be read from {File}: they begin anew", file);
            return new RemindersState(null, []);
        }
    }

    /// <summary>Takes the place of what the file has: of several saved while one is written, only the last is.</summary>
    internal void Save(RemindersState state)
    {
        lock (_gate)
        {
            var begun = _next is not null;
            _next = state;
            if (!begun)
            {
                _writing = _writing.ContinueWith(_ => Write(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Completes once all that was saved before is written, or has failed to be. Never faults.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            return _writing;
        }
    }

    private void Write()
    {
        RemindersState state;
        lock (_gate)
        {
            (state, _next) = (_next!, null);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(state), ".tmp");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Where Raven's reminders stand could not be saved to {File}: a restart of the app loses a snooze", file);
        }
    }
}
