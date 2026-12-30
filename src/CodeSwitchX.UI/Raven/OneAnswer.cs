using System.Text;
using CodeSwitchX.Conductor;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>One question to a model without tools, for what runs in the background.</summary>
internal static class OneAnswer
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    /// <summary>The whole answer; null when it failed, which is in the log, and when the app closes. Never faults.</summary>
    /// <param name="what">What could not be done then: "The talk could not be noted".</param>
    public static async Task<string?> OfAsync(IConductorBrain brain, string question, string what, TimeProvider time, ILogger logger, CancellationToken stop)
    {
        var answer = new StringBuilder();
        using var limit = new CancellationTokenSource(Limit, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
        try
        {
            await foreach (var e in brain.AskAsync(question, both.Token).ConfigureAwait(false))
            {
                switch (e)
                {
                    case BrainText { Delta: var piece }:
                        answer.Append(piece);
                        break;
                    case BrainFailed or BrainNotice { Warning: true }:
                        logger.LogWarning("{What}: {Why}", what, e);
                        return null;
                }
            }

            return answer.ToString();
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            return null; // the app closes: it is done after the next start
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{What}", what);
            return null;
        }
    }
}
