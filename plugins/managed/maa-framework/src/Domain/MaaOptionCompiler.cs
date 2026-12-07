using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaOptionCompiler(MaaPiProject project, MaaImportedProfile profile, CancellationToken cancellationToken)
{
    private int evaluations;
    internal bool Active(JsonObject definition) => (MaaJson.Strings(definition["controller"]) is var controllers && (controllers.Length == 0 || controllers.Contains(profile.Controller, StringComparer.Ordinal))) &&
        (MaaJson.Strings(definition["resource"]) is var resources && (resources.Length == 0 || resources.Contains(profile.Resource, StringComparer.Ordinal)));
    internal void Apply(IEnumerable<string> names, JsonObject supplied, JsonObject pipeline, bool savedOnly)
    {
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var processed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names) Evaluate(name, supplied, pipeline, visiting, savedOnly, processed: processed, effective: null);
    }
    internal JsonObject Effective(IEnumerable<string> names, JsonObject supplied)
    {
        var result = new JsonObject(); var visiting = new HashSet<string>(StringComparer.Ordinal);
        var processed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names) Evaluate(name, supplied, new JsonObject(), visiting, false, result, processed);
        return result;
    }
    private void Evaluate(string name, JsonObject supplied, JsonObject pipeline, HashSet<string> visiting, bool savedOnly,
        JsonObject? effective, HashSet<string>? processed)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (++evaluations > 100000) throw new MaaInputFailure("maa_option_evaluation_budget");
        var definition = project.Options[name] as JsonObject ?? throw new MaaInputFailure("maa_option_reference_missing:" + name);
        if (!Active(definition) || savedOnly && !supplied.ContainsKey(name)) return;
        if (profile.Kind == "mfa" && processed is not null && !processed.Add(name)) return;
        if (visiting.Count > 32 || !visiting.Add(name)) throw new MaaInputFailure("maa_option_cycle_or_depth");
        var type = MaaJson.Text(definition, "type", "select");
        if (type is "input" or "hotkey")
        {
            var fields = MaaInputValues.Read(definition, MaaImportRules.Data(supplied[name]), MaaJson.Required(project.Select("controller", profile.Controller), "type"), effective is not null);
            MaaProtectedInput.RequireOrdinary(definition["pipeline_override"]);
            if (effective is not null) effective[name] = new JsonObject(fields.Select(pair => KeyValuePair.Create<string, JsonNode?>(pair.Key, pair.Value.DeepClone())));
            else MaaPipeline.Apply(pipeline, MaaPipeline.Expand(definition["pipeline_override"], fields), profile.Kind == "cfa", true);
        }
        else
        {
            var cases = MaaJson.Objects(definition["cases"], singleton: false); var value = supplied[name] ?? MaaOptionDefaults.Selection(definition, project.ClientKind);
            var selected = type == "checkbox" ? MaaJson.Strings(value) : [value?.GetValue<string>() ?? (cases.Length > 0 ? MaaJson.Required(cases[0], "name") : "")];
            if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Length || selected.Any(key => !cases.Any(item => MaaJson.Required(item, "name") == key)) ||
                type == "checkbox" && (selected.Length < (definition["min_count"]?.GetValue<int>() ?? 0) || selected.Length > (definition["max_count"]?.GetValue<int>() ?? cases.Length)))
                throw new MaaBusinessFailure("maa_option_selection_invalid");
            if (effective is not null) effective[name] = type == "checkbox"
                ? new JsonArray(selected.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()) : JsonValue.Create(selected[0]);
            foreach (var choice in cases.Where(item => selected.Contains(MaaJson.Required(item, "name"), StringComparer.Ordinal)))
            {
                if (effective is null) MaaPipeline.Apply(pipeline, choice["pipeline_override"], profile.Kind == "cfa", protectedExpansion: false);
                if (profile.Kind != "cfa" && (effective is null || type != "checkbox"))
                    foreach (var child in MaaJson.Strings(choice["option"])) Evaluate(child, supplied, pipeline, visiting, savedOnly, effective, processed);
            }
        }
        visiting.Remove(name);
    }
}

