using System.Text.Json.Nodes;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed record MaaCompiledTask(string OccurrenceId, string SourceId, string Name, string Entry, int Order, int RepeatCount, JsonObject Pipeline, string Kind);
internal sealed record MaaSemanticPlan(MaaCompiledTask[] Tasks, JsonObject Controller, JsonObject Resource,
    MaaTaskOccurrence[] Pretasks, JsonNode? Agent, MaaSourceProof[] Sources, string SourceFingerprint, string[] ResourcePaths)
{
    public MaaProgramSpec[] Programs { get; init; } = [];
    internal string Fingerprint => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
        new { format = "nexus.maa.semantic-plan", version = 1, Tasks, Controller, Resource, Pretasks, Agent, Sources, SourceFingerprint, ResourcePaths, Programs })));
}
internal static class MaaSemanticCompiler
{
    internal static MaaSemanticPlan Compile(MaaPiProject project, MaaImportedProfile profile, CancellationToken cancellationToken, MaaRuntimeSelection? runtime)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.PiFingerprint != project.CompilationFingerprint) throw new MaaInputFailure("maa_compiled_pi_changed");
        foreach (var configured in new[] { profile.GlobalOptions, profile.ResourceOptions, profile.ControllerOptions }.Concat(profile.Tasks.Select(task => task.Options)))
            if (configured.Any(pair => !project.Options.ContainsKey(pair.Key))) throw new MaaBusinessFailure("maa_saved_option_unmapped");
        MaaImportRules.Selection(project, profile.Controller, profile.Resource, policy: null);
        var controller = project.Select("controller", profile.Controller); var resource = project.Select("resource", profile.Resource);
        var paths = Resources(project, profile);
        if (MaaJson.Required(controller, "type") == "Adb" && controller["adb"] is JsonObject overrides && overrides.Count > 0)
            throw new MaaBusinessFailure("maa_adb_methods_unmapped");
        foreach (var agent in MaaJson.Objects(project.Declaration["agent"], true))
            if (profile.Connection["agentEmbedded"]?.GetValue<bool>() ?? MaaJson.Boolean(agent, "embedded", fallback: false)) throw new MaaBusinessFailure("maa_embedded_agent_unsupported");
        var engine = new MaaOptionCompiler(project, profile, cancellationToken); var tasks = new List<MaaCompiledTask>();
        foreach (var occurrence in profile.Tasks.Where(task => task.Enabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MaaWaitPolicy.Supports(occurrence.Entry))
            {
                _ = MaaWaitPolicy.Parameters(occurrence.Entry, occurrence.Pipeline);
                tasks.Add(new(occurrence.Id, occurrence.SourceId, occurrence.Name, occurrence.Entry, occurrence.Order, 1, MaaJson.Clone(occurrence.Pipeline), "mfa-wait"));
                continue;
            }
            var declaration = MaaImportRules.Definition(project, occurrence.Name, true, policy: null);
            if (MaaJson.Required(declaration, "entry") != occurrence.Entry || !engine.Active(declaration)) throw new MaaInputFailure("maa_task_definition_changed");
            var pipeline = profile.Kind == "cfa" ? new JsonObject() : MaaImportRules.Data(declaration["pipeline_override"]);
            if (profile.Kind == "cfa")
            {
                foreach (var saved in new[] { profile.GlobalOptions, profile.ResourceOptions, profile.ControllerOptions }) engine.Apply(saved.Select(pair => pair.Key), saved, pipeline, true);
                MaaPipeline.Apply(pipeline, declaration["pipeline_override"], true, protectedExpansion: false); engine.Apply(occurrence.Options.Select(pair => pair.Key), occurrence.Options, pipeline, true);
            }
            else if (profile.SourceSchema == "mfa-flat")
            {
                foreach (var saved in new[] { profile.ResourceOptions, occurrence.Options }) engine.Apply(saved.Select(pair => pair.Key), saved, pipeline, true);
            }
            else
            {
                foreach (var (keys, layer) in new[] { (project.Declaration["global_option"], profile.GlobalOptions), (resource["option"], profile.ResourceOptions),
                    (controller["option"], profile.ControllerOptions), (declaration["option"], occurrence.Options) })
                {
                    var values = MaaJson.Clone(profile.GlobalOptions); foreach (var pair in layer) values[pair.Key] = pair.Value?.DeepClone();
                    engine.Apply(MaaJson.Strings(keys), values, pipeline, savedOnly: false);
                }
            }
            MaaPipeline.Apply(pipeline, occurrence.Pipeline, profile.Kind == "cfa", protectedExpansion: false);
            tasks.Add(new(occurrence.Id, occurrence.SourceId, occurrence.Name, occurrence.Entry, occurrence.Order, occurrence.RepeatCount, pipeline, Kind: "native"));
        }
        if (tasks.Sum(task => (long)task.RepeatCount) > 100000) throw new MaaInputFailure("maa_compiled_task_budget");
        return new(tasks.ToArray(), MaaJson.Clone(controller), MaaJson.Clone(resource), profile.Pretasks.Where(task => task.Enabled).ToArray(),
            project.Declaration["agent"]?.DeepClone(), profile.Sources, profile.SourceFingerprint, paths)
            { Programs = MaaProgramCompiler.Compile(project, profile, engine, runtime) };
    }
    internal static string[] Resources(MaaPiProject project, MaaImportedProfile profile)
    {
        var resource = project.Select("resource", profile.Resource); var controller = project.Select("controller", profile.Controller);
        var constraints = MaaJson.Strings(resource["controller"]);
        if (constraints.Length > 0 && !constraints.Contains(profile.Controller, StringComparer.Ordinal)) throw new MaaInputFailure("maa_resource_incompatible");
        var paths = MaaJson.Strings(resource["path"]);
        if (paths.Length == 0) throw new MaaInputFailure("maa_resource_paths_required");
        return paths.Concat(MaaJson.Strings(controller["attach_resource_path"]))
            .Select(path => MaaResourcePaths.Resolve(project.InterfacePath, path)).ToArray();
    }
}

