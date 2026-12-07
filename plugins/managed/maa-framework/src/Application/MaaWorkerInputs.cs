using NexusPipeline.Extensibility.Execution;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaWorkerInputs : IMaaSessionInputs
{
    private readonly ExecutionWorkDirectory workspace;
    public string RuntimeLibrary => Path.Combine(NativeDirectory, "MaaFramework.dll");
    public string LogDirectory { get; }
    internal string NativeDirectory { get; }
    internal IReadOnlyList<RuntimeFile> NativeFiles { get; }
    internal string AgentLibrary => Path.Combine(NativeDirectory, "MaaAgentClient.dll");
    public IReadOnlyList<string> ResourceDirectories { get; }

    internal MaaWorkerInputs(string package, ExecutionWorkDirectory workspace, MaaFrozenResources resources, MaaRuntimePlan? plan)
    {
        this.workspace = workspace;
        workspace.RequireHeld();
        ResourceDirectories = resources.Directories;
        var selected = plan?.Runtime?.NativeDirectory;
        NativeDirectory = MaaNativePath.Capture(selected is null ? Path.Combine(package, "runtime/win-x64")
            : Path.Combine(resources.ProjectRoot, selected), true);
        NativeFiles = selected is null
            ? JsonSerializer.Deserialize<RuntimeLock>(File.ReadAllBytes(Path.Combine(NativeDirectory, "runtime-lock.json")),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Files
            : Directory.EnumerateFiles(NativeDirectory, "*.dll").Select(path => {
                var name = Path.GetFileName(path);
                var proof = resources.File(selected + "/" + name);
                return new RuntimeFile(name, proof.Bytes, proof.Sha256);
            }).ToArray();
        if (plan?.Programs.Any(program => program.Kind == "agent") == true && !File.Exists(AgentLibrary))
            throw new IOException("maa_agent_library_missing");
        LogDirectory = Path.Combine(workspace.OutputDirectory, "logs");
        Directory.CreateDirectory(LogDirectory);
    }

    public void RequireCurrent() => workspace.RequireHeld();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed record RuntimeLock(RuntimeFile[] Files);
    internal sealed record RuntimeFile(string Name, long SizeBytes, string Sha256);
}

internal sealed class MaaWorkerOutput : IMaaOutputScope
{
    private readonly ExecutionWorkDirectory workspace;
    private readonly List<FileStream> files = [];
    private MaaOutputSnapshot? snapshot;
    private bool disposed;
    public string Root => workspace.OutputDirectory;
    internal MaaWorkerOutput(ExecutionWorkDirectory workspace)
    {
        this.workspace = workspace; workspace.RequireCurrent();
        Directory.CreateDirectory(Path.Combine(Root, "screencap"));
    }
    public void RequireCurrent()
    { ObjectDisposedException.ThrowIf(disposed, this); workspace.RequireHeld(); }
    public ValueTask<MaaOutputSnapshot> FreezeAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested(); RequireCurrent();
        if (snapshot is not null) return ValueTask.FromResult(snapshot);
        if (Directory.EnumerateFileSystemEntries(Root).Any(path => Path.GetFileName(path) is not ("logs" or "screencap")) ||
            Directory.EnumerateFileSystemEntries(Path.Combine(Root, "logs")).Any()) throw new IOException("maa_output_unknown_member");
        var result = new List<MaaOutputFile>(); long total = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(Path.Combine(Root, "screencap")).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); RequireCurrent();
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("maa_output_link_rejected");
            var name = Path.GetFileName(path);
            var match = Regex.Match(name, @"^\d{4}\.\d{2}\.\d{2}-\d{2}\.\d{2}\.\d{2}\.\d{1,3}_(?<node>.+)\.png$", RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
            if (!match.Success) throw new IOException("maa_output_name_rejected");
            MaaScreencapPolicy.Name(match.Groups["node"].Value);
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); files.Add(file); total += file.Length;
            if (result.Count >= 128 || file.Length is < 33 or > 8388608 || total > 64L * 1024 * 1024) throw new IOException("maa_output_quota_exceeded");
            var header = new byte[8]; file.ReadExactly(header);
            if (!header.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw new IOException("maa_output_png_invalid");
            file.Position = 0; result.Add(new(name, file.Length, Convert.ToHexStringLower(SHA256.HashData(file)))); file.Position = 0;
        }
        RequireCurrent(); snapshot = new(result.ToArray(), total, true, true, false);
        return ValueTask.FromResult(snapshot);
    }
    public ValueTask DisposeAsync()
    {
        if (disposed) return ValueTask.CompletedTask; disposed = true;
        foreach (var file in files) file.Dispose(); files.Clear();
        return ValueTask.CompletedTask;
    }
}

internal sealed class MaaProgramInputs : IAsyncDisposable
{
    private readonly MaaRuntimePlan plan;
    private readonly MaaFrozenResources resources;
    private readonly MaaWorkerInputs inputs;
    private readonly MaaWorkerSecrets secrets;
    private readonly string directory;
    private readonly MaaProgramSpec[] programs;
    private readonly HashSet<string> libraryDirectories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MaaProgramProcess> preparation = [];
    private bool disposed;

