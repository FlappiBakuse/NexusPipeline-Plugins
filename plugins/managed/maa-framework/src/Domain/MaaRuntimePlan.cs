using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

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

internal static class MaaPipeline
{
    internal static void Apply(JsonObject destination, JsonNode? source, bool deep, bool protectedExpansion)
    {
        if (source is null) return;
        if (!protectedExpansion) MaaProtectedInput.RequireOrdinary(source);
        foreach (var (name, node) in MaaJson.Object(source))
        {
            var fields = MaaJson.Object(node);
            if (destination[name] is not JsonObject target) destination[name] = target = new();
            foreach (var (field, value) in fields)
                if (deep && target[field] is JsonObject previous && value is JsonObject next) Merge(previous, next);
                else target[field] = value?.DeepClone();
        }
    }
    private static void Merge(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            if (target[key] is JsonObject previous && value is JsonObject next) Merge(previous, next);
            else target[key] = value?.DeepClone();
    }
    internal static JsonNode? Expand(JsonNode? template, IReadOnlyDictionary<string, JsonNode> values)
    {
        if (template is JsonObject record) return new JsonObject(record.Select(pair => KeyValuePair.Create(pair.Key, Expand(pair.Value, values))));
        if (template is JsonArray array) return new JsonArray(array.Select(value => Expand(value, values)).ToArray());
        if (template is not JsonValue scalar || !scalar.TryGetValue<string>(out var text)) return template?.DeepClone();
        if (values.Any(pair => MaaProtectedInput.IsDeferred(pair.Value) && Contains(text, pair.Key)))
        {
            var used = new JsonObject();
            foreach (var (key, value) in values.Where(pair => Contains(text, pair.Key))) used[key] = value.DeepClone();
            foreach (var (key, value) in used)
                if (text == "{" + key + "}" || text == Suffix(key)) return value!.DeepClone();
            return new JsonObject { ["$maaExpansion"] = new JsonObject { ["text"] = text, ["values"] = used } };
        }
        var tokens = values.OrderByDescending(pair => pair.Key.Length)
            .SelectMany(pair => new[] { (Text: "{" + pair.Key + "}", Value: pair.Value), (Text: Suffix(pair.Key), Value: pair.Value) }).ToArray();
        foreach (var token in tokens)
            if (text == token.Text) return token.Value.DeepClone();
        var result = new StringBuilder();
        // Agent expressions and regular expressions own braces outside the declared inputs; inserted values are literal.
        for (var offset = 0; offset < text.Length;)
        {
            var token = tokens.FirstOrDefault(candidate => text.AsSpan(offset).StartsWith(candidate.Text, StringComparison.Ordinal));
            if (token.Text is null) { result.Append(text[offset++]); continue; }
            result.Append(token.Value is JsonValue field && field.TryGetValue<string>(out var literal) ? literal : token.Value.ToJsonString());
            offset += token.Text.Length;
        }
        return JsonValue.Create(result.ToString());
    }
    private static string Suffix(string key)
    {
        var dot = key.IndexOf('.');
        return dot < 0 ? "{" + key + "}" : "{" + key[..dot] + "}" + key[dot..];
    }
    private static bool Contains(string text, string key) => text.Contains("{" + key + "}", StringComparison.Ordinal) ||
        text.Contains(Suffix(key), StringComparison.Ordinal);
}
