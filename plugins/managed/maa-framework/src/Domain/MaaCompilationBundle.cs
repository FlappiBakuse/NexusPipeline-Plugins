using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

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
    bool CanExecute, MaaCompilationDiagnostic[] BlockingDiagnostics, MaaSemanticPlan? Semantic)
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
            profile.SourceFingerprint, semanticFingerprint, snapshotFingerprint, semantic is not null, diagnostics, semantic);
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
