using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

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

internal sealed record MaaConfigBinding(string Path, string ResourceId, long Revision, string SourceSha256,
    string RelativePath, long ContractRevision, string ContractSha256, string SnapshotSha256);

internal sealed record MaaSourceInput(string Path, ReadOnlyMemory<byte> Content, string Sha256, string Identity);
internal sealed record MaaSourceProof(string Path, string Sha256, string Identity, int Bytes);
internal sealed class MaaSourceSet
{
    private readonly Dictionary<string, MaaSourceInput> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MaaSourceProof> used = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] paths;
    private readonly string observationFingerprint;
    private readonly MaaConfigBinding[] bindings;
    private MaaSourceSet(MaaSourceSet source) { files = source.files; paths = source.paths; observationFingerprint = source.observationFingerprint; bindings = source.bindings; }
    internal MaaSourceSet Fork() => new(this);
    internal MaaSourceSet(IReadOnlyList<MaaSourceInput> inputs, IReadOnlyList<string>? knownPaths, string observationFingerprint, IReadOnlyList<MaaConfigBinding>? configurationBindings)
    {
        if (inputs.Count is < 1 or > 128 || inputs.Sum(input => (long)input.Content.Length) > 32 * 1024 * 1024)
            throw new MaaInputFailure("maa_source_budget");
        foreach (var input in inputs)
        {
            var path = Normalize(input.Path); var captured = input.Content.ToArray();
            if (captured.Length is < 1 or > 8 * 1024 * 1024 || string.IsNullOrWhiteSpace(input.Identity) || input.Identity.Length > 2048 || input.Identity.Any(char.IsControl) ||
                input.Sha256.Length != 64 || input.Sha256.Any(character => !char.IsAsciiHexDigitLower(character)) ||
                Convert.ToHexStringLower(SHA256.HashData(captured)) != input.Sha256 || files.ContainsKey(path))
                throw new MaaInputFailure("maa_source_identity_invalid");
            files.Add(path, input with { Path = path, Content = captured });
        }
        paths = (knownPaths ?? files.Keys.ToArray()).Select(Normalize).Order(StringComparer.Ordinal).ToArray();
        if (paths.Length > 4096 || paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length ||
            files.Keys.Any(path => !paths.Contains(path, StringComparer.Ordinal)) ||
            observationFingerprint.Length != 0 && (observationFingerprint.Length != 64 || observationFingerprint.Any(character => !char.IsAsciiHexDigitLower(character))))
            throw new MaaInputFailure("maa_source_listing_invalid");
        this.observationFingerprint = observationFingerprint;
        bindings = (configurationBindings ?? []).Select(binding => binding with { }).OrderBy(binding => binding.Path, StringComparer.Ordinal).ToArray();
        if (bindings.Length > 128 || bindings.Select(binding => binding.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != bindings.Length ||
            bindings.Any(binding => !files.TryGetValue(binding.Path, out var input) || input.Sha256 != binding.SourceSha256 ||
                binding.Revision is < 1 or > 9007199254740991 || binding.ContractRevision is < 1 or > 9007199254740991 ||
                string.IsNullOrWhiteSpace(binding.ResourceId) || binding.ResourceId.Length > 120 || binding.ResourceId.Any(char.IsControl) ||
                !Digest(binding.ContractSha256) || !Digest(binding.SnapshotSha256))) throw new MaaInputFailure("maa_configuration_binding_invalid");
        foreach (var binding in bindings) if (binding.RelativePath.Length > 0) Normalize(binding.RelativePath);
    }
    internal string[] Paths => paths.ToArray();
    internal MaaSourceProof[] SnapshotProofs => files.Values.OrderBy(file => file.Path, StringComparer.Ordinal)
        .Select(file => new MaaSourceProof(file.Path, file.Sha256, file.Identity, file.Content.Length)).ToArray();
    internal string SnapshotFingerprint => Convert.ToHexStringLower(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
        new { Files = SnapshotProofs, Paths = paths, ObservationFingerprint = observationFingerprint, ConfigurationBindings = bindings })));
    internal MaaConfigBinding[] ConfigurationBindings => bindings.Select(binding => binding with { }).ToArray();
    internal bool Contains(string path) => paths.Contains(Normalize(path), StringComparer.OrdinalIgnoreCase);
    internal JsonObject Read(string path)
    {
        path = Normalize(path);
        if (!files.TryGetValue(path, out var file)) throw new MaaInputFailure("maa_source_missing:" + path);
        used[path] = new(file.Path, file.Sha256, file.Identity, file.Content.Length);
        return MaaJson.Read(file.Content);
    }
    internal MaaSourceProof[] Proofs => used.Values.OrderBy(proof => proof.Path, StringComparer.Ordinal).ToArray();
    internal string Fingerprint => Hash(Proofs);
    internal static string Hash(IEnumerable<MaaSourceProof> proofs) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
        proofs.OrderBy(proof => proof.Path, StringComparer.Ordinal).Select(proof => proof.Path + "\n" + proof.Sha256 + "\n" + proof.Identity)))));
    internal static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Contains('\\') || path.Contains(':') || path.StartsWith('/') ||
            path.Any(char.IsControl) || path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.')))
            throw new MaaInputFailure("maa_relative_path_invalid");
        return path;
    }
    internal static string Relative(string basis, string path)
    { Normalize(path); var split = Normalize(basis).LastIndexOf('/'); return split < 0 ? path : Normalize(basis[..(split + 1)] + path); }
    private static bool Digest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
}
