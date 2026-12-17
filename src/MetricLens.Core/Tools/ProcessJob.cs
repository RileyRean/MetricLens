using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MetricLens.Tools
{
    // A Windows job object that ends every process in it when it is closed (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE): also when
    // the program that made it ends or crashes. The outside tools MetricLens starts (PresentMon from the collector, the
    // stress test from the viewer) go into one, so none of them outlives MetricLens. Children they start are in it too.
    public sealed class ProcessJob : IDisposable
    {
        IntPtr _job;

        ProcessJob(IntPtr job) { _job = job; }

        // Null when Windows refused (not on Windows, or the job could not be made): the caller still ends the tree itself.
        public static ProcessJob Create()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return null;
                var info = new ExtendedLimit();
                info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                int size = Marshal.SizeOf(typeof(ExtendedLimit));
                IntPtr p = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, p, false);
                    if (!SetInformationJobObject(job, 9, p, (uint)size)) { CloseHandle(job); return null; }
                }
                finally { Marshal.FreeHGlobal(p); }
                return new ProcessJob(job);
            }
            catch { return null; }
        }

        public bool Add(Process p)
        {
            if (_job == IntPtr.Zero || p == null) return false;
            if (AssignProcessToJobObject(_job, p.Handle)) return true;
            Log.Warn("Process not put in a job object (Windows error " + Marshal.GetLastWin32Error() + ").");
            return false;
        }

        // Ends everything still in the job.
        public void Dispose()
        {
            if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimit
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimit
        {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
    }
}
