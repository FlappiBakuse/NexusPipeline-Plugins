using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaProjectImport(MaaSourceSet sources, MaaPiProject project, MaaCompilationPolicy? policy)
{
    private readonly MaaCompilationPolicy rules = policy ?? new(readOnly: false);
    internal MaaImportedProfile Import(MaaImportSelection selection)
        => new MaaProjectImport(sources.Fork(), project, rules).ImportCore(selection);
    private MaaImportedProfile ImportCore(MaaImportSelection selection)
    {
        MaaImportRules.Instance(selection.InstanceId); _ = MaaSourceSet.Normalize(selection.Path);
        var profile = selection.Kind switch {
            "mxu" => Mxu(selection), "maapicli" => Cli(selection),
            "mfa" => new MaaMfaImport(sources, project, rules).Import(selection),
            "cfa" => new MaaCfaImport(sources, project, rules).Import(selection),
            _ => throw new MaaInputFailure("maa_source_kind_unsupported") };
        if (profile.Tasks.Length + profile.Pretasks.Length > 4096) throw new MaaInputFailure("maa_occurrence_budget");
        MaaImportRules.Unique(profile.Tasks.Concat(profile.Pretasks).Select(task => task.Id));
        var proofs = project.Sources.Concat(profile.Sources).GroupBy(proof => proof.Path, StringComparer.OrdinalIgnoreCase).Select(group => {
            if (group.Select(proof => (proof.Sha256, proof.Identity)).Distinct().Count() != 1) throw new MaaInputFailure("maa_import_source_changed");
            return group.First();
        }).OrderBy(proof => proof.Path, StringComparer.Ordinal).ToArray();
        return profile with { PiFingerprint = project.CompilationFingerprint, Sources = proofs, SourceFingerprint = MaaSourceSet.Hash(proofs) };
    }
    private MaaImportedProfile Mxu(MaaImportSelection selection)
    {
        if (!MaaImportRules.IsMxuConfigurationPath(selection.Path)) throw new MaaInputFailure("maa_mxu_config_path_invalid");
        var source = sources.Read(selection.Path);
        if (MaaJson.Required(source, "version") != "1.0") throw new MaaInputFailure("maa_mxu_schema_unsupported");
        var matches = MaaJson.Objects(source["instances"], singleton: false).Where(item => MaaJson.Required(item, "id") == selection.InstanceId).ToArray();
        if (matches.Length != 1) throw new MaaInputFailure("maa_explicit_instance_required");
        var instance = matches[0]; var controller = MaaJson.Required(instance, "controllerName"); var resource = MaaJson.Required(instance, "resourceName");
        var instanceIndex = Array.IndexOf(MaaJson.Objects(source["instances"], singleton: false), instance);
        MaaImportRules.Selection(project, controller, resource, rules);
        var tasks = new List<MaaTaskOccurrence>(); var pretasks = new List<MaaTaskOccurrence>();
        var savedRows = MaaJson.Objects(instance["tasks"], singleton: false);
        for (var sourceIndex = 0; sourceIndex < savedRows.Length; sourceIndex++)
        {
            var saved = savedRows[sourceIndex];
            var name = MaaJson.Required(saved, "taskName"); var enabled = MaaJson.Boolean(saved, "enabled", fallback: false); var id = MaaJson.Required(saved, "id");
            if (saved["enabledByController"] is JsonObject cache && cache[controller] is not null && cache[controller]!.GetValue<bool>() != enabled)
                throw new MaaInputFailure("maa_mxu_enabled_cache_conflict");
            var isPretask = name.StartsWith("__MXU_PRETASK__", StringComparison.Ordinal);
            var definition = isPretask ? MaaJson.Objects(project.Declaration["pretask"], true).SingleOrDefault(item => "__MXU_PRETASK__" + MaaJson.Required(item, "name") == name)
                ?? throw new MaaInputFailure("maa_pretask_unmapped") : MaaImportRules.Definition(project, name, enabled, rules);
            var known = isPretask || MaaImportRules.HasDefinition(project, definition);
            var pointer = "/instances/" + MaaImportRules.Position(instanceIndex) + "/tasks/" + MaaImportRules.Position(sourceIndex);
            var row = new MaaTaskOccurrence(MaaImportRules.Identity("mxu", selection.InstanceId, id), id, name,
                isPretask ? "" : MaaJson.Text(definition, "entry", fallback: ""), isPretask ? pretasks.Count : tasks.Count, enabled, 1,
                MxuOptions(saved["optionValues"], enabled || known), new(), isPretask ? "technical" : "business")
                { Origin = new("local", selection.Path, pointer, pointer, sourceIndex), DefinitionKnown = known };
            (isPretask ? pretasks : tasks).Add(row);
        }
        MaaImportRules.Unique(tasks.Concat(pretasks).Select(task => task.SourceId));
        var connection = MaaImportRules.Data(instance["savedDevice"]);
        var actions = instance["preActions"] is not null ? MaaJson.Objects(instance["preActions"], singleton: false) : MaaJson.Objects(instance["preAction"], true);
        var active = actions.Where(action => MaaJson.Boolean(action, "enabled", fallback: false)).ToArray();
        if (active.Length > 0)
        {
            if (active.Length != 1 || MaaJson.Boolean(active[0], "useCmd", fallback: false) || MaaJson.Boolean(active[0], "waitForExit", fallback: false) ||
                !MaaJson.Boolean(active[0], "skipIfRunning", fallback: false) || MaaJson.Required(project.Select("controller", controller), "type") != "Win32")
                rules.Block("maa_mxu_external_action_unsupported", stage: "import");
            var program = MaaJson.Required(active[0], "program");
            if (!Path.IsPathFullyQualified(program) || !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new MaaInputFailure("maa_launch_executable_identity_required");
            if (rules.Diagnostics.Length == 0) connection["hostLaunch"] = new JsonObject { ["executable"] = program, ["arguments"] = MaaJson.Text(active[0], "args", fallback: ""), ["skipIfRunning"] = true };
        }
        return Profile(selection, source, controller, resource, tasks.ToArray(), pretasks.ToArray(), MxuOptions(source["globalOptionValues"], relevant: true), new(), new(), connection);
    }
    private MaaImportedProfile Cli(MaaImportSelection selection)
    {
        var source = sources.Read(selection.Path); var controller = MaaJson.Required(MaaJson.Object(source["controller"]), "name");
        var resource = MaaJson.Required(source, "resource"); MaaImportRules.Selection(project, controller, resource, rules);
        var tasks = MaaJson.Objects(source["task"], singleton: false).Select((saved, index) => {
            var name = MaaJson.Required(saved, "name"); var definition = MaaImportRules.Definition(project, name, true, rules);
            return new MaaTaskOccurrence(MaaImportRules.Identity("maapicli", selection.InstanceId, index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                index.ToString(System.Globalization.CultureInfo.InvariantCulture), name, MaaJson.Text(definition, "entry", fallback: ""), index, true, 1, CliOptions(saved["option"]), new(), Role: "business")
                { Origin = new("local", selection.Path, "/task/" + MaaImportRules.Position(index), "/task/" + MaaImportRules.Position(index), index), DefinitionKnown = MaaImportRules.HasDefinition(project, definition) };
        }).ToArray();
        var connection = new JsonObject();
        foreach (var field in new[] { "adb", "win32" }) if (source[field] is not null) connection[field] = source[field]!.DeepClone();
        return Profile(selection, source, controller, resource, tasks, [], CliOptions(source["global_option"]), CliOptions(source["resource_option"]), CliOptions(source["controller_option"]), connection);
    }
    private JsonObject MxuOptions(JsonNode? source, bool relevant)
    {
        var result = new JsonObject();
        foreach (var (key, node) in source is null ? new JsonObject() : MaaJson.Object(source))
        {
            var item = MaaJson.Object(node);
            if (item["encryptedValues"] is JsonObject encrypted && encrypted.Count > 0) throw new MaaInputFailure("maa_password_reentry_required");
            if (!project.Options.ContainsKey(key)) { if (relevant) rules.Block("maa_saved_option_unmapped:" + key, stage: "import"); continue; }
            var definition = MaaJson.Object(project.Options[key]); var type = MaaJson.Text(definition, "type", "select");
            if (MaaJson.Required(item, "type") != type) throw new MaaInputFailure("maa_mxu_option_type_mismatch");
            result[key] = type is "input" or "hotkey" ? MaaSavedOptions.Inputs(definition, item["values"]) : type == "switch" ? MaaSavedOptions.Switch(definition, MaaJson.Boolean(item, "value", fallback: false)) :
                (type == "checkbox" ? item["caseNames"] : item["caseName"])?.DeepClone() ?? throw new MaaInputFailure("maa_mxu_option_value_missing");
        }
        return result;
    }
    private JsonObject CliOptions(JsonNode? source)
    {
        var result = new JsonObject();
        foreach (var item in MaaJson.Objects(source, singleton: false))
        {
            var name = MaaJson.Required(item, "name"); if (!project.Options.ContainsKey(name) || result.ContainsKey(name)) throw new MaaInputFailure("maa_saved_option_unmapped:" + name);
            var type = MaaJson.Text(MaaJson.Object(project.Options[name]), "type", "select");
            result[name] = type is "input" or "hotkey" ? MaaSavedOptions.Inputs(MaaJson.Object(project.Options[name]), item["inputs"]) :
                type == "checkbox" ? item["values"]?.DeepClone() ?? new JsonArray() : item["value"]?.DeepClone() ?? throw new MaaInputFailure("maa_cli_option_value_missing");
        }
        return result;
    }
    internal MaaImportedProfile Profile(MaaImportSelection selection, JsonObject source, string controller, string resource, MaaTaskOccurrence[] tasks,
        MaaTaskOccurrence[] pretasks, JsonObject global, JsonObject resourceOptions, JsonObject controlOptions, JsonObject connection) =>
        new(selection.Kind, selection.InstanceId, controller, resource, tasks, pretasks, global, resourceOptions, controlOptions, connection,
            MaaJson.Clone(source), sources.Proofs, sources.Fingerprint, SourceSchema: "", PiFingerprint: "");
}

internal sealed record MaaImportSelection(string Kind, string Path, string InstanceId);
internal sealed record MaaTaskOccurrence(string Id, string SourceId, string Name, string Entry, int Order, bool Enabled,
    int RepeatCount, JsonObject Options, JsonObject Pipeline, string Role)
{
    public string Role { get; init; } = string.IsNullOrEmpty(Role) ? "business" : Role;
    public MaaRowOrigin? Origin { get; init; }
    public bool DefinitionKnown { get; init; } = true;
}
internal sealed record MaaRowOrigin(string Kind, string? Path, string? Pointer, string? SnapshotPointer, int? Index);
internal sealed record MaaProfileInheritance(string GlobalPath, string RequestedConfig, string ResolvedConfig);
internal sealed record MaaImportedProfile(string Kind, string InstanceId, string Controller, string Resource,
    MaaTaskOccurrence[] Tasks, MaaTaskOccurrence[] Pretasks, JsonObject GlobalOptions, JsonObject ResourceOptions,
    JsonObject ControllerOptions, JsonObject Connection, [property: System.Text.Json.Serialization.JsonIgnore] JsonObject SourceSnapshot,
    MaaSourceProof[] Sources, string SourceFingerprint, string SourceSchema, string PiFingerprint)
{
    public MaaProfileInheritance? Inheritance { get; init; }
}
internal static class MaaImportRules
{
    internal static bool IsMxuConfigurationPath(string path) =>
        path.Equals("config/mxu.json", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("config/mxu-", StringComparison.OrdinalIgnoreCase) &&
        path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && path.IndexOf('/', "config/".Length) < 0;

    internal static string Identity(string kind, string instance, string sourceId)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes("nexus.maa.occurrence/1\n" + kind + "\n" + instance + "\n" + sourceId));
        digest[6] = (byte)((digest[6] & 15) | 128); digest[8] = (byte)((digest[8] & 63) | 128);
        return new Guid(digest.AsSpan(0, 16), bigEndian: true).ToString("D");
    }
    internal static void Instance(string id)
    { if (id.Length is < 1 or > 128 || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))) throw new MaaInputFailure("maa_explicit_instance_required"); }
    internal static JsonObject Definition(MaaPiProject project, string name, bool enabled, MaaCompilationPolicy? policy)
    {
        var matches = project.Tasks.Where(task => MaaJson.Required(task, "name") == name).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1) throw new MaaInputFailure("maa_source_identity_ambiguous");
        if (enabled) (policy ?? new(readOnly: false)).Block("maa_enabled_task_unmapped:" + name, stage: "import");
        return new() { ["name"] = name, ["entry"] = "", ["unmapped"] = true };
    }
    internal static void Selection(MaaPiProject project, string controller, string resource, MaaCompilationPolicy? policy)
    {
        var control = project.Select("controller", controller); var selected = project.Select("resource", resource);
        if (MaaJson.Required(control, "type") is not ("Win32" or "Adb")) (policy ?? new(readOnly: false)).Block("maa_controller_not_supported", stage: "import");
        var constraints = MaaJson.Strings(selected["controller"]);
        if (constraints.Length > 0 && !constraints.Contains(controller, StringComparer.Ordinal)) throw new MaaInputFailure("maa_resource_incompatible");
    }
    internal static int Repeat(JsonObject item, JsonObject definition)
    {
        var count = item["repeat_count"]?.GetValue<int>() ?? 1;
        if (count is < 1 or > 100 || count != 1 && !MaaJson.Boolean(definition, "repeatable", fallback: false)) throw new MaaInputFailure("maa_repeat_invalid");
        return count;
    }
    internal static JsonObject Data(JsonNode? node) => node is null ? new() : MaaJson.Clone(MaaJson.Object(node));
    internal static void Unique(IEnumerable<string> ids)
    { var array = ids.ToArray(); if (array.Length != array.Distinct(StringComparer.Ordinal).Count()) throw new MaaInputFailure("maa_source_identity_ambiguous"); }
    internal static string Escape(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    internal static string Position(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal static bool HasDefinition(MaaPiProject project, JsonObject definition) => project.Tasks.Any(task => ReferenceEquals(task, definition));
}

internal sealed class MaaCfaImport(MaaSourceSet sources, MaaPiProject project, MaaCompilationPolicy? policy)
{
    private readonly MaaCompilationPolicy rules = policy ?? new(readOnly: false);
    internal MaaImportedProfile Import(MaaImportSelection selection)
    {
        if (selection.Path != "config/configs/" + selection.InstanceId + ".json") throw new MaaInputFailure("maa_cfa_instance_path_mismatch");
        var main = sources.Read("config/multi_config.json");
        if (!MaaJson.Strings(main["config_list"]).Contains(selection.InstanceId, StringComparer.Ordinal)) throw new MaaInputFailure("maa_cfa_instance_removed");
        var source = sources.Read(selection.Path);
        if (MaaJson.Required(source, "item_id") != selection.InstanceId) throw new MaaInputFailure("maa_cfa_instance_mismatch");
        var bundle = MaaJson.Required(source, "bundle"); var declaration = MaaJson.Object(MaaJson.Object(main["bundle"])[bundle]);
        var bundlePath = MaaJson.Required(declaration, "path");
        while (bundlePath.StartsWith("./", StringComparison.Ordinal)) bundlePath = bundlePath[2..];
        bundlePath = bundlePath == "." ? "" : MaaSourceSet.Normalize(bundlePath);
        var directory = project.InterfacePath.Contains('/') ? project.InterfacePath[..project.InterfacePath.LastIndexOf('/')] : "";
        if (!directory.Equals(bundlePath, StringComparison.OrdinalIgnoreCase)) throw new MaaInputFailure("maa_cfa_bundle_selection_required");
        var rows = MaaJson.Objects(source["tasks"], singleton: false); MaaImportRules.Unique(rows.Select(row => MaaJson.Required(row, "item_id")));
        JsonObject Base(string key) => MaaJson.Object(rows.SingleOrDefault(row => MaaJson.Required(row, "item_id") == key)?["task_option"]);
        var controller = Base("Controller"); var resource = Base("Resource");
        var name = controller["controller_type"] is JsonObject wrapper ? MaaJson.Required(wrapper, "value") : MaaJson.Required(controller, "controller_type");
        var resourceName = MaaJson.Required(resource, "resource"); MaaImportRules.Selection(project, name, resourceName, rules);
        if (MaaJson.Boolean(controller, "agent_embedded", fallback: false)) rules.Block("maa_cfa_embedded_agent_unsupported", stage: "import");
        var connection = MaaImportRules.Data(controller[name]); var type = MaaJson.Required(project.Select("controller", name), "type");
        if (controller["agent_embedded"] is not null) connection["agentEmbedded"] = MaaJson.Boolean(controller, "agent_embedded", fallback: false);
        if (type == "Adb" && (connection["input_methods"] is not null || connection["screencap_methods"] is not null))
            rules.Block("maa_cfa_adb_methods_unmapped", stage: "import");
        var tasks = new List<MaaTaskOccurrence>();
        for (var sourceIndex = 0; sourceIndex < rows.Length; sourceIndex++)
        {
            var row = rows[sourceIndex];
            var id = MaaJson.Required(row, "item_id"); var enabled = MaaJson.Boolean(row, "is_checked", fallback: false); var options = MaaImportRules.Data(row["task_option"]);
            if (id is "Controller" or "Resource" or "Setting") continue;
            if (id is "PreTask" or "Post-Action")
            { if (enabled && options.Count > 0) rules.Block("maa_cfa_external_action_unsupported", stage: "import"); continue; }
            if (MaaJson.Text(row, "task_source", "resource") != "resource" || MaaJson.Text(row, "builtin_key", fallback: "").Length > 0)
                rules.Block("maa_cfa_builtin_action_unsupported", stage: "import");
            if (options["_speedrun_config"] is not null)
            { if (MaaJson.Boolean(MaaJson.Object(options["_speedrun_config"]), "enabled", true)) rules.Block("maa_cfa_schedule_unsupported", stage: "import"); options.Remove("_speedrun_config"); }
            var taskName = MaaJson.Required(row, "name"); var definition = MaaImportRules.Definition(project, taskName, enabled, rules);
            tasks.Add(new(MaaImportRules.Identity("cfa", selection.InstanceId, id), id, taskName, MaaJson.Text(definition, "entry", fallback: ""), tasks.Count,
                enabled, 1, Values(options), new(), Role: "business") { Origin = new("local", selection.Path, "/tasks/" + MaaImportRules.Position(sourceIndex), "/tasks/" + MaaImportRules.Position(sourceIndex), sourceIndex),
                    DefinitionKnown = MaaImportRules.HasDefinition(project, definition) });
        }
        var allowedController = MaaJson.Strings(project.Select("controller", name)["option"]);
        var savedController = controller["controller_options"] as JsonObject ?? new();
        var selectedController = new JsonObject(savedController.Where(pair => allowedController.Contains(pair.Key, StringComparer.Ordinal))
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())));
        return new(selection.Kind, selection.InstanceId, name, resourceName, tasks.ToArray(), [], Values(MaaImportRules.Data(resource["setting_options"])),
            Values(MaaImportRules.Data(resource["resource_options"])), Values(selectedController), connection, MaaJson.Clone(source), sources.Proofs, sources.Fingerprint, SourceSchema: "", PiFingerprint: "");
    }
    private JsonObject Values(JsonObject saved)
    {
        var result = new JsonObject();
        void Add(string name, JsonNode? node, int depth)
        {
            if (depth > 32) throw new MaaInputFailure("maa_cfa_option_depth");
            if (node is JsonObject hidden && MaaJson.Boolean(hidden, "hidden", fallback: false)) return;
            var marker = name.IndexOf("_child_", StringComparison.Ordinal);
            if (marker >= 0)
            {
                var suffix = name[(marker + 7)..]; var first = suffix.IndexOf('_'); var last = suffix.LastIndexOf('_');
                if (first < 0 || last <= first) throw new MaaInputFailure("maa_cfa_child_identity_invalid"); name = suffix[(first + 1)..last];
            }
            var definition = project.Options[name] as JsonObject ?? throw new MaaInputFailure("maa_saved_option_unmapped:" + name);
            var value = node is JsonObject wrapper && wrapper.ContainsKey("value") ? wrapper["value"] : node;
            if (MaaJson.Text(definition, "type", "select") is "input" or "hotkey")
            {
                var text = MaaImportRules.Data(value);
                foreach (var pair in text.ToArray())
                    if (pair.Value is JsonValue scalar && !scalar.TryGetValue<string>(out _))
                        text[pair.Key] = scalar.TryGetValue<bool>(out var boolean) ? boolean.ToString() : scalar.ToJsonString();
                value = MaaSavedOptions.Inputs(definition, text);
            }
            if (result.ContainsKey(name) && !JsonNode.DeepEquals(result[name], value)) throw new MaaInputFailure("maa_cfa_option_conflict");
            result[name] = value?.DeepClone();
            if (node is not JsonObject payload) return;
            var branches = MaaImportRules.Data(payload["branches"]);
            foreach (var (key, child) in payload["children"] as JsonObject ?? new()) if (!branches.ContainsKey(key)) branches[key] = child?.DeepClone();
            foreach (var (key, child) in branches)
            {
                if (child is not JsonObject group || new[] { "value", "hidden", "branches", "children" }.Any(group.ContainsKey))
                {
                    Add(key, child, depth + 1);
                    continue;
                }
                foreach (var pair in group) Add(pair.Key, pair.Value, depth + 1);
            }
        }
        foreach (var (name, node) in saved) Add(name, node, 0); return result;
    }
}