internal static class MaaResourcePaths
{
    internal static string Resolve(string interfacePath, string relative)
    {
        relative = relative.Replace('\\', '/');
        if (relative.StartsWith("{PROJECT_DIR}/", StringComparison.Ordinal)) relative = relative[14..];
        if (relative.Length == 0 || relative.Length > 4096 || relative.StartsWith('/') || relative.Contains(':') || relative.Any(char.IsControl))
            throw new MaaInputFailure("maa_resource_scope_invalid");
        var directory = interfacePath.Contains('/') ? interfacePath[..interfacePath.LastIndexOf('/')] : "";
        var segments = directory.Length == 0 ? new List<string>() : directory.Split('/').ToList();
        foreach (var segment in relative.Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            { if (segments.Count == 0) throw new MaaInputFailure("maa_resource_scope_escape"); segments.RemoveAt(segments.Count - 1); }
            else
            { if (segment.EndsWith('.') || segment.EndsWith(' ')) throw new MaaInputFailure("maa_resource_scope_invalid"); segments.Add(segment); }
        }
        if (segments.Count == 0) throw new MaaInputFailure("maa_resource_scope_invalid");
        return MaaSourceSet.Normalize(string.Join('/', segments));
    }
}

internal sealed record MaaProgramSpec(string OccurrenceId, string Kind, string Executable, string[] Arguments,
    long TimeoutMilliseconds, string Identifier, JsonObject? Options, int? ScriptIndex);

