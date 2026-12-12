using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PearUI.Native;

/// <summary>Programs that must not outlive PearUI, however it ends: Windows stops them when the last handle to the job object closes, which is when PearUI is gone.</summary>
internal static class ChildProcesses
{
    private static readonly Lazy<IntPtr> Job = new(Create);

    public static void EndWithUs(Process p)
    {
        try { if (Job.Value != IntPtr.Zero) AssignProcessToJobObject(Job.Value, p.Handle); } catch { }   // it may be over already
    }

    private static IntPtr Create()
    {
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        var limits = new ExtendedLimits { LimitFlags = 0x2000 /*JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE*/ };
        if (job != IntPtr.Zero) SetInformationJobObject(job, 9 /*JobObjectExtendedLimitInformation*/, ref limits, Marshal.SizeOf<ExtendedLimits>());
        return job;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION, flattened.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr security, string name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
