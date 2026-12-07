using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaRuntimePlan(MaaSemanticPlan semantic, MaaRuntimeSelection? runtime, string interfacePath)
{
    internal string Fingerprint => semantic.Fingerprint;
    internal JsonObject Controller => MaaJson.Clone(semantic.Controller);
    internal JsonObject Resource => MaaJson.Clone(semantic.Resource);
    internal IReadOnlyList<string> ResourcePaths => semantic.ResourcePaths;
    internal MaaProgramSpec[] Programs => semantic.Programs;
    internal MaaRuntimeSelection? Runtime { get; } = runtime;
    internal string InterfacePath { get; } = interfacePath;

    internal static MaaRuntimePlan Read(ReadOnlyMemory<byte> artifact, JsonElement view, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (artifact.Length is < 1 or > MaaCompilationBundle.MaximumBundleBytes ||
            view.GetProperty("format").GetString() != "maa-internal-execution" ||
            !view.GetProperty("canExecute").GetBoolean() ||
            view.GetProperty("artifactSha256").GetString() != MaaCompilationBundle.Hash(artifact.Span))
            throw new MaaInputFailure("maa_runtime_plan_unbound");
        using var document = JsonDocument.Parse(artifact);
        var root = document.RootElement;
        var selection = root.GetProperty("selection").Deserialize<MaaCompilationSelection>()
            ?? throw new MaaInputFailure("maa_runtime_selection_invalid");
        var semantic = root.GetProperty("semantic").Deserialize<MaaSemanticPlan>()
            ?? throw new MaaInputFailure("maa_runtime_plan_blocked");
        return new(semantic, selection.Runtime, selection.InterfacePath);
    }

    internal MaaCompiledTask[] Select(IReadOnlyList<string> occurrenceIds)
    {
        var selected = occurrenceIds.ToHashSet(StringComparer.Ordinal);
        var tasks = semantic.Tasks.Where(task => selected.Contains(task.OccurrenceId)).ToArray();
        if (tasks.Length == 0 || tasks.Length != occurrenceIds.Count)
            throw new MaaInputFailure("maa_runtime_selection_unmapped");
        return tasks;
    }
}

internal sealed record MaaRuntimeSelection(string? NativeDirectory, IReadOnlyDictionary<string, string> Executables, string[] Directories)
{
    internal static MaaRuntimeSelection? Read(JsonNode? node)
    {
        if (node is null) return null;
        var value = MaaJson.Object(node);
        if (value.Any(pair => pair.Key is not ("NativeDirectory" or "Executables" or "Directories")))
            throw new MaaInputFailure("maa_runtime_selection_unknown");
        var directory = value["NativeDirectory"] is null ? null : MaaSourceSet.Normalize(MaaJson.Required(value, "NativeDirectory"));
        var paths = MaaJson.Strings(value["Directories"]).Select(MaaSourceSet.Normalize).ToArray();
        var executables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in value["Executables"] is null ? new JsonObject() : MaaJson.Object(value["Executables"]))
        {
            if (entry.Key.Length is < 1 or > 4096 || entry.Key.Any(char.IsControl) || entry.Value is not JsonValue scalar ||
                !scalar.TryGetValue<string>(out var path)) throw new MaaInputFailure("maa_program_binding_invalid");
            executables.Add(entry.Key, MaaSourceSet.Normalize(path));
        }
        if (paths.Length > 32 || paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length || executables.Count > 32)
            throw new MaaInputFailure("maa_runtime_selection_budget");
        return new(directory, executables, paths);
    }
}
