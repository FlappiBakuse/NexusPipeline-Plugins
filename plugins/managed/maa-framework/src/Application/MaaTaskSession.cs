using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaTaskSession : IAsyncDisposable
{
    private readonly object gate = new(), nativeGate = new();
    private readonly IMaaSessionInputs inputs;
    private readonly IMaaController controllerPort;
    private readonly IMaaOutputScope? outputScope;
    private readonly MaaAgentSession? agents;
    private readonly Func<MaaSessionItem, CancellationToken, ValueTask<MaaTaskPayload>>? payloadFactory;
    private readonly TimeProvider clock;
    private readonly string? outputRoot;
    private readonly TimeSpan operationTimeout, stopTimeout;
    private readonly string library, logDirectory;
    private readonly string[] resources;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<MaaNativeTaskFact> facts = [];
    private readonly List<long> resourceOperations = [];
    private Task? active, stopTask;
    private MaaNative? native;
    private MaaControllerBridge? callbacks;
    private MaaWaitBridge? waits;
    private nint resource, controller, tasker;
    private long connection, activeTask, stopId, sink;
    private GCHandle retention;
    private bool initialized, runIssued, closing, cleaned;
    private static int runtimeOwner;
    private bool ownsRuntime;
    internal bool IsDrained { get { lock (gate) return cleaned; } }
    internal MaaNativeTaskFact[] Facts { get { lock (gate) return facts.ToArray(); } }
    internal MaaNativeEvent[] Events => callbacks?.Events ?? [];
    internal int AcceptedWaits => waits?.Accepted ?? 0;
    internal MaaOutputSnapshot? Outputs { get; private set; }

    internal MaaTaskSession(IMaaSessionInputs inputs, IMaaController controllerPort, TimeSpan operationTimeout, TimeSpan stopTimeout,
        IMaaOutputScope? outputScope, TimeProvider? clock,
        Func<MaaSessionItem, CancellationToken, ValueTask<MaaTaskPayload>>? payloadFactory, MaaAgentSession? agents)
    {
        if (operationTimeout <= TimeSpan.Zero || operationTimeout > TimeSpan.FromDays(1) || stopTimeout <= TimeSpan.Zero || stopTimeout > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(operationTimeout));
        this.inputs = inputs; this.controllerPort = controllerPort; this.operationTimeout = operationTimeout; this.stopTimeout = stopTimeout;
        this.clock = clock ?? TimeProvider.System;
        this.payloadFactory = payloadFactory;
        this.agents = agents;
        this.outputScope = outputScope; outputRoot = outputScope is null ? null : MaaNativePath.Capture(outputScope.Root, true);
        RequireCurrent(); library = MaaNativePath.Capture(inputs.RuntimeLibrary, false); logDirectory = MaaNativePath.Capture(inputs.LogDirectory, true);
        resources = inputs.ResourceDirectories.Select(path => MaaNativePath.Capture(path, true)).ToArray();
        if (resources.Length is < 1 or > 8 || resources.Distinct(StringComparer.OrdinalIgnoreCase).Count() != resources.Length) throw new IOException("maa_resource_roots_invalid");
    }
    internal async Task InitializeAsync(CancellationToken cancellation)
    {
        await GuardAsync(Start(() => InitializeCore(cancellation), false)).ConfigureAwait(false);
    }
    internal async Task<IReadOnlyList<MaaNativeTaskFact>> RunAsync(IReadOnlyList<MaaSessionTask> tasks, CancellationToken cancellation)
    {
        var plan = MaaSessionPlan.Freeze(tasks, outputScope is not null);
        await GuardAsync(Start(() => RunCore(plan, cancellation), true)).ConfigureAwait(false);
        return Facts;
    }
    private Task Start(Func<Task> operation, bool run)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing || cleaned, this);
            if (active is { IsCompleted: false }) throw new IOException("maa_session_operation_active");
            if (run ? !initialized || runIssued : initialized || native is not null) throw new IOException("maa_session_phase_invalid");
            if (run) runIssued = true;
            active = Task.Run(operation); return active;
        }
    }
    private async Task GuardAsync(Task operation)
    {
        try { await operation.ConfigureAwait(false); }
        catch (Exception failure)
        {
            try { await StopAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException("maa_session_cleanup_unverified", failure, cleanup); }
            throw;
        }
    }
    private async Task InitializeCore(CancellationToken cancellation)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stopping.Token);
        var token = linked.Token; token.ThrowIfCancellationRequested(); RequireCurrent();
        MaaPipelineGuard.CheckResources(resources, token, outputScope is not null);
        if (Interlocked.CompareExchange(ref runtimeOwner, 1, 0) != 0) throw new IOException("maa_worker_runtime_busy");
        ownsRuntime = true; retention = GCHandle.Alloc(this);
        var timer = Stopwatch.StartNew();
        lock (nativeGate)
        {
            ThrowStopping();
            native = MaaNative.Load(library);
            if (Marshal.PtrToStringUTF8(native.MaaVersion()) is not ("v5.14.3" or "5.14.3")) throw new IOException("maa_runtime_version_unverified");
            // Vendor info logs include pipeline inputs; the worker exposes only filtered task facts.
            Require(native.MaaGlobalSetOption(1, [], 0) != 0 && native.MaaGlobalSetOption(4, BitConverter.GetBytes(0), 4) != 0 &&
                native.MaaGlobalSetOption(2, [0], 1) != 0 && native.MaaGlobalSetOption(6, [0], 1) != 0 &&
                native.MaaGlobalSetOption(7, [0], 1) != 0, "maa_logging_policy_rejected");
            resource = native.MaaResourceCreate(); Require(resource != 0, "maa_resource_create_failed");
            waits = new(native, resource, stopping.Token, RequireCurrent, clock);
            waits.Register();
        }
        foreach (var path in resources)
        {
            token.ThrowIfCancellationRequested();
            long id;
            lock (nativeGate) { ThrowStopping(); id = native.MaaResourcePostBundle(resource, MaaNativePath.Vendor(path)); if (id > 0) resourceOperations.Add(id); }
            Require(id > 0, "maa_resource_not_accepted");
            var status = await WaitAsync(() => native.MaaResourceStatus(resource, id), timer, token).ConfigureAwait(false);
            Require(status == 3000 && native.MaaResourceLoaded(resource) != 0, "maa_resource_load_failed");
            lock (nativeGate) resourceOperations.Remove(id);
        }
        token.ThrowIfCancellationRequested();
        lock (nativeGate)
        {
            ThrowStopping();
            new MaaNativeQueries(native).CheckResource(resource, outputScope is not null);
            callbacks = new(native, controllerPort, stopping.Token, RequireCurrent);
            controller = native.MaaCustomControllerCreate(callbacks.Table, 0); Require(controller != 0, "maa_controller_create_failed");
            Require(native.MaaControllerSetOption(controller, 3, [1], 1) != 0, "maa_raw_size_rejected");
            connection = native.MaaControllerPostConnection(controller); Require(connection > 0, "maa_connection_not_accepted");
        }
        Require(await WaitAsync(() => native.MaaControllerStatus(controller, connection), timer, token).ConfigureAwait(false) == 3000, "maa_connection_failed");
        Interlocked.Exchange(ref connection, 0);
        token.ThrowIfCancellationRequested();
        lock (nativeGate)
        {
            ThrowStopping();
            tasker = native.MaaTaskerCreate(); Require(tasker != 0, "maa_tasker_create_failed");
            callbacks.BindTasker(tasker); sink = native.MaaTaskerAddSink(tasker, callbacks.EventPointer, 0); Require(sink > 0, "maa_task_sink_failed");
            Require(native.MaaTaskerBindResource(tasker, resource) != 0 && native.MaaTaskerBindController(tasker, controller) != 0 &&
                native.MaaTaskerInited(tasker) != 0, "maa_tasker_bind_failed");
        }
        if (agents is not null) await agents.StartAsync(native, resource, controller, tasker, token).ConfigureAwait(false);
        lock (gate) { if (closing) throw new OperationCanceledException(stopping.Token); initialized = true; }
    }
    private async Task RunCore(MaaSessionItem[] plan, CancellationToken cancellation)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stopping.Token);
        var token = linked.Token;
        RequireCurrent();
        var timer = Stopwatch.StartNew();
        foreach (var task in plan)
            for (var repetition = task.CompletedRepetitions + 1; repetition <= task.RepeatCount; repetition++)
            {
                token.ThrowIfCancellationRequested(); ThrowCallback(); agents?.RequireRunning();
                long id;
                using (var payload = payloadFactory is null ? null : await payloadFactory(task, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested(); ThrowCallback();
                    lock (nativeGate)
                    {
                        ThrowStopping();
                        id = payload is null ? native!.MaaTaskerPostTask(tasker, task.Entry, task.Pipeline) :
                            payload.Post(native!, tasker, task.Entry, outputScope is not null);
                        if (id > 0) Interlocked.Exchange(ref activeTask, id);
                    }
                }
                Require(id > 0, "maa_task_not_accepted");
                var status = await WaitAsync(() => native!.MaaTaskerStatus(tasker, id), timer, token, callbacks).ConfigureAwait(false);
                lock (gate) facts.Add(new(task.OccurrenceId, task.SourceId, repetition, id, status));
                Interlocked.Exchange(ref activeTask, 0);
                token.ThrowIfCancellationRequested(); ThrowCallback(); agents?.RequireRunning();
                if (status != 3000) return;
            }
    }
    private async Task<int> WaitAsync(Func<int> status, Stopwatch timer, CancellationToken cancellation,
        MaaControllerBridge? events = null)
    {
        var signalled = false;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested(); ThrowCallback();
            int value; lock (nativeGate) value = status();
            if (value is 3000 or 4000) return value;
            Require(value is 1000 or 2000, "maa_operation_status_invalid");
            // Terminal events can precede the native status update. Only the status above completes a task.
            var remaining = operationTimeout - timer.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("maa_operation_timeout");
            var interval = TimeSpan.FromMilliseconds(events is null ? 50 : signalled ? 1 : 250);
            var delay = remaining < interval ? remaining : interval;
            if (events is null) await Task.Delay(delay, cancellation).ConfigureAwait(false);
            else signalled = await events.WaitForTaskChangeAsync(delay, cancellation).ConfigureAwait(false);
        }
    }
    internal Task StopAsync()
    {
        Task completion;
        lock (gate)
        {
            if (cleaned) return Task.CompletedTask;
            if (stopTask is null)
            {
                closing = true; callbacks?.CloseInputs();
                stopTask = Task.Run(async () => {
                    try { stopping.Cancel(); } catch (AggregateException) { }
                    await StopCore().ConfigureAwait(false);
                });
            }
            completion = stopTask;
        }
        return completion.WaitAsync(stopTimeout);
    }
    private async Task StopCore()
    {
        var timer = Stopwatch.StartNew();
        lock (nativeGate)
        {
            if (native is not null && tasker != 0 && initialized) stopId = native.MaaTaskerPostStop(tasker);
        }
        Task? operation; lock (gate) operation = active;
        if (operation is not null)
        {
            try { await operation.WaitAsync(Remaining(timer)).ConfigureAwait(false); }
            catch (Exception) when (operation.IsCompleted) { }
        }
        while (true)
        {
            bool idle;
            lock (nativeGate)
            {
                idle = native is null || resourceOperations.All(id => Terminal(native.MaaResourceStatus(resource, id))) &&
                    (connection <= 0 || Terminal(native.MaaControllerStatus(controller, connection))) &&
                    (activeTask <= 0 || Terminal(native.MaaTaskerStatus(tasker, activeTask))) &&
                    (stopId <= 0 || Terminal(native.MaaTaskerStatus(tasker, stopId))) &&
                    (tasker == 0 || native.MaaTaskerRunning(tasker) == 0 && native.MaaTaskerStopping(tasker) == 0);
            }
            if (idle) break;
            await Task.Delay(TimeSpan.FromMilliseconds(10) < Remaining(timer) ? TimeSpan.FromMilliseconds(10) : Remaining(timer)).ConfigureAwait(false);
        }
        if (callbacks is not null) await callbacks.CloseAsync().WaitAsync(Remaining(timer)).ConfigureAwait(false);
        if (waits is not null) await waits.CloseAsync().WaitAsync(Remaining(timer)).ConfigureAwait(false);
        if (agents is not null) await agents.StopAsync(Remaining(timer)).ConfigureAwait(false);
        lock (nativeGate)
        {
            if (native is not null)
            {
                if (tasker != 0) { if (sink > 0) native.MaaTaskerRemoveSink(tasker, sink); native.MaaTaskerDestroy(tasker); tasker = 0; }
                if (controller != 0) { native.MaaControllerDestroy(controller); controller = 0; }
                callbacks?.Dispose();
                waits?.Unregister();
                if (resource != 0) { native.MaaResourceDestroy(resource); resource = 0; }
                native.Dispose(); native = null;
            }
        }
        try
        {
            if (outputScope is not null)
            {
                RequireCurrent(); using var budget = new CancellationTokenSource(Remaining(timer));
                Outputs = await outputScope.FreezeAsync(budget.Token).ConfigureAwait(false);
                Require(Outputs.NativeWritersDrained && !Outputs.ProcessFamilyStopped && Outputs.MayOverwrite, "maa_output_snapshot_scope_invalid");
            }
        }
        finally
        {
            // The caller retains the output/family master lease beyond this native-only borrow.
            await controllerPort.DisposeAsync().ConfigureAwait(false); await inputs.DisposeAsync().ConfigureAwait(false);
            if (ownsRuntime) { Interlocked.Exchange(ref runtimeOwner, 0); ownsRuntime = false; }
            lock (gate) cleaned = true;
            if (retention.IsAllocated) retention.Free(); stopping.Dispose();
        }
    }
    private TimeSpan Remaining(Stopwatch timer)
    {
        var remaining = stopTimeout - timer.Elapsed;
        if (remaining <= TimeSpan.Zero) throw new TimeoutException("maa_native_drain_unverified");
        return remaining;
    }
    private void ThrowCallback()
    { if ((callbacks?.Fault ?? waits?.Fault) is { } fault) throw new IOException(fault); }
    internal MaaNativeAction ReadAction(string node)
    {
        lock (nativeGate) { ThrowStopping(); RequireCurrent(); return new MaaNativeQueries(native ?? throw new IOException("maa_session_not_initialized")).ReadAction(tasker, node); }
    }
    private void RequireCurrent()
    {
        inputs.RequireCurrent();
        if (outputScope is null) return;
        outputScope.RequireCurrent();
        if (!Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.CurrentDirectory)).Equals(Path.TrimEndingDirectorySeparator(outputRoot!), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(outputScope.Root).Equals(outputRoot, StringComparison.OrdinalIgnoreCase)) throw new IOException("maa_output_worker_cwd_mismatch");
    }
    private void ThrowStopping() { if (Volatile.Read(ref closing)) throw new OperationCanceledException(stopping.Token); }
    private static bool Terminal(int status) => status is 3000 or 4000;
    private static void Require(bool value, string code) { if (!value) throw new IOException(code); }
    public ValueTask DisposeAsync() => new(StopAsync());
}

