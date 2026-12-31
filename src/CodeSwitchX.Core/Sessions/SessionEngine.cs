using System.Collections.Concurrent;
using System.Globalization;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Workspaces;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Core.Sessions;

/// <summary>
/// Reconciles hook events, transcript facts and liveness into one <see cref="SessionSnapshot"/> per chat.
/// Every change is stamped with a monotonic <see cref="SessionSnapshot.Version"/> and published while the engine
/// lock is held, so subscribers always receive the snapshots of a session in the order they were produced.
/// </summary>
public sealed class SessionEngine : IDisposable
{
    private static readonly HashSet<string> ShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "sh", "bash", "zsh", "conhost", "wt",
    };

    private static readonly HashSet<string> ClaudeNames = new(StringComparer.OrdinalIgnoreCase) { "claude", "node" };

    private readonly IEventBus _bus;
    private readonly IWorkspaceResolver _resolver;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionEngine> _logger;
    private readonly SessionEngineOptions _options;
    private readonly IProcessProbe? _probe;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SessionSnapshot> _sessions = new(StringComparer.Ordinal);

    /// <summary>Per chat, what its agents are up to (see <see cref="Agents"/>); a chat without an entry is treated as before agents were told apart.</summary>
    private readonly Dictionary<string, Agents> _agents = new(StringComparer.Ordinal);

    /// <summary>Chats whose tile the app chose when it started them (<see cref="Claim"/>); their folder does not move them.</summary>
    private readonly ConcurrentDictionary<string, Guid> _claims = new(StringComparer.Ordinal);

    /// <summary>Per chat, the claude process whose VS Code window was looked up (<see cref="LookUp"/>); not stored.</summary>
    private readonly ConcurrentDictionary<string, int> _windowLookups = new(StringComparer.Ordinal);

    /// <summary>Per chat, the claude process whose window lookup could not tell yet, and how often (<see cref="MaxWindowTries"/>).</summary>
    private readonly ConcurrentDictionary<string, (int Pid, int Tries)> _windowMisses = new(StringComparer.Ordinal);

    /// <summary>How often a lookup that cannot tell yet is tried for one claude before the chat keeps what it has.</summary>
    internal const int MaxWindowTries = 5;
    private readonly IIdeWindows? _windows;
    private readonly IChatTabs? _tabs;
    private const int OpenToolsKept = 32;
    private readonly List<IDisposable> _subscriptions = [];
    private ITimer? _sweepTimer;
    private long _version;

    public SessionEngine(IEventBus bus, IWorkspaceResolver resolver, TimeProvider time, ILogger<SessionEngine> logger,
        SessionEngineOptions? options = null, IProcessProbe? probe = null, IIdeWindows? windows = null, IChatTabs? tabs = null)
    {
        _bus = bus;
        _resolver = resolver;
        _time = time;
        _logger = logger;
        _options = options ?? new SessionEngineOptions();
        _probe = probe;
        _windows = windows;
        _tabs = tabs;
    }

    public IReadOnlyCollection<SessionSnapshot> Snapshots
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values.ToArray();
            }
        }
    }

    public SessionSnapshot? Get(string sessionId)
    {
        lock (_gate)
        {
            return _sessions.GetValueOrDefault(sessionId);
        }
    }

    /// <summary>
    /// Loads persisted snapshots. One that comes back as stored is not published (its row is already right); one this
    /// corrects is committed like any other change, so the stored row follows. Hook evidence does not survive a restart
    /// (<see cref="SessionSnapshot.HookSeen"/> resets). A saved claude PID is checked once: if that process is gone the
    /// chat's turn ended while the app was down, so it comes back Idle rather than as a red Errored row, and the PID is
    /// forgotten. A process that started after the chat's last event holds a reused PID and counts as gone.
    /// A Working session that has been quiet longer than the inferred idle window drops to Idle, because its Stop
    /// hook most likely fired while the app was down, and an Idle one quiet for the stale window comes back Stale, as the
    /// first sweep would make it 5 s on (until then its row would sit on the tile). Waiting sessions with a live process
    /// are left alone: a permission prompt is quiet by nature, and the liveness monitor decides when such a chat is really gone.
    /// The wait for a turn that reacts to the end of the last job (<see cref="SessionSnapshot.JobsEndedAt"/>) is kept only by a
    /// chat that comes back Waiting with no job open (#395), for when its prompt is answered.
    /// </summary>
    public void Restore(IEnumerable<SessionSnapshot> persisted)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            foreach (var snapshot in persisted)
            {
                var restored = snapshot with { HookSeen = false };
                _sessions[restored.SessionId] = restored;

                // A title stored before #118 can be the start of a cross-session envelope, which names no task: none then. No cut:
                // a title is never shortened here, whatever length it was stored at.
                var corrected = restored.TitleLocked ? restored : restored with { Title = ChatTitle.FromPrompt(restored.Title, int.MaxValue) };
                if (corrected.ClaudePid is { } pid && !ProcessStillRuns(pid, corrected.LastEventAt))
                {
                    corrected = corrected with { ClaudePid = null };
                    if (corrected.State is SessionState.Working or SessionState.Waiting or SessionState.Starting)
                    {
                        corrected = corrected with { State = SessionState.Idle, StateSince = now };
                    }
                }

                // With no process to watch, nothing would ever clear a job with no end marker.
                if (corrected.ClaudePid is null && corrected.OpenJobs.Count > 0)
                {
                    corrected = corrected with { OpenJobs = [], TurnOverAt = null };
                }

                // A chat still running a foreground command or holding a job has said all it will say until that is over. Any
                // other quiet Working chat may have lost its Stop while the app was closed, and no later line would tell.
                var runsTool = corrected.AwaitingToolResult && corrected.ClaudePid is not null;
                var tab = corrected.State == SessionState.Working ? _tabs?.TabOf(corrected.SessionId) : null;
                // Unless its tab says a turn runs or a prompt is open (#456): the first sweep then takes the state from the tab.
                if (corrected.State == SessionState.Working && now - corrected.LastEventAt > _options.InferredIdleAfter && !runsTool && corrected.OpenJobs.Count == 0
                    && tab?.Status is not (ChatTabStatus.Busy or ChatTabStatus.Waiting))
                {
                    corrected = corrected with { State = SessionState.Idle, StateSince = now };
                }
                else if (corrected.State == SessionState.Working && corrected.OpenJobs.Count > 0 && tab is { Status: ChatTabStatus.Idle } idle)
                {
                    // Its jobs are background commands (#458): idle since its tab said so, not since the restart, which is no news.
                    var since = idle.Since is { } said && said > corrected.LastEventAt && said <= now ? said : corrected.LastEventAt;
                    corrected = corrected with
                    {
                        State = SessionState.Idle, StateSince = since, LastEventAt = since, TurnOverAt = null, OpenJobs = EndJobsLocked(corrected, since),
                    };
                }

                if (corrected.State == SessionState.Working && runsTool)
                {
                    corrected = corrected with { RestoredWorking = true };
                }

                if (corrected.State == SessionState.Idle && now - corrected.LastEventAt >= _options.StaleAfter)
                {
                    corrected = corrected with { State = SessionState.Stale, StateSince = StaleSince(corrected) };
                }

                // The wait for a turn that reacts to the end of the last job is stored (#395): a chat restored Waiting on a
                // background agent's prompt keeps it for when the prompt is answered. Any other restores as before: a Working
                // one's wait may have run out while the app was down, and the first sweep would end it before its transcript
                // tells of a reacting turn that began meanwhile.
                var keepsWait = corrected.State == SessionState.Waiting && corrected.OpenJobs.Count == 0;
                corrected = corrected with { JobsEndedAt = keepsWait ? corrected.JobsEndedAt : null };

                // Whom it waits for is stored too (#401): only those agents' steps end the Waiting, as before the restart.
                if (corrected.State == SessionState.Waiting && Agents.Decode(corrected.WaitingAgents, corrected.StateSince) is { Count: > 0 } waiting)
                {
                    var agents = new Agents { TurnEnded = corrected.WaitingTurnEnded };
                    foreach (var (agent, since) in waiting)
                    {
                        agents.Waiting[agent] = new WaitStart(since, Restored: true);
                    }

                    _agents[corrected.SessionId] = agents;
                }

                Commit(restored, corrected);
            }
        }
    }

    /// <summary>
    /// A chat the app takes over is known again as it was stored (#548), its title above all; one the engine knows already stays as it is. All are told of it either way: its row is made anew,
    /// and nothing else may be heard of it for a while.
    /// </summary>
    /// <param name="stored">Null when nothing is stored of it, or it is known.</param>
    public void Recall(string sessionId, SessionSnapshot? stored)
    {
        lock (_gate)
        {
            if (stored is not null && !_sessions.ContainsKey(stored.SessionId))
            {
                // Before it is known, as that is told to all: it belongs where it was put, not where it was stored, which may be another project or one that was removed.
                Restore([_claims.TryGetValue(sessionId, out var claimed) ? stored with { WorkspaceId = claimed } : stored]);
            }

            if (_sessions.TryGetValue(sessionId, out var known))
            {
                Commit(null, known);
            }
        }
    }

    public void Start()
    {
        _subscriptions.Add(_bus.Subscribe<HookEventReceived>(m => Apply(m.Event)));
        _subscriptions.Add(_bus.Subscribe<TranscriptUpdated>(m => Apply(m.Update)));
        _subscriptions.Add(_bus.Subscribe<WorkspaceRootsChanged>(_ => ReResolveWorkspaces()));
        _sweepTimer = _time.CreateTimer(_ => SweepStale(), null, _options.SweepInterval, _options.SweepInterval);
    }

    /// <summary>
    /// Puts a chat the app starts itself on the tile of <paramref name="workspaceId"/>, before its first event: a folder
    /// two workspaces share, or one a folder workspace registers too, would otherwise put it on the other tile. Applies to
    /// a chat already known as well. Not stored: the claim lasts as long as this process; after a restart the chat's VS
    /// Code window places it.
    /// </summary>
    public void Claim(string sessionId, Guid workspaceId)
    {
        lock (_gate)
        {
            _claims[sessionId] = workspaceId;
            if (_sessions.GetValueOrDefault(sessionId) is { } s && s.WorkspaceId != workspaceId)
            {
                Commit(s, s with { WorkspaceId = workspaceId });
            }
        }
    }

    /// <summary>
    /// How long the end of a chat's last job may go without a sign of the turn it starts before the chat counts as idle: most
    /// such ends have a turn that reacts, but some have none (a quarter had no Stop within the hour).
    /// </summary>
    public static readonly TimeSpan JobEndSettle = TimeSpan.FromMinutes(2);

    /// <summary>The jobs each chat's hooks or transcript told the end of, since its process started: a start told after one opens nothing. Under <see cref="_gate"/>.</summary>
    private readonly Dictionary<string, RecentIds> _endedJobs = new(StringComparer.Ordinal);

    /// <summary>
    /// Per chat, when its tab last said idle (#458): a job started before that ran no agent, as an agent keeps the tab busy, so a
    /// start told after, of a step begun before, is a background command's. Under <see cref="_gate"/>.
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _tabEnded = new(StringComparer.Ordinal);

    /// <summary>
    /// Per chat, the jobs its tab ended as background commands (#458): the turn that reacts to such a job's end has no prompt
    /// hook, and one that only replies no step either; its lines tell it. Under <see cref="_gate"/>.
    /// </summary>
    private readonly Dictionary<string, RecentIds> _tabEndedJobs = new(StringComparer.Ordinal);

    /// <summary>
    /// How long the tab's idle word must have held before it ends a turn (#458): between a background agent's end and the turn
    /// that reacts to it, Claude Code may say idle for a moment.
    /// </summary>
    private static readonly TimeSpan TabIdleHeld = TimeSpan.FromSeconds(2);

    /// <summary>Per chat, what tells a main step's hook told late (<see cref="MainTurn"/>). Under <see cref="_gate"/>.</summary>
    private readonly Dictionary<string, MainTurn> _mainTurns = new(StringComparer.Ordinal);

    public void Apply(HookEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var chainPid = PickClaudePid(e.ParentChain);
        var lookup = LookUp(e.SessionId, chainPid, e.ParentChain, seenAt: null);
        // A job's end may look like the end of the chat's work; its tab knows whether a turn or agent still runs (#458). Asked
        // outside the lock, as it reads files.
        // A job's start told late may be of a turn the tab said idle after: a background command's (#458).
        var tabNow = e.EndedJob is not null || e is { BackgroundJob: not null, AgentId: null } ? _tabs?.TabOf(e.SessionId) : null;
        var tabBusy = e.EndedJob is not null && tabNow?.Status == ChatTabStatus.Busy;
        var rests = e.Signal == SessionSignal.SessionEnd && _tabs?.Keeps(e.SessionId) == true;
        lock (_gate)
        {
            var previous = _sessions.GetValueOrDefault(e.SessionId);
            var s = previous ?? NewSession(e.SessionId, e.At);
            if (tabNow is { Status: ChatTabStatus.Idle, Since: { } idleSince })
            {
                NoteTabIdleLocked(e.SessionId, idleSince);
            }

            var state = s.State;
            var signal = SignalOfLocked(e, s, out var late);
            // idle_prompt reports a quiet minute. Activity within the quiet window means it raced the next prompt (each relay
            // may take up to a second to land) and describes the turn before, which has already ended.
            var staleIdlePrompt = signal == SessionSignal.IdlePrompt && e.At - s.LastEventAt < _options.InferredIdleAfter;
            if (signal is { } known && !staleIdlePrompt && SessionStateMachine.TryNext(state, known, out var next))
            {
                state = next;
            }
            else if (e.Signal is null && !e.Informational)
            {
                _logger.LogInformation("Unknown hook event {EventName} for session {SessionId}", e.EventName, e.SessionId);
            }

            if (rests)
            {
                state = AtRest(s.State); // its process ended, and the chat goes on (#530)
            }

            var jobs = JobsAfterLocked(e, signal, s, late);
            // A stale idle prompt describes the turn before: it tells nothing new of the main agent's turn.
            // Nor does a hook of the main agent's step told late (#396, #397).
            var ofMainTurn = !staleIdlePrompt && !late.Any && OfMainTurnLocked(e, signal);
            var turnOver = staleIdlePrompt ? s.TurnOverAt : TurnOverAfter(e, signal, s, jobs, ofMainTurn);
            // What tells nothing of the main agent's turn (a background agent's steps and prompts) leaves a settling end as it is.
            var jobsEndedAt = ofMainTurn ? null : s.JobsEndedAt;
            if (late.StoppedBefore is { } stoppedAt && jobs.Count > s.OpenJobs.Count)
            {
                // A job start told after the turn's Stop (#397): the turn was over when the Stop came, before the job was told.
                turnOver ??= stoppedAt;
            }

            if (state == SessionState.Idle && jobs.Count > 0)
            {
                state = SessionState.Working;
            }
            else if (e.EndedJob is not null && TurnOverOfLastJobEnd(jobs, s, state) is not null)
            {
                turnOver = null;
                if (state == SessionState.Working && !tabBusy)
                {
                    // A sub-agent stopped the last job while the chat sat at its input prompt, or the stop's hook landed after
                    // the turn's Stop (#381). No turn reacts to a stop, which tells no task notification (#379): the chat is done.
                    state = SessionState.Idle;
                }
                else
                {
                    // Stopped while a background agent's prompt holds the chat Waiting (#390): once that prompt is answered, the
                    // wait for a reacting turn runs out as for any end after the turn. Or its tab is busy (#458): the sweep ends
                    // the chat once the tab idles.
                    jobsEndedAt = e.At;
                }
            }

            var cwd = e.Cwd ?? s.Cwd;
            var ping = e.EventName == "UserPromptSubmit" && KeepAlive.IsPing(e.Prompt);
            var claudePid = rests ? null : chainPid ?? s.ClaudePid;
            var window = WindowOfLocked(s, claudePid, lookup);
            var windowChanged = !SameFolders(window, s.WindowFolders);
            var awaitingToolResult = e.EventName switch
            {
                "PreToolUse" when late.StaleStart => s.AwaitingToolResult, // its result came already
                "PreToolUse" or "PermissionRequest" => true,
                "PostToolUse" => false,
                "SessionEnd" when rests => false,
                _ => s.AwaitingToolResult,
            };
            Commit(previous, s with
            {
                State = state,
                StateSince = state == s.State && previous is not null ? s.StateSince : e.At,
                LastEventAt = e.At > s.LastEventAt && !(rests && previous is not null) ? e.At : s.LastEventAt, // a rest is no use of the chat
                // The event's own signal: a tool use the agents make no progress of is still the chat at work.
                // A keep-alive ping is the app's own, not the user's (#386).
                LastUseAt = ping ? s.LastUseAt : UsedAt(s, e.Signal, state, e.At),
                Cwd = cwd,
                WorkspaceId = _claims.TryGetValue(e.SessionId, out var claimed) ? claimed
                    : cwd != s.Cwd || s.WorkspaceId is null || windowChanged ? _resolver.Resolve(cwd, window) : s.WorkspaceId,
                WindowFolders = windowChanged ? window : s.WindowFolders,
                TranscriptPath = e.TranscriptPath ?? s.TranscriptPath,
                Model = e.Model ?? s.Model,
                LastToolName = e.ToolName ?? s.LastToolName,
                LastNotification = e.Signal == SessionSignal.Notification ? e.Message ?? e.NotificationType : s.LastNotification,
                Title = s.Title ?? (ping ? null : ChatTitle.FromPrompt(e.Prompt, _options.TitleMaxLength)),
                Inferred = false,
                HookSeen = true,
                AwaitingToolResult = awaitingToolResult,
                ClaudePid = claudePid,
                TurnFailed = e.EventName switch
                {
                    "StopFailure" => true,
                    "Stop" or "UserPromptSubmit" or "SessionStart" => false,
                    _ => s.TurnFailed,
                },
                TurnStartedAt = e.EventName == "UserPromptSubmit" ? e.At : s.TurnStartedAt,
                KeepAliveTurn = e is { EventName: "UserPromptSubmit", AgentId: null } ? ping : KeepAliveGoesOn(s),
                OpenJobs = jobs,
                TurnOverAt = turnOver,
                JobsEndedAt = WaitAfter(s.State, state, jobs, jobsEndedAt, e.At),
            });
        }
    }

    /// <summary>
    /// <see cref="SessionSnapshot.JobsEndedAt"/> once a chat in <paramref name="was"/> moves to <paramref name="state"/> at
    /// <paramref name="at"/>: Waiting to Working is the prompt answered, and a turn that reacts to the end may have waited
    /// behind it, so the wait for it begins at <paramref name="at"/>. On the transcript route too, which tells it for a chat
    /// restored Waiting before its first hook: its stored wait must not run out at once (#395). The caller weighs a reacting
    /// request against the wait first, as the answer must not put the wait past it.
    /// </summary>
    private static DateTimeOffset? WaitAfter(SessionState was, SessionState state, IReadOnlyList<string> jobs, DateTimeOffset? endedAt, DateTimeOffset at) =>
        WaitAfter(state, jobs, was == SessionState.Waiting && state == SessionState.Working && endedAt is not null ? at : endedAt);

    /// <summary>
    /// <see cref="SessionSnapshot.JobsEndedAt"/> as a chat in <paramref name="state"/> with <paramref name="jobs"/> open keeps
    /// it: the wait for the turn that reacts to the end of its last job holds only while it works on, or waits, with no job
    /// open. A job open again is waited for by itself, and a chat that is done waits for nothing (#390).
    /// </summary>
    private static DateTimeOffset? WaitAfter(SessionState state, IReadOnlyList<string> jobs, DateTimeOffset? endedAt) =>
        jobs.Count == 0 && state is SessionState.Working or SessionState.Waiting ? endedAt : null;

    /// <summary>
    /// The chat's open jobs once this event is applied (#332). A new process took the old ones with it, and so did the chat's
    /// end; a compact, which has no signal, leaves them. A sub-agent's job is left out: its end may never reach the chat's
    /// own transcript. A stopped job ends here (#381), before the turn's Stop, which follows sooner than the transcript is
    /// read; from a sub-agent too, as the transcript counts its stops. The same list when nothing changed, as a snapshot
    /// compares by it.
    /// </summary>
    /// <param name="late">Whether the event is a hook of the main agent's step told late: its step began before the turn's Stop.</param>
    private IReadOnlyList<string> JobsAfterLocked(HookEvent e, SessionSignal? signal, SessionSnapshot s, ToldLate late)
    {
        if (signal is SessionSignal.SessionStart or SessionSignal.SessionEnd)
        {
            _endedJobs.Remove(e.SessionId);
            _tabEnded.Remove(e.SessionId);
            _tabEndedJobs.Remove(e.SessionId);
            return s.OpenJobs.Count > 0 ? [] : s.OpenJobs;
        }

        var jobs = e.BackgroundJob is { } job && e.AgentId is null ? WithJobLocked(s.OpenJobs, e.SessionId, job, late.StoppedBefore ?? e.At) : s.OpenJobs;
        return e.EndedJob is { } ended ? WithoutJobLocked(jobs, e.SessionId, ended) : jobs;
    }

    /// <param name="startedBy">When the step that started it ran, at the latest.</param>
    private IReadOnlyList<string> WithJobLocked(IReadOnlyList<string> jobs, string sessionId, string job, DateTimeOffset startedBy)
    {
        if (_tabEnded.TryGetValue(sessionId, out var tabEnded) && startedBy <= tabEnded)
        {
            // Started before the tab said idle, which it would not with an agent running: a background command (#458).
            return WithoutJobLocked(jobs, sessionId, job);
        }

        return jobs.Contains(job) || (_endedJobs.TryGetValue(sessionId, out var ended) && ended.Contains(job)) ? jobs : [.. jobs, job];
    }

    /// <summary>
    /// Ends the chat's open jobs, as its tab idles at <paramref name="at"/> with them open (#458): background commands, which are
    /// no work of the chat's. Remembered as ended, and so is every job started before, so a start told late opens nothing.
    /// </summary>
    private IReadOnlyList<string> EndJobsLocked(SessionSnapshot s, DateTimeOffset at)
    {
        var jobs = s.OpenJobs;
        if (s.OpenJobs.Count > 0 && !_tabEndedJobs.TryGetValue(s.SessionId, out _))
        {
            _tabEndedJobs[s.SessionId] = new RecentIds(RecentIds.JobsKept);
        }

        foreach (var job in s.OpenJobs)
        {
            jobs = WithoutJobLocked(jobs, s.SessionId, job);
            _tabEndedJobs[s.SessionId].Add(job);
        }

        NoteTabIdleLocked(s.SessionId, at);
        return jobs;
    }

    /// <summary>
    /// When the chat's own request that reacts to the end of a job its tab ended came, as these lines tell (#458); null for none:
    /// a request after the end, and after the chat went idle. Claude Code is busy with no such request when it compacts.
    /// </summary>
    private DateTimeOffset? ReactedToTabEndedJobLocked(TranscriptUpdate u, SessionSnapshot s)
    {
        if (u.Historical || u.LastRequestAt is not { } request || request <= s.StateSince || !_tabEndedJobs.TryGetValue(u.SessionId, out var byTab))
        {
            return null;
        }

        return u.JobsEnded.Any(j => byTab.Contains(j.Id) && request > j.At) ? request : null;
    }

    /// <summary>Remembers that the chat's tab said idle at <paramref name="at"/> (<see cref="_tabEnded"/>).</summary>
    private void NoteTabIdleLocked(string sessionId, DateTimeOffset at)
    {
        if (!_tabEnded.TryGetValue(sessionId, out var known) || at > known)
        {
            _tabEnded[sessionId] = at;
        }
    }

    /// <summary>
    /// When the chat's turn was over, if its last job just ended after that, while it sat at its input prompt or while a
    /// background agent's prompt held it Waiting (#390); else null.
    /// </summary>
    private static DateTimeOffset? TurnOverOfLastJobEnd(IReadOnlyList<string> jobs, SessionSnapshot s, SessionState state) =>
        jobs.Count == 0 && s.OpenJobs.Count > 0 && state is SessionState.Working or SessionState.Waiting ? s.TurnOverAt : null;

    /// <summary>
    /// Whether an event tells of the main agent's turn (#390): an event with no signal does not, nor does any of a background
    /// agent's, its prompts included. A prompt whose hook names no agent is the main agent's only when the main agent is the
    /// one it waits for (<see cref="Agents"/>); one that restates a background agent's prompt is that agent's. The start of
    /// the main agent's step is its turn even where it is no progress for a Waiting another agent's prompt holds; a step's
    /// result is not, as it may land after the turn's Stop.
    /// </summary>
    private bool OfMainTurnLocked(HookEvent e, SessionSignal? signal) => (signal ?? (MainStepBegins(e) ? e.Signal : null)) switch
    {
        null => false,
        _ when e.AgentId is not null => false,
        SessionSignal.Notification => _agents.TryGetValue(e.SessionId, out var agents) && agents.Waiting.ContainsKey(Agents.Main),
        _ => true,
    };

    /// <summary>The jobs without one that ended, remembered as ended so a start told later opens nothing.</summary>
    private IReadOnlyList<string> WithoutJobLocked(IReadOnlyList<string> jobs, string sessionId, string job)
    {
        if (!_endedJobs.TryGetValue(sessionId, out var known))
        {
            _endedJobs[sessionId] = known = new RecentIds(RecentIds.JobsKept);
        }

        known.Add(job);
        return jobs.Contains(job) ? jobs.Where(j => j != job).ToArray() : jobs;
    }

    /// <summary>
    /// The newest ids of a kind a chat is done with: the ends of its jobs (#390), the main steps whose result came (#396,
    /// #397). What is told late comes seconds after, by another route or relay, so the newest ones are enough, and a chat that
    /// runs for days does not keep every id it ever saw.
    /// </summary>
    internal sealed class RecentIds(int kept)
    {
        internal const int JobsKept = 1024;

        internal const int StepsKept = 64;

        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
        private readonly Queue<string> _order = new();

        public bool Contains(string id) => _ids.Contains(id);

        public void Add(string id)
        {
            if (!_ids.Add(id))
            {
                return;
            }

            _order.Enqueue(id);
            if (_order.Count > kept)
            {
                _ids.Remove(_order.Dequeue());
            }
        }
    }

    /// <summary>
    /// What tells a hook of the main agent's own steps told late (#396, #397), each by a relay of its own that may land up to
    /// a second after the next: when its turn stopped, until its next prompt or step, and the steps whose result came. Claude
    /// Code ends every step of a turn before its Stop, so a step result after the Stop was told late; and a step start after
    /// its own result was too. Not known after a restart, when every hook counts as before.
    /// </summary>
    private sealed class MainTurn
    {
        public DateTimeOffset? StoppedAt { get; set; }

        public RecentIds Done { get; } = new(RecentIds.StepsKept);
    }

    /// <summary>What a hook of the main agent's own step told late is (<see cref="MainTurn"/>).</summary>
    private readonly record struct ToldLate(bool StaleStart, DateTimeOffset? StoppedBefore)
    {
        public bool Any => StaleStart || StoppedBefore is not null;
    }

    /// <summary>
    /// <see cref="SessionSnapshot.TurnOverAt"/> once this event is applied: a stop, or the idle prompt notice, with jobs open
    /// ends the turn; a prompt, a question or a step of the main agent is a turn again. A background agent's steps say nothing
    /// about the chat's own turn. Nor does a stop's result (#381): it ends a step its PreToolUse already told, and one that
    /// lands after the turn's Stop must not open the turn again. Nor does a background agent's prompt (#390).
    /// </summary>
    private static DateTimeOffset? TurnOverAfter(HookEvent e, SessionSignal? signal, SessionSnapshot s, IReadOnlyList<string> jobs, bool ofMainTurn) =>
        // The main turn's own stop counts though a background agent's prompt holds the Waiting on (#390).
        (signal ?? (e.AgentId is null && e.Signal is SessionSignal.Stop or SessionSignal.IdlePrompt ? e.Signal : null)) switch
    {
        SessionSignal.Stop => jobs.Count > 0 ? e.At : null,
        SessionSignal.IdlePrompt => jobs.Count > 0 ? s.TurnOverAt ?? e.At : null,
        _ when !ofMainTurn || e.EndedJob is not null => s.TurnOverAt,
        _ => null,
    };

    /// <summary>
    /// The signal an event carries once the chat's agents are told apart (<see cref="Agents"/>). Sub-agents run tools while
    /// the parent's turn goes on, and while another agent's permission prompt waits, so the chat waits for a set of agents:
    /// a PermissionRequest adds the agent it names (none: the main agent); a Notification adds the agent it names, or for a
    /// nameless permission_prompt, the agent of the latest tool use still open unless a prompt already waits (it restates
    /// that one), and for any other nameless dialog the main agent. A tool use by a waiting agent takes it out of the set,
    /// and so does its SubagentStop; the Waiting ends when the set is empty, as Working, or as Idle when the main turn ended
    /// meanwhile. A tool use by any other agent leaves the Waiting alone. The main turn's stop or idle prompt takes the main
    /// agent out and ends the Waiting unless a sub-agent still waits; a new prompt takes the main agent out and works on.
    /// The PreToolUse of the very step a prompt waits for, when the prompt names it and it comes late, is no progress.
    /// A restored Waiting has its set back (#401); without one (an inferred Waiting, a row stored before #401) the first tool
    /// use ends it, as before.
    /// </summary>
    /// <param name="late">Whether the event is a hook of the main agent's step told late (<see cref="MainTurn"/>): no progress.</param>
    private SessionSignal? SignalOfLocked(HookEvent e, SessionSnapshot s, out ToldLate late)
    {
        late = MainStepToldLateLocked(e);
        if (late.Any)
        {
            // It changes nothing of what the agents are up to: the step's result came already, or its turn stopped.
            return null;
        }

        var agents = _agents.GetValueOrDefault(e.SessionId) ?? new Agents();
        var agent = Agents.Key(e.AgentId);
        var signal = e.Signal;
        switch (e.EventName)
        {
            case "PreToolUse":
                agents.Open.Add((agent, e.ToolUseId));
                if (agents.Open.Count > OpenToolsKept)
                {
                    agents.Open.RemoveAt(0);
                }

                break;
            case "PostToolUse":
                var index = agents.Open.FindLastIndex(t => t.ToolUseId is not null && t.ToolUseId == e.ToolUseId);
                // A result that names its step and finds it not open ends none: its start comes late, or is long gone.
                if (index < 0 && e.ToolUseId is null)
                {
                    index = agents.Open.FindLastIndex(t => t.Agent == agent);
                }

                if (index >= 0)
                {
                    agents.Open.RemoveAt(index);
                }

                break;
            case "SubagentStop":
                agents.Open.RemoveAll(t => t.Agent == agent);
                if (agents.Waiting.Remove(agent) && s.State == SessionState.Waiting && agents.Waiting.Count == 0)
                {
                    signal = Released(agents, s); // the waiting agent stopped (its prompt denied): nobody waits
                }

                break;
        }

        switch (signal)
        {
            case SessionSignal.Notification:
                if (WaitingAgentOf(e, agents) is { } waiting)
                {
                    agents.Waiting.TryAdd(waiting, new WaitStart(e.At, Restored: false)); // a prompt restated keeps when it began
                    if (e.ToolUseId is { } asking)
                    {
                        agents.WaitingSteps.Add(asking);
                    }
                }

                break;
            case SessionSignal.ToolUse when s.State == SessionState.Waiting && e.EventName == "PreToolUse" && e.ToolUseId is { } step
                && agents.WaitingSteps.Contains(step):
                // The start of the very step that waits, told late (its relay and the one that asks run side by side): no progress.
                signal = null;
                break;
            case SessionSignal.ToolUse when s.State == SessionState.Waiting && agents.Waiting.Count > 0:
                if (MainStepBegins(e))
                {
                    agents.TurnEnded = false; // the main agent steps again (#390): its turn goes on once the prompts are answered
                }

                signal = !agents.Waiting.Remove(agent) || agents.Waiting.Count > 0 ? null : Released(agents, s);
                break;
            case SessionSignal.ToolUse:
                agents.Waiting.Remove(agent);
                break;
            case SessionSignal.Stop or SessionSignal.IdlePrompt:
                agents.Waiting.Remove(Agents.Main);
                agents.Open.RemoveAll(t => t.Agent == Agents.Main);
                if (s.State == SessionState.Waiting && agents.Waiting.Count > 0)
                {
                    agents.TurnEnded = true; // a background sub-agent's prompt still blocks it
                    signal = null;
                }
                else
                {
                    agents.TurnEnded = false;
                }

                break;
            case SessionSignal.PromptSubmit:
                agents.Waiting.Remove(Agents.Main);
                agents.Open.RemoveAll(t => t.Agent == Agents.Main);
                agents.TurnEnded = false;
                break;
            case SessionSignal.SessionStart or SessionSignal.SessionEnd:
                agents = new Agents();
                break;
        }

        if (agents.Waiting.Count == 0)
        {
            agents.WaitingSteps.Clear();
        }

        if (agents.Idle)
        {
            _agents.Remove(e.SessionId);
        }
        else
        {
            _agents[e.SessionId] = agents;
        }

        return signal;
    }

    /// <summary>
    /// Keeps the chat's <see cref="MainTurn"/> up to date with the event and tells whether it is a hook of the main agent's
    /// step told late (#396, #397): a step start whose result came already, or a step result after the turn's Stop with no
    /// prompt or step of its own since. A job start or end such a result tells still counts; it is no progress otherwise.
    /// </summary>
    private ToldLate MainStepToldLateLocked(HookEvent e)
    {
        // By the signal, as the jobs are: a SessionStart after compaction has none, and keeps the turn as it is.
        if (e.Signal is SessionSignal.SessionStart or SessionSignal.SessionEnd)
        {
            _mainTurns.Remove(e.SessionId);
            return default;
        }

        if (e.AgentId is not null || e.EventName is not ("Stop" or "StopFailure" or "UserPromptSubmit" or "PreToolUse" or "PostToolUse"))
        {
            return default;
        }

        if (!_mainTurns.TryGetValue(e.SessionId, out var turn))
        {
            _mainTurns[e.SessionId] = turn = new MainTurn();
        }

        switch (e.EventName)
        {
            case "Stop" or "StopFailure":
                turn.StoppedAt = e.At;
                return default;
            case "UserPromptSubmit":
                turn.StoppedAt = null;
                return default;
            case "PreToolUse" when e.ToolUseId is { } step && turn.Done.Contains(step):
                return new ToldLate(StaleStart: true, StoppedBefore: null);
            case "PreToolUse":
                turn.StoppedAt = null; // the main agent steps again: a turn that reacts to a job's end needs no prompt
                return default;
            default: // PostToolUse
                if (e.ToolUseId is { } done)
                {
                    turn.Done.Add(done);
                }

                return turn.StoppedAt is { } stopped ? new ToldLate(StaleStart: false, StoppedBefore: stopped) : default;
        }
    }

    /// <summary>The agent a prompt waits for, or null for a permission_prompt that restates a prompt already waited for.</summary>
    private static string? WaitingAgentOf(HookEvent e, Agents agents)
    {
        if (e.EventName == "PermissionRequest" || e.AgentId is not null)
        {
            return Agents.Key(e.AgentId);
        }

        if (!string.Equals(e.NotificationType, "permission_prompt", StringComparison.OrdinalIgnoreCase))
        {
            return Agents.Main; // a dialog in the chat itself: the main agent's next own event ends it
        }

        // The Notification names no agent and comes 6 s after the prompt opened: the prompt belongs to a tool use still open.
        return agents.Waiting.Count > 0 ? null : agents.Open.Count > 0 ? agents.Open[^1].Agent : Agents.Main;
    }

    /// <summary>
    /// <see cref="SessionSnapshot.WaitingAgents"/> and <see cref="SessionSnapshot.WaitingTurnEnded"/> of a chat in
    /// <paramref name="state"/>, from what its agents are up to (#401): nothing unless it waits and knows whom for.
    /// </summary>
    private (string? Agents, bool TurnEnded) WaitingLocked(string sessionId, SessionState state) =>
        state == SessionState.Waiting && _agents.TryGetValue(sessionId, out var agents) && agents.Waiting.Count > 0
            ? (Agents.Encode(agents.Waiting), agents.TurnEnded)
            : (null, false);

    /// <summary>
    /// The signal that ends a Waiting whose agents are known, once these lines are applied (#401); null while it goes on. A
    /// wait that came back from storage may have been answered while the app was down, after which no hook of that agent may
    /// come: its reply written after it began to wait is that agent at work again. A wait of this run is ended by hooks alone,
    /// as before. The chat's own file tells the main agent as inference always did while no hook was seen: a recent write is
    /// its answer (or, while it does not wait, its turn going on), a quiet end its turn's end (as its Stop would), a tool
    /// call left open its prompt still waiting. Lines of an agent nobody waits for end nothing.
    /// </summary>
    private SessionSignal? ReleasedByLinesLocked(TranscriptUpdate u, SessionSnapshot s, Agents agents)
    {
        var writer = Agents.Key(u.AgentId);
        var said = u.AgentId is null ? (s.HookSeen ? null : u.InferredSignal) : null;
        if (!agents.Waiting.TryGetValue(writer, out var wait))
        {
            if (writer == Agents.Main && said == SessionSignal.ToolUse && u.LastReplyAt is not null)
            {
                agents.TurnEnded = false; // the main agent steps again, as its own step on the hook route says (#390)
            }

            return null;
        }

        if (u.AgentId is not null)
        {
            // A reply that leaves a call open may be the agent asking again, or a step it still runs: its next hook tells.
            said = wait.Restored && u.LastReplyAt is { } replied && replied > wait.Since && u.AgentCallOpen == false ? SessionSignal.ToolUse : null;
        }

        if (said is not (SessionSignal.ToolUse or SessionSignal.Stop))
        {
            return null;
        }

        agents.Waiting.Remove(writer);
        if (said == SessionSignal.Stop)
        {
            agents.TurnEnded = true; // the main turn is over, as its Stop says while a background agent's prompt waits
        }

        if (agents.Waiting.Count > 0)
        {
            return null;
        }

        agents.WaitingSteps.Clear();
        var released = Released(agents, s);
        if (agents.Idle)
        {
            _agents.Remove(u.SessionId);
        }

        return released;
    }

    /// <summary>Nobody waits for the user in the chat any more, though no agent's step said so (Esc, a sweep, its process's end).</summary>
    private void ForgetWaitingLocked(string sessionId)
    {
        if (!_agents.TryGetValue(sessionId, out var agents))
        {
            return;
        }

        agents.Waiting.Clear();
        agents.WaitingSteps.Clear();
        agents.TurnEnded = false;
        if (agents.Idle)
        {
            _agents.Remove(sessionId);
        }
    }

    /// <summary>
    /// Nobody waits any more: the parent's turn goes on, or is over when it ended while the prompt was open. Unless its last
    /// job ended since (#390): the turn that reacts may still come, and the chat works on until the wait for it runs out.
    /// </summary>
    private static SessionSignal Released(Agents agents, SessionSnapshot s)
    {
        var ended = agents.TurnEnded;
        agents.TurnEnded = false;
        return ended && s.JobsEndedAt is null ? SessionSignal.Stop : SessionSignal.ToolUse;
    }

    /// <summary>Whether the event starts a step of the main agent: a step's result may land after the turn's Stop (#381).</summary>
    private static bool MainStepBegins(HookEvent e) => e is { EventName: "PreToolUse", AgentId: null };

    /// <summary>When an agent began to wait, and whether that wait came back from storage (#401): only such a wait is ended by the agent's lines.</summary>
    private readonly record struct WaitStart(DateTimeOffset Since, bool Restored);

    /// <summary>
    /// What a chat's agents are up to, while it has hooks in this run: the tool uses whose PreToolUse has no PostToolUse yet,
    /// the agents whose prompt waits for the user and since when, and whether the main turn ended meanwhile. The last two are
    /// stored with the chat while it waits (<see cref="SessionSnapshot.WaitingAgents"/>, #401) and come back on a restore.
    /// </summary>
    private sealed class Agents
    {
        /// <summary>The main agent's key; sub-agents are keyed by their agent_id.</summary>
        public const string Main = "";

        public List<(string Agent, string? ToolUseId)> Open { get; } = [];

        /// <summary>The agents whose prompt waits for the user, each with when it began to wait and whether a restore brought it back.</summary>
        public Dictionary<string, WaitStart> Waiting { get; } = new(StringComparer.Ordinal);

        /// <summary>The tool uses whose prompt waits, where the prompt named one: their own late PreToolUse is no progress.</summary>
        public HashSet<string> WaitingSteps { get; } = new(StringComparer.Ordinal);

        public bool TurnEnded { get; set; }

        public bool Idle => Open.Count == 0 && Waiting.Count == 0 && !TurnEnded;

        public static string Key(string? agentId) => agentId ?? Main;

        /// <summary>
        /// What <see cref="SessionSnapshot.WaitingAgents"/> stores of the waiting agents: one per line, ordered, the main one as
        /// <c>main</c>, each with when it began to wait in UTC ticks after a space.
        /// </summary>
        public static string Encode(IReadOnlyDictionary<string, WaitStart> waiting) => string.Join('\n',
            waiting.Select(w => $"{(w.Key == Main ? "main" : w.Key)} {w.Value.Since.UtcTicks.ToString(CultureInfo.InvariantCulture)}").Order(StringComparer.Ordinal));

        /// <summary>The waiting agents <see cref="Encode"/> stored; one stored with no time waits since <paramref name="since"/>.</summary>
        public static IReadOnlyList<(string Agent, DateTimeOffset Since)> Decode(string? stored, DateTimeOffset since) =>
            stored?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
            {
                var parts = line.Split(' ', 2);
                var at = parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    ? new DateTimeOffset(ticks, TimeSpan.Zero) : since;
                return (parts[0] == "main" ? Main : parts[0], at);
            }).ToArray() ?? [];
    }

    public void Apply(TranscriptUpdate u)
    {
        ArgumentNullException.ThrowIfNull(u);

        // Quiet is a prompt waiting, a long command or thought, or the turn's end: the chat's tab knows which (#456). Asked
        // outside the lock, as it reads files, and only while no hook told of the chat.
        var tab = u.InferredSignal is SessionSignal.Notification or SessionSignal.Stop && !u.Historical && Get(u.SessionId) is not { HookSeen: true }
            ? _tabs?.TabOf(u.SessionId)?.Status : null;
        // A job's end read with the lines of a turn that reacts to it must not end the chat while its tab is busy (#458).
        var tabNow = (u.JobsStarted.Count > 0 || u.JobsEnded.Count > 0) && !u.Historical ? _tabs?.TabOf(u.SessionId) : null;
        var tabBusy = u.JobsEnded.Count > 0 && (tab ?? tabNow?.Status) == ChatTabStatus.Busy;
        if (tab is { } status)
        {
            u = u with { InferredSignal = SignalOf(status) };
        }

        lock (_gate)
        {
            var previous = _sessions.GetValueOrDefault(u.SessionId);
            if (previous is null && u.Historical)
            {
                // Old transcripts feed telemetry only; they must not resurface as chat rows.
                return;
            }

            var s = previous ?? (NewSession(u.SessionId, u.LastActivityAt ?? u.ObservedAt) with { Inferred = true });
            if (tabNow is { Status: ChatTabStatus.Idle, Since: { } idleSince })
            {
                // Also for a chat whose hooks have not spoken since a restart: the lines read late start no job of a turn that ended.
                NoteTabIdleLocked(u.SessionId, idleSince);
            }

            var state = s.State;
            var stateSince = s.StateSince;
            var activityAt = u.LastActivityAt ?? u.ObservedAt;
            var answeredByLines = false;
            // Esc ends the turn without a Stop hook; the transcript's interrupt marker is the only evidence there is, and the
            // newest: Interrupted means the file ends with it, so the same lines infer nothing newer (their recent writes
            // would say Working). For a hook-backed chat an interrupt older than the current state belongs to an earlier
            // turn and must not undo a newer hook; without hooks the state came from this transcript or a sweep of it.
            if (u.Interrupted && state is SessionState.Working or SessionState.Waiting or SessionState.Starting && (!s.HookSeen || activityAt >= s.StateSince))
            {
                state = SessionState.Idle;
                stateSince = activityAt;
            }
            else if (!u.Interrupted && state == SessionState.Waiting && _agents.TryGetValue(u.SessionId, out var agents) && agents.Waiting.Count > 0)
            {
                // Whom the chat waits for is known (#401): only a waiting agent's own lines can tell its prompt was answered.
                if (ReleasedByLinesLocked(u, s, agents) is { } released && SessionStateMachine.TryNext(state, released, out var after))
                {
                    stateSince = after != state ? activityAt : stateSince;
                    state = after;
                    answeredByLines = tab is null; // told by the tab, the step may well run on
                }
            }
            else if (!u.Interrupted && !s.HookSeen && u.InferredSignal is { } signal && SessionStateMachine.TryNext(state, signal, out var next))
            {
                if (next != state)
                {
                    stateSince = activityAt; // every transcript write re-signals Working; only a real change restarts the timer
                }

                state = next;
            }

            var jobs = JobsAfterLocked(u, s);
            var turnOver = s.TurnOverAt;
            var jobsEndedAt = s.JobsEndedAt;

            // The turn is over, as Esc or the transcript's quiet tells it, but a job goes on.
            if (state == SessionState.Idle && jobs.Count > 0)
            {
                stateSince = s.State == SessionState.Working ? s.StateSince : activityAt;
                state = SessionState.Working;
                turnOver ??= activityAt;
            }
            else if (TurnOverOfLastJobEnd(jobs, s, state) is { } over)
            {
                // The last job ended. A stop since then was the turn that reacted to it, read late: the chat is done. Else that
                // turn may still come, and the sweep ends the wait if it does not; while a background agent's prompt holds the
                // chat Waiting (#390), it begins again once the prompt is answered.
                turnOver = null;
                var endedAt = u.JobsEnded.Max(j => j.At);
                if (endedAt <= over && state == SessionState.Working && !tabBusy)
                {
                    state = SessionState.Idle;
                    stateSince = activityAt;
                }
                else
                {
                    jobsEndedAt = endedAt;
                }
            }
            else if (state is SessionState.Idle or SessionState.Stale && ReactedToTabEndedJobLocked(u, s) is { } reaction)
            {
                // The chat reacts to the end of a command its tab ended (#458): it works until that turn's Stop, or its tab idles.
                state = SessionState.Working;
                stateSince = reaction;
            }

            // A request of the chat's own (a sub-agent's lines hold none) after the end is the turn that reacts to it: it ends
            // with its own stop, so the wait for it is over (#390).
            if (jobsEndedAt is { } settling && u.LastRequestAt is { } reacting && reacting > settling)
            {
                jobsEndedAt = null;
            }

            if (s.State == SessionState.Waiting && state != SessionState.Waiting)
            {
                ForgetWaitingLocked(u.SessionId); // Esc, or the transcript's quiet: nobody waits any more
            }

            var cwd = s.Cwd ?? u.Cwd;
            // Sub-agent transcripts carry usage for their own model and no Model; the parent's context bar keeps the parent's.
            var model = u.Model ?? s.Model;
            var lastEvent = u.LastActivityAt is { } activity && activity > s.LastEventAt ? activity : s.LastEventAt;
            // One not known before: lines read late, or a transcript read from its beginning again, tell old ones.
            var newRequest = u.LastRequestAt is { } request && (s.LastRequestAt is not { } known || request > known) ? request : (DateTimeOffset?)null;
            Commit(previous, s with
            {
                State = state,
                StateSince = stateSince,
                LastEventAt = lastEvent,
                Cwd = cwd,
                WorkspaceId = _claims.TryGetValue(s.SessionId, out var claimed) ? claimed : s.WorkspaceId ?? _resolver.Resolve(cwd, s.WindowFolders),
                TranscriptPath = s.TranscriptPath ?? u.TranscriptPath,
                Model = model,
                Title = s.TitleLocked ? s.Title : u.Title ?? s.Title,
                LatestContext = u.LatestContext ?? s.LatestContext,
                LastRequestAt = newRequest ?? s.LastRequestAt,
                // By the snapshot before, not KeepAliveGoesOn (#487): a ping's lines are read after its Stop, which with a job open is the
                // last to say that the turn was a ping's.
                LastUseRequestAt = s.KeepAliveTurn ? s.LastUseRequestAt : newRequest ?? s.LastUseRequestAt,
                // The step that asked has its result once the waiting agent replied after it: no sweep may take the quiet that
                // follows for that step still waiting (#401).
                AwaitingToolResult = !u.Interrupted && !answeredByLines && (u.PendingToolUse ?? s.AwaitingToolResult),
                OpenJobs = jobs,
                TurnOverAt = turnOver,
                JobsEndedAt = WaitAfter(s.State, state, jobs, jobsEndedAt, activityAt),
                RestoredWorking = s.RestoredWorking && u.PendingToolUse != false,
                KeepAliveTurn = KeepAliveGoesOn(s),
            });
        }
    }

    /// <summary>
    /// Whether the chat's keep-alive turn (#386) is still what the next change is about: until the user's next prompt, so the
    /// Yard shows the chat as idle since the user left it; but not once the turn is over with a background job open, whose
    /// end is the user's own news again.
    /// </summary>
    private static bool KeepAliveGoesOn(SessionSnapshot s) => s.KeepAliveTurn && s.TurnOverAt is null;

    /// <summary>
    /// The chat's open jobs once these lines are applied. A start counts only for a chat whose end or process can clear it, in
    /// lines that are not old, and from since the chat began: a copy <c>claude --resume</c> made keeps its old time.
    /// </summary>
    private IReadOnlyList<string> JobsAfterLocked(TranscriptUpdate u, SessionSnapshot s)
    {
        var jobs = s.OpenJobs;
        if (!u.Historical && (s.HookSeen || s.ClaudePid is not null))
        {
            foreach (var started in u.JobsStarted.Where(j => j.At >= s.StartedAt))
            {
                jobs = WithJobLocked(jobs, s.SessionId, started.Id, started.At);
            }
        }

        foreach (var ended in u.JobsEnded)
        {
            jobs = WithoutJobLocked(jobs, s.SessionId, ended.Id);
        }

        return jobs;
    }

    /// <summary>
    /// Errored, when the chat's claude is still <paramref name="pid"/> as of the event the probe was made for
    /// (<paramref name="seenAt"/>, its <see cref="SessionSnapshot.LastEventAt"/> then). A chat that moved on while it
    /// was probed is left alone: a "claude --resume" that got the same PID back was never probed. Returns whether it applied.
    /// A chat that stays without its process only rests (<see cref="IChatTabs.Keeps"/>): that it was cut off, who runs it says (<see cref="CutOff"/>).
    /// </summary>
    public bool MarkProcessGone(string sessionId, int pid, DateTimeOffset seenAt)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var s) && s.ClaudePid == pid && s.LastEventAt == seenAt)
            {
                if (_tabs?.Keeps(sessionId) == true)
                {
                    RestLocked(s);
                }
                else
                {
                    SignalLocked(sessionId, SessionSignal.ProcessGone);
                }

                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// The chat's Claude Code does not run, and the chat goes on (#530): one at work is idle, one that ended elsewhere, before the app took it over, is open
    /// again. One that was cut off stays so until its next turn.
    /// </summary>
    public void Rest(string sessionId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var s))
            {
                RestLocked(s);
            }
        }
    }

    /// <summary>The user closed a chat that runs in CodeSwitchX (#530): one at rest has no process whose end would say so.</summary>
    public void End(string sessionId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var s) && s.State != SessionState.Ended)
            {
                SignalLocked(sessionId, SessionSignal.SessionEnd);
            }
        }
    }

    /// <summary>The Claude Code of a chat that runs in CodeSwitchX ended by itself (#530): Errored, with <paramref name="why"/> as what it says last.</summary>
    public void CutOff(string sessionId, string why)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var s))
            {
                Commit(s, s with { ClaudePid = null, LastNotification = why });
                SignalLocked(sessionId, SessionSignal.ProcessGone);
            }
        }
    }

    private static SessionState AtRest(SessionState state) =>
        state is SessionState.Working or SessionState.Waiting or SessionState.Starting or SessionState.Ended ? SessionState.Idle : state;

    private void RestLocked(SessionSnapshot s)
    {
        ForgetWaitingLocked(s.SessionId);
        var state = AtRest(s.State);
        Commit(s, s with
        {
            State = state,
            StateSince = state == s.State ? s.StateSince : _time.GetUtcNow(),
            ClaudePid = null,
            AwaitingToolResult = false,
            OpenJobs = [],
            TurnOverAt = null,
            JobsEndedAt = null,
        });
    }

    public void Rename(string sessionId, string title)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var previous))
            {
                Commit(previous, previous with { Title = title, TitleLocked = true });
            }
        }
    }

    /// <summary>
    /// Timer-driven decay. Idle chats go Stale after <see cref="SessionEngineOptions.StaleAfter"/>. Without hook evidence
    /// "Working" only means "the transcript was written recently", so a quiet inferred Working chat becomes Waiting when
    /// its last assistant message left a tool call unanswered (the spec's permission-prompt case) and Idle otherwise.
    /// Waiting never decays on the idle timer; an inferred Waiting chat with no known claude process gives up after the
    /// stale window, while one with a PID is left to the liveness monitor. Where the chat is open in a VS Code tab, what
    /// Claude Code says of the tab goes before all these guesses (#456): a long command is as quiet as a permission prompt.
    /// And whether a turn or a background agent runs, for every chat, though its hooks speak (#458).
    /// </summary>
    public void SweepStale()
    {
        var tabs = AskTabs();
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            foreach (var s in _sessions.Values.ToArray())
            {
                var quiet = now - s.LastEventAt;
                // Before the guesses below. Asked again whether the tab decides: a hook may have spoken since the tabs were read.
                var tab = tabs.GetValueOrDefault(s.SessionId);
                if (tab is { Status: ChatTabStatus.Idle, Since: { } idleSince })
                {
                    NoteTabIdleLocked(s.SessionId, idleSince);
                }

                SessionSignal? byTab = null;
                var told = tab is not null && TabTells(s, tab, now, out byTab);
                SessionSignal? signal = told ? byTab : s.State switch
                {
                    SessionState.Idle when quiet >= _options.StaleAfter => SessionSignal.StaleTimeout,
                    // Only an unknown hook event leaves a session in Starting; nothing else would ever move it.
                    SessionState.Starting when quiet >= _options.InferredIdleAfter => SessionSignal.Stop,
                    // From the end itself (#390): a background agent's steps, which keep the wait, must not put it off either.
                    SessionState.Working when s.JobsEndedAt is { } ended && now - ended >= JobEndSettle => SessionSignal.Stop,
                    SessionState.Working when !s.HookSeen && !s.RestoredWorking && s.OpenJobs.Count == 0 && quiet >= _options.InferredIdleAfter =>
                        s.AwaitingToolResult ? SessionSignal.Notification : SessionSignal.Stop,
                    SessionState.Waiting when !s.HookSeen && s.ClaudePid is null && quiet >= _options.StaleAfter => SessionSignal.Stop,
                    _ => null,
                };

                if (signal is { } decay)
                {
                    // An idle tab with a job open runs a background command only, which is no work of the chat's (#458).
                    SignalLocked(s.SessionId, decay, decay == SessionSignal.StaleTimeout ? StaleSince(s) : null,
                        endsJobs: told && tab!.Status == ChatTabStatus.Idle ? tab.Since ?? now : null);
                    // A turn the tab just ended was no quiet chat: an Esc after a long step must not leave it Stale, which no line moves.
                    if (!told && _sessions[s.SessionId].State == SessionState.Idle && quiet >= _options.StaleAfter)
                    {
                        SignalLocked(s.SessionId, SessionSignal.StaleTimeout, StaleSince(s));
                    }
                }
            }
        }
    }

    /// <summary>
    /// What Claude Code says of the tabs of the chats it may decide for (<see cref="TabDecides"/>, <see cref="TurnStates"/>).
    /// Reads files, so outside <see cref="_gate"/>.
    /// </summary>
    private Dictionary<string, ChatTab> AskTabs()
    {
        var known = new Dictionary<string, ChatTab>(StringComparer.Ordinal);
        if (_tabs is null)
        {
            return known;
        }

        var now = _time.GetUtcNow();
        foreach (var s in Snapshots.Where(s => TabDecides(s, now) || TurnStates(s.State)))
        {
            if (_tabs.TabOf(s.SessionId) is { } tab)
            {
                known[s.SessionId] = tab;
            }
        }

        return known;
    }

    /// <summary>
    /// The states in which the tab's word on the turn is asked (#458): a Working chat it may end, and an idle one whose idle
    /// word ends the jobs started before it. A Waiting is the hooks' to end.
    /// </summary>
    private static bool TurnStates(SessionState state) => state is SessionState.Working or SessionState.Idle or SessionState.Stale;

    /// <summary>
    /// Whether the chat's tab decides its state at this sweep, and the signal that takes it there (null: it stays). A chat no hook told of goes by the tab as #456 has it. For any other chat the tab tells whether a
    /// turn or a background agent runs (#458), which Claude Code knows and the hooks only hint at: a background command
    /// (a server) keeps no chat working, and a busy tab no chat finished. A busy tab keeps a working chat so at once; the
    /// other words count once they are newer than the chat's last hook or line, or those have been quiet a while: the Stop
    /// hook comes a moment before the record says idle, and a prompt a moment before it says busy.
    /// </summary>
    private bool TabTells(SessionSnapshot s, ChatTab tab, DateTimeOffset now, out SessionSignal? signal)
    {
        signal = null;
        if (TabDecides(s, now))
        {
            var said = SignalOf(tab.Status);
            signal = SessionStateMachine.Next(s.State, said) != s.State ? said : null;
            return true;
        }

        if (tab.Status == ChatTabStatus.Waiting || !TurnStates(s.State))
        {
            return false;
        }

        if (s.State == SessionState.Working && tab.Status == ChatTabStatus.Busy)
        {
            return true; // no guess below may end it: a sub-agent's steps keep the hooks from going quiet
        }

        // A busy tab wakes no chat its hooks or a sweep ended: Claude Code is busy without a turn of the user's too (it compacts
        // an idle chat), and while other Stop hooks run. The guesses that end a turn early ask the tab themselves.
        if (s.State != SessionState.Working || tab.Status != ChatTabStatus.Idle)
        {
            return false;
        }

        if (tab.Since is { } written && now - written < TabIdleHeld)
        {
            return false; // a moment's idle between an agent's end and the turn that reacts to it
        }

        var newer = tab.Since is { } since && since > s.LastEventAt;
        if (!newer && now - s.LastEventAt < _options.InferredIdleAfter)
        {
            return false;
        }

        signal = SessionSignal.Stop;
        return true;
    }

    /// <summary>Whether the chat's tab says a turn or a background agent runs (#458). Reads files, so outside <see cref="_gate"/>.</summary>
    private bool TabBusy(string sessionId) => _tabs?.TabOf(sessionId)?.Status == ChatTabStatus.Busy;

    /// <summary>
    /// Whether the chat's tab tells its state (#456): no hook spoke in this run, and it waits, or it works with no job open and
    /// is quiet or done waiting for the turn that reacts to its last job. Whether a step is open does not matter: of steps
    /// side by side, the first result clears that. Never once a hook spoke: a question Raven holds keeps the chat Waiting
    /// while its tab shows none and is busy.
    /// </summary>
    private bool TabDecides(SessionSnapshot s, DateTimeOffset now) =>
        !s.HookSeen && (s.State == SessionState.Waiting
            || (s.State == SessionState.Working && s.OpenJobs.Count == 0
                && (now - s.LastEventAt >= _options.InferredIdleAfter || (s.JobsEndedAt is { } ended && now - ended >= JobEndSettle))));

    private static SessionSignal SignalOf(ChatTabStatus status) => status switch
    {
        ChatTabStatus.Waiting => SessionSignal.Notification,
        ChatTabStatus.Busy => SessionSignal.ToolUse,
        _ => SessionSignal.Stop,
    };

    public void ReResolveWorkspaces()
    {
        SessionSnapshot[] sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToArray();
        }

        var lookups = new Dictionary<string, WindowLookup>(StringComparer.Ordinal);
        foreach (var s in sessions)
        {
            if (LookUp(s.SessionId, s.ClaudePid, chain: null, seenAt: s.LastEventAt) is { } lookup)
            {
                lookups[s.SessionId] = lookup;
            }
        }

        lock (_gate)
        {
            foreach (var s in _sessions.Values.ToArray())
            {
                var window = WindowOfLocked(s, s.ClaudePid, lookups.GetValueOrDefault(s.SessionId));
                var windowChanged = !SameFolders(window, s.WindowFolders);
                var resolved = _claims.TryGetValue(s.SessionId, out var claimed) ? claimed : _resolver.Resolve(s.Cwd, window);
                if (resolved != s.WorkspaceId || windowChanged)
                {
                    Commit(s, s with { WorkspaceId = resolved, WindowFolders = windowChanged ? window : s.WindowFolders });
                }
            }
        }
    }

    public void Dispose()
    {
        _sweepTimer?.Dispose();
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    private bool ProcessStillRuns(int pid, DateTimeOffset seenAt)
    {
        if (_probe is null)
        {
            return true;
        }

        try
        {
            return _probe.IsAlive(pid, seenAt);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Cannot query process {Pid} during restore; keeping it", pid);
            return true;
        }
    }

    /// <summary>
    /// When a chat quiet for the whole stale window became Stale: the end of that window, not the sweep or restore that
    /// noticed. The tile keeps a Stale row 30 min from here, so yesterday's chats must not date from this morning's start.
    /// </summary>
    private DateTimeOffset StaleSince(SessionSnapshot s) => s.LastEventAt + _options.StaleAfter;

    /// <param name="since">When the new state began, where the caller knows better than now (a chat found stale).</param>
    /// <param name="endsJobs">
    /// When the chat's tab said idle, where its open jobs end with its turn: they are background commands (#458). Else a turn
    /// that ends with a job open leaves the chat working until the job ends.
    /// </param>
    private void SignalLocked(string sessionId, SessionSignal signal, DateTimeOffset? since = null, DateTimeOffset? endsJobs = null)
    {
        if (!_sessions.TryGetValue(sessionId, out var previous) || !SessionStateMachine.TryNext(previous.State, signal, out var next))
        {
            return;
        }

        var over = next is SessionState.Ended or SessionState.Errored;
        if ((previous.State == SessionState.Waiting && next != SessionState.Waiting) || next is SessionState.Ended or SessionState.Errored)
        {
            // A sweep decided the Waiting is over, or the chat is (#401): nobody waits. A Working chat keeps a background
            // agent's prompt that is still open, as the hook route does.
            ForgetWaitingLocked(sessionId);
        }

        if (over)
        {
            _endedJobs.Remove(sessionId);
            _tabEnded.Remove(sessionId);
            _tabEndedJobs.Remove(sessionId);
            _mainTurns.Remove(sessionId); // a chat whose process went gets no SessionEnd to clear it
        }

        var now = _time.GetUtcNow();
        var turnOver = over ? null : previous.TurnOverAt;
        var jobs = over && previous.OpenJobs.Count > 0 ? [] : previous.OpenJobs;
        var jobsEndedAt = over ? null : WaitAfter(previous.State, next, previous.OpenJobs, previous.JobsEndedAt, now);
        if (next == SessionState.Idle && endsJobs is { } idleAt)
        {
            jobs = EndJobsLocked(previous, idleAt);
            turnOver = null;
            jobsEndedAt = null;
        }
        else if (next == SessionState.Idle && previous.OpenJobs.Count > 0)
        {
            // The turn is over, as the chat's tab tells it (#456), but a job goes on.
            next = SessionState.Working;
            turnOver ??= now;
        }

        Commit(previous, previous with
        {
            State = next,
            StateSince = since ?? now,
            // The tab's idle word is the chat's own (#458): the quiet that makes it Stale counts from there.
            LastEventAt = endsJobs is { } said && next == SessionState.Idle && said > previous.LastEventAt && said <= now ? said : previous.LastEventAt,
            OpenJobs = jobs,
            TurnOverAt = turnOver,
            JobsEndedAt = jobsEndedAt,
            KeepAliveTurn = KeepAliveGoesOn(previous),
        });
    }

    /// <summary>
    /// <see cref="SessionSnapshot.LastUseAt"/> once <paramref name="signal"/> of the chat <paramref name="s"/> is applied at
    /// <paramref name="at"/>, leaving it in <paramref name="state"/>. Use is a prompt, a tool use, or an ask that has the
    /// chat wait for the user; not its start or end (its window opened, reloaded or closed), a turn's end, or the idle
    /// notice a minute after it. Only the chat's own hook events tell it, never which window or tab the user has open, nor
    /// its transcript: that is written without hooks too, when Raven compacts or names the chat headless with hooks off. An
    /// earlier time than the one known changes nothing.
    /// </summary>
    private static DateTimeOffset? UsedAt(SessionSnapshot s, SessionSignal? signal, SessionState state, DateTimeOffset at)
    {
        var use = signal is SessionSignal.PromptSubmit or SessionSignal.ToolUse
            || (signal == SessionSignal.Notification && state == SessionState.Waiting);
        return use && (s.LastUseAt is not { } known || at > known) ? at : s.LastUseAt;
    }

    /// <summary>Stores and publishes a changed snapshot. Must be called under <see cref="_gate"/> so versions and publish order agree.</summary>
    private void Commit(SessionSnapshot? previous, SessionSnapshot candidate)
    {
        // Whom the chat waits for is what its agents are up to (#401): taken here, so no change of state or agents misses it.
        var (waitingAgents, waitingTurnEnded) = WaitingLocked(candidate.SessionId, candidate.State);
        candidate = candidate with { WaitingAgents = waitingAgents, WaitingTurnEnded = waitingTurnEnded };
        if (previous is not null && candidate == previous)
        {
            return;
        }

        var current = candidate with { Version = ++_version };
        _sessions[current.SessionId] = current;
        _bus.Publish(new SessionChanged(previous, current));
    }

    /// <summary>What a lookup of claude <paramref name="Pid"/>'s VS Code window found: its folders, or null for none.</summary>
    private sealed record WindowLookup(int Pid, IReadOnlyList<string>? Folders);

    /// <summary>
    /// Looks up the VS Code window of the chat's claude, once per claude process: two workspaces can share a folder, and
    /// only the window tells which one the chat belongs to. Called outside <see cref="_gate"/>, which it never takes: the
    /// lookup reads the lock folder and the system's tables, and the UI reads snapshots under that lock. Null when there is
    /// nothing to look up (no process, a claimed chat, a process already looked up, a stored PID whose claude is gone) or
    /// the lookup cannot tell yet; that one is tried again with the next event, up to <see cref="MaxWindowTries"/> times,
    /// after which the chat keeps the window it had.
    /// </summary>
    /// <param name="chain">The event's processes, from the hook up: the ones above the claude spare reading every process.</param>
    /// <param name="seenAt">For a PID taken from the chat rather than an event: its last event, to tell a reused PID.</param>
    private WindowLookup? LookUp(string sessionId, int? claudePid, IReadOnlyList<ProcessRef>? chain, DateTimeOffset? seenAt)
    {
        if (_windows is null || claudePid is not { } pid || _claims.ContainsKey(sessionId)
            || (_windowLookups.TryGetValue(sessionId, out var looked) && looked == pid)
            || (seenAt is { } at && !ProcessStillRuns(pid, at)))
        {
            return null;
        }

        if (_windows.TryFoldersOf(pid, Above(chain, pid), out var folders))
        {
            return new WindowLookup(pid, folders);
        }

        var misses = _windowMisses.AddOrUpdate(sessionId, (pid, 1), (_, m) => m.Pid == pid ? (pid, m.Tries + 1) : (pid, 1));
        return misses.Tries >= MaxWindowTries ? new WindowLookup(pid, Folders: null) : null;
    }

    /// <summary>
    /// The window folders the chat has once <paramref name="lookup"/> is taken in: a lookup of its claude records the
    /// process as looked up, and a window it found replaces the one the chat had. The chat keeps what it had without a
    /// lookup, after one of another process (its claude changed meanwhile), once claimed, and when the lookup found no
    /// window (a resume in a terminal, a reused PID).
    /// </summary>
    private IReadOnlyList<string>? WindowOfLocked(SessionSnapshot s, int? claudePid, WindowLookup? lookup)
    {
        if (lookup is null || lookup.Pid != claudePid || _claims.ContainsKey(s.SessionId))
        {
            return s.WindowFolders;
        }

        _windowLookups[s.SessionId] = lookup.Pid;
        return lookup.Folders ?? s.WindowFolders;
    }

    /// <summary>The processes above <paramref name="pid"/> in a hook's chain; null when it is not in the chain or tops it.</summary>
    private static IReadOnlyList<int>? Above(IReadOnlyList<ProcessRef>? chain, int pid)
    {
        if (chain is null)
        {
            return null;
        }

        for (var i = 0; i < chain.Count - 1; i++)
        {
            if (chain[i].Pid == pid)
            {
                return chain.Skip(i + 1).Select(p => p.Pid).ToList();
            }
        }

        return null;
    }

    private static bool SameFolders(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b, StringComparer.Ordinal);

    private static SessionSnapshot NewSession(string sessionId, DateTimeOffset at) => new()
    {
        SessionId = sessionId,
        State = SessionState.Starting,
        StartedAt = at,
        LastEventAt = at,
        StateSince = at,
    };

    private static int? PickClaudePid(IReadOnlyList<ProcessRef> chain)
    {
        if (chain.Count == 0)
        {
            return null;
        }

        foreach (var p in chain)
        {
            if (ClaudeNames.Contains(BaseName(p.Name)))
            {
                return p.Pid;
            }
        }

        foreach (var p in chain)
        {
            if (!ShellNames.Contains(BaseName(p.Name)))
            {
                return p.Pid;
            }
        }

        return null;
    }

    private static string BaseName(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
}