internal sealed class MaaMfaImport(MaaSourceSet sources, MaaPiProject project, MaaCompilationPolicy? policy)
{
    private readonly MaaCompilationPolicy rules = policy ?? new(readOnly: false);
    internal MaaImportedProfile Import(MaaImportSelection selection)
    {
        var settings = sources.Read("appsettings.json"); var separate = selection.Path == "config/instances/" + selection.InstanceId + ".json";
        if (!separate && selection.Path.StartsWith("config/instances/", StringComparison.OrdinalIgnoreCase)) throw new MaaInputFailure("maa_mfa_instance_path_mismatch");
        var selected = MaaJson.Text(settings, separate ? "DefaultConfig" : "Instance." + selection.InstanceId + ".Config", MaaJson.Text(settings, "DefaultConfig", "Default"));
        if (selected.Length is < 1 or > 128 || selected.Any(character => character is '/' or '\\' or ':' || char.IsControl(character))) throw new MaaInputFailure("maa_mfa_config_invalid");
        var globalPath = selected == "Default" ? "config/config.json" : "config/mfa_" + selected + ".json";
        var resolved = selected;
        if (!sources.Contains(globalPath)) { globalPath = "config/config.json"; resolved = "Default"; }
        if (!separate && !selection.Path.Equals(globalPath, StringComparison.OrdinalIgnoreCase)) throw new MaaInputFailure("maa_mfa_profile_path_mismatch");
        var global = sources.Read(globalPath); var instance = separate ? sources.Read(selection.Path) : new JsonObject();
        JsonNode? Get(string key) => Inherit(instance, global, selection.InstanceId, key);
        var controller = Get("CurrentControllerName")?.GetValue<string>() ?? "";
        if (controller.Length == 0)
        {
            var type = Get("CurrentController")?.ToString() ?? "Adb"; type = type switch { "1" => "Win32", "2" => "Adb", _ => type };
            var matches = MaaJson.Objects(project.Declaration["controller"], singleton: false).Where(item => MaaJson.Text(item, "type", fallback: "") == type).ToArray();
            controller = matches.Length == 1 ? MaaJson.Required(matches[0], "name") : throw new MaaInputFailure("maa_mfa_controller_ambiguous");
        }
        var resource = Get("Resource")?.GetValue<string>() ?? MaaJson.Required(MaaJson.Objects(project.Declaration["resource"], singleton: false).First(), "name");
        MaaImportRules.Selection(project, controller, resource, rules);
        foreach (var key in new[] { "BeforeTask", "AfterTask" })
            if (Get(key) is { } action && action.GetValue<string>() != "None") rules.Block("maa_mfa_external_action_unsupported:" + key, stage: "import");
        foreach (var key in new[] { "Prescript", "Post-script" })
            if (Get(key) is { } script && !string.IsNullOrWhiteSpace(script.GetValue<string>())) rules.Block("maa_mfa_external_action_unsupported:" + key, stage: "import");
        if (Get("RetryOnDisconnectedWin32")?.GetValue<bool>() == true) rules.Block("maa_mfa_external_action_unsupported", stage: "import");
        var saved = MaaJson.Objects(Get("TaskItems"), singleton: false).Select(MaaJson.Clone).ToList();
        var savedCount = saved.Count;
        var history = MaaJson.Strings(Get("CurrentTasks")).Select(NormalizeHistory).ToHashSet(StringComparer.Ordinal);
        var preset = Get("InstancePresetKey")?.GetValue<string>() ?? "";
        HashSet<string>? presetTasks = preset.Length == 0 ? null : MaaJson.Objects(project.Select("preset", preset)["task"], singleton: false).Select(item => MaaJson.Required(item, "name")).ToHashSet(StringComparer.Ordinal);
        foreach (var definition in project.Tasks)
        {
            var name = MaaJson.Required(definition, "name"); var entry = MaaJson.Required(definition, "entry");
            if (saved.Any(item => MaaJson.Text(item, "entry", fallback: "") == entry && (MaaJson.Text(item, "name", fallback: "") == name ||
                    project.Tasks.Count(task => MaaJson.Text(task, "entry", fallback: "") == entry) == 1)) ||
                history.Contains(name + "<|||>" + entry) || presetTasks is not null && !presetTasks.Contains(name)) continue;
            var added = MaaJson.Clone(definition); added.Remove("option"); saved.Add(added);
        }
        var tasks = saved.Select((item, index) => Row(item, index, selection.InstanceId, controller, resource,
            Origin(instance, global, selection, globalPath, index, savedCount))).ToArray();
        var connection = new JsonObject();
        foreach (var key in new[] { "AdbDevice", "Win32ClassName", "Win32WindowName", "AgentTcpMode", "SoftwarePath", "CurrentController" })
            if (Get(key) is { } value) connection[key] = value.DeepClone();
        return new(selection.Kind, selection.InstanceId, controller, resource, tasks, [], MaaSavedOptions.Mfa(Get("GlobalOptionItems"), project, controller, resource),
            MaaSavedOptions.Mfa(Get("ResourceOptionItems")?[resource], project, controller, resource), MaaSavedOptions.Mfa(Get("ControllerOptionItems")?[controller], project, controller, resource),
            connection, new() { ["instance"] = instance.DeepClone(), ["global"] = global.DeepClone(), ["settings"] = settings.DeepClone() }, sources.Proofs, sources.Fingerprint,
            separate ? "mfa-instance-2.16" : "mfa-flat", PiFingerprint: "") { Inheritance = new(globalPath, selected, resolved) };
    }
    private MaaTaskOccurrence Row(JsonObject item, int index, string instance, string controller, string resource, MaaRowOrigin origin)
    {
        var enabled = MaaJson.Boolean(item, "default_check", fallback: false); var name = MaaJson.Required(item, "name"); var entry = MaaJson.Required(item, "entry");
        if (MaaWaitPolicy.Supports(entry))
        {
            var pipeline = MaaImportRules.Data(item["pipeline_override"]); _ = MaaWaitPolicy.Parameters(entry, pipeline);
            if (MaaJson.Objects(item["option"], singleton: false).Length != 0 || (item["repeat_count"]?.GetValue<int>() ?? 1) != 1) throw new MaaInputFailure("maa_wait_options_unsupported");
            return new(MaaImportRules.Identity("mfa", instance, index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                index.ToString(System.Globalization.CultureInfo.InvariantCulture), name, entry, index, enabled, 1, new(), pipeline, "technical") { Origin = origin };
        }
        var definitions = project.Tasks.Where(task => MaaJson.Text(task, "entry", fallback: "") == entry).ToArray();
        var definition = definitions.Length == 1 ? definitions[0] : MaaImportRules.Definition(project, name, enabled, rules);
        var known = MaaImportRules.HasDefinition(project, definition);
        if (known && MaaJson.Text(definition, "entry", fallback: "") != entry && enabled) throw new MaaInputFailure("maa_mfa_entry_changed");
        if (MaaJson.Objects(item["advanced"], singleton: false).Length > 0) rules.Block("maa_mfa_advanced_unmapped", stage: "import");
        return new(MaaImportRules.Identity("mfa", instance, index.ToString(System.Globalization.CultureInfo.InvariantCulture)), index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            MaaJson.Required(definition, "name"), entry, index, enabled, MaaImportRules.Repeat(item, definition), MaaSavedOptions.Mfa(item["option"], project, controller, resource), MaaImportRules.Data(item["pipeline_override"]), Role: "business")
            { Origin = origin, DefinitionKnown = known };
    }
    private static MaaRowOrigin Origin(JsonObject instance, JsonObject global, MaaImportSelection selection, string globalPath, int index, int savedCount)
    {
        if (index >= savedCount) return new("default", null, null, null, null);
        var position = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (instance["TaskItems"] is not null) return new("local", selection.Path, "/TaskItems/" + position, "/instance/TaskItems/" + position, index);
        var key = new[] { "Instance." + selection.InstanceId + ".TaskItems", selection.InstanceId == "default" ? "" : "Instance.default.TaskItems", "TaskItems" }
            .First(name => name.Length > 0 && global[name] is not null);
        var pointer = "/" + MaaImportRules.Escape(key) + "/" + position;
        return new("inherited", globalPath, pointer, "/global" + pointer, index);
    }
    internal static JsonNode? Inherit(JsonObject instance, JsonObject global, string id, string key)
    {
        if (instance[key] is { } local) return local.DeepClone();
        foreach (var name in new[] { "Instance." + id + "." + key, id == "default" ? "" : "Instance.default." + key, key })
            if (name.Length > 0 && global[name] is { } value) return value.DeepClone();
        return null;
    }
    private static string NormalizeHistory(string key)
    { var split = key.IndexOf(':'); return key.Contains("<|||>", StringComparison.Ordinal) || split < 0 ? key : key[..split] + "<|||>" + key[(split + 1)..]; }
}