internal interface IMaaController : IAsyncDisposable
{
    bool Connect(CancellationToken cancellation);
    bool Connected(CancellationToken cancellation);
    ulong Features(CancellationToken cancellation);
    ReadOnlyMemory<byte> Capture(CancellationToken cancellation);
    bool Click(int x, int y, CancellationToken cancellation);
    bool Swipe(int x1, int y1, int x2, int y2, int milliseconds, CancellationToken cancellation);
    bool Touch(int phase, int contact, int x, int y, int pressure, CancellationToken cancellation);
    bool Key(int phase, int code, CancellationToken cancellation);
    bool Text(string text, CancellationToken cancellation);
    bool Scroll(int dx, int dy, CancellationToken cancellation);
    bool Move(int dx, int dy, CancellationToken cancellation);
    bool Inactive(CancellationToken cancellation);
    bool StartApp(string intent, CancellationToken cancellation);
    bool StopApp(string intent, CancellationToken cancellation);
    string? Shell(string command, long timeoutMilliseconds, CancellationToken cancellation);
}

internal interface IMaaSessionInputs : IAsyncDisposable
{
    string RuntimeLibrary { get; }
    string LogDirectory { get; }
    IReadOnlyList<string> ResourceDirectories { get; }
    void RequireCurrent();
}