internal static class MaaInputValues
{
    internal static Dictionary<string, JsonNode> Read(JsonObject option, JsonObject supplied, string controller, bool raw)
    {
        var hotkey = MaaJson.Text(option, "type", fallback: "") == "hotkey"; var definitions = MaaJson.Objects(option[hotkey ? "hotkeys" : "inputs"], singleton: false);
        if (supplied.Any(pair => !definitions.Any(field => MaaJson.Required(field, "name") == pair.Key))) throw new MaaInputFailure("maa_saved_input_unmapped");
        var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var field in definitions)
        {
            var name = MaaJson.Required(field, "name");
            if (MaaJson.Boolean(field, "password", fallback: false))
            {
                if (MaaJson.Text(field, "default", fallback: "").Length > 0) throw new MaaInputFailure("maa_password_reentry_required");
                if (supplied[name] is null) throw new MaaBusinessFailure("maa_password_binding_required");
                var key = MaaProtectedInput.ReadBinding(supplied[name]);
                if (MaaJson.Text(field, "pipeline_type", "string") is not ("string" or "int" or "bool"))
                    throw new MaaInputFailure("maa_input_conversion_failed");
                MaaInputPattern.Declare(MaaJson.Text(field, "verify", fallback: ""));
                result.Add(name, MaaProtectedInput.Deferred(key, field, controller, hotkey ? raw ? "raw-hotkey" : "primary" : null, raw));
                if (hotkey && !raw)
                {
                    result.Add(name + ".primary", MaaProtectedInput.Deferred(key, field, controller, "primary", raw: false));
                    for (var index = 1; index <= 4; index++) result.Add(name + ".modifier" + index,
                        MaaProtectedInput.Deferred(key, field, controller, "modifier" + index, raw: false));
                }
                continue;
            }
            var text = supplied[name]?.GetValue<string>() ?? MaaJson.Text(field, "default", fallback: "");
            if (text.Length > 4096) throw new MaaInputFailure("maa_input_too_large");
            Verify(text, MaaJson.Text(field, "verify", fallback: ""));
            if (raw)
            {
                if (hotkey) _ = KeyCodes(text, controller);
                result.Add(name, JsonValue.Create(text)!); continue;
            }
            if (!hotkey) result.Add(name, Convert(text, MaaJson.Text(field, "pipeline_type", "string")));
            else
            {
                var codes = KeyCodes(text, controller); result.Add(name, JsonValue.Create(codes[^1])!); result.Add(name + ".primary", JsonValue.Create(codes[^1])!);
                for (var index = 0; index < codes.Length - 1; index++) result.Add(name + ".modifier" + (index + 1), JsonValue.Create(codes[index])!);
            }
        }
        return result;
    }
    internal static JsonNode Convert(string text, string type) => type switch {
        "string" => JsonValue.Create(text)!, "int" when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number)!,
        "bool" when bool.TryParse(text, out var boolean) => JsonValue.Create(boolean)!, _ => throw new MaaInputFailure("maa_input_conversion_failed") };
    internal static void Verify(string text, string expression) => MaaInputPattern.Verify(text, expression);
    internal static int[] KeyCodes(string text, string controller)
    {
        var keys = text.Split('+', StringSplitOptions.TrimEntries); var windows = controller == "Win32";
        if (keys.Length is < 1 or > 5 || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length ||
            keys.Take(keys.Length - 1).Any(key => key.ToUpperInvariant() is not ("CTRL" or "SHIFT" or "ALT" or "WIN"))) throw new MaaInputFailure("maa_hotkey_invalid");
        return keys.Select(key => {
            var name = key.ToUpperInvariant();
            if (name.Length == 1 && char.IsAsciiLetter(name[0])) return windows ? name[0] : name[0] - 'A' + 29;
            if (name.Length == 1 && char.IsAsciiDigit(name[0])) return windows ? name[0] : name[0] - '0' + 7;
            if (name.StartsWith('F') && int.TryParse(name[1..], out var number) && number is >= 1 and <= 12) return windows ? 111 + number : 130 + number;
            return (name, windows) switch { ("CTRL", true) => 17, ("CTRL", false) => 113, ("SHIFT", true) => 16, ("SHIFT", false) => 59,
                ("ALT", true) => 18, ("ALT", false) => 57, ("WIN", true) => 91, ("ENTER", true) => 13, ("ENTER", false) => 66,
                ("SPACE", true) => 32, ("SPACE", false) => 62, ("ESC", true) => 27, ("ESC", false) => 111, _ => throw new MaaInputFailure("maa_hotkey_key_unsupported") };
        }).ToArray();
    }
}

internal static class MaaInputPattern
{
    internal static void Declare(string expression) => _ = Create(expression);

    internal static void Verify(string text, string expression)
    {
        if (text.Length > 4096) throw new MaaInputFailure("maa_input_too_large");
        var pattern = Create(expression);
        if (pattern is null) return;
        try
        {
            if (!pattern.IsMatch(text)) throw new MaaInputFailure("maa_input_verify_failed");
        }
        catch (RegexMatchTimeoutException) { throw new MaaInputFailure("maa_input_verify_timeout"); }
    }

