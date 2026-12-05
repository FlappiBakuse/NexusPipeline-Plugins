using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexusPipeline.Extensions.MaaFramework;

internal class MaaInputFailure(string code) : Exception(code)
{ internal string Code { get; } = code; }
internal static class MaaJson
{
    internal static JsonObject Read(ReadOnlyMemory<byte> bytes)
    {
        using var document = Parse(bytes);
        return Read(document.RootElement);
    }
    internal static JsonDocument Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Span.StartsWith(new byte[] { 239, 187, 191 })) bytes = bytes[3..];
        return JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 64 });
    }
    internal static JsonObject Read(JsonElement value)
    {
        Unique(value);
        if (value.ValueKind != JsonValueKind.Object) throw new MaaInputFailure("maa_object_required");
        return JsonObject.Create(value.Clone())!;
    }
    internal static void Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            { if (!names.Add(property.Name)) throw new MaaInputFailure("maa_duplicate_field"); Unique(property.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) Unique(item);
    }
    internal static string Text(JsonObject value, string key, string fallback) => value[key] is null ? fallback :
        value[key] is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : throw new MaaInputFailure("maa_string_required:" + key);
    internal static string Required(JsonObject value, string key)
    { var result = Text(value, key, fallback: ""); return result.Length is > 0 and <= 4096 && !string.IsNullOrWhiteSpace(result) && !result.Any(char.IsControl) ? result : throw new MaaInputFailure("maa_identity_required:" + key); }
    internal static JsonObject Object(JsonNode? node) => node as JsonObject ?? throw new MaaInputFailure("maa_object_required");
    internal static JsonObject[] Objects(JsonNode? node, bool singleton) => node is null ? [] : singleton && node is JsonObject single ? [single] :
        node is JsonArray array ? array.Select(Object).ToArray() : throw new MaaInputFailure("maa_array_required");
    internal static string[] Strings(JsonNode? node) => node is null ? [] : node is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? [text] :
        node is JsonArray array ? array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var name) ? name : throw new MaaInputFailure("maa_string_array_required")).ToArray() :
        throw new MaaInputFailure("maa_string_array_required");
    internal static bool Boolean(JsonObject value, string key, bool fallback) => value[key] is null ? fallback :
        value[key] is JsonValue scalar && scalar.TryGetValue<bool>(out var boolean) ? boolean : throw new MaaInputFailure("maa_boolean_required:" + key);
    internal static JsonObject Clone(JsonObject value) => (JsonObject)value.DeepClone();
}

internal static class MaaWaitPolicy
{
    internal static bool Supports(string entry) => entry is "CountdownAction" or "TimedWaitAction";
    internal static DateTime Target(JsonObject parameters, DateTime now)
    {
        var target = now.Date.AddHours(parameters["hour"]!.GetValue<int>()).AddMinutes(parameters["minute"]!.GetValue<int>());
        return target <= now ? target.AddDays(1) : target;
    }
    internal static JsonObject Parameters(string entry, JsonObject pipeline)
    {
        if (!Supports(entry) || pipeline.Count != 1 || pipeline[entry] is not JsonObject node || node.Count != 3 ||
            MaaJson.Text(node, "action", fallback: "") != "Custom" || MaaJson.Text(node, "custom_action", fallback: "") != entry)
            throw new MaaInputFailure("maa_wait_shape_unsupported");
        var parameters = MaaJson.Object(node["custom_action_param"]); var keys = entry == "CountdownAction" ? new[] { "seconds" } : ["hour", "minute"];
        if (parameters.Count != keys.Length || parameters.Any(pair => !keys.Contains(pair.Key, StringComparer.Ordinal))) throw new MaaInputFailure("maa_wait_parameters_unsupported");
        foreach (var key in keys)
            if (parameters[key] is not JsonValue value || !value.TryGetValue<int>(out var number) || number < 0 ||
                number > (key == "seconds" ? 86400 : key == "hour" ? 23 : 59)) throw new MaaInputFailure("maa_wait_value_invalid");
        return MaaJson.Clone(parameters);
    }
}
