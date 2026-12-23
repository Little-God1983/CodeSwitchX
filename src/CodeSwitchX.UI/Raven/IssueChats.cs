using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The chats Raven keeps for GitHub issues (#507): those it started itself and gave a job for an issue (<see cref="IsJob"/>). Its brains are told which they are,
/// with the chats and in the briefing, and give the next job to the same chat. By its title such a chat was hardly ever found again, as Claude Code gives most
/// chats one of its own soon after, so every question about an issue started another. Saved, as such a chat stays open in VS Code over a restart, when nothing
/// says any more who started it.
/// </summary>
public sealed class IssueChats(ISettingsStore settings, ILogger<IssueChats> logger)
{
    /// <summary>How a job for an issue begins. The brains' prompts have them begin each one so (<c>BrainSettings</c>): nothing else says what a message is.</summary>
    internal const string JobStart = "Run gh issue";

    /// <summary>The most chats that are kept: nobody says that one is gone for good.</summary>
    private const int Most = 100;

    // Marked on the UI thread, asked for on the threads of the Yard's tools, and loaded on another: every access holds the lock.
    private readonly List<string> _marked = []; // the one marked first is first
    private readonly Lock _gate = new();
    private Task _saving = Task.CompletedTask;

    /// <summary>The saves asked for so far. Never faults.</summary>
    internal Task PendingSave
    {
        get
        {
            lock (_gate)
            {
                return _saving;
            }
        }
    }

    /// <summary>Whether what a chat is told is a job for a GitHub issue: by how it begins, whatever its case.</summary>
    internal static bool IsJob(string? message) => message?.TrimStart().StartsWith(JobStart, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The saved marks, with those made since after them; unreadable ones mark no chat, and the next issue starts one. Never throws.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            if (await settings.GetAsync<string[]>(SettingKeys.RavenIssueChats, ct).ConfigureAwait(false) is { } stored)
            {
                lock (_gate)
                {
                    string[] before = [.. stored.Except(_marked, StringComparer.OrdinalIgnoreCase)];
                    _marked.InsertRange(0, before);
                    DropOldest();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The chats kept for GitHub issues could not be read; the next issue starts a chat: {Failure}", FailureText.Of(ex));
        }
    }

    public bool Has(string sessionId)
    {
        lock (_gate)
        {
            return IsMarked(sessionId);
        }
    }

    /// <summary>The chat is kept for issues from now on; nothing for one that is already.</summary>
    public void Mark(string sessionId)
    {
        lock (_gate)
        {
            if (IsMarked(sessionId))
            {
                return;
            }

            _marked.Add(sessionId);
            DropOldest();
            // Saves run one after another, each writing the marks as they are when it runs, so an earlier list never lands over a later one.
            var previous = _saving;
            _saving = Task.Run(() => SaveAfterAsync(previous));
        }

        logger.LogInformation("Raven keeps chat {Id} for GitHub issues", sessionId);
    }

    /// <summary>Under <see cref="_gate"/>.</summary>
    private bool IsMarked(string sessionId) => _marked.Contains(sessionId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Those past <see cref="Most"/> go, the ones marked first. Under <see cref="_gate"/>.</summary>
    private void DropOldest() => _marked.RemoveRange(0, Math.Max(0, _marked.Count - Most));

    private async Task SaveAfterAsync(Task previous)
    {
        await previous.ConfigureAwait(false); // never faults: a failed save is logged below
        try
        {
            string[] marked;
            lock (_gate)
            {
                marked = [.. _marked];
            }

            await settings.SetAsync(SettingKeys.RavenIssueChats, marked, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning("The chats kept for GitHub issues could not be saved; they are known until the app closes: {Failure}", FailureText.Of(ex));
        }
    }
}
