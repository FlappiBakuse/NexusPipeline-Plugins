using NexusPipeline.Extensibility.Compilation;
using NexusPipeline.Extensibility.Lifecycle;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;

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

internal static class MaaCompilerAssets
{
    internal static CompilationResult CreateSourcePreview(MaaCompilationBundle bundle)
    {
        var editor = MaaEditorProjection.Build(bundle, maximumIndexBytes: 524288);
        return new("editor-index", EditorAssets(editor), JsonSerializer.SerializeToElement(new { canExecute = false }))
        { CanExecute = false, PreviewIndex = "editor-index", ResourceTrees = [] };
    }

    internal static CompilationResult Create(MaaCompilationBundle bundle, MaaSelectedFiles files)
    {
        var pages = bundle.Pi.Pages.Keys.Order(StringComparer.Ordinal).Select(PageName).ToArray();
        var editor = MaaEditorProjection.Build(bundle, maximumIndexBytes: 524288);
        var editorAssets = EditorAssets(editor);
        var observations = files.Observations();
        var root = MaaCompilationBundle.Serialize(new { kind = "maa-provider-index", version = 1,
            compilation = MaaCompilationBundle.Reference(bundle.Index.Length, bundle.IndexSha256), sourceObservations = MaaCompilationBundle.Reference(observations),
            editor = MaaCompilationBundle.Reference(editor.Index.Length, editor.IndexSha256), bundle.SnapshotFingerprint }, 65536);
        var assets = new List<CompiledAsset> {
            new("project", CompiledAssetKind.Index, root, ["bundle-index", "source-observations", "editor-index"]),
            editorAssets[0],
            new("source-observations", CompiledAssetKind.Artifact, observations, []),
            new("bundle-index", CompiledAssetKind.Index, bundle.Index, ["bundle-artifact", "execution", "pi-index"]),
            new("bundle-artifact", CompiledAssetKind.Artifact, bundle.Artifact, ["pi-artifact", "pi-index", .. pages]),
            new("execution", CompiledAssetKind.Artifact, bundle.Execution, ["bundle-artifact"]),
            new("pi-artifact", CompiledAssetKind.Artifact, bundle.Pi.Artifact, []),
            new("pi-index", CompiledAssetKind.Index, bundle.Pi.View, pages) };
        assets.AddRange(bundle.Pi.Pages.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new CompiledAsset(PageName(pair.Key), CompiledAssetKind.Page, pair.Value, [])));
        assets.AddRange(editorAssets.Skip(1));
        if (assets.Sum(asset => (long)asset.Content.Length) > 32 * 1024 * 1024) throw new MaaInputFailure("maa_compiler_asset_budget");
        using var execution = JsonDocument.Parse(bundle.Execution);
        var semantic = bundle.Semantic;
        var uses = (semantic?.Tasks ?? []).SelectMany(task => MaaProtectedInput.Keys(task.Pipeline).Select(key => (Key: key, Occurrence: task.OccurrenceId)))
            .Concat((semantic?.Programs ?? []).SelectMany(program => MaaProtectedInput.Keys(program.Options).Select(key => (Key: key, Occurrence: program.OccurrenceId))));
        var protectedInputs = uses.GroupBy(item => item.Key, StringComparer.Ordinal).Select(group =>
            new ProjectProtectedInput(group.Key, group.Select(item => item.Occurrence).Distinct(StringComparer.Ordinal).ToArray())).ToArray();
        return new("project", assets.ToArray(), execution.RootElement.Clone()) {
            InitializationOccurrences = (semantic?.Programs ?? []).Where(program => program.Kind == "pretask")
                .Select(program => program.OccurrenceId).ToArray(),
            CanExecute = bundle.CanExecute, PreviewIndex = "editor-index", ProtectedInputs = protectedInputs, ResourceTrees = files.ResourceTrees.Select((path, index) =>
            new SourceResourceTree("resource-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), path) { ReadOnlySource = true })
            .Concat(files.ProgramPaths.Count == 0 ? [] : new[] { new SourceResourceTree("program-input", "") { IncludedPaths = files.ProgramPaths.ToArray() } }).ToArray() };
    }

    private static CompiledAsset[] EditorAssets(MaaEditorArtifact editor)
    {
        var pages = editor.Pages.Select((bytes, page) =>
            new CompiledAsset(MaaEditorArtifact.PageName(page), CompiledAssetKind.Page, bytes, [])).ToArray();
        return [new("editor-index", CompiledAssetKind.Index, editor.Index, pages.Select(page => page.Name).ToArray()), .. pages];
    }

    private static string PageName(string sha) => "pi-page-" + sha;
}

internal static class MaaSourceCapture
{
    internal static async ValueTask CaptureDiscoveryAsync(MaaSelectedFiles files, MaaCompilerChoice choice)
    {
        var root = await files.ListAsync("");
        if (root.Entries.Any(entry => entry.Name == "assets" && entry.Kind == SourceEntryKind.Directory))
            await files.ListAsync("assets");
        await files.ListAsync("config");
        await files.ListAsync("config/instances");
        var settings = await files.ReadAsync("appsettings.json", required: false);
        await files.ReadAsync("config/maa_pi_config.json", required: false);
        var main = await files.ReadAsync("config/multi_config.json", required: false);
        if (main is not null)
        {
            foreach (var id in MaaJson.Strings(main["config_list"]))
            { MaaImportRules.Instance(id); await files.ReadAsync("config/configs/" + id + ".json", true); }
            foreach (var item in (main["bundle"] as JsonObject ?? new()).Select(pair => MaaJson.Object(pair.Value)))
            {
                var path = MaaJson.Required(item, "path"); while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
                if (path == ".") path = ""; if (path.Length > 0) MaaSourceSet.Normalize(path);
                await files.ListAsync(path);
            }
        }
        if (settings is not null)
        {
            await files.ReadAsync("config/config.json", required: false);
            var ids = MaaJson.Text(settings, "Instances.List", fallback: "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var last = MaaJson.Text(settings, "Instances.LastActive", fallback: ""); if (last.Length > 0) ids.Add(last);
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                MaaImportRules.Instance(id);
                var name = MaaJson.Text(settings, "Instance." + id + ".Config", MaaJson.Text(settings, "DefaultConfig", "Default"));
                await files.ReadAsync(GlobalPath(name), required: false);
            }
            foreach (var path in files.Paths.Where(path => path.StartsWith("config/instances/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)))
                await files.ReadAsync(path, true);
        }
        foreach (var path in files.Paths.Where(Interface)) await files.ReadAsync(path, true);
        foreach (var path in files.Paths.Where(MaaImportRules.IsMxuConfigurationPath))
            await files.ReadAsync(path, true);
        if (choice.InterfacePath is not null) await CaptureInterfaceSourcesAsync(files, choice.InterfacePath, choice.ClientKind, choice.Language);
    }
    private static bool Interface(string path) => path is "interface.json" or "interface.jsonc" ||
        path.EndsWith("/interface.json", StringComparison.Ordinal) || path.EndsWith("/interface.jsonc", StringComparison.Ordinal);
    private static string GlobalPath(string name)
    {
        if (name.Length is < 1 or > 128 || name.Any(character => character is '/' or '\\' or ':' || char.IsControl(character)))
            throw new MaaInputFailure("maa_mfa_config_invalid");
        return name == "Default" ? "config/config.json" : MaaSourceSet.Normalize("config/mfa_" + name + ".json");
    }

    private static async ValueTask CaptureInterfaceSourcesAsync(MaaSelectedFiles files, string root, string client, string language)
    {
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async ValueTask<JsonObject> Load(string path, int depth)
        {
            if (depth > 32 || !stack.Add(path)) throw new MaaInputFailure("maa_import_cycle_or_depth");
            try
            {
                var document = MaaJson.Clone(await files.ReadAsync(path, true) ?? throw new MaaInputFailure("maa_interface_missing"));
                foreach (var import in MaaJson.Strings(document["import"]))
                    MaaPiMerge.Apply(document, await Load(MaaSourceSet.Relative(root, import), depth + 1), client);
                return document;
            }
            finally { stack.Remove(path); }
        }
        var declaration = await Load(root, 0);
        if (declaration["languages"] is JsonObject languages && languages[language] is JsonValue value && value.TryGetValue<string>(out var relative))
            await files.ReadAsync(MaaSourceSet.Relative(root, relative), true);
    }
    internal static async ValueTask<MaaCompilationBundle> CompileAsync(MaaSelectedFiles files, MaaCompilationSelection selection,
        bool sourcePreview, CancellationToken cancellation)
    {
        files.BindConfigurations(selection.Source.InstanceId, sourcePreview); files.RequireConfiguration(selection.Source.Path);
        await CaptureInterfaceSourcesAsync(files, selection.InterfacePath, selection.ClientKind, selection.Language);
        await files.ReadAsync(selection.Source.Path, true);
        if (selection.Source.Kind == "mfa")
        {
            files.RequireConfiguration("appsettings.json");
            var settings = await files.ReadAsync("appsettings.json", true) ?? throw new MaaInputFailure("maa_source_missing:appsettings.json");
            var separate = selection.Source.Path == "config/instances/" + selection.Source.InstanceId + ".json";
            var config = MaaJson.Text(settings, separate ? "DefaultConfig" : "Instance." + selection.Source.InstanceId + ".Config",
                MaaJson.Text(settings, "DefaultConfig", "Default"));
            var global = GlobalPath(config);
            files.RequireConfiguration(global);
            if (await files.ReadAsync(global, required: false) is null)
            { files.RequireConfiguration("config/config.json"); await files.ReadAsync("config/config.json", true); }
        }
        if (selection.Source.Kind == "cfa")
        { files.RequireConfiguration("config/multi_config.json"); await files.ReadAsync("config/multi_config.json", true); }
        var snapshot = files.Snapshot();
        var state = MaaCompilationBundle.Prepare(snapshot, selection, cancellation);
        var roots = MaaSemanticCompiler.Resources(state.Project, state.Profile).Distinct(StringComparer.Ordinal).ToArray();
        if (roots.Length > 8 || roots.Distinct(StringComparer.OrdinalIgnoreCase).Count() != roots.Length)
            throw new MaaInputFailure("maa_resource_tree_budget");
        foreach (var root in roots)
        {
            if (!(await files.ListAsync(root)).Exists) throw new MaaInputFailure("maa_resource_directory_missing:" + root);
            await files.ListAsync(root + "/pipeline"); files.ResourceTrees.Add(root);
        }
        await CaptureProgramSourcesAsync(files, state, selection.Runtime);
        if (files.ResourceTrees.Count + (files.ProgramPaths.Count == 0 ? 0 : 1) > 8)
            throw new MaaInputFailure("maa_resource_tree_budget");
        var bundle = MaaCompilationBundle.Build(state, files.Snapshot(), selection, cancellationToken: cancellation, maximumExecutionBytes: 262144);
        return bundle;
    }

    private static async ValueTask CaptureProgramSourcesAsync(MaaSelectedFiles files, MaaCompilationState state, MaaRuntimeSelection? runtime)
    {
        if (state.Semantic is not { } semantic) return;
        var programs = semantic.Programs;
        if (programs.Length == 0 && runtime?.NativeDirectory is null) return;
        if (programs.Length > 0 && runtime?.NativeDirectory is null) throw new MaaInputFailure("maa_project_runtime_selection_required");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in runtime?.Directories ?? []) await Add(directory, directory: true);
        if (runtime?.NativeDirectory is { } native) await Add(native, directory: true);
        foreach (var program in programs)
        {
            await Add(program.Executable, directory: false);
            var parent = Parent(program.Executable);
            if (parent.Length > 0) await Add(parent, directory: true);
            if (program.ScriptIndex is { } index)
            {
                var script = program.Arguments[index]; await Add(script, directory: false);
                var code = Parent(script);
                if (code.Length > 0) await Add(code, directory: true);
            }
            if (Path.GetFileNameWithoutExtension(program.Executable).Equals("uv", StringComparison.OrdinalIgnoreCase))
            {
                var interfaceRoot = Parent(state.Project.InterfacePath);
                foreach (var name in new[] { "uv.lock", "pyproject.toml", ".venv" })
                    await Add(MaaSelectedFiles.Join(interfaceRoot, name), name == ".venv");
            }
        }
        foreach (var proof in state.Project.Sources) await Add(proof.Path, directory: false);
        var selected = paths.Order(StringComparer.Ordinal).Where(path => !paths.Any(other =>
            !other.Equals(path, StringComparison.OrdinalIgnoreCase) && path.StartsWith(other + "/", StringComparison.OrdinalIgnoreCase))).ToArray();
        if (selected.Length > 128) throw new MaaInputFailure("maa_program_input_budget");
        files.ProgramPaths.AddRange(selected);

        async ValueTask Add(string path, bool directory)
        {
            MaaSourceSet.Normalize(path);
            var parent = Parent(path); var name = path[(parent.Length == 0 ? 0 : parent.Length + 1)..];
            var listing = await files.ListAsync(parent);
            var entry = listing.Entries.SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Name != name || entry.Kind != (directory ? SourceEntryKind.Directory :
                SourceEntryKind.File)) throw new MaaInputFailure("maa_program_source_missing");
            paths.Add(path);
        }
    }
    private static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
}

internal sealed class MaaSelectedFiles(ISelectedSource source, CancellationToken cancellation)
{
    private readonly Dictionary<string, SourceDirectory> directories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaaSourceInput> files = new(StringComparer.Ordinal);
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);
    private int entries;
    private long bytes;
    private MaaConfigMounts? configurations;
    private bool unmountedPreview;
    private readonly HashSet<string> configured = new(StringComparer.Ordinal);
    internal List<string> ResourceTrees { get; } = [];
    internal List<string> ProgramPaths { get; } = [];
    internal void BindConfigurations(string instance, bool sourcePreview)
    {
        MaaImportRules.Instance(instance);
        configurations = new(source, instance);
        if (sourcePreview && configurations.Metadata.Count > 0)
            throw new MaaInputFailure("maa_source_preview_forbidden_with_mounts");
        unmountedPreview = sourcePreview;
    }
    internal void RequireConfiguration(string path)
    {
        if (unmountedPreview) return;
        (configurations ?? throw new MaaInputFailure("maa_saved_configuration_required")).Require(path);
        configured.Add(path);
    }
    internal async ValueTask<SourceDirectory> ListAsync(string path)
    {
        cancellation.ThrowIfCancellationRequested(); if (path.Length != 0) MaaSourceSet.Normalize(path);
        if (directories.TryGetValue(path, out var previous)) return previous;
        if (directories.Count >= 128) throw new MaaInputFailure("maa_directory_budget");
        var value = await source.ListAsync(path, cancellation).ConfigureAwait(false);
        if (entries + value.Entries.Count > 4096) throw new MaaInputFailure("maa_directory_budget");
        value = new(value.Exists, value.Entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray());
        entries += value.Entries.Count; directories.Add(path, value); return value;
    }
    internal async ValueTask<JsonObject?> ReadAsync(string path, bool required)
    {
        MaaSourceSet.Normalize(path); cancellation.ThrowIfCancellationRequested();
        if (files.TryGetValue(path, out var previous)) return MaaJson.Read(previous.Content);
        if (missing.Contains(path)) return required ? throw new MaaInputFailure("maa_source_missing:" + path) : null;
        var slash = path.LastIndexOf('/'); var parent = slash < 0 ? "" : path[..slash]; var name = path[(slash + 1)..];
        var listing = await ListAsync(parent).ConfigureAwait(false);
        var entry = listing.Entries.SingleOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (entry is not null && (entry.Name != name || entry.Kind != SourceEntryKind.File)) throw new MaaInputFailure("maa_source_alias_invalid");
        var file = await source.ReadAsync(path, cancellation).ConfigureAwait(false);
        if (file is null)
        {
            if (entry is not null || missing.Count >= 128) throw new MaaInputFailure("maa_source_observation_changed");
            missing.Add(path); return required ? throw new MaaInputFailure("maa_source_missing:" + path) : null;
        }
        if (entry is null || file.Path != path || file.Identity != entry.Identity || files.Count >= 128 ||
            file.Content.Length is < 1 or > 8 * 1024 * 1024 || bytes + file.Content.Length > 32 * 1024 * 1024)
            throw new MaaInputFailure("maa_source_observation_changed");
        var input = new MaaSourceInput(path, file.Content.ToArray(), file.Sha256, file.Identity);
        files.Add(path, input);
        bytes += input.Content.Length;
        return MaaJson.Read(input.Content);
    }
    internal string[] Paths => directories.SelectMany(pair => pair.Value.Entries.Where(entry => entry.Kind == SourceEntryKind.File)
        .Select(entry => Join(pair.Key, entry.Name))).Order(StringComparer.Ordinal).ToArray();
    internal byte[] Observations()
    {
        return MaaCompilationBundle.Serialize(new {
        kind = "maa-selected-source-observations", version = 1,
        directories = directories.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = pair.Key, pair.Value.Exists, pair.Value.Entries }).ToArray(),
        absentFiles = missing.Order(StringComparer.Ordinal).ToArray(), configurations = configurations?.Metadata ?? [],
        resourceTrees = ResourceTrees.ToArray(), programPaths = ProgramPaths.ToArray() }, 4 * 1024 * 1024);
    }
    internal MaaSourceSet Snapshot() => new(files.Values.ToArray(), Paths, MaaCompilationBundle.Hash(Observations()),
        configured.Where(path => files.ContainsKey(path)).Select(path => configurations!.Bind(path, files[path].Sha256)).ToArray());
    internal static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;
}

