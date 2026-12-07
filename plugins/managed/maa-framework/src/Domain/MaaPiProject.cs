using System.Text.Json.Nodes;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed record MaaPiProject(string InterfacePath, JsonObject Declaration, JsonObject Translations,
    MaaSourceProof[] Sources, string SourceFingerprint, string ClientKind)
{
    internal string CompilationFingerprint => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes("nexus.maa.pi/1\n" + ClientKind + "\n" + SourceFingerprint + "\n" + Declaration.ToJsonString())));
    internal JsonObject[] Tasks => MaaJson.Objects(Declaration["task"], singleton: false);
    internal JsonObject Options => Declaration["option"] as JsonObject ?? new();
    internal JsonObject Select(string field, string name) => MaaJson.Objects(Declaration[field], singleton: false).SingleOrDefault(item => MaaJson.Required(item, "name") == name)
        ?? throw new MaaInputFailure("maa_selection_missing:" + field);
}
internal sealed class MaaPiCompiler(MaaSourceSet sources, string clientKind)
{
    private readonly HashSet<string> stack = new(StringComparer.OrdinalIgnoreCase);
    private MaaSourceSet reader = sources.Fork();
    private CancellationToken cancellation;
    private string root = "";
    internal MaaPiProject Compile(string interfacePath, string language, CancellationToken cancellationToken)
    {
        cancellation = cancellationToken; cancellation.ThrowIfCancellationRequested();
        if (clientKind is not ("project" or "mxu" or "mfa" or "cfa" or "maapicli")) throw new MaaInputFailure("maa_client_kind_unknown");
        reader = sources.Fork(); root = MaaSourceSet.Normalize(interfacePath); var declaration = Load(root, 0);
        MaaProtectedInput.RequireOrdinary(declaration);
        if (clientKind == "cfa" && MaaJson.Strings(declaration["global_option"]) is { Length: > 0 } global)
        {
            var settings = declaration["setting"] is null ? new JsonArray() : (JsonArray)declaration["setting"]!.DeepClone();
            settings.Insert(0, new JsonObject { ["name"] = "global_option", ["label"] = "Global Option", ["option"] = new JsonArray(global.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()), ["default_expand"] = true });
            declaration["setting"] = settings; declaration.Remove("global_option");
        }
        if (declaration["interface_version"]?.GetValue<int>() != 2) throw new MaaInputFailure("maa_pi_v2_required");
        _ = MaaJson.Required(declaration, "name");
        foreach (var field in new[] { "controller", "resource", "task", "preset", "group", "setting" }) ValidateNames(declaration, field);
        var translations = new JsonObject();
        if (declaration["languages"] is JsonObject languages && languages[language] is JsonValue path && path.TryGetValue<string>(out var relative))
            translations = reader.Read(MaaSourceSet.Relative(root, relative));
        MaaPiValidation.Validate(declaration);
        return new(root, declaration, translations, reader.Proofs, reader.Fingerprint, clientKind);
    }
    private JsonObject Load(string path, int depth)
    {
        cancellation.ThrowIfCancellationRequested();
        if (depth > 32 || !stack.Add(path)) throw new MaaInputFailure("maa_import_cycle_or_depth");
        try
        {
            var document = reader.Read(path);
            foreach (var import in MaaJson.Strings(document["import"]))
                MaaPiMerge.Apply(document, Load(MaaSourceSet.Relative(root, import), depth + 1), clientKind);
            return document;
        }
        finally { stack.Remove(path); }
    }
    private static void ValidateNames(JsonObject declaration, string field)
    {
        var names = MaaJson.Objects(declaration[field], singleton: false).Select(item => MaaJson.Required(item, "name")).ToArray();
        if (names.Length != names.Distinct(StringComparer.Ordinal).Count()) throw new MaaInputFailure("maa_ambiguous_name:" + field);
    }
}

internal static class MaaPiMerge
{
    internal static void Apply(JsonObject target, JsonObject imported, string client)
    {
        var fields = client == "maapicli" ? new[] { "task", "preset", "group" } :
            client == "mfa" ? ["controller", "resource", "task", "preset", "group", "setting", "pretask", "global_option"] :
            ["task", "preset", "group", "setting", "pretask", "global_option"];
        foreach (var field in fields)
        {
            if (imported[field] is null) continue;
            var existing = List(target[field], field); var additions = List(imported[field], field);
            foreach (var addition in additions)
            {
                var index = field == "global_option" ? existing.ToList().FindIndex(prior => JsonNode.DeepEquals(prior, addition)) :
                    field is "group" || client == "mfa" && field is "controller" or "resource" or "task" or "preset" ?
                        existing.ToList().FindIndex(prior => MaaJson.Required(MaaJson.Object(prior), "name") == MaaJson.Required(MaaJson.Object(addition), "name")) : -1;
                if (index < 0) existing.Add(addition?.DeepClone());
                else if (client == "mfa" && field != "global_option")
                {
                    if (field == "task") Patch(MaaJson.Object(existing[index]), MaaJson.Object(addition), false);
                    else existing[index] = addition?.DeepClone();
                }
            }
            target[field] = existing;
        }
        if (imported["option"] is not null)
        {
            var options = MaaImportRules.Data(target["option"]);
            foreach (var (key, value) in MaaJson.Object(imported["option"]))
                if (client == "maapicli" && options.ContainsKey(key)) continue;
                else if (options[key] is JsonObject before && value is JsonObject after && client is "mfa" or "cfa")
                { if (client == "mfa") Patch(before, after, true); else Deep(before, after); }
                else options[key] = value?.DeepClone();
            target["option"] = options;
        }
    }
    private static JsonArray List(JsonNode? node, string field) => node is null ? new() : field == "pretask" && node is JsonObject single ?
        new(single.DeepClone()) : node is JsonArray array ? (JsonArray)array.DeepClone() : throw new MaaInputFailure("maa_declaration_shape:" + field);
    private static void Patch(JsonObject target, JsonObject source, bool option)
    {
        var strings = option ? new[] { "label", "description", "icon" } : ["label", "display_name_override", "remark", "entry", "description", "icon"];
        var nullable = option ? new[] { "cases", "inputs", "hotkeys", "pipeline_override", "controller", "resource" } :
            ["default_check", "resource", "controller", "group", "doc", "repeatable", "repeat_count", "advanced", "option", "pipeline_override"];
        foreach (var key in strings)
            if (source[key] is JsonValue text && text.TryGetValue<string>(out var value) && value.Length > 0) target[key] = value;
        foreach (var key in nullable) if (source[key] is not null) target[key] = source[key]!.DeepClone();
        if (option && source["default_case"] is { } selected && MaaJson.Strings(selected).Length > 0) target["default_case"] = selected.DeepClone();
    }
    private static void Deep(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            if (value is JsonObject next && target[key] is JsonObject previous) Deep(previous, next);
            else target[key] = value?.DeepClone();
    }
}