internal sealed record MaaSessionTask(string OccurrenceId, string SourceId, string Entry, ReadOnlyMemory<byte> Pipeline, int RepeatCount)
{
    internal int CompletedRepetitions { get; init; }
}
internal sealed record MaaNativeTaskFact(string OccurrenceId, string SourceId, int Repetition, long NativeTaskId, int Status);
internal sealed record MaaNativeEvent(long TaskId, string Code);

internal interface IMaaOutputScope : IAsyncDisposable
{
    string Root { get; }
    // This borrow does not grant freshness from a path; its producer holds actual worker/input/output identities.
    void RequireCurrent();
    ValueTask<MaaOutputSnapshot> FreezeAsync(CancellationToken cancellation);
}

internal sealed record MaaOutputFile(string Name, long SizeBytes, string Sha256);
internal sealed record MaaOutputSnapshot(IReadOnlyList<MaaOutputFile> Files, long TotalBytes, bool MayOverwrite,
    bool NativeWritersDrained, bool ProcessFamilyStopped);
internal sealed record MaaNativeAction(string Node, string Action, bool Success, string DetailJson);

internal sealed class MaaTaskPayload : IDisposable
{
    private byte[]? bytes;

    internal MaaTaskPayload(ReadOnlySpan<byte> content)
    {
        if (content.Length is < 2 or > 32 * 1024 * 1024 || content.Contains((byte)0))
            throw new IOException("maa_task_payload_invalid");
        bytes = new byte[content.Length + 1];
        content.CopyTo(bytes);
    }