internal sealed class MaaConfigMounts(ISelectedSource source, string instance)
{
    internal IReadOnlyList<SourceConfiguration> Metadata { get; } = source.Configurations.ToArray();

    internal void Require(string path) => Find(path);

    internal MaaConfigBinding Bind(string path, string sha)
    {
        var mount = Find(path);
        return new(path, mount.ResourceId, mount.Revision, sha, mount.Kind == SourceEntryKind.File ? "" : path[(mount.Path.Length + 1)..],
            mount.ContractRevision, mount.ContractSha256, mount.SnapshotSha256);
    }

    private SourceConfiguration Find(string path)
    {
        var mount = Metadata.SingleOrDefault(item => item.Kind == SourceEntryKind.File ? path == item.Path :
            path.StartsWith(item.Path + "/", StringComparison.Ordinal));
        if (mount is null || mount.RequiresInstance && mount.InstanceKey != instance)
            throw new MaaInputFailure("maa_saved_configuration_required:" + path);
        return mount;
    }
}

internal sealed record MaaSourceCandidate(string Id, string Kind, string Path, string InstanceId, string Name);
internal sealed record MaaProjectCandidates(string[] Interfaces, string? SelectedInterface, MaaSourceCandidate[] Sources);
internal static class MaaProjectDiscovery
{
    internal static MaaProjectCandidates Discover(MaaSourceSet sources, string? selectedInterface)
    {
        var interfaces = sources.Paths.Where(path => path.Equals("interface.json", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("interface.jsonc", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/interface.json", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/interface.jsonc", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (interfaces.Length == 0) throw new MaaInputFailure("maa_interface_missing");
        if (selectedInterface is not null && !interfaces.Contains(selectedInterface, StringComparer.OrdinalIgnoreCase)) throw new MaaInputFailure("maa_interface_selection_missing");
        var selected = selectedInterface ?? (interfaces.Length == 1 ? interfaces[0] : null);
        var candidates = new List<MaaSourceCandidate>();
        void Add(string kind, string path, string id, string name)
        {
            MaaImportRules.Instance(id);
            if (name.Length > 256 || candidates.Count >= 64) throw new MaaInputFailure("maa_source_candidate_budget");
            if (!sources.Contains(path)) throw new MaaInputFailure("maa_source_instance_missing");
            candidates.Add(new(MaaImportRules.Identity(kind, path, id), kind, path, id, name));
        }
        foreach (var file in sources.Paths.Where(MaaImportRules.IsMxuConfigurationPath))
        {
            var document = sources.Read(file); if (MaaJson.Required(document, "version") != "1.0") throw new MaaInputFailure("maa_mxu_schema_unsupported");
            foreach (var instance in MaaJson.Objects(document["instances"], singleton: false)) Add("mxu", file, MaaJson.Required(instance, "id"), MaaJson.Text(instance, "name", "MXU"));
        }
        if (sources.Contains("appsettings.json"))
        {
            var settings = sources.Read("appsettings.json");
            foreach (var file in sources.Paths.Where(path => path.StartsWith("config/instances/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                var id = file["config/instances/".Length..^5]; var local = sources.Read(file);
                Add("mfa", file, id, MaaJson.Text(local, "InstanceName", id));
            }
            var ids = MaaJson.Text(settings, "Instances.List", fallback: "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var last = MaaJson.Text(settings, "Instances.LastActive", fallback: ""); if (last.Length > 0 && !ids.Contains(last, StringComparer.Ordinal)) ids.Add(last);
            if (ids.Count == 0 && sources.Contains("config/config.json") && sources.Read("config/config.json")["TaskItems"] is JsonArray) ids.Add("default");
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                if (candidates.Any(candidate => candidate.Kind == "mfa" && candidate.InstanceId == id)) continue;
                var cfg = MaaJson.Text(settings, "Instance." + id + ".Config", MaaJson.Text(settings, "DefaultConfig", "Default"));
                var file = cfg == "Default" ? "config/config.json" : "config/mfa_" + cfg + ".json";
                if (!sources.Contains(file)) continue;
                var global = sources.Read(file);
                if (global["Instance." + id + ".TaskItems"] is JsonArray || global["TaskItems"] is JsonArray)
                    Add("mfa", file, id, MaaJson.Text(settings, "Instance." + id + ".Name", id));
            }
        }
        if (sources.Contains("config/multi_config.json"))
        {
            var main = sources.Read("config/multi_config.json");
            foreach (var id in MaaJson.Strings(main["config_list"]))
            { var file = "config/configs/" + id + ".json"; Add("cfa", file, id, MaaJson.Text(sources.Read(file), "name", id)); }
        }
        if (sources.Contains("config/maa_pi_config.json")) Add("maapicli", "config/maa_pi_config.json", "cli", "MaaPiCli");
        MaaImportRules.Unique(candidates.Select(candidate => candidate.Id));
        return new(interfaces, selected, candidates.ToArray());
    }
}