    internal MaaProgramInputs(MaaRuntimePlan plan, MaaFrozenResources resources, MaaWorkerInputs inputs, MaaWorkerSecrets secrets,
        bool initialize)
    {
        this.plan = plan; this.resources = resources; this.inputs = inputs; this.secrets = secrets;
        programs = plan.Programs.Where(program => !initialize || program.Kind == "pretask").ToArray();
        directory = Path.GetDirectoryName(Path.Combine(resources.ProjectRoot, plan.InterfacePath.Replace('/', Path.DirectorySeparatorChar)))!;
        foreach (var program in programs)
        {
            var executable = Path.Combine(resources.ProjectRoot, program.Executable);
            var name = Path.GetFileNameWithoutExtension(executable);
            if (!name.StartsWith("python", StringComparison.OrdinalIgnoreCase) && !name.Equals("uv", StringComparison.OrdinalIgnoreCase))
                BindLibraries(Path.GetDirectoryName(executable)!);
        }
    }
    internal MaaAgentSession? Agents()
    {
        var agents = programs.Where(item => item.Kind == "agent").ToArray();
        return agents.Length == 0 ? null : new(inputs.AgentLibrary,
            agents.Select(program => new MaaAgentLaunch(program.Identifier, program.TimeoutMilliseconds,
                (identifier, token) => StartAsync(program, identifier, token))).ToArray(), inputs.RequireCurrent);
    }
    internal async Task RunPretasksAsync(IReadOnlyList<string> occurrenceIds, CancellationToken cancellation,
        Func<string, bool, Task>? publish, bool retainChildren)
    {
        var selectedPrograms = occurrenceIds.Select(id => programs.SingleOrDefault(item => item.Kind == "pretask" && item.OccurrenceId == id)
            ?? throw new MaaInputFailure("maa_initialization_selection_unbound")).ToArray();
        if (occurrenceIds.Distinct(StringComparer.Ordinal).Count() != occurrenceIds.Count) throw new MaaInputFailure("maa_initialization_selection_unbound");
        foreach (var program in selectedPrograms)
        {
            var process = await StartAsync(program, null, cancellation).ConfigureAwait(false);
            preparation.Add(process);
            var succeeded = await process.WaitAsync(TimeSpan.FromMilliseconds(program.TimeoutMilliseconds), cancellation, !retainChildren).ConfigureAwait(false) == 0;
            if (publish is not null) await publish(program.OccurrenceId, succeeded).ConfigureAwait(false);
            if (!succeeded)
                throw new IOException("maa_pretask_failed");
            if (!retainChildren) { await process.DisposeAsync().ConfigureAwait(false); preparation.Remove(process); }
        }
    }
    private async ValueTask<MaaProgramProcess> StartAsync(MaaProgramSpec program, string? identifier, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var executable = resources.VerifyProgram(program.Executable); var arguments = program.Arguments.ToList();
        if (program.ScriptIndex is { } index) arguments[index] = resources.VerifyProgram(arguments[index]);
        var environment = EnvironmentFor(program, executable);
        MaaProgramProcess Start()
        {
            cancellation.ThrowIfCancellationRequested();
            return new(executable, arguments, directory, environment, inputs.RequireCurrent);
        }
        if (identifier is not null) arguments.Add(identifier);
        if (program.Options is null) return Start();
        if (program.Kind != "pretask") throw new MaaInputFailure("maa_program_secret_scope_invalid");
        using var payload = await secrets.ToJsonAsync(program.Options, program.OccurrenceId, cancellation).ConfigureAwait(false);
        MaaProgramProcess? process = null;
        payload.Use(bytes => {
            arguments.Add(new UTF8Encoding(false, true).GetString(bytes));
            try { process = Start(); }
            finally { arguments.RemoveAt(arguments.Count - 1); }
        });
        return process ?? throw new IOException("maa_program_start_failed");
    }
    private Dictionary<string, string> EnvironmentFor(MaaProgramSpec program, string executable)
    {
        var resource = plan.Resource; resource["path"] = new JsonArray(resources.Directories.Select(path => (JsonNode)JsonValue.Create(path)!).ToArray());
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["PI_INTERFACE_VERSION"] = "v2.10.2", ["PI_CLIENT_NAME"] = "NexusPipeline", ["PI_CLIENT_VERSION"] = "0.18.0",
            ["PI_CLIENT_MAAFW_VERSION"] = "5.14.3", ["PI_CONTROLLER"] = plan.Controller.ToJsonString(), ["PI_RESOURCE"] = resource.ToJsonString(),
            ["PYTHONIOENCODING"] = "utf-8", ["PYTHONUTF8"] = "1", ["PYTHONNOUSERSITE"] = "1", ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["PYTHONPATH"] = "" };
        if (Path.GetFileNameWithoutExtension(executable).Equals("uv", StringComparison.OrdinalIgnoreCase))
        {
            var local = Path.Combine(directory, ".venv");
            _ = resources.File(Path.GetRelativePath(resources.ProjectRoot, Path.Combine(local, "Scripts/python.exe")).Replace('\\', '/'));
            result["UV_NO_SYNC"] = "1"; result["UV_OFFLINE"] = "1"; result["UV_PYTHON_DOWNLOADS"] = "never";
            result["UV_PROJECT_ENVIRONMENT"] = local; result["UV_NO_CACHE"] = "1";
        }
        return result;
    }
    private void BindLibraries(string target)
    {
        if (!libraryDirectories.Add(target)) return;
        foreach (var file in inputs.NativeFiles)
        {
            var original = Path.Combine(inputs.NativeDirectory, file.Name);
            var path = Path.Combine(target, file.Name);
            if (path.Equals(original, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(path))
            {
                var existing = resources.File(Path.GetRelativePath(resources.ProjectRoot, path).Replace('\\', '/'));
                if (existing.Bytes != file.SizeBytes || existing.Sha256 != file.Sha256)
                    throw new IOException("maa_program_native_combination_changed");
            }
            else if (!CreateHardLink(MaaNativePath.Vendor(path), MaaNativePath.Vendor(original), 0))
                throw new IOException("maa_program_native_alias_failed");
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        foreach (var process in preparation) await process.DisposeAsync().ConfigureAwait(false);
        preparation.Clear(); disposed = true;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLink(string path, string existing, nint reserved);
}
