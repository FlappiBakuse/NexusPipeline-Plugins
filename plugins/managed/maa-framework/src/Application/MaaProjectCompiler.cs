using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using NexusPipeline.Extensibility.Compilation;
using NexusPipeline.Extensibility.Lifecycle;

[assembly: InternalsVisibleTo("NexusPipeline.MaaWorker")]

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaProjectCompiler : IProjectCompiler
{
    internal static ValueTask RegisterAsync(ICompilerRegistration? registration, CancellationToken cancellation)
        => (registration ?? throw new IOException("maa_compiler_registration_unavailable")).RegisterAsync("project", new MaaProjectCompiler(), cancellation);
    public async ValueTask<JsonElement> DiscoverAsync(ISelectedSource source, JsonElement selection, CancellationToken cancellationToken)
    {
        try
        {
            var choice = MaaCompilerChoice.Read(selection, false); var files = new MaaSelectedFiles(source, cancellationToken);
            await MaaSourceCapture.CaptureDiscoveryAsync(files, choice);
            var candidates = MaaProjectDiscovery.Discover(files.Snapshot(), choice.InterfacePath);
            return JsonSerializer.SerializeToElement(candidates);
        }
        catch (MaaInputFailure error) { throw ProjectInputError(error); }
    }
    public async ValueTask<CompilationResult> CompileAsync(ISelectedSource source, JsonElement selection, CancellationToken cancellationToken)
    {
        try
        {
            var choice = MaaCompilerChoice.Read(selection, true); var files = new MaaSelectedFiles(source, cancellationToken);
            var bundle = await MaaSourceCapture.CompileAsync(files,
                new MaaCompilationSelection(choice.InterfacePath!, choice.ClientKind, choice.Language, choice.Source!)
                    { Profile = choice.Profile, Preset = choice.Preset, Runtime = choice.Runtime }, choice.SourcePreview, cancellationToken);
            return choice.SourcePreview ? MaaCompilerAssets.CreateSourcePreview(bundle) : MaaCompilerAssets.Create(bundle, files);
        }
        catch (MaaInputFailure error) { throw ProjectInputError(error); }
    }

    private static IOException ProjectInputError(MaaInputFailure error) => new(
        error.Code.StartsWith("maa_saved_configuration_required", StringComparison.Ordinal)
            ? "project_maa_saved_configuration_required" : "project_maa_input_invalid", error);
}

internal sealed record MaaCompilerChoice(string? InterfacePath, string ClientKind, string Language, MaaImportSelection? Source)
{
    public JsonObject? Profile { get; init; }
    public string? Preset { get; init; }
    public MaaRuntimeSelection? Runtime { get; init; }
    public bool SourcePreview { get; init; }
    internal static MaaCompilerChoice Read(JsonElement selection, bool compile)
    {
        var node = MaaJson.Read(JsonSerializer.SerializeToUtf8Bytes(selection));
        if (node.Any(pair => pair.Key is not ("InterfacePath" or "ClientKind" or "Language" or "Source" or "Profile" or "Preset" or "Runtime" or "SourcePreview")))
            throw new MaaInputFailure("maa_compiler_selection_unknown");
        var sourcePreview = node.ContainsKey("SourcePreview");
        if (sourcePreview && (!compile || !JsonNode.DeepEquals(node["SourcePreview"], JsonValue.Create(true))))
            throw new MaaInputFailure("maa_compiler_selection_invalid");
        MaaImportSelection? source = null;
        if (node["Source"] is not null)
        {
            var item = MaaJson.Object(node["Source"]);
            if (item.Count != 3 || item.Any(pair => pair.Key is not ("Kind" or "Path" or "InstanceId"))) throw new MaaInputFailure("maa_compiler_selection_unknown");
            source = new(MaaJson.Required(item, "Kind"), MaaJson.Required(item, "Path"), MaaJson.Required(item, "InstanceId"));
            MaaSourceSet.Normalize(source.Path); MaaImportRules.Instance(source.InstanceId);
            if (source.Kind is not ("mxu" or "mfa" or "cfa" or "maapicli")) throw new MaaInputFailure("maa_source_kind_unsupported");
            if (source.Kind == "mxu" && !MaaImportRules.IsMxuConfigurationPath(source.Path))
                throw new MaaInputFailure("maa_mxu_config_path_invalid");
        }
        var path = node["InterfacePath"] is null ? null : MaaJson.Required(node, "InterfacePath");
        if (path is not null) MaaSourceSet.Normalize(path);
        var client = MaaJson.Text(node, "ClientKind", source?.Kind ?? "project");
        if (client is not ("project" or "mxu" or "mfa" or "cfa" or "maapicli")) throw new MaaInputFailure("maa_client_kind_unknown");
        var language = MaaJson.Text(node, "Language", "zh_cn");
        if (language.Length is < 1 or > 128 || language.Any(char.IsControl) || compile && (path is null || source is null || client != source.Kind))
            throw new MaaInputFailure("maa_compiler_selection_required");
        var preset = node["Preset"] is null ? null : MaaJson.Required(node, "Preset");
        if (preset is { Length: > 512 }) throw new MaaInputFailure("maa_preset_invalid");
        return new(path, client, language, source) { Preset = preset, Runtime = MaaRuntimeSelection.Read(node["Runtime"]), SourcePreview = sourcePreview,
            Profile = node.TryGetPropertyValue("Profile", out var draft) ? MaaJson.Clone(MaaJson.Object(draft)) : null };
    }
}

public sealed class MaaFrameworkExtension(ExtensionActivationContext context) : IExtension
{
    public async ValueTask ActivateAsync(IExtensionScope scope, CancellationToken cancellationToken)
    {
        await MaaProjectCompiler.RegisterAsync(context.Compilers, cancellationToken);
    }
}
