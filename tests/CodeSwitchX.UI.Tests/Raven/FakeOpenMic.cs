using LittleGod.Speech.Listening;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>Keeps runs as the real listener does: a start ends the run before it, a stop of an old run does nothing.</summary>
internal sealed class FakeOpenMic : IOpenMicListener
{
    private readonly object _gate = new();
    private readonly List<string> _started = [];
    private OpenMicRun? _run;
    private OpenMicRun? _opening;

    public bool ModelsPresent { get; set; } = true;

    public Exception? DownloadFails { get; set; }

    public Exception? StartFails { get; set; }

    /// <summary>When set, Start waits for it before it opens: a start still in flight.</summary>
    public TaskCompletionSource? StartGate { get; set; }

    /// <summary>When set, the download waits for it: a download still running.</summary>
    public TaskCompletionSource? DownloadGate { get; set; }

    public int Downloads { get; private set; }

    /// <summary>The device it listens on now; null while stopped.</summary>
    public string? Listening
    {
        get
        {
            lock (_gate)
            {
                return _run?.DeviceId;
            }
        }
    }

    /// <summary>A start is under way: it has begun and not returned.</summary>
    public bool Opening => Volatile.Read(ref _opening) is not null;

    /// <summary>The devices started on, in order: a copy, as the starts run on the pool, off the panel thread.</summary>
    public List<string> Started
    {
        get
        {
            lock (_gate)
            {
                return [.. _started];
            }
        }
    }

    public bool IgnoreSpeech { get; set; }

    public event EventHandler<OpenMicRun>? SpeechStarted;

    public event EventHandler<OpenMicTurn>? TurnEnded;

    public event EventHandler<HeardAudio>? Heard;

    public event EventHandler<OpenMicRun>? Failed;

    public async Task DownloadModelsAsync(IProgress<double>? progress, CancellationToken ct)
    {
        Downloads++;
        if (DownloadGate is { } gate)
        {
            await gate.Task;
        }

        if (DownloadFails is { } error)
        {
            throw error;
        }

        ModelsPresent = true;
        progress?.Report(1);
    }

    /// <summary>Back at once, the start on the pool, as the real listener's since 0.12: a test's gate holds it there.</summary>
    public Task<OpenMicRun> StartAsync(string deviceId, CancellationToken ct = default) => Task.Run(() => Start(deviceId), ct);

    public Task StopAsync(OpenMicRun run)
    {
        Stop(run);
        return Task.CompletedTask;
    }

    public OpenMicRun Start(string deviceId)
    {
        var run = new OpenMicRun(deviceId);
        Volatile.Write(ref _opening, run);
        StartGate?.Task.Wait();
        if (StartFails is { } error)
        {
            Volatile.Write(ref _opening, null);
            throw error; // after the gate: a start can fail once the user has moved on
        }

        lock (_gate)
        {
            _run = run.Failure is null ? run : null; // one that died while it opened has stopped itself
            _started.Add(deviceId);
        }

        Volatile.Write(ref _opening, null);
        return run;
    }

    public void Stop(OpenMicRun run)
    {
        lock (_gate)
        {
            if (run == _run)
            {
                _run = null;
            }
        }
    }

    /// <summary>The open run; null while stopped.</summary>
    public OpenMicRun? Run
    {
        get
        {
            lock (_gate)
            {
                return _run;
            }
        }
    }

    /// <summary>Speech in the open run, or in <paramref name="run"/>: an old one, raising late.</summary>
    public void Speak(OpenMicRun? run = null) => SpeechStarted?.Invoke(this, run ?? Run!);

    public void EndTurn(OpenMicRun? run = null, double seconds = 2) =>
        TurnEnded?.Invoke(this, new OpenMicTurn(run ?? Run!, new float[(int)(seconds * 16_000)]));

    /// <summary>A word on its own: the listener ends it as a short turn, with no <see cref="Speak"/> before it.</summary>
    public void SayShort(OpenMicRun? run = null) =>
        TurnEnded?.Invoke(this, new OpenMicTurn(run ?? Run!, new float[(int)(1.1 * 16_000)], Short: true));

    /// <summary>A batch of 50 ms at this level, as the listener raises them; <paramref name="quietest"/> is its quietest
    /// block (the whole batch at <paramref name="rms"/> unless given).</summary>
    public void Hear(float rms, float? quietest = null) =>
        Heard?.Invoke(this, new HeardAudio(rms, quietest ?? rms, TimeSpan.FromMilliseconds(50)));

    /// <summary>The detector failed mid-turn: the listener ends the turn with an empty clip.</summary>
    public void LoseTurn() => TurnEnded?.Invoke(this, new OpenMicTurn(Run!, []));

    /// <summary>The microphone of <paramref name="run"/>, else of the run being opened, else of the open one, dies; the
    /// listener stops that run itself.</summary>
    public void Fail(OpenMicRun? run = null)
    {
        run ??= Volatile.Read(ref _opening) ?? Run!;
        run.Fail(new MicrophoneException(MicrophoneFailureKind.Missing, "gone", new Exception("gone")));
        Failed?.Invoke(this, run);
        Stop(run);
    }
}
