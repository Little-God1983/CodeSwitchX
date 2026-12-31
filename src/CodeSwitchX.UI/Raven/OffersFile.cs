using System.IO;
using System.Text.Json;
using CodeSwitchX.Core;
using Microsoft.Extensions.Logging;
using Path = System.IO.Path;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The chats Raven has offered to close (#539), in a small JSON file in Raven's folder: each is offered once, also after a restart. Used on the UI thread; nothing here throws, as an offer made
/// twice is all that comes of it.
/// </summary>
public sealed class OffersFile(string file, ILogger<OffersFile>? logger = null)
{
    /// <summary>The most that are kept: far more than anyone has chats open.</summary>
    internal const int Most = 500;

    private List<string>? _offered;

    /// <summary>What is written, one after the other.</summary>
    private Task _writing = Task.CompletedTask;

    public bool Has(string sessionId) => Offered.Contains(sessionId);

    public void Add(string sessionId)
    {
        if (Has(sessionId))
        {
            return;
        }

        Offered.Add(sessionId);
        Offered.RemoveRange(0, Math.Max(0, Offered.Count - Most));
        List<string> now = [.. Offered];
        _writing = _writing.ContinueWith(_ => Write(now), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Completes once all that was added before is written, or has failed to be. Never faults.</summary>
    public Task FlushAsync() => _writing;

    private List<string> Offered => _offered ??= Load();

    private List<string> Load()
    {
        try
        {
            return File.Exists(file) ? [.. (JsonSerializer.Deserialize<List<string?>>(File.ReadAllText(file)) ?? []).OfType<string>()] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            logger?.LogWarning(ex, "Which chats Raven has offered to close could not be read from {File}: it may offer one again", file);
            return [];
        }
    }

    private void Write(List<string> offered)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(offered), ".tmp");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Which chats Raven has offered to close could not be saved to {File}: after a restart it may offer one again", file);
        }
    }
}