internal static class MaaPiValidation
{
    internal static void Validate(JsonObject declaration)
    {
        var options = declaration["option"] as JsonObject ?? new();
        if (declaration["option"] is not null && declaration["option"] is not JsonObject) throw new MaaInputFailure("maa_option_shape");
        var controllers = MaaJson.Objects(declaration["controller"], singleton: false); var resources = MaaJson.Objects(declaration["resource"], singleton: false);
        if (controllers.Length == 0 || resources.Length == 0) throw new MaaInputFailure("maa_controller_resource_required");
        foreach (var controller in controllers)
            if (MaaJson.Required(controller, "type") is not ("Win32" or "Adb" or "PlayCover" or "MacOS" or "Linux" or "Gamepad"))
                throw new MaaInputFailure("maa_controller_type_unknown");
        foreach (var field in new[] { "task", "controller", "resource", "setting" })
            foreach (var item in MaaJson.Objects(declaration[field], singleton: false))
            { References(item["option"], options); Constraints(item, controllers, resources); }
        foreach (var pretask in MaaJson.Objects(declaration["pretask"], true)) References(pretask["option"], options);
        References(declaration["global_option"], options);
        foreach (var (key, value) in options)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new MaaInputFailure("maa_option_identity");
            var option = MaaJson.Object(value); var type = MaaJson.Text(option, "type", "select");
            if (type is not ("select" or "switch" or "checkbox" or "input" or "hotkey")) throw new MaaInputFailure("maa_option_type_unknown");
            Constraints(option, controllers, resources);
            var cases = MaaJson.Objects(option["cases"], singleton: false);
            if (cases.Select(item => MaaJson.Required(item, "name")).Distinct(StringComparer.Ordinal).Count() != cases.Length)
                throw new MaaInputFailure("maa_option_case_ambiguous");
            foreach (var choice in cases) References(choice["option"], options);
            foreach (var input in MaaJson.Objects(option[type == "hotkey" ? "hotkeys" : "inputs"], singleton: false))
                if (MaaJson.Boolean(input, "password", fallback: false) && MaaJson.Text(input, "default", fallback: "").Length != 0) throw new MaaInputFailure("maa_password_default_forbidden");
        }
        var heights = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var key in options.Select(pair => pair.Key)) Visit(key, options, new(StringComparer.Ordinal), heights, 0);
        foreach (var task in MaaJson.Objects(declaration["task"], singleton: false)) _ = MaaJson.Required(task, "entry");
    }
    private static int Visit(string key, JsonObject options, HashSet<string> stack, Dictionary<string, int> heights, int depth)
    {
        if (depth > 32 || !stack.Add(key)) throw new MaaInputFailure("maa_option_cycle_or_depth");
        if (heights.TryGetValue(key, out var cached))
        { stack.Remove(key); return depth + cached <= 32 ? cached : throw new MaaInputFailure("maa_option_cycle_or_depth"); }
        var height = 0;
        foreach (var choice in MaaJson.Objects(MaaJson.Object(options[key])["cases"], singleton: false))
            foreach (var child in MaaJson.Strings(choice["option"])) height = Math.Max(height, 1 + Visit(child, options, stack, heights, depth + 1));
        stack.Remove(key); heights[key] = height; return height;
    }
    private static void References(JsonNode? node, JsonObject options)
    { foreach (var name in MaaJson.Strings(node)) if (!options.ContainsKey(name)) throw new MaaInputFailure("maa_option_reference_missing:" + name); }
    private static void Constraints(JsonObject item, JsonObject[] controllers, JsonObject[] resources)
    {
        if (MaaJson.Strings(item["controller"]).Any(name => !controllers.Any(controller => MaaJson.Required(controller, "name") == name)) ||
            MaaJson.Strings(item["resource"]).Any(name => !resources.Any(resource => MaaJson.Required(resource, "name") == name)))
            throw new MaaInputFailure("maa_constraint_reference_missing");
    }
}
