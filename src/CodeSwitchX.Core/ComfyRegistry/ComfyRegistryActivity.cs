using CodeSwitchX.Core.GitHub;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Core.ComfyRegistry;

/// <summary>
/// What the Comfy registry holds of the packs on the Yard's tiles (#481), in memory only. A round reads each pack once, four at a time; a
/// read that fails keeps the last result, and a result that did not change keeps its instance, so the tiles built on it stay as they are.
/// </summary>
/// <param name="read">Reads one pack: <see cref="ComfyRegistryReader.ReadAsync"/>.</param>
public sealed class ComfyRegistryActivity(Func<string, CancellationToken, Task<ComfyRegistryStatus?>> read, ILogger<ComfyRegistryActivity> logger)
{
    private const int MostReadsAtOnce = 4;

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _round = new(1, 1);
    private readonly Dictionary<string, ComfyRegistryStatus> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A round changed at least one result; raised at its end, on whichever thread ran it.</summary>
    public event EventHandler? Changed;

    /// <summary>What was last read for the pack; null before the first read that got an answer.</summary>
    public ComfyRegistryStatus? For(string name)
    {
        lock (_gate)
        {
            return _results.GetValueOrDefault(name);
        }
    }

    /// <summary>
    /// The packs nobody asked about yet, for the caller to read now; each is given once, whatever its read comes to. A pack that could not
    /// be read waits for the next regular round instead of being asked about with every look at git.
    /// </summary>
    public IReadOnlyList<string> TakeUnasked(IEnumerable<string> names)
    {
        lock (_gate)
        {
            return [.. names.Where(_asked.Add)];
        }
    }

    /// <summary>Lets go of every pack not in <paramref name="names"/>: one that comes back is read afresh.</summary>
    public void Retain(IReadOnlyCollection<string> names)
    {
        var keep = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            _asked.RemoveWhere(n => !keep.Contains(n));
            foreach (var gone in _results.Keys.Where(n => !keep.Contains(n)).ToList())
            {
                _results.Remove(gone);
            }
        }
    }

    /// <summary>Reads each pack once and raises <see cref="Changed"/> once at the end if a result differs. Throws only when <paramref name="ct"/> is cancelled.</summary>
    public async Task RefreshAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        await _round.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var packs = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var changed = 0;
            var failed = 0;
            string? failure = null;
            await Parallel.ForEachAsync(packs, new ParallelOptions { MaxDegreeOfParallelism = MostReadsAtOnce, CancellationToken = ct }, async (name, token) =>
            {
                try
                {
                    if (await read(name, token).ConfigureAwait(false) is { } status)
                    {
                        Interlocked.Add(ref changed, Store(name, status) ? 1 : 0);
                        return;
                    }

                    Interlocked.CompareExchange(ref failure, "the answer is no list of versions", null);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Also the client's own timeout, which is an OperationCanceledException nobody asked for.
                    Interlocked.CompareExchange(ref failure, FailureText.Of(ex), null);
                }

                Interlocked.Increment(ref failed);
            }).ConfigureAwait(false);

            if (failed > 0)
            {
                logger.LogWarning("Comfy registry round: {Failed} of {Total} packs could not be read, their last results stay: {Failure}", failed, packs.Count, failure);
            }

            if (changed > 0)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _round.Release();
        }
    }

    /// <returns>Whether the result differs from the last one.</returns>
    private bool Store(string name, ComfyRegistryStatus status)
    {
        lock (_gate)
        {
            if (_results.TryGetValue(name, out var last) && last.SameAs(status))
            {
                return false;
            }

            _results[name] = status;
            return true;
        }
    }
}
