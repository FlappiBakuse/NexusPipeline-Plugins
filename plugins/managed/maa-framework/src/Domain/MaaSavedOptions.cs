using System.Text.Json.Nodes;

namespace NexusPipeline.Extensions.MaaFramework;

internal static class MaaSavedOptions
{
    internal static JsonObject Inputs(JsonObject definition, JsonNode? values)
    {
        var source = values is null ? new JsonObject() : MaaJson.Object(values); var result = new JsonObject();
        var fields = MaaJson.Objects(definition[MaaJson.Text(definition, "type", fallback: "") == "hotkey" ? "hotkeys" : "inputs"], singleton: false);
        var names = fields.Select(field => MaaJson.Required(field, "name")).ToArray();
        if (source.Any(pair => !names.Contains(pair.Key, StringComparer.Ordinal))) throw new MaaInputFailure("maa_saved_input_unmapped");
        foreach (var field in fields)
        {
            var name = MaaJson.Required(field, "name"); if (source[name] is null) continue;
            var text = source[name]!.GetValue<string>();
            if (MaaJson.Boolean(field, "password", fallback: false))
            { if (text.Length > 0) throw new MaaInputFailure("maa_password_reentry_required"); continue; }
            result[name] = text;
        }
        return result;
    }
    internal static JsonNode Switch(JsonObject definition, bool enabled)
    {
        var accepted = enabled ? new[] { "Yes", "yes", "Y", "y", "True", "true" } : ["No", "no", "N", "n", "False", "false"];
        var names = MaaJson.Objects(definition["cases"], singleton: false).Select(choice => MaaJson.Required(choice, "name")).Where(name => accepted.Contains(name, StringComparer.Ordinal)).ToArray();
        return names.Length == 1 ? JsonValue.Create(names[0])! : throw new MaaInputFailure("maa_switch_case_ambiguous");
    }
    internal static JsonObject Mfa(JsonNode? node, MaaPiProject project, string controller, string resource)
    {
        var result = new JsonObject();
        void Read(IEnumerable<JsonObject> source, int depth)
        {
            if (depth > 32) throw new MaaInputFailure("maa_saved_option_depth");
            foreach (var item in source)
            {
                var name = MaaJson.Required(item, "name"); var definition = project.Options[name] as JsonObject ?? throw new MaaInputFailure("maa_saved_option_unmapped:" + name);
                if (result.ContainsKey(name)) continue;
                var controllers = MaaJson.Strings(definition["controller"]); var resources = MaaJson.Strings(definition["resource"]);
                if (controllers.Length > 0 && !controllers.Contains(controller, StringComparer.Ordinal) ||
                    resources.Length > 0 && !resources.Contains(resource, StringComparer.Ordinal)) continue;
                var type = MaaJson.Text(definition, "type", "select");
                if (type is "input" or "hotkey") result[name] = Inputs(definition, item["data"]);
                else if (type == "checkbox") result[name] = item["selected_cases"]?.DeepClone() ?? new JsonArray();
                else
                {
                    var cases = MaaJson.Objects(definition["cases"], singleton: false); var index = item["index"]?.GetValue<int>() ?? -1;
                    if (index == -1) index = Array.FindIndex(cases, choice => MaaJson.Text(choice, "name", fallback: "") == MaaJson.Text(definition, "default_case", fallback: ""));
                    if (index == -1) index = 0;
                    if (index < 0 || index >= cases.Length) throw new MaaInputFailure("maa_saved_case_index");
                    result[name] = MaaJson.Required(cases[index], "name");
                }
                if (type is "input" or "hotkey") continue;
                var selected = type == "checkbox" ? MaaJson.Strings(result[name]) : [result[name]!.GetValue<string>()];
                foreach (var choice in MaaJson.Objects(definition["cases"], singleton: false).Where(choice => selected.Contains(MaaJson.Required(choice, "name"), StringComparer.Ordinal)))
                {
                    var children = MaaJson.Strings(choice["option"]);
                    Read(MaaJson.Objects(item["sub_options"], singleton: false).Where(child => children.Contains(MaaJson.Required(child, "name"), StringComparer.Ordinal)), depth + 1);
                }
            }
        }
        Read(MaaJson.Objects(node, singleton: false), 0); return result;
    }
}

internal static class MaaOptionDefaults
{
    internal static JsonNode? Selection(JsonObject definition, string clientKind)
    {
        var type = MaaJson.Text(definition, "type", "select");
        if (type is "input" or "hotkey") return null;
        var cases = MaaJson.Objects(definition["cases"], singleton: false);
        if (type == "checkbox") return definition["default_case"]?.DeepClone() ?? new JsonArray();
        var chosen = definition["default_case"]?.DeepClone();
        if (chosen is null || clientKind == "mfa" && !cases.Any(item => MaaJson.Required(item, "name") == chosen.GetValue<string>()))
            return JsonValue.Create(cases.Length == 0 ? "" : MaaJson.Required(cases[0], "name"));
        return chosen;
    }
}

internal static class MaaPreset
{
    internal static MaaImportedProfile Apply(MaaPiProject project, MaaImportedProfile profile, string presetName)
    {
        if (profile.PiFingerprint != project.CompilationFingerprint) throw new MaaInputFailure("maa_compiled_pi_changed");
        var preset = project.Select("preset", presetName); var rows = MaaJson.Objects(preset["task"], singleton: false);
        if (rows.Length > 4096) throw new MaaInputFailure("maa_occurrence_budget");
        var tasks = rows.Select((row, index) => {
            var name = MaaJson.Required(row, "name"); var enabled = MaaJson.Boolean(row, "enabled", true);
            var definition = MaaImportRules.Definition(project, name, enabled, policy: null); var id = "preset:" + presetName + "/" + index;
            var occurrence = MaaImportRules.Identity("preset", profile.InstanceId, id);
            return new MaaTaskOccurrence(occurrence, "nexus-profile:" + occurrence, name, MaaJson.Text(definition, "entry", fallback: ""), index, enabled, 1,
                MaaImportRules.Data(row["option"]), new(), Role: "business");
        }).ToArray();
        var definitions = MaaJson.Objects(project.Declaration["pretask"], true); var selected = MaaJson.Objects(preset["pretask"], singleton: false);
        if (selected.Length > 4096 || selected.Any(row => !definitions.Any(item => MaaJson.Required(item, "name") == MaaJson.Required(row, "name"))))
            throw new MaaInputFailure("maa_pretask_unmapped");
        var pretasks = definitions.Where(item => selected.Any(row => MaaJson.Required(row, "name") == MaaJson.Required(item, "name")))
            .Select((item, index) => {
                var name = MaaJson.Required(item, "name"); var row = selected.Single(row => MaaJson.Required(row, "name") == name);
                var id = MaaImportRules.Identity("preset", profile.InstanceId, "preset:" + presetName + "/pretask/" + name);
                return new MaaTaskOccurrence(id, "nexus-profile:" + id, "__MXU_PRETASK__" + name, "", index,
                    MaaJson.Boolean(row, "enabled", true), 1, MaaImportRules.Data(row["option"]), new(), "technical");
            }).ToArray();
        var proposed = profile with { Tasks = tasks, Pretasks = pretasks };
        _ = MaaSemanticCompiler.Compile(project, proposed, cancellationToken: CancellationToken.None, runtime: null); return proposed;
    }
}
