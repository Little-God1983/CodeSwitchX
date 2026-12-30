using Microsoft.Win32;

namespace CodeSwitchX.UI.Infrastructure;

/// <summary>Whether Windows is locked (#538).</summary>
public interface IPcLock
{
    /// <summary>It was locked (true) or unlocked. Raised on any thread.</summary>
    event Action<bool>? Changed;
}

/// <summary>Windows tells of its own lock screen, and of a session that is taken over by remote desktop or by another user.</summary>
public sealed class PcLock : IPcLock, IDisposable
{
    public PcLock() => SystemEvents.SessionSwitch += OnSwitch;

    public event Action<bool>? Changed;

    private void OnSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect)
        {
            Changed?.Invoke(true);
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect)
        {
            Changed?.Invoke(false);
        }
    }

    public void Dispose() => SystemEvents.SessionSwitch -= OnSwitch;
}
