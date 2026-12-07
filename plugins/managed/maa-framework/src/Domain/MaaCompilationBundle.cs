using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed record MaaCompilationSelection(string InterfacePath, string ClientKind, string Language, MaaImportSelection Source)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Profile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Preset { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MaaRuntimeSelection? Runtime { get; init; }
}
internal sealed record MaaCompilationBundle(byte[] Artifact, string ArtifactSha256, byte[] Index, string IndexSha256, byte[] Execution, string ExecutionSha256,
    MaaProjectionArtifact Pi, string SourceFingerprint, string? SemanticFingerprint, string SnapshotFingerprint,
    bool CanExecute, MaaCompilationDiagnostic[] BlockingDiagnostics, MaaSemanticPlan? Semantic,
    MaaCompilationState State, MaaCompilationSelection Selection, MaaConfigBinding[] ConfigurationBindings)
{
    internal const int MaximumExecutionBytes = 262144;
    internal const int MaximumBundleBytes = 32 * 1024 * 1024;

    internal static MaaCompilationBundle Build(MaaSourceSet sources, MaaCompilationSelection selection,
        int maximumExecutionBytes, CancellationToken cancellationToken)
    {
        RequireSelection(selection, maximumExecutionBytes);
        cancellationToken.ThrowIfCancellationRequested();
        return Build(Prepare(sources, selection, cancellationToken), sources, selection, maximumExecutionBytes, cancellationToken);
    }

    internal static MaaCompilationBundle Build(MaaCompilationState state, MaaSourceSet sources, MaaCompilationSelection selection,
        int maximumExecutionBytes, CancellationToken cancellationToken)
    {
        RequireSelection(selection, maximumExecutionBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var (project, profile, semantic, diagnostics) = state;
        var snapshotFingerprint = sources.SnapshotFingerprint;
        var semanticFingerprint = semantic?.Fingerprint;
        var bindings = sources.ConfigurationBindings;
        var pi = MaaCompactProjection.Build(project, maximumViewBytes: 524288);
        var profileJson = JsonSerializer.SerializeToNode(profile)!.AsObject();
        profileJson.Add("SourceSnapshot", profile.SourceSnapshot.DeepClone());
        var semanticJson = semantic is null ? null : JsonSerializer.SerializeToNode(semantic)!.AsObject();
        var artifact = Serialize(new {
            kind = "maa-internal-compilation", version = 1, selection,
            snapshotFingerprint, snapshotSources = sources.SnapshotProofs,
            sourceFingerprint = profile.SourceFingerprint, compilationFingerprint = project.CompilationFingerprint,
            semanticFingerprint, canExecute = semantic is not null, blockingDiagnostics = diagnostics,
            configurationBindings = bindings,
            pi = new { artifact = Reference(pi.Artifact.Length, pi.ArtifactSha256), view = Reference(pi.View.Length, pi.ViewSha256),
                pages = pi.Pages.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => Reference(pair.Value.Length, pair.Key)).ToArray() },
            profile = profileJson, semantic = semanticJson }, MaximumBundleBytes);
        var artifactSha = Hash(artifact);
        var execution = MaaExecutionProjection.Build(artifactSha, snapshotFingerprint, project, profile, semantic, diagnostics, bindings, maximumExecutionBytes);
        var executionSha = Hash(execution);
        var index = Serialize(new { kind = "maa-internal-compilation-index", version = 1,
            artifact = Reference(artifact.Length, artifactSha), execution = Reference(execution.Length, executionSha),
            piView = Reference(pi.View.Length, pi.ViewSha256),
            sourceFingerprint = profile.SourceFingerprint, compilationFingerprint = project.CompilationFingerprint,
            semanticFingerprint, canExecute = semantic is not null, snapshotFingerprint }, 65536);
        var result = new MaaCompilationBundle(artifact, artifactSha, index, Hash(index), execution, executionSha, pi,
            profile.SourceFingerprint, semanticFingerprint, snapshotFingerprint, semantic is not null, diagnostics, semantic,
            state, selection, bindings);
        result.RequireBudget(maximumExecutionBytes); cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static void RequireSelection(MaaCompilationSelection selection, int maximumExecutionBytes)
    {
        if (maximumExecutionBytes is < 1 or > MaximumExecutionBytes || selection is null || selection.Source is null ||
            string.IsNullOrEmpty(selection.Language) || selection.Language.Length > 128 || selection.Language.Any(char.IsControl))
            throw new MaaInputFailure("maa_compilation_selection_invalid");
    }

    internal static MaaCompilationState Prepare(MaaSourceSet sources, MaaCompilationSelection selection, CancellationToken cancellation)
    {
        var project = new MaaPiCompiler(sources, selection.ClientKind).Compile(selection.InterfacePath, selection.Language, cancellation);
        var rules = new MaaCompilationPolicy(true); var profile = new MaaProjectImport(sources, project, rules).Import(selection.Source);
        if (selection.Profile is not null || selection.Preset is not null) rules.RevalidateProfile();
        if (selection.Preset is not null) profile = MaaPreset.Apply(project, profile, selection.Preset);
        if (selection.Profile is not null) profile = MaaProfileDraft.Apply(project, profile, selection.Profile, rules);
        MaaSemanticPlan? semantic = null;
        if (rules.Diagnostics.Length == 0)
        {
            try { semantic = MaaSemanticCompiler.Compile(project, profile, cancellation, selection.Runtime); }
            catch (MaaBusinessFailure failure) { rules.Block(failure.Code, "semantic"); }
            if (semantic is { Programs.Length: > 0 } && selection.Runtime?.NativeDirectory is null)
            {
                rules.Block("maa_project_runtime_selection_required", "runtime"); semantic = null;
            }
        }
        return new(project, profile, semantic, rules.Diagnostics);
    }

    private void RequireBudget(int maximumExecutionBytes)
    {
        var contents = new[] { (ArtifactSha256, Artifact.Length), (IndexSha256, Index.Length),
            (ExecutionSha256, Execution.Length), (Pi.ArtifactSha256, Pi.Artifact.Length), (Pi.ViewSha256, Pi.View.Length) };
        if (Artifact.Length < 1 || Index.Length is < 1 or > 65536 || Execution.Length < 1 || Execution.Length > maximumExecutionBytes ||
            contents.Concat(Pi.Pages.Select(page => (page.Key, page.Value.Length)))
                .DistinctBy(content => content.Item1).Sum(content => (long)content.Item2) > MaximumBundleBytes)
            throw new MaaInputFailure("maa_compilation_bundle_budget");
    }
    internal static JsonObject Reference(ReadOnlyMemory<byte> bytes) => Reference(bytes.Length, Hash(bytes.Span));
    internal static JsonObject Reference(int bytes, string sha256) => new() { ["sha256"] = sha256, ["bytes"] = bytes };
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static byte[] Serialize<T>(T value, int maximumBytes)
    {
        using var output = new BudgetStream(maximumBytes);
        JsonSerializer.Serialize(output, value); return output.ToArray();
    }
    private sealed class BudgetStream(int maximumBytes) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) { Require(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Require(buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value) { Require(1); base.WriteByte(value); }
        private void Require(int count)
        { if (Length + count > maximumBytes) throw new MaaInputFailure("maa_compilation_serialization_budget"); }
    }
}

internal sealed class MaaBusinessFailure(string code) : MaaInputFailure(code);
internal sealed record MaaCompilationDiagnostic(string Code, string Stage, string? Detail);
internal sealed class MaaCompilationPolicy(bool readOnly)
{
    private readonly List<MaaCompilationDiagnostic> blocking = [];
    internal MaaCompilationDiagnostic[] Diagnostics => blocking.ToArray();
    internal void RevalidateProfile() => blocking.RemoveAll(issue => issue.Code is "maa_enabled_task_unmapped" or "maa_controller_not_supported");
    internal void Block(string code, string stage)
    {
        if (!readOnly) throw new MaaBusinessFailure(code);
        var split = code.IndexOf(':');
        var issue = new MaaCompilationDiagnostic(split < 0 ? code : code[..split], stage, split < 0 ? null : code[(split + 1)..]);
        if (issue.Code.Length is < 1 or > 120 || issue.Detail?.Length > 4096) throw new MaaInputFailure("maa_diagnostic_invalid");
        if (!blocking.Contains(issue)) blocking.Add(issue);
        if (blocking.Count > 256) throw new MaaInputFailure("maa_diagnostic_budget");
    }
}
internal sealed record MaaCompilationState(MaaPiProject Project, MaaImportedProfile Profile, MaaSemanticPlan? Semantic,
    MaaCompilationDiagnostic[] Diagnostics);

internal static class MaaExecutionProjection
{
    internal static byte[] Build(string artifactSha256, string snapshotFingerprint, MaaPiProject project,
        MaaImportedProfile profile, MaaSemanticPlan? semantic, MaaCompilationDiagnostic[] diagnostics, MaaConfigBinding[] bindings, int maximumBytes)
    {
        var compiled = semantic?.Tasks.Select((task, index) => (task, index)).ToDictionary(item => item.task.OccurrenceId, StringComparer.Ordinal);
        object Row(MaaTaskOccurrence task, int index, bool pretask)
        {
            object? submission = null;
            if (semantic is not null && !pretask && task.Enabled)
            {
                if (!compiled!.TryGetValue(task.Id, out var item) || item.task.SourceId != task.SourceId || item.task.Name != task.Name ||
                    item.task.Entry != task.Entry || item.task.Order != task.Order || item.task.RepeatCount != task.RepeatCount)
                    throw new MaaInputFailure("maa_compilation_task_unbound");
                submission = new { item.task.Kind, Pipeline = Part(item.task.Pipeline, "/semantic/Tasks/" + Position(item.index) + "/Pipeline") };
            }
            var pointer = "/profile/" + (pretask ? "Pretasks" : "Tasks") + "/" + Position(index);
            return new { task.Id, task.SourceId, task.Name, task.Entry, task.Order, task.Enabled, task.RepeatCount, task.Role,
                task.Origin, task.DefinitionKnown,
                Options = Part(task.Options, pointer + "/Options"), Pipeline = Part(task.Pipeline, pointer + "/Pipeline"), Compiled = submission };
        }
        var result = MaaCompilationBundle.Serialize(new {
            format = "maa-internal-execution", version = 1, artifactSha256, snapshotFingerprint,
            compilationFingerprint = project.CompilationFingerprint, sourceFingerprint = profile.SourceFingerprint,
            semanticFingerprint = semantic?.Fingerprint, canExecute = semantic is not null, blockingDiagnostics = diagnostics,
            configurationBindings = bindings, profile.Kind, profile.InstanceId, profile.SourceSchema, profile.Inheritance,
            profile.Controller, profile.Resource,
            Tasks = profile.Tasks.Select((task, index) => Row(task, index, false)).ToArray(),
            Pretasks = profile.Pretasks.Select((task, index) => Row(task, index, true)).ToArray(),
            ControllerOptions = Part(profile.ControllerOptions, "/profile/ControllerOptions"),
            ResourceOptions = Part(profile.ResourceOptions, "/profile/ResourceOptions"),
            GlobalOptions = Part(profile.GlobalOptions, "/profile/GlobalOptions"),
            Connection = Part(profile.Connection, "/profile/Connection"),
            ControllerDefinition = semantic is null ? null : Part(semantic.Controller, "/semantic/Controller"),
            ResourceDefinition = semantic is null ? null : Part(semantic.Resource, "/semantic/Resource"),
            Agent = semantic is null ? null : Part(semantic.Agent, "/semantic/Agent"), ResourcePaths = MaaSemanticCompiler.Resources(project, profile) }, maximumBytes);
        if (result.Length > maximumBytes) throw new MaaInputFailure("maa_compilation_execution_budget:" + result.Length);
        return result;
    }
    private static JsonObject Part(JsonNode? node, string pointer)
    {
        var reference = MaaCompilationBundle.Reference(JsonSerializer.SerializeToUtf8Bytes(node));
        reference.Add("pointer", pointer); return reference;
    }
    private static string Position(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed record MaaProjectionBinding(string Pointer, string Sha256, int Bytes);
internal sealed record MaaProjectionArtifact(byte[] Artifact, string ArtifactSha256, byte[] View, string ViewSha256,
    string CompilationFingerprint, MaaProjectionBinding[] Bindings, IReadOnlyDictionary<string, byte[]> Pages);

internal static class MaaCompactProjection
{
    internal const int MaximumViewBytes = 524288;
    internal static MaaProjectionArtifact Build(MaaPiProject project, int maximumViewBytes)
    {
        if (maximumViewBytes is < 1 or > MaximumViewBytes || project.SourceFingerprint != MaaSourceSet.Hash(project.Sources))
            throw new MaaInputFailure("maa_projection_binding_invalid");
        var declaration = MaaJson.Clone(project.Declaration); var bindings = new List<MaaProjectionBinding>();
        Extract(declaration, "", bindings, 0);
        var fingerprint = project.CompilationFingerprint;
        var artifact = JsonSerializer.SerializeToUtf8Bytes(new {
            kind = "maa-internal-full-project", project.InterfacePath, project.ClientKind, project.SourceFingerprint,
            compilationFingerprint = fingerprint, project.Sources, declaration = project.Declaration, translations = project.Translations });
        if (artifact.Length > 32 * 1024 * 1024) throw new MaaInputFailure("maa_projection_artifact_budget");
        var artifactHash = Hash(artifact);
        var pages = new MaaProjectionPages();
        var view = JsonSerializer.SerializeToUtf8Bytes(new {
            kind = "maa-internal-compact-project", project.InterfacePath, project.ClientKind, project.SourceFingerprint,
            compilationFingerprint = fingerprint, project.Sources, artifact = new { sha256 = artifactHash, bytes = artifact.Length },
            metadata = pages.Encode(declaration, depth: 0), translations = pages.Encode(project.Translations, depth: 0),
            externalized = pages.Encode(JsonSerializer.SerializeToNode(bindings), depth: 0) });
        if (view.Length > maximumViewBytes) throw new MaaInputFailure("maa_projection_view_budget:" + view.Length);
        return new(artifact, artifactHash, view, Hash(view), fingerprint, bindings.ToArray(), pages.Contents);
    }
    private static void Extract(JsonNode? node, string pointer, List<MaaProjectionBinding> bindings, int depth)
    {
        if (depth > 64) throw new MaaInputFailure("maa_projection_depth");
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                var path = pointer + "/" + Escape(pair.Key);
                if (pair.Key == "pipeline_override" && pair.Value is not null)
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(pair.Value);
                    if (bytes.Length >= 256)
                    { bindings.Add(new(path, Hash(bytes), bytes.Length)); obj.Remove(pair.Key); continue; }
                }
                Extract(pair.Value, path, bindings, depth + 1);
            }
        }
        else if (node is JsonArray array)
            for (var index = 0; index < array.Count; index++) Extract(array[index], pointer + "/" + index, bindings, depth + 1);
    }
    private static string Escape(string value) => value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

internal sealed class MaaProjectionPages
{
    internal const int MaximumPageBytes = 65536;
    internal readonly Dictionary<string, byte[]> Contents = new(StringComparer.Ordinal);
    internal JsonObject Encode(JsonNode? value, int depth)
    {
        if (depth > 64) throw new MaaInputFailure("maa_projection_depth");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length <= 8192) return new() { ["kind"] = "inline", ["value"] = value?.DeepClone() };
        if (value is JsonObject obj)
            return Container("object", obj.Select(pair => (JsonNode)new JsonObject { ["name"] = pair.Key, ["node"] = Encode(pair.Value, depth + 1) }));
        if (value is JsonArray array) return Container("array", array.Select(item => (JsonNode)Encode(item, depth + 1)));
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            var pieces = new List<JsonNode>(); var current = new StringBuilder();
            foreach (var rune in text.EnumerateRunes())
            { current.Append(rune.ToString()); if (current.Length >= 1024) { pieces.Add(JsonValue.Create(current.ToString())!); current.Clear(); } }
            if (current.Length > 0) pieces.Add(JsonValue.Create(current.ToString())!);
            return Container("string", pieces);
        }
        throw new MaaInputFailure("maa_projection_scalar_budget");
    }
    private JsonObject Container(string kind, IEnumerable<JsonNode> values)
    {
        var references = new JsonArray(); var page = new JsonArray(); var count = 0; var size = 2;
        void Save()
        {
            if (page.Count == 0) return;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(page); var sha = Hash(bytes);
            if (bytes.Length > MaximumPageBytes) throw new MaaInputFailure("maa_projection_page_budget");
            if (!Contents.ContainsKey(sha)) Contents.Add(sha, bytes);
            if (Contents.Count > 4096 || Contents.Values.Sum(item => (long)item.Length) > 32 * 1024 * 1024)
                throw new MaaInputFailure("maa_projection_pages_budget");
            references.Add(new JsonObject { ["sha256"] = sha, ["bytes"] = bytes.Length, ["count"] = page.Count });
            page = new(); size = 2;
        }
        foreach (var value in values)
        {
            var itemSize = JsonSerializer.SerializeToUtf8Bytes(value).Length;
            if (size + itemSize + 1 > MaximumPageBytes) Save();
            page.Add(value); size += itemSize + 1; count++;
        }
        Save(); return new() { ["kind"] = kind, ["count"] = count, ["pages"] = references };
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
