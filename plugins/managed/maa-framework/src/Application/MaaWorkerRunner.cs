using NexusPipeline.Extensibility.Execution;
using NexusPipeline.Extensibility.Protocol;
using NexusPipeline.Extensibility.Secrets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal static class MaaWorkerRunner
{
    internal static async Task<int> RunAsync(ExecutionProviderChannel channel)
    {
        ExecutionWorkDirectory? workspace = null;
        MaaTaskSession? session = null;
        MaaWorkerInputs? inputs = null;
        MaaWorkerOutput? output = null;
        MaaDeviceController? controller = null;
        MaaWorkerProject? project = null;
        MaaProgramInputs? programs = null;
        ExecutionProviderBootstrap? bootstrap = null;
        var outcome = "failed"; var reason = "maa_worker_failed"; var exit = 1;
        var phase = "project";
        try
        {
            var token = channel.Stopping;
            bootstrap = channel.Bootstrap;
            await using var reader = await ExecutionProjectReader.ConnectAsync(bootstrap, token).ConfigureAwait(false);
            if (bootstrap.Purpose is not (null or "initialization")) throw new MaaInputFailure("maa_runtime_purpose_invalid");
            var manifest = await reader.ManifestAsync(token).ConfigureAwait(false);
            project = await MaaProjectInputs.ReadAsync(reader, manifest, token,
                bootstrap.Purpose == "initialization").ConfigureAwait(false);
            MaaWorkerPolicy.Require(project, bootstrap.Device?.Kind ?? "");
            phase = "workspace";
            workspace = channel.OpenWorkspace();
            phase = "resources";
            var resources = await MaaFrozenResources.CreateAsync(new MaaResourceSource(reader), manifest,
                project.Plan.ResourcePaths, workspace.InputDirectory, token,
                programInputs: project.Plan.Programs.Length > 0 || project.Plan.Runtime?.NativeDirectory is not null).ConfigureAwait(false);
            var package = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            phase = "native_inputs";
            inputs = new(package, workspace, resources, project.Plan);
            phase = "output_scope"; output = new(workspace);
            phase = "output_cwd"; Environment.CurrentDirectory = workspace.OutputDirectory;
            var protectedInputs = new MaaWorkerSecrets(reader);
            if (project.Plan.Programs.Length > 0) programs = new(project.Plan, resources, inputs, protectedInputs, project.IsInitialization);
            if (project.IsInitialization)
            {
                phase = "initialization";
                await (programs ?? throw new MaaInputFailure("maa_initialization_selection_unbound"))
                    .RunPretasksAsync(project.InitializationOccurrences, token, publish: null, retainChildren: false).ConfigureAwait(false);
                outcome = "succeeded"; reason = "maa_initialization_completed"; exit = 0;
            }
            else
            {
                if (project.PreparationOccurrences.Count > 0)
                {
                    phase = "preparation";
                    var preparationFacts = new MaaProgramFacts(bootstrap, project);
                    await (programs ?? throw new MaaInputFailure("maa_runtime_preparation_unbound"))
                        .RunPretasksAsync(project.PreparationOccurrences, token, preparationFacts.WriteAsync, retainChildren: true).ConfigureAwait(false);
                }
                phase = "device";
                controller = new(await ExecutionDeviceClient.ConnectAsync(bootstrap, token).ConfigureAwait(false));
                await controller.ConfigureAsync(project.Plan.Controller, token).ConfigureAwait(false);
                session = new(inputs, controller, TimeSpan.FromDays(1), TimeSpan.FromSeconds(8), output,
                    payloadFactory: protectedInputs.PayloadAsync, agents: programs?.Agents(), clock: null);
                phase = "native_init";
                await session.InitializeAsync(token).ConfigureAwait(false);
                var rows = project.Tasks.Select(task => new MaaSessionTask(task.OccurrenceId, task.SourceId, task.Entry,
                    JsonSerializer.SerializeToUtf8Bytes(task.Pipeline), task.RepeatCount)
                    { CompletedRepetitions = project.CompletedRepetitions(task.OccurrenceId) }).ToArray();
                phase = "native_tasks";
                var facts = await session.RunAsync(rows, token).ConfigureAwait(false);
                if (facts.Count == rows.Sum(task => task.RepeatCount - task.CompletedRepetitions) && facts.All(fact => fact.Status == 3000))
                { outcome = "succeeded"; reason = "maa_tasks_completed"; exit = 0; }
                else reason = "maa_task_failed";
            }
        }
        catch (OperationCanceledException) { outcome = "cancelled"; reason = "maa_worker_cancelled"; exit = 2; }
        catch (MaaInputFailure) { reason = "maa_worker_input_rejected"; }
        catch (IOException error) when (error.Message.StartsWith("maa_", StringComparison.Ordinal) &&
            error.Message.Length <= 80 && error.Message.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
        { reason = error.Message; }
        catch (Exception error) { reason = "maa_" + phase + "_" + unchecked((uint)error.HResult).ToString("x8", System.Globalization.CultureInfo.InvariantCulture); }
        try
        {
            if (session is not null) await session.StopAsync().ConfigureAwait(false);
            else
            {
                if (controller is not null) await controller.DisposeAsync().ConfigureAwait(false);
                if (inputs is not null) await inputs.DisposeAsync().ConfigureAwait(false);
            }
            if (programs is not null) await programs.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            await TerminalAsync(channel, "failed", "maa_native_drain_unverified").ConfigureAwait(false);
            // Retain native callback and file owners until the Host stops this entire process family.
            await Task.Delay(Timeout.InfiniteTimeSpan).ConfigureAwait(false);
        }
        try
        {
            if (session is not null && project is not null && bootstrap is not null)
                await MaaWorkerFacts.WriteAsync(bootstrap, project, session.Facts).ConfigureAwait(false);
        }
        catch { outcome = "failed"; reason = "maa_native_facts_unavailable"; exit = 1; }
        if (output is not null) await output.DisposeAsync().ConfigureAwait(false);
        workspace?.Dispose();
        await TerminalAsync(channel, outcome, reason).ConfigureAwait(false);
        return exit;
    }
    private static async Task TerminalAsync(ExecutionProviderChannel channel, string outcome, string reason)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await channel.PublishTerminalAsync(outcome, reason, timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}

internal sealed class MaaProgramFacts(ExecutionProviderBootstrap bootstrap, MaaWorkerProject project)
{
    private int sequence;
    internal async Task WriteAsync(string occurrence, bool succeeded)
    {
        if (sequence >= project.PreparationOccurrences.Count || project.PreparationOccurrences[sequence] != occurrence)
            throw new IOException("maa_program_fact_unbound");
        var text = JsonSerializer.Serialize(new { format = "nexus.maa.program-fact", version = 1,
            runId = bootstrap.Identity.RunId, attemptId = bootstrap.Identity.AttemptId, planDigest = bootstrap.Identity.PlanDigest,
            projectFingerprint = bootstrap.Project!.Fingerprint, consumerExtensionId = project.ConsumerExtensionId,
            taskId = project.BusinessId(occurrence), executionTaskId = occurrence, sequence = ++sequence,
            outcome = succeeded ? "succeeded" : "failed" });
        if (text.Length > 2048) throw new IOException("maa_program_fact_budget");
        await Console.Out.WriteLineAsync(text).ConfigureAwait(false);
        await Console.Out.FlushAsync().ConfigureAwait(false);
    }
}

internal static class MaaWorkerFacts
{
    internal static async Task WriteAsync(ExecutionProviderBootstrap bootstrap, MaaWorkerProject project,
        IReadOnlyList<MaaNativeTaskFact> facts)
    {
        var tasks = project.Tasks.ToDictionary(task => task.OccurrenceId, StringComparer.Ordinal);
        long sequence = 0, previous = 0;
        foreach (var fact in facts)
        {
            if (!tasks.TryGetValue(fact.OccurrenceId, out var task) || fact.SourceId != task.SourceId ||
                fact.Repetition < 1 || fact.Repetition > task.RepeatCount || fact.Status is not (3000 or 4000) ||
                fact.NativeTaskId <= previous || fact.NativeTaskId > 9007199254740991) throw new IOException("maa_native_fact_invalid");
            previous = fact.NativeTaskId;
            var text = JsonSerializer.Serialize(new { format = "nexus.maa.native-fact", version = 1,
                runId = bootstrap.Identity.RunId, attemptId = bootstrap.Identity.AttemptId, planDigest = bootstrap.Identity.PlanDigest,
                projectFingerprint = bootstrap.Project!.Fingerprint, consumerExtensionId = project.ConsumerExtensionId,
                taskId = project.BusinessId(fact.OccurrenceId), executionTaskId = fact.OccurrenceId, repetition = fact.Repetition,
                nativeTaskId = fact.NativeTaskId, status = fact.Status, sequence = ++sequence });
            if (text.Length > 2048) throw new IOException("maa_native_fact_budget");
            await Console.Out.WriteLineAsync(text).ConfigureAwait(false);
        }
        await Console.Out.FlushAsync().ConfigureAwait(false);
    }
}

internal sealed class MaaWorkerSecrets(ExecutionProjectReader reader)
{
    internal async ValueTask<MaaTaskPayload> PayloadAsync(MaaSessionItem task, CancellationToken cancellation)
    {
        using var payload = await ToJsonAsync(MaaJson.Read(Encoding.UTF8.GetBytes(task.Pipeline)), task.OccurrenceId, cancellation).ConfigureAwait(false);
        MaaTaskPayload? result = null;
        payload.Use(bytes => result = new MaaTaskPayload(bytes));
        return result ?? throw new MaaInputFailure("maa_password_payload_unavailable");
    }

    internal async ValueTask<MaaSecretPayload> ToJsonAsync(JsonObject template, string occurrenceId, CancellationToken cancellation)
    {
        var secrets = new Dictionary<string, SecretDraft>(StringComparer.Ordinal);
        byte[]? bytes = null;
        try
        {
            foreach (var key in MaaProtectedInput.Keys(template))
            {
                cancellation.ThrowIfCancellationRequested();
                secrets.Add(key, await reader.ReadSecretAsync(key, occurrenceId, cancellation).ConfigureAwait(false));
            }
            cancellation.ThrowIfCancellationRequested();
            var expanded = MaaProtectedPipeline.Resolve(template, key =>
            {
                cancellation.ThrowIfCancellationRequested();
                if (!secrets.TryGetValue(key, out var value)) throw new MaaInputFailure("maa_password_binding_unbound");
                string? text = null;
                value.Use(material => text = new string(material));
                return text ?? throw new MaaInputFailure("maa_password_unavailable");
            });
            bytes = MaaCompilationBundle.Serialize(expanded, MaaCompilationBundle.MaximumBundleBytes);
            cancellation.ThrowIfCancellationRequested();
            var payload = new MaaSecretPayload(bytes); bytes = null;
            return payload;
        }
        finally
        {
            foreach (var value in secrets.Values) value.Dispose();
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

internal delegate void MaaSecretBytes(ReadOnlySpan<byte> bytes);

internal sealed class MaaSecretPayload : IDisposable
{
    private readonly object gate = new();
    private byte[]? bytes;
    internal MaaSecretPayload(byte[] bytes) => this.bytes = bytes;

    internal void Use(MaaSecretBytes action)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(bytes is null, this);
            action(bytes);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (bytes is not { } previous) return;
            bytes = null; CryptographicOperations.ZeroMemory(previous);
        }
    }
    public override string ToString() => "[protected-json]";
}

internal sealed class MaaDeviceController(ExecutionDeviceClient client) : IMaaController
{
    private ulong _features;
    internal async Task ConfigureAsync(System.Text.Json.Nodes.JsonObject controller, CancellationToken cancellation)
    {
        if (MaaJson.Required(controller, "type") == "Adb")
        {
            var configured = await client.InvokeAsync(new() { Sequence = 1, Kind = "configure", CaptureMethod = "adb",
                MouseMethod = "adb", KeyboardMethod = "adb" }, cancellation).ConfigureAwait(false);
            if (!configured.Success) throw new IOException("maa_device_configuration_unavailable");
            _features = 0; return;
        }
        var methods = controller["win32"]!.AsObject();
        var capture = MaaJson.Required(methods, "screencap") switch {
            "PrintWindow" => "printWindow", "GDI" => "gdi", "ScreenDC" => "screenDc", "FramePool" => "framePool",
            _ => throw new MaaInputFailure("maa_controller_methods_unavailable") };
        static string Input(string value) => value switch {
            "SendMessage" => "sendMessage", "PostMessage" => "postMessage",
            "SendMessageWithCursorPos" => "sendMessageWithCursorPos", "Seize" => "seize",
            _ => throw new MaaInputFailure("maa_controller_methods_unavailable") };
        var response = await client.InvokeAsync(new() { Sequence = 1, Kind = "configure", CaptureMethod = capture,
            MouseMethod = Input(MaaJson.Required(methods, "mouse")), KeyboardMethod = Input(MaaJson.Required(methods, "keyboard")) }, cancellation).ConfigureAwait(false);
        if (!response.Success) throw new IOException("maa_device_configuration_unavailable");
        _features = 3;
    }
    public bool Connect(CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "connect" }, cancellation).Success;
    public bool Connected(CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "connected" }, cancellation).Success;
    public ulong Features(CancellationToken cancellation)
    {
        var response = Call(new() { Sequence = 1, Kind = "features" }, cancellation);
        // Maa applies its configured press duration when Win32 input exposes separate down and up callbacks.
        return response.Success && response.Features is >= 0 ? checked((ulong)response.Features.Value) | _features : throw new IOException("maa_device_features_unavailable");
    }
    public ReadOnlyMemory<byte> Capture(CancellationToken cancellation) => client.CaptureAsync(cancellation).GetAwaiter().GetResult();
    public bool Click(int x, int y, CancellationToken cancellation) =>
        Call(new() { Sequence = 1, Kind = "click", X = x, Y = y }, cancellation).Success;
    public bool Swipe(int x1, int y1, int x2, int y2, int milliseconds, CancellationToken cancellation) =>
        Call(new() { Sequence = 1, Kind = "swipe", X = x1, Y = y1, X2 = x2, Y2 = y2, DurationMilliseconds = milliseconds }, cancellation).Success;
    public bool Touch(int phase, int contact, int x, int y, int pressure, CancellationToken cancellation) =>
        Call(new() { Sequence = 1, Kind = "touch", Phase = phase, Contact = contact,
            X = phase == 2 ? null : x, Y = phase == 2 ? null : y, Pressure = phase == 2 ? null : pressure }, cancellation).Success;
    public bool Key(int phase, int code, CancellationToken cancellation) =>
        Call(new() { Sequence = 1, Kind = "key", Phase = phase, KeyCode = code }, cancellation).Success;
    public bool Text(string text, CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "text", Text = text }, cancellation).Success;
    public bool Scroll(int dx, int dy, CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "scroll", Dx = dx, Dy = dy }, cancellation).Success;
    public bool Move(int dx, int dy, CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "move", Dx = dx, Dy = dy }, cancellation).Success;
    public bool Inactive(CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "inactive" }, cancellation).Success;
    public bool StartApp(string intent, CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "startApp", Intent = intent }, cancellation).Success;
    public bool StopApp(string intent, CancellationToken cancellation) => Call(new() { Sequence = 1, Kind = "stopApp", Intent = intent }, cancellation).Success;
    public string? Shell(string command, long timeoutMilliseconds, CancellationToken cancellation)
    {
        var response = Call(new() { Sequence = 1, Kind = "shell", Command = command, TimeoutMilliseconds = timeoutMilliseconds }, cancellation);
        return response.Success ? response.Text : null;
    }
    private ExecutionDeviceResponse Call(ExecutionDeviceRequest request, CancellationToken cancellation) =>
        client.InvokeAsync(request, cancellation).GetAwaiter().GetResult();
    public ValueTask DisposeAsync() => client.DisposeAsync();
}