    internal long Post(MaaNative native, nint tasker, string entry, bool outputScope)
    {
        var content = bytes ?? throw new ObjectDisposedException(nameof(MaaTaskPayload));
        MaaPipelineGuard.CheckRoot(MaaJson.Read(content.AsMemory(0, content.Length - 1)), outputScope);
        var held = GCHandle.Alloc(content, GCHandleType.Pinned);
        try { return native.PostBytes(tasker, entry, held.AddrOfPinnedObject()); }
        finally { held.Free(); }
    }

    public void Dispose()
    {
        var previous = Interlocked.Exchange(ref bytes, null);
        if (previous is not null) CryptographicOperations.ZeroMemory(previous);
    }
}

internal sealed record MaaSessionItem(string OccurrenceId, string SourceId, string Entry, string Pipeline, int RepeatCount, int CompletedRepetitions);
internal static class MaaSessionPlan
{
    internal static MaaSessionItem[] Freeze(IReadOnlyList<MaaSessionTask> tasks, bool outputScope)
    {
        if (tasks.Count is < 1 or > 4096 || tasks.Any(task => task is null) || tasks.Sum(task => (long)task.Pipeline.Length) > 32 * 1024 * 1024 ||
            tasks.Sum(task => (long)task.RepeatCount) > 100000 || tasks.Select(task => task.OccurrenceId).Distinct(StringComparer.Ordinal).Count() != tasks.Count)
            throw new IOException("maa_session_task_budget");
        return tasks.Select(task => {
            if (!Identity(task.OccurrenceId, 120) || !Identity(task.SourceId, 120) || !Identity(task.Entry, 4096) || task.RepeatCount is < 1 or > 100 ||
                task.CompletedRepetitions < 0 || task.CompletedRepetitions >= task.RepeatCount ||
                task.Pipeline.Length is < 2 or > 32 * 1024 * 1024) throw new IOException("maa_session_task_invalid");
            var pipeline = MaaJson.Read(task.Pipeline); MaaPipelineGuard.CheckRoot(pipeline, outputScope);
            if (MaaWaitPolicy.Supports(task.Entry)) _ = MaaWaitPolicy.Parameters(task.Entry, pipeline);
            return new MaaSessionItem(task.OccurrenceId, task.SourceId, task.Entry, new UTF8Encoding(false, true).GetString(task.Pipeline.Span),
                task.RepeatCount, task.CompletedRepetitions);
        }).ToArray();
    }
    private static bool Identity(string value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
}

internal static class MaaPipelineGuard
{
    internal static void Check(JsonNode? value, bool outputScope)
    {
        if (value is JsonObject item)
        {
            if (item["action"] is { } action)
            {
                var type = action is JsonObject detail ? detail["type"] : action;
                if (type is JsonValue scalar && scalar.TryGetValue<string>(out var name))
                {
                    if (name == "Command" || name == "Screencap" && !outputScope) throw new IOException("maa_native_action_requires_host_owner:" + name);
                    if (name == "Screencap") MaaScreencapPolicy.Parameters(item);
                }
            }
            foreach (var property in item) Check(property.Value, outputScope);
        }
        else if (value is JsonArray array) foreach (var child in array) Check(child, outputScope);
    }
    internal static void CheckRoot(JsonObject value, bool outputScope)
    {
        if (outputScope)
            foreach (var row in value)
            {
                if (row.Value is not JsonObject node) continue;
                var action = node["action"]; var type = action is JsonObject detail ? detail["type"] : action;
                var inherited = type is null || type is JsonValue scalar && scalar.TryGetValue<string>(out var name) && name is "Default" or "Screencap";
                if (inherited) { MaaScreencapPolicy.Name(row.Key); MaaScreencapPolicy.Parameters(node); }
            }
        Check(value, outputScope);
    }
    internal static void CheckResources(IReadOnlyList<string> resources, CancellationToken cancellation, bool outputScope)
    {
        var count = 0; long bytes = 0;
        foreach (var resource in resources)
        {
            var pending = new Stack<string>(); pending.Push(resource);
            while (pending.Count > 0)
            {
                var directory = MaaNativePath.Capture(pending.Pop(), true);
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellation.ThrowIfCancellationRequested(); if (++count > 32768) throw new IOException("maa_pipeline_entry_budget");
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("maa_input_reparse_point");
                    if ((attributes & FileAttributes.Directory) != 0) { pending.Push(entry); continue; }
                    var relative = Path.GetRelativePath(resource, entry).Replace('\\', '/');
                    var pipeline = relative.StartsWith("pipeline/", StringComparison.OrdinalIgnoreCase);
                    var defaults = relative is "default_pipeline.json" or "default_pipeline.jsonc";
                    if (!defaults && (!pipeline || !Path.GetExtension(entry).Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                        !Path.GetExtension(entry).Equals(".jsonc", StringComparison.OrdinalIgnoreCase))) continue;
                    using var input = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read);
                    bytes += input.Length;
                    if (input.Length > 32 * 1024 * 1024 || bytes > 32 * 1024 * 1024) throw new IOException("maa_pipeline_bytes_budget");
                    using var buffer = new MemoryStream(); input.CopyTo(buffer); CheckRoot(MaaJson.Read(buffer.ToArray()), outputScope);
                }
            }
        }
    }
}

