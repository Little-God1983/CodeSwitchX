using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CodeSwitchX.UI.Infrastructure;

/// <summary>Whether Windows is locked (#538).</summary>
public interface IPcLock
{
    /// <summary>Now. False when Windows does not say.</summary>
    bool IsLocked { get; }

    /// <summary>It was locked (true) or unlocked. Raised on any thread.</summary>
    event Action<bool>? Changed;
}

/// <summary>Windows tells of its own lock screen, and of a session that is taken over by remote desktop or by another user.</summary>
public sealed class PcLock : IPcLock, IDisposable
{
    public PcLock() => SystemEvents.SessionSwitch += OnSwitch;

    public event Action<bool>? Changed;

    public bool IsLocked => Session() is { Flags: Locked };

    /// <summary>This process's session: its id, and whether it is locked. Null when Windows does not say.</summary>
    internal static (int Id, int Flags)? Session()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, SessionInfoEx, out var info, out var bytes))
        {
            return null;
        }

        try
        {
            // WTSINFOEXW: the level (1), and from byte 8 on the id, the state and the flags.
            return bytes >= 20 && Marshal.ReadInt32(info) == 1 ? (Marshal.ReadInt32(info, 8), Marshal.ReadInt32(info, 16)) : null;
        }
        finally
        {
            WTSFreeMemory(info);
        }
    }

    /// <summary>WTS_CURRENT_SESSION, WTSSessionInfoEx and the two WTS_SESSIONSTATE values.</summary>
    private const int CurrentSession = -1, SessionInfoEx = 25;

    internal const int Locked = 0, Unlocked = 1;

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr memory);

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