    private static Regex? Create(string expression)
    {
        if (expression.Length == 0) return null;
        if (expression.Length > 1024) throw new MaaInputFailure("maa_input_verify_too_large");
        // Boost's POSIX classes and unscoped free-spacing comments do not share this engine's grammar.
        if (expression.Contains("[:", StringComparison.Ordinal) || Regex.IsMatch(expression, @"\(\?[a-zA-Z-]*x",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new MaaInputFailure("maa_input_verify_unsupported");
        try { return new Regex(@"\A(?:" + expression + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException) { throw new MaaInputFailure("maa_input_verify_invalid"); }
    }
}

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

internal static class MaaProtectedInput
{
    internal static string Key(string scope, string option, string input) => "input-" +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\0" + option + "\0" + input)));

    internal static JsonObject Binding(string key) => new() { ["$maaSecret"] = RequireKey(key) };

    internal static string ReadBinding(JsonNode? node)
    {
        if (node is not JsonObject value || value.Count != 1 || value["$maaSecret"] is not JsonValue scalar ||
            !scalar.TryGetValue<string>(out var key)) throw new MaaInputFailure("maa_password_binding_required");
        return RequireKey(key);
    }

    internal static JsonObject Deferred(string key, JsonObject definition, string controller, string? part, bool raw) => new()
    {
        ["$maaProtected"] = new JsonObject
        {
            ["key"] = RequireKey(key), ["type"] = raw ? "string" : MaaJson.Text(definition, "pipeline_type", "string"),
            ["verify"] = MaaJson.Text(definition, "verify", fallback: ""), ["controller"] = controller, ["part"] = part
        }
    };

    internal static bool IsDeferred(JsonNode? node) => node is JsonObject value && value.Count == 1 && value.ContainsKey("$maaProtected");

    internal static void RequireOrdinary(JsonNode? node)
    {
        if (node is JsonObject record)
        {
            if (record.Any(pair => pair.Key is "$maaProtected" or "$maaExpansion" or "$maaSecret"))
                throw new MaaInputFailure("maa_protected_marker_reserved");
            foreach (var pair in record) RequireOrdinary(pair.Value);
        }
        else if (node is JsonArray array) foreach (var item in array) RequireOrdinary(item);
    }

    internal static string[] Keys(JsonNode? node)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Visit(JsonNode? item, int depth)
        {
            if (depth > 64) throw new MaaInputFailure("maa_protected_input_depth");
            if (IsDeferred(item))
            {
                keys.Add(RequireKey(MaaJson.Required(MaaJson.Object(item!["$maaProtected"]), "key")));
                return;
            }
            if (item is JsonObject record) foreach (var pair in record) Visit(pair.Value, depth + 1);
            else if (item is JsonArray array) foreach (var child in array) Visit(child, depth + 1);
        }
        Visit(node, 0);
        return keys.Order(StringComparer.Ordinal).ToArray();
    }

    private static string RequireKey(string key)
    {
        if (key.Length != 70 || !key.StartsWith("input-", StringComparison.Ordinal) || !key.AsSpan(6).ToArray().All(char.IsAsciiHexDigitLower))
            throw new MaaInputFailure("maa_password_binding_invalid");
        return key;
    }
}

internal static class MaaProtectedPipeline
{
    internal static JsonObject Resolve(JsonObject pipeline, Func<string, string> read)
        => MaaJson.Object(Visit(pipeline, read, 0));

    private static JsonNode? Visit(JsonNode? node, Func<string, string> read, int depth)
    {
        if (depth > 64) throw new MaaInputFailure("maa_protected_input_depth");
        if (MaaProtectedInput.IsDeferred(node))
        {
            var value = MaaJson.Object(node!["$maaProtected"]);
            if (value.Count != 5) throw Invalid();
            var text = read(MaaJson.Required(value, "key"));
            if (text.Length > 4096) throw new MaaInputFailure("maa_input_too_large");
            MaaInputValues.Verify(text, MaaJson.Text(value, "verify", fallback: ""));
            if (value["part"] is null) return MaaInputValues.Convert(text, MaaJson.Required(value, "type"));
            var codes = MaaInputValues.KeyCodes(text, MaaJson.Required(value, "controller"));
            var part = MaaJson.Required(value, "part");
            if (part == "raw-hotkey") return JsonValue.Create(text);
            if (part == "primary") return JsonValue.Create(codes[^1]);
            if (part.Length == 9 && part.StartsWith("modifier", StringComparison.Ordinal) && part[8] is >= '1' and <= '4' && part[8] - '0' < codes.Length)
                return JsonValue.Create(codes[part[8] - '1']);
            throw new MaaInputFailure("maa_hotkey_modifier_missing");
        }
        if (node is JsonObject expression && expression.Count == 1 && expression["$maaExpansion"] is JsonObject expansion)
        {
            if (expansion.Count != 2) throw Invalid();
            var values = MaaJson.Object(expansion["values"]).ToDictionary(pair => pair.Key,
                pair => Visit(pair.Value, read, depth + 1) ?? throw Invalid(), StringComparer.Ordinal);
            return MaaPipeline.Expand(JsonValue.Create(MaaJson.Text(expansion, "text", fallback: "")), values);
        }
        if (node is JsonObject record) return new JsonObject(record.Select(pair => KeyValuePair.Create(pair.Key, Visit(pair.Value, read, depth + 1))));
        if (node is JsonArray array) return new JsonArray(array.Select(item => Visit(item, read, depth + 1)).ToArray());
        return node?.DeepClone();
    }

    private static MaaInputFailure Invalid() => new("maa_protected_pipeline_invalid");
}