internal static class MaaScreencapPolicy
{
    internal static void Name(string name)
    {
        if (name.Length is < 1 or > 120 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character))) throw new IOException("maa_screencap_node_unsafe");
    }
    internal static void Parameters(JsonObject node)
    {
        var action = node["action"] as JsonObject;
        var parameters = action?["param"] as JsonObject ?? action ?? node;
        foreach (var value in new[] { node, parameters })
        {
            if (value.TryGetPropertyValue("filename", out var filename) && !Text(filename, "")) throw new IOException("maa_screencap_filename_rejected");
            if (value.TryGetPropertyValue("format", out var format) && !Text(format, "png")) throw new IOException("maa_screencap_format_rejected");
            if (value.TryGetPropertyValue("quality", out var quality) && (quality is not JsonValue scalar || !scalar.TryGetValue<int>(out var number) || number != 100))
                throw new IOException("maa_screencap_quality_rejected");
        }
    }
    private static bool Text(JsonNode? value, string expected) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && text == expected;
}

internal sealed record MaaAgentLaunch(string Identifier, long TimeoutMilliseconds,
    Func<string, CancellationToken, ValueTask<MaaProgramProcess>> Start);

internal sealed class MaaAgentSession(string library,
    IReadOnlyList<MaaAgentLaunch> launches, Action requireCurrent)
{
    private readonly List<(MaaAgentNative Client, MaaProgramProcess? Process)> owned = [];
    private Task<bool>? connecting;
    private bool started, stopped;

    internal async Task StartAsync(MaaNative native, nint resource, nint controller, nint tasker, CancellationToken cancellation)
    {
        if (started || stopped || owned.Count != 0 || launches.Count is < 1 or > 16) throw new IOException("maa_agent_phase_invalid");
        foreach (var launch in launches)
        {
            cancellation.ThrowIfCancellationRequested(); requireCurrent();
            var client = new MaaAgentNative(native, library, launch.Identifier, launch.TimeoutMilliseconds);
            owned.Add((client, null)); client.Bind(resource); client.RegisterSinks(resource, controller, tasker);
            var process = await launch.Start(client.Identifier, cancellation).ConfigureAwait(false);
            owned[^1] = (client, process);
            process.RequireRunning();
            connecting = Task.Run(client.Connect);
            if (!await connecting.WaitAsync(cancellation).ConfigureAwait(false) || !client.Connected)
                throw new IOException("maa_agent_connection_failed");
            connecting = null; process.RequireRunning();
        }
        started = true;
    }
    internal void RequireRunning()
    {
        requireCurrent();
        if (!started || stopped) throw new IOException("maa_agent_phase_invalid");
        foreach (var item in owned)
        {
            item.Process!.RequireRunning();
            if (!item.Client.Connected) throw new IOException("maa_agent_disconnected");
        }
    }
    internal async Task StopAsync(TimeSpan timeout)
    {
        if (stopped) return;
        var timer = Stopwatch.StartNew();
        if (connecting is { } pending)
        {
            try { _ = await pending.WaitAsync(Remaining(timer, timeout)).ConfigureAwait(false); }
            catch (Exception) when (pending.IsCompleted) { }
            connecting = null;
        }
        foreach (var item in owned.AsEnumerable().Reverse())
        {
            item.Client.BoundStop();
            var disconnect = Task.Run(item.Client.Disconnect);
            await disconnect.WaitAsync(Remaining(timer, timeout)).ConfigureAwait(false);
            if (item.Process is { } process)
            {
                try { _ = await process.WaitAsync(Minimum(Remaining(timer, timeout), TimeSpan.FromSeconds(1)), default, waitForFamily: true).ConfigureAwait(false); }
                catch (TimeoutException) { await process.StopAsync(Remaining(timer, timeout)).ConfigureAwait(false); }
                await process.DisposeAsync().ConfigureAwait(false);
            }
            item.Client.Dispose();
        }
        owned.Clear(); stopped = true;
    }
    private static TimeSpan Minimum(TimeSpan left, TimeSpan right) => left <= right ? left : right;
    private static TimeSpan Remaining(Stopwatch timer, TimeSpan maximum) => maximum - timer.Elapsed is var remaining && remaining > TimeSpan.Zero
        ? remaining : throw new TimeoutException("maa_agent_drain_unverified");
}
