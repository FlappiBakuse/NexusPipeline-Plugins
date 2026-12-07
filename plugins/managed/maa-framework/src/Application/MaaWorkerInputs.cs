using System.Text.Json;
using NexusPipeline.Extensibility.Execution;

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
