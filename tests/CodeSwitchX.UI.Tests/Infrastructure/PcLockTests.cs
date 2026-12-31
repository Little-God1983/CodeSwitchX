using System.Diagnostics;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Tests.Infrastructure;

public sealed class PcLockTests
{
    /// <summary>The session's id proves that the places read in Windows' answer are the right ones (#538).</summary>
    [Fact]
    public void Windows_says_of_this_session_whether_it_is_locked()
    {
        var session = PcLock.Session().ShouldNotBeNull();

        using var self = Process.GetCurrentProcess();
        session.Id.ShouldBe(self.SessionId);
        session.Flags.ShouldBeOneOf(PcLock.Locked, PcLock.Unlocked);
    }
}