internal static class MaaProgramCompiler
{
    internal static MaaProgramSpec[] Compile(MaaPiProject project, MaaImportedProfile profile, MaaOptionCompiler options, MaaRuntimeSelection? runtime)
    {
        var programs = new List<MaaProgramSpec>();
        var agents = MaaJson.Objects(project.Declaration["agent"], true);
        for (var index = 0; index < agents.Length; index++)
        {
            var id = MaaImportRules.Identity("agent", profile.InstanceId, project.CompilationFingerprint + "/" + index);
            programs.Add(Build(agents[index], id, "agent", null));
        }
        foreach (var occurrence in profile.Pretasks.Where(row => row.Enabled).OrderBy(row => row.Order))
        {
            var declaration = MaaJson.Objects(project.Declaration["pretask"], true).SingleOrDefault(item =>
                "__MXU_PRETASK__" + MaaJson.Required(item, "name") == occurrence.Name) ?? throw new MaaInputFailure("maa_pretask_unmapped");
            if (!options.Active(declaration)) continue;
            var names = MaaJson.Strings(declaration["option"]);
            programs.Add(Build(declaration, occurrence.Id, "pretask", names.Length == 0 ? null : options.Effective(names, occurrence.Options)));
        }
        if (programs.Count > 32 || programs.Select(item => item.OccurrenceId).Distinct(StringComparer.Ordinal).Count() != programs.Count)
            throw new MaaInputFailure("maa_program_budget");
        return programs.ToArray();

        MaaProgramSpec Build(JsonObject declaration, string id, string kind, JsonObject? payload)
        {
            var agent = kind == "agent";
            var declared = MaaJson.Required(declaration, agent ? "child_exec" : "exec");
            string executable;
            if (runtime?.Executables.TryGetValue(declared, out var chosen) == true) executable = chosen;
            else
            {
                if (!declared.Contains('/') && !declared.Contains('\\') || Path.IsPathRooted(declared))
                    throw new MaaBusinessFailure("maa_program_executable_selection_required");
                executable = MaaResourcePaths.Resolve(project.InterfacePath, declared);
                if (!Path.HasExtension(executable)) executable += ".exe";
            }
            var arguments = MaaJson.Strings(declaration[agent ? "child_args" : "args"]);
            if (arguments.Length > 256 || arguments.Any(value => value.Length > 32760 || value.Contains('\0')))
                throw new MaaInputFailure("maa_program_arguments_invalid");
            var name = Path.GetFileNameWithoutExtension(executable);
            int? scriptIndex = null;
            if (name.Equals("uv", StringComparison.OrdinalIgnoreCase))
            {
                if (arguments.Length < 3 || arguments[0] != "run" || arguments[1] != "python")
                    throw new MaaBusinessFailure("maa_python_environment_incomplete");
                scriptIndex = PythonEntry(arguments, 2);
            }
            else if (name.StartsWith("python", StringComparison.OrdinalIgnoreCase) &&
                name[6..].All(value => value is 'w' or 'W' or '.' || char.IsAsciiDigit(value))) scriptIndex = PythonEntry(arguments, 0);
            if (scriptIndex is { } entry) arguments[entry] = MaaResourcePaths.Resolve(project.InterfacePath, arguments[entry]);
            var timeout = declaration["timeout"]?.GetValue<long>() ?? (agent ? 10000 : 900000);
            if ((timeout < 1 || timeout > (agent ? 120000 : 1200000)) && !(agent && timeout == -1))
                throw new MaaInputFailure("maa_program_timeout_invalid");
            var identifier = agent ? MaaJson.Text(declaration, "identifier", fallback: "") : "";
            if (identifier.Length > 128 || identifier.Any(char.IsControl)) throw new MaaInputFailure("maa_agent_identifier_invalid");
            return new(id, kind, executable, arguments, timeout, identifier, payload, scriptIndex);
        }
    }
    private static int PythonEntry(string[] arguments, int start)
    {
        for (var index = start; index < arguments.Length; index++)
        {
            var value = arguments[index];
            if (value is "-u" or "-B" or "-E" or "-s" or "-S" or "-I" or "-O" or "-OO") continue;
            if (value == "-X" && index + 1 < arguments.Length && arguments[index + 1] is "utf8" or "utf8=1") { index++; continue; }
            if (!value.StartsWith('-') && (value.EndsWith(".py", StringComparison.OrdinalIgnoreCase) || value.EndsWith(".pyw", StringComparison.OrdinalIgnoreCase))) return index;
            throw new MaaBusinessFailure("maa_python_entry_unbound");
        }
        throw new MaaBusinessFailure("maa_python_entry_unbound");
    }
}

internal static class MaaProfileDraft
{
    internal static MaaImportedProfile Apply(MaaPiProject project, MaaImportedProfile saved, JsonObject draft, MaaCompilationPolicy policy)
    {
        Members(draft, "Controller", "Resource", "Tasks", "Pretasks", "GlobalOptions", "ResourceOptions", "ControllerOptions");
        var controller = Text(draft, "Controller", saved.Controller);
        var resource = Text(draft, "Resource", saved.Resource);
        MaaImportRules.Selection(project, controller, resource, policy);
        var tasks = Rows(project, saved.Tasks, draft, "Tasks", "business", policy);
        var pretasks = Rows(project, saved.Pretasks, draft, "Pretasks", "technical", policy);
        if (tasks.Length + pretasks.Length > 4096) throw new MaaInputFailure("maa_occurrence_budget");
        MaaImportRules.Unique(tasks.Select(row => row.Id).Concat(pretasks.Select(row => row.Id)));
        return saved with
        {
            Controller = controller, Resource = resource, Tasks = tasks, Pretasks = pretasks,
            GlobalOptions = Options(project, saved.GlobalOptions, draft, "GlobalOptions", policy, scope: null),
            ResourceOptions = Options(project, saved.ResourceOptions, draft, "ResourceOptions", policy, "ResourceOptions/" + resource),
            ControllerOptions = Options(project, saved.ControllerOptions, draft, "ControllerOptions", policy, "ControllerOptions/" + controller)
        };
    }

