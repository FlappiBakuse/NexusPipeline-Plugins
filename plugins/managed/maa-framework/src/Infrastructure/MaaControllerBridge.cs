using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaControllerBridge : IDisposable
{
    private readonly MaaNative native;
    private readonly IMaaController port;
    private readonly CancellationToken cancellation;
    private readonly Action requireCurrent;
    private nint expectedTasker;
    private readonly List<Delegate> roots = [];
    private readonly object gate = new();
    private readonly Queue<MaaNativeEvent> events = [];
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim taskChanged = new(0, 1);
    internal Task<bool> WaitForTaskChangeAsync(TimeSpan timeout, CancellationToken token) => taskChanged.WaitAsync(timeout, token);
    private int active;
    private bool inputsClosed, closed;
    private string? fault;
    private nint table;
    private readonly string uuid = Guid.NewGuid().ToString("N");
    internal nint Table => table;
    internal nint EventPointer { get; }
    internal string? Fault => Volatile.Read(ref fault);
    internal MaaNativeEvent[] Events { get { lock (gate) return events.ToArray(); } }

    internal MaaControllerBridge(MaaNative native, IMaaController port, CancellationToken cancellation, Action requireCurrent)
    {
        this.native = native; this.port = port; this.cancellation = cancellation; this.requireCurrent = requireCurrent;
        table = Marshal.AllocHGlobal(21 * IntPtr.Size);
        try
        {
            Add(0, new Unary(_ => Call(() => port.Connect(cancellation))));
            Add(1, new Unary(_ => Call(() => port.Connected(cancellation))));
            Add(2, new Buffer((_, buffer) => Call(() => native.MaaStringBufferSet(buffer, uuid) != 0)));
            Add(3, new Features(_ => CallFeatures()));
            Add(4, new Text((text, _) => Call(() => port.StartApp(ReadText(text), cancellation))));
            Add(5, new Text((text, _) => Call(() => port.StopApp(ReadText(text), cancellation))));
            Add(6, new Buffer((_, image) => Call(() => Capture(image))));
            Add(7, new Point((x, y, _) => Call(() => port.Click(x, y, cancellation))));
            Add(8, new Swipe((x1, y1, x2, y2, duration, _) => Call(() => port.Swipe(x1, y1, x2, y2, duration, cancellation))));
            Add(9, new Touch((contact, x, y, pressure, _) => Call(() => port.Touch(0, contact, x, y, pressure, cancellation))));
            Add(10, new Touch((contact, x, y, pressure, _) => Call(() => port.Touch(1, contact, x, y, pressure, cancellation))));
            Add(11, new Key((contact, _) => Call(() => port.Touch(2, contact, 0, 0, 0, cancellation))));
            Add(12, new Key((key, _) => Call(() => port.Key(0, key, cancellation))));
            Add(13, new Text((text, _) => Call(() => port.Text(ReadText(text), cancellation))));
            Add(14, new Key((key, _) => Call(() => port.Key(1, key, cancellation))));
            Add(15, new Key((key, _) => Call(() => port.Key(2, key, cancellation))));
            Add(16, new Point((x, y, _) => Call(() => port.Scroll(x, y, cancellation))));
            Add(17, new Point((x, y, _) => Call(() => port.Move(x, y, cancellation))));
            Add(18, new Shell((command, timeout, _, output) => Call(() => {
                var value = port.Shell(ReadText(command), timeout, cancellation);
                if (value is null) return false;
                if (value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > 1048576) throw new IOException("maa_shell_output_invalid");
                return native.MaaStringBufferSet(output, value) != 0;
            })));
            Add(19, new Unary(_ => Call(() => port.Inactive(cancellation))));
            Add(20, new Buffer((_, output) => Call(() => native.MaaStringBufferSet(output, "{\"externalController\":true}") != 0)));
            var sink = new EventSink(OnEvent); roots.Add(sink); EventPointer = Marshal.GetFunctionPointerForDelegate(sink);
        }
        catch { lock (gate) { closed = true; } Dispose(); throw; }
    }
    internal void BindTasker(nint tasker) { if (tasker == 0 || expectedTasker != 0) throw new IOException("maa_event_owner_invalid"); expectedTasker = tasker; }
    internal void CloseInputs() { lock (gate) inputsClosed = true; }
    internal Task CloseAsync()
    {
        lock (gate) { closed = true; inputsClosed = true; if (active == 0) drained.TrySetResult(); return drained.Task; }
    }
    private bool Enter(bool input)
    {
        lock (gate) { if (closed || input && inputsClosed) return false; active++; return true; }
    }
    private void Exit()
    {
        lock (gate) { active--; if (closed && active == 0) drained.TrySetResult(); }
    }
    private byte Call(Func<bool> action)
    {
        if (!Enter(true)) return 0;
        try { cancellation.ThrowIfCancellationRequested(); requireCurrent(); return action() ? (byte)1 : (byte)0; }
        catch (Exception failure) { RecordFault(failure); return 0; }
        finally { Exit(); }
    }
    private ulong CallFeatures()
    {
        if (!Enter(true)) return 0;
        try { cancellation.ThrowIfCancellationRequested(); requireCurrent(); return port.Features(cancellation); }
        catch (Exception failure) { RecordFault(failure); return 0; }
        finally { Exit(); }
    }
    private bool Capture(nint image)
    {
        var frame = port.Capture(cancellation);
        // The device client returns a dedicated frame. A slice must never expose its surrounding bytes to native code.
        var bytes = MemoryMarshal.TryGetArray(frame, out var segment) && segment.Array is { } array && array.Length == frame.Length
            ? array : frame.ToArray();
        if (bytes.Length is < 33 or > 8388608 || !bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw new IOException("maa_capture_format_invalid");
        return native.MaaImageBufferSetEncoded(image, bytes, (ulong)bytes.Length) != 0;
    }
    private void OnEvent(nint handle, nint message, nint details, nint argument)
    {
        if (!Enter(false)) return;
        try
        {
            if (expectedTasker == 0 || handle != expectedTasker) throw new IOException("maa_event_owner_unbound");
            var code = Read(message, 128);
            if (code is not ("Tasker.Task.Starting" or "Tasker.Task.Succeeded" or "Tasker.Task.Failed")) return;
            using var json = JsonDocument.Parse(Read(details, 65536));
            if (!json.RootElement.TryGetProperty("task_id", out var id) || !id.TryGetInt64(out var task) || task < 1) throw new IOException("maa_task_event_invalid");
            lock (gate)
            {
                if (events.Count == 256) events.Dequeue();
                events.Enqueue(new(task, code));
                if (code != "Tasker.Task.Starting" && taskChanged.CurrentCount == 0) taskChanged.Release();
            }
        }
        catch (Exception failure) { RecordFault(failure); }
        finally { Exit(); }
    }
    private void RecordFault(Exception failure)
    {
        if (failure is OperationCanceledException && cancellation.IsCancellationRequested) return;
        Interlocked.CompareExchange(ref fault, "maa_controller_callback_" + failure.GetType().Name, null);
        lock (gate) if (taskChanged.CurrentCount == 0) taskChanged.Release();
    }
    private void Add(int index, Delegate callback)
    {
        roots.Add(callback); Marshal.WriteIntPtr(table, index * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(callback));
    }
    private static string ReadText(nint pointer)
    {
        var value = Read(pointer, 16384);
        if (value.Length > 4096) throw new IOException("maa_callback_text_budget");
        return value;
    }
    private static string Read(nint pointer, int maximum)
    {
        if (pointer == 0) throw new IOException("maa_callback_string_missing");
        var length = 0; while (length <= maximum && Marshal.ReadByte(pointer, length) != 0) length++;
        if (length > maximum) throw new IOException("maa_callback_string_budget");
        var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length); return new UTF8Encoding(false, true).GetString(bytes);
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (!closed || active != 0) throw new IOException("maa_callback_drain_unproven");
            taskChanged.Dispose();
            var value = Interlocked.Exchange(ref table, 0); if (value != 0) Marshal.FreeHGlobal(value); roots.Clear();
        }
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Unary(nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong Features(nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Buffer(nint argument, nint output);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Text(nint text, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Point(int x, int y, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Swipe(int x1, int y1, int x2, int y2, int duration, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Touch(int contact, int x, int y, int pressure, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Key(int key, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Shell(nint command, long timeout, nint argument, nint output);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EventSink(nint handle, nint message, nint details, nint argument);
}

internal sealed class MaaWaitBridge
{
    private readonly object gate = new();
    private readonly MaaNative native;
    private readonly nint resource;
    private readonly CancellationToken cancellation;
    private readonly Action requireCurrent;
    private readonly TimeProvider clock;
    private readonly ActionCall callback;
    private readonly List<string> registrations = [];
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int active, accepted;
    private bool closed;
    private string? fault;
    internal string? Fault => Volatile.Read(ref fault);
    internal int Accepted => Volatile.Read(ref accepted);

    internal MaaWaitBridge(MaaNative native, nint resource, CancellationToken cancellation, Action requireCurrent, TimeProvider clock)
    {
        this.native = native; this.resource = resource; this.cancellation = cancellation; this.requireCurrent = requireCurrent; this.clock = clock;
        callback = OnAction;
    }

    internal void Register()
    {
        var register = native.Resolve<RegisterCall>("MaaResourceRegisterCustomAction");
        foreach (var name in new[] { "CountdownAction", "TimedWaitAction" })
        {
            if (register(resource, name, Marshal.GetFunctionPointerForDelegate(callback), 0) == 0) throw new IOException("maa_wait_registration_failed");
            registrations.Add(name);
        }
    }

    private byte OnAction(nint context, long taskId, nint nodeName, nint actionName, nint parameters, long recognitionId, nint box, nint argument)
    {
        lock (gate) { if (closed || cancellation.IsCancellationRequested) return 0; active++; }
        try
        {
            cancellation.ThrowIfCancellationRequested(); requireCurrent();
            var entry = Text(actionName, 64);
            if (context == 0 || taskId <= 0 || !MaaWaitPolicy.Supports(entry) || Text(nodeName, 4096) != entry)
                throw new IOException("maa_wait_callback_unbound");
            var settings = MaaJson.Read(Encoding.UTF8.GetBytes(Text(parameters, 1024)));
            _ = MaaWaitPolicy.Parameters(entry, new() { [entry] = new JsonObject {
                ["action"] = "Custom", ["custom_action"] = entry, ["custom_action_param"] = settings.DeepClone() } });
            Interlocked.Increment(ref accepted);
            Wait(entry, settings); return 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return 0; }
        catch (Exception failure)
        { Interlocked.CompareExchange(ref fault, "maa_wait_callback_" + failure.GetType().Name, null); return 0; }
        finally { lock (gate) { active--; if (closed && active == 0) drained.TrySetResult(); } }
    }

    private void Wait(string entry, JsonObject settings)
    {
        var now = clock.GetLocalNow().DateTime;
        var remaining = entry == "CountdownAction" ? TimeSpan.FromSeconds(settings["seconds"]!.GetValue<int>())
            : MaaWaitPolicy.Target(settings, now) - now;
        if (remaining > TimeSpan.Zero) Task.Delay(remaining, clock, cancellation).GetAwaiter().GetResult();
        cancellation.ThrowIfCancellationRequested();
        requireCurrent();
    }

    internal Task CloseAsync()
    { lock (gate) { closed = true; if (active == 0) drained.TrySetResult(); return drained.Task; } }
    internal void Unregister()
    {
        lock (gate)
        {
            if (!closed || active != 0) throw new IOException("maa_wait_drain_unproven");
            var unregister = native.Resolve<UnregisterCall>("MaaResourceUnregisterCustomAction");
            foreach (var name in registrations.ToArray())
            {
                if (unregister(resource, name) == 0) throw new IOException("maa_wait_unregister_failed");
                registrations.Remove(name);
            }
            GC.KeepAlive(callback);
        }
    }
    private static string Text(nint pointer, int maximum)
    {
        if (pointer == 0) throw new IOException("maa_wait_text_missing");
        var length = 0; while (length <= maximum && Marshal.ReadByte(pointer, length) != 0) length++;
        if (length > maximum) throw new IOException("maa_wait_text_budget");
        var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length); return new UTF8Encoding(false, true).GetString(bytes);
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte ActionCall(nint context, long taskId, nint nodeName, nint actionName, nint parameters, long recognitionId, nint box, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte RegisterCall(nint resource, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint callback, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte UnregisterCall(nint resource, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
}

internal sealed class MaaAgentNative : IDisposable
{
    private readonly MaaNative framework;
    private nint module, client;
    private readonly DestroyCall destroy;
    private readonly FlagCall connect, disconnect, connected;
    private readonly BindCall bind;
    internal string Identifier { get; }

    internal MaaAgentNative(MaaNative framework, string path, string identifier, long timeout)
    {
        if (identifier.Length > 128 || identifier.Any(char.IsControl) || timeout is < -1 or 0 or > 120000)
            throw new IOException("maa_agent_settings_invalid");
        this.framework = framework;
        try
        {
            path = MaaNativePath.Capture(path, false);
            if (Path.GetFileName(path) != "MaaAgentClient.dll") throw new IOException("maa_agent_library_unbound");
            module = NativeLibrary.Load(path, typeof(MaaAgentNative).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
            destroy = Export<DestroyCall>("MaaAgentClientDestroy");
            connect = Export<FlagCall>("MaaAgentClientConnect"); disconnect = Export<FlagCall>("MaaAgentClientDisconnect");
            connected = Export<FlagCall>("MaaAgentClientConnected");
            _ = Export<FlagCall>("MaaAgentClientAlive");
            bind = Export<BindCall>("MaaAgentClientBindResource");
            if (identifier.Length == 0) client = Export<CreateTcpCall>("MaaAgentClientCreateTcp")(0);
            else
            {
                var buffer = framework.Resolve<CreateBuffer>("MaaStringBufferCreate")();
                if (buffer == 0) throw new IOException("maa_agent_identifier_failed");
                try
                {
                    if (framework.MaaStringBufferSet(buffer, identifier) == 0) throw new IOException("maa_agent_identifier_failed");
                    client = Export<CreateCall>("MaaAgentClientCreateV2")(buffer);
                }
                finally { framework.Resolve<DestroyCall>("MaaStringBufferDestroy")(buffer); }
            }
            if (client == 0 || Export<TimeoutCall>("MaaAgentClientSetTimeout")(client, timeout) == 0)
                throw new IOException("maa_agent_create_failed");
            Identifier = ReadIdentifier();
            if (Identifier.Length is < 1 or > 128 || Identifier.Any(char.IsControl)) throw new IOException("maa_agent_identifier_failed");
        }
        catch
        {
            if (client != 0 && module != 0)
                Marshal.GetDelegateForFunctionPointer<DestroyCall>(NativeLibrary.GetExport(module, "MaaAgentClientDestroy"))(client);
            client = 0;
            if (module != 0) NativeLibrary.Free(module);
            module = 0; throw;
        }
    }

    internal void Bind(nint resource)
    {
        RequireCurrent();
        if (resource == 0 || bind(client, resource) == 0) throw new IOException("maa_agent_resource_failed");
    }
    internal void RegisterSinks(nint resource, nint controller, nint tasker)
    {
        RequireCurrent();
        if (Export<BindCall>("MaaAgentClientRegisterResourceSink")(client, resource) == 0 ||
            Export<BindCall>("MaaAgentClientRegisterControllerSink")(client, controller) == 0 ||
            Export<BindCall>("MaaAgentClientRegisterTaskerSink")(client, tasker) == 0)
            throw new IOException("maa_agent_sinks_failed");
    }
    internal bool Connect() { RequireCurrent(); return connect(client) != 0; }
    internal bool Connected { get { RequireCurrent(); return connected(client) != 0; } }
    internal void BoundStop()
    {
        RequireCurrent();
        if (Export<TimeoutCall>("MaaAgentClientSetTimeout")(client, 1000) == 0) throw new IOException("maa_agent_timeout_failed");
    }
    internal void Disconnect()
    {
        RequireCurrent();
        if (disconnect(client) == 0) throw new IOException("maa_agent_disconnect_failed");
    }
    internal void RequireCurrent()
    {
        ObjectDisposedException.ThrowIf(client == 0 || module == 0, this);
    }
    private string ReadIdentifier()
    {
        var buffer = framework.Resolve<CreateBuffer>("MaaStringBufferCreate")();
        if (buffer == 0) throw new IOException("maa_agent_identifier_failed");
        try
        {
            if (Export<BindCall>("MaaAgentClientIdentifier")(client, buffer) == 0) throw new IOException("maa_agent_identifier_failed");
            var size = framework.Resolve<SizeCall>("MaaStringBufferSize")(buffer);
            if (size is < 1 or > 128) throw new IOException("maa_agent_identifier_failed");
            return Marshal.PtrToStringUTF8(framework.Resolve<GetBuffer>("MaaStringBufferGet")(buffer), checked((int)size))
                ?? throw new IOException("maa_agent_identifier_failed");
        }
        finally { framework.Resolve<DestroyCall>("MaaStringBufferDestroy")(buffer); }
    }
    private T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));

    public void Dispose()
    {
        if (client != 0) destroy(client);
        client = 0;
        if (module != 0) NativeLibrary.Free(module);
        module = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateTcpCall(ushort port);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateCall(nint identifier);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateBuffer();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint GetBuffer(nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong SizeCall(nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DestroyCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte FlagCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BindCall(nint client, nint resource);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte TimeoutCall(nint client, long milliseconds);
}
