using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaJobExit : IDisposable
{
    private const uint ActiveProcessZero = 4;
    private const uint StopObserver = uint.MaxValue;
    private readonly SafeFileHandle port;
    internal Task Completed { get; }

    internal MaaJobExit(SafeFileHandle job, Func<uint> activeCount)
    {
        port = CreateIoCompletionPort(-1, 0, 0, 1);
        var association = new Association { Key = 1, Port = port.DangerousGetHandle() };
        if (port.IsInvalid || !SetInformationJobObject(job, 7, ref association, (uint)Marshal.SizeOf<Association>()))
        {
            port.Dispose();
            throw new IOException("maa_program_job_notification_unavailable");
        }
        Completed = Task.Factory.StartNew(() => Observe(activeCount), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Observe(Func<uint> activeCount)
    {
        while (GetQueuedCompletionStatus(port, out var message, out _, out _, uint.MaxValue))
            if (message == StopObserver || message == ActiveProcessZero && activeCount() == 0) return;
        throw new IOException("maa_program_job_notification_failed");
    }

    public void Dispose()
    {
        try
        {
            if (!Completed.IsCompleted && !PostQueuedCompletionStatus(port, StopObserver, 0, 0))
                throw new IOException("maa_program_job_notification_stop_failed");
            Completed.GetAwaiter().GetResult();
        }
        finally { port.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Association { public nint Key, Port; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateIoCompletionPort(nint file, nint existing, nuint key, uint concurrency);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Association association, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetQueuedCompletionStatus(SafeFileHandle port, out uint message, out nuint key, out nint value, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostQueuedCompletionStatus(SafeFileHandle port, uint message, nuint key, nint value);
}