    private static MaaTaskOccurrence[] Rows(MaaPiProject project, MaaTaskOccurrence[] saved, JsonObject draft, string key,
        string role, MaaCompilationPolicy policy)
    {
        if (!draft.TryGetPropertyValue(key, out var node)) return saved;
        if (node is not JsonArray items || items.Count > 4096) throw Invalid();
        var rows = new List<MaaTaskOccurrence>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = MaaJson.Object(items[index]);
            Members(item, "Id", "SourceId", "Name", "Order", "Enabled", "RepeatCount", "Options", "Pipeline");
            var id = MaaJson.Required(item, "Id");
            if (!Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty || parsed.ToString("D") != id) throw Invalid();
            var original = saved.SingleOrDefault(row => row.Id == id);
            var name = Text(item, "Name", original?.Name ?? "");
            if (name.Length is < 1 or > 512 || original is not null && original.Name != name) throw Invalid();
            var enabled = MaaJson.Boolean(item, "Enabled", original?.Enabled ?? true);
            var definition = role == "business" ? MaaImportRules.Definition(project, name, enabled, policy) :
                MaaJson.Objects(project.Declaration["pretask"], true).SingleOrDefault(row => "__MXU_PRETASK__" + MaaJson.Text(row, "name", fallback: "") == name)
                    ?? throw new MaaInputFailure("maa_pretask_unmapped");
            var sourceId = original?.SourceId ?? "nexus-profile:" + id;
            if (item.TryGetPropertyValue("SourceId", out var supplied) && supplied?.GetValue<string>() != sourceId) throw Invalid();
            var order = Integer(item, "Order", index, 0, 100000);
            var repeat = Integer(item, "RepeatCount", original?.RepeatCount ?? 1, 1, 100);
            if (repeat > 1 && !MaaJson.Boolean(definition, "repeatable", fallback: false)) throw new MaaInputFailure("maa_repeat_invalid");
            var options = original is null ? new JsonObject() : MaaJson.Clone(original.Options);
            options = Options(project, options, item, "Options", policy, id);
            var pipeline = item.TryGetPropertyValue("Pipeline", out var edits) ? MaaImportRules.Data(edits) :
                original is null ? new JsonObject() : MaaJson.Clone(original.Pipeline);
            var entry = original?.Entry ?? (role == "business" ? MaaJson.Text(definition, "entry", fallback: "") : "");
            rows.Add(new(id, sourceId, name, entry, order, enabled, repeat, options, pipeline, original?.Role ?? role)
                { Origin = original?.Origin, DefinitionKnown = role != "business" || MaaImportRules.HasDefinition(project, definition) });
        }
        MaaImportRules.Unique(rows.Select(row => row.Id));
        if (rows.Select(row => row.Order).Distinct().Count() != rows.Count) throw Invalid();
        return rows.OrderBy(row => row.Order).ToArray();
    }

    private static JsonObject Options(MaaPiProject project, JsonObject saved, JsonObject draft, string key, MaaCompilationPolicy policy, string? scope)
    {
        if (!draft.TryGetPropertyValue(key, out var node)) return MaaJson.Clone(saved);
        if (node is not JsonObject edits || edits.Count > 4096) throw Invalid();
        var definitions = MaaJson.Object(project.Declaration["option"] ?? new JsonObject());
        var result = MaaJson.Clone(saved);
        foreach (var (name, value) in edits)
        {
            if (definitions[name] is not JsonObject definition) throw new MaaInputFailure("maa_option_unknown:" + name);
            if (MaaJson.Text(definition, "type", "select") is not ("input" or "hotkey"))
            {
                result[name] = value?.DeepClone();
                continue;
            }
            if (value is not JsonObject fields) throw Invalid();
            var merged = result[name] is JsonObject prior ? MaaJson.Clone(prior) : new JsonObject();
            var inputs = MaaJson.Objects(definition[MaaJson.Text(definition, "type", fallback: "") == "hotkey" ? "hotkeys" : "inputs"], singleton: false);
            foreach (var (field, content) in fields)
            {
                var input = inputs.SingleOrDefault(item => MaaJson.Text(item, "name", fallback: "") == field) ?? throw Invalid();
                if (MaaJson.Boolean(input, "password", fallback: false) && !JsonNode.DeepEquals(merged[field], content))
                {
                    var binding = MaaProtectedInput.ReadBinding(content);
                    if (binding != MaaProtectedInput.Key(project.CompilationFingerprint + "/" + (scope ?? key), name, field))
                        policy.Block("maa_password_binding_changed", "semantic");
                }
                merged[field] = content?.DeepClone();
            }
            result[name] = merged;
        }
        return result;
    }
    private static string Text(JsonObject value, string key, string fallback) => value.ContainsKey(key) ? MaaJson.Required(value, key) : fallback;
    private static int Integer(JsonObject value, string key, int fallback, int minimum, int maximum)
    {
        if (!value.TryGetPropertyValue(key, out var node)) return fallback;
        return node is JsonValue number && number.TryGetValue<int>(out var result) && result >= minimum && result <= maximum ? result : throw Invalid();
    }
    private static void Members(JsonObject value, params string[] names)
    {
        if (value.Any(pair => !names.Contains(pair.Key, StringComparer.Ordinal))) throw Invalid();
    }
    private static MaaInputFailure Invalid() => new("maa_profile_draft_invalid");
}
