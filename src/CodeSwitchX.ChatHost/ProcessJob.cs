using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.System.JobObjects;

namespace CodeSwitchX.ChatHost;

/// <summary>Ties processes, and those they start, to this one: Windows ends them when the job's last handle goes, however this process ended.</summary>
internal sealed class ProcessJob : IDisposable
{
    private readonly SafeFileHandle _job;

    public unsafe ProcessJob()
    {
        _job = PInvoke.CreateJobObject(null, null);
        if (_job.IsInvalid)
        {
            throw new Win32Exception();
        }

        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!PInvoke.SetInformationJobObject(_job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, MemoryMarshal.AsBytes(new ReadOnlySpan<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(in limits))))
        {
            throw new Win32Exception();
        }
    }

    public void Add(Process process)
    {
        if (!PInvoke.AssignProcessToJobObject(_job, process.SafeHandle) && !process.HasExited)
        {
            throw new Win32Exception();
        }
    }

    public void Dispose() => _job.Dispose();
}
