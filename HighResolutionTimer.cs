using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed partial class Mapper
{
    sealed class HighResolutionTimer : WaitHandle
    {
        HighResolutionTimer(SafeWaitHandle handle) { SafeWaitHandle = handle; }

        public static HighResolutionTimer TryCreate()
        {
            const uint highResolution = 2, waitAndModify = 0x00100002;
            var handle = CreateWaitableTimerEx(IntPtr.Zero, null, highResolution, waitAndModify);
            if (!handle.IsInvalid) return new HighResolutionTimer(handle);
            handle.Dispose();
            return null;
        }

        public bool Arm(long delay100ns)
        {
            long due = -Math.Max(1, delay100ns);
            return SetWaitableTimer(SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode)]
        static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string name, uint flags, uint access);
        [DllImport("kernel32.dll")]
        static extern bool SetWaitableTimer(SafeWaitHandle handle, ref long due, int period, IntPtr callback, IntPtr data, bool resume);
    }
}
