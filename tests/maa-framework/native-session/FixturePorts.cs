using NexusPipeline.Extensions.MaaFramework;

internal sealed class FixtureInputs : IMaaSessionInputs
{
    private bool disposed;
    public string RuntimeLibrary { get; }
    public string LogDirectory { get; }
    public IReadOnlyList<string> ResourceDirectories { get; }
    internal bool Disposed => disposed;
    internal FixtureInputs(string root, string[] resources)
    {
        var runtime = Path.GetFullPath(Path.Combine(root, "../../..", "runtime"));
        RuntimeLibrary = Path.Combine(runtime, "bin/MaaFramework.dll");
        LogDirectory = Path.Combine(root, "logs"); Directory.CreateDirectory(LogDirectory);
        ResourceDirectories = resources;
    }
    public void RequireCurrent() { ObjectDisposedException.ThrowIf(disposed, this); }
    public ValueTask DisposeAsync()
    {
        disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class NoInputController(byte[] image) : IMaaController
{
    internal bool SliceImage;
    internal int Captures, Actions;
    internal bool Disposed;
    internal string? LastIntent, LastCommand;
    internal long ShellTimeout;
    internal ManualResetEventSlim? CaptureEntered, CaptureRelease;
    public bool Connect(CancellationToken cancellation) => true;
    public bool Connected(CancellationToken cancellation) => !Disposed;
    public ulong Features(CancellationToken cancellation) => 0;
    public ReadOnlyMemory<byte> Capture(CancellationToken cancellation)
    {
        Interlocked.Increment(ref Captures); CaptureEntered?.Set(); CaptureRelease?.Wait(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!SliceImage) return image;
        var padded = new byte[image.Length + 2];
        image.CopyTo(padded, 1);
        return padded.AsMemory(1, image.Length);
    }
    private bool Deny() { Interlocked.Increment(ref Actions); return false; }
    public bool Click(int x, int y, CancellationToken cancellation) => Deny();
    public bool Swipe(int x1, int y1, int x2, int y2, int milliseconds, CancellationToken cancellation) => Deny();
    public bool Touch(int phase, int contact, int x, int y, int pressure, CancellationToken cancellation) => Deny();
    public bool Key(int phase, int code, CancellationToken cancellation) => Deny();
    public bool Text(string text, CancellationToken cancellation) => Deny();
    public bool Scroll(int dx, int dy, CancellationToken cancellation) => Deny();
    public bool Move(int dx, int dy, CancellationToken cancellation) => Deny();
    public bool Inactive(CancellationToken cancellation) => true;
    public bool StartApp(string intent, CancellationToken cancellation) { LastIntent = "start:" + intent; return Deny(); }
    public bool StopApp(string intent, CancellationToken cancellation) { LastIntent = "stop:" + intent; return Deny(); }
    public string? Shell(string command, long timeoutMilliseconds, CancellationToken cancellation)
    { LastCommand = command; ShellTimeout = timeoutMilliseconds; Deny(); return null; }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}
