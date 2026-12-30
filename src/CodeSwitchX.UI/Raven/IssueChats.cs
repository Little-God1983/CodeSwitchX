using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Settings;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The chats Raven keeps for GitHub issues (#507). The mark says that a chat is there for nothing else: Raven started it, and it was given jobs for issues
/// (<see cref="IsJob"/>) and nothing but those. Raven's brains are told which they are, with the chats and in the briefing, and give the next job to such a chat.
/// By its title one was hardly ever found again, as Claude Code gives most chats one of its own soon after, so every question about an issue started another.
/// Saved, as such a chat stays open in VS Code over a restart, when nothing says any more who started it.
/// </summary>
/// <remarks>
/// Anything else it is given takes the mark away, and for good: by "have it fix that" the chat that read an issue is one with work in it, and the next job would land
/// in the middle of that. So does "fix it" that the user types into the chat in VS Code, as they send it. What it costs: the issue after it starts a new chat, also
/// when it was only a word on the one before. What is not seen: an answer the user gives on the chat's card, what another chat writes to it, and what is typed into
/// it while the app is closed. Of words typed while the chat is in the turn that reads the issue it is not known whether they are: Claude Code has to call the
/// prompt's hook for them, which 2.1.316 does by its code, and no run has shown it.
/// </remarks>
public sealed class IssueChats : IDisposable
{
    /// <summary>How a job for an issue begins. The brains' prompts have them begin each one so (<c>BrainSettings</c>): nothing else says what a message is.</summary>
    internal const string JobStart = Core.Yard.RavenOrder.IssueJob;

    /// <summary>The most chats that are kept: nobody says that one is gone for good.</summary>
    private const int Most = 100;

    private readonly ISettingsStore _settings;
    private readonly ILogger<IssueChats> _logger;
    private readonly IDisposable _subscription;

    // Told of on the UI thread and the hooks', asked for on the threads of the Yard's tools, and loaded on another: every access holds the lock.
    private readonly List<string> _marked = []; // the one marked first is first

    /// <summary>
    /// The chats known in this run to have been given something else. It need not be kept: that a chat is one Raven started is known in the run it did so only, and
    /// without that none is marked.
    /// </summary>
    private readonly HashSet<string> _atWork = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private Task _saving = Task.CompletedTask;

    /// <param name="bus">Brings every chat's prompts as they are sent, by their hook.</param>
    public IssueChats(IEventBus bus, ISettingsStore settings, ILogger<IssueChats> logger)
    {
        _settings = settings;
        _logger = logger;
        _subscription = bus.Subscribe<HookEventReceived>(received => Hear(received.Event));
    }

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

    /// <summary>
    /// The saved marks, but for a chat that is known already to have work in it. Unreadable ones mark no chat, and the next issue starts one. Never throws.
    /// </summary>
    /// <remarks>
    /// No chat is marked before this: that takes a question of the user's, and the shell awaits this before its window shows. What each chat was last asked before this
    /// run comes first, as a rule: the panel takes that from the ledger as it is made, and the shell has the panel.
    /// </remarks>
    public async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            if (await _settings.GetAsync<string[]>(SettingKeys.RavenIssueChats, ct).ConfigureAwait(false) is { } stored)
            {
                lock (_gate)
                {
                    _marked.AddRange(stored.Except(_atWork, StringComparer.OrdinalIgnoreCase));
                    if (stored.Any(_atWork.Contains))
                    {
                        Save(); // or the next start would have it marked again
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The chats kept for GitHub issues could not be read; the next issue starts a chat: {Failure}", FailureText.Of(ex));
        }
    }

    public bool Has(string sessionId)
    {
        lock (_gate)
        {
            return IsMarked(sessionId);
        }
    }

    /// <summary>
    /// The chat was given something to do, by a message of Raven's that has gone out or by the user in the chat itself. By a job for an issue it is kept for them, if
    /// Raven started it and it was given nothing else; by anything else it is not, from then on. So it does not matter in which order two of them are known.
    /// </summary>
    /// <param name="issueJob">It is a job for an issue (<see cref="IsJob"/>).</param>
    /// <param name="startedByRaven">
    /// Whether Raven started the chat: one of the user's own that got a job by mistake would get every one after it too. False as well where a job is to keep no chat,
    /// whoever started it.
    /// </param>
    public void Told(string sessionId, bool issueJob, bool startedByRaven)
    {
        lock (_gate)
        {
            if (!(issueJob ? startedByRaven && Marks(sessionId) : Unmarks(sessionId)))
            {
                return;
            }

            Save();
        }

        _logger.LogInformation("Raven {Keeps} chat {Id} for GitHub issues", issueJob ? "keeps" : "no longer keeps", sessionId);
    }

    /// <summary>
    /// A chat's prompt. What the user types into the chat counts as they send it, whatever becomes of the turn: the ledger has the prompt of its last reply alone, and
    /// that can be the end of a background job. A message from another session is not theirs, and Raven's own are told of as they go out. Any thread.
    /// </summary>
    private void Hear(HookEvent hook)
    {
        if (hook is { EventName: "UserPromptSubmit", AgentId: null, Prompt: { } prompt } && TranscriptDigest.TypedIn(prompt) is { } typed && !IsJob(typed))
        {
            Told(hook.SessionId, issueJob: false, startedByRaven: false);
        }
    }

    /// <summary>Marks the chat, unless it has work in it; false for one that is marked already, too. Under <see cref="_gate"/>.</summary>
    private bool Marks(string sessionId)
    {
        if (IsMarked(sessionId) || _atWork.Contains(sessionId))
        {
            return false;
        }

        _marked.Add(sessionId);
        DropOldest();
        return true;
    }

    /// <summary>The chat has work in it from now on; whether that has taken a mark away. Under <see cref="_gate"/>.</summary>
    private bool Unmarks(string sessionId)
    {
        _atWork.Add(sessionId);
        return _marked.RemoveAll(id => id.Equals(sessionId, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>
    /// Has the marks saved. Saves run one after another, each writing the marks as they are when it runs, so an earlier list never lands over a later one. Under
    /// <see cref="_gate"/>.
    /// </summary>
    private void Save()
    {
        var previous = _saving;
        _saving = Task.Run(() => SaveAfterAsync(previous));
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

            await _settings.SetAsync(SettingKeys.RavenIssueChats, marked, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The chats kept for GitHub issues could not be saved; they are known until the app closes: {Failure}", FailureText.Of(ex));
        }
    }

    public void Dispose() => _subscription.Dispose();
}
