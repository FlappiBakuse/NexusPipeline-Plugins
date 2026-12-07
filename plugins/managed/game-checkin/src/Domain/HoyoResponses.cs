using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class HoyoResponses
{
    internal static string? Error(JsonElement root)
    {
        var code = CheckInJson.Property(root, "retcode", JsonValueKind.Number);
        if (!code.TryGetInt32(out var number)) return "verification_state_unknown";
        if (number != 0) return number switch {
            -100 or -101 => "invalid_cookie", -500 => "rate_limited", -10002 => "game_not_available",
            -5003 => "success_unconfirmed", _ => "api_error" };
        return Challenge(root);
    }
    internal static bool? Signed(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        bool? signed = null;
        foreach (var name in new[] { "is_sign", "isSign" })
        {
            if (!data.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || signed is { } previous && previous != value.GetBoolean()) return null;
            signed = value.GetBoolean();
        }
        return signed;
    }
    internal static bool FirstBind(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return false;
        return new[] { "first_bind", "firstBind" }.Any(name => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True);
    }
    private static string? Challenge(JsonElement root)
    {
        var nodes = new List<JsonElement> { root };
        if (root.TryGetProperty("data", out var data) && data.ValueKind != JsonValueKind.Null)
        {
            if (data.ValueKind != JsonValueKind.Object) return "verification_state_unknown";
            nodes.Add(data);
            if (data.TryGetProperty("gt_result", out var nested))
            { if (nested.ValueKind != JsonValueKind.Object) return "verification_state_unknown"; nodes.Add(nested); }
        }
        bool? required = null;
        var anyField = false; var anyParameter = false; var complete = false;
        foreach (var node in nodes)
        {
            if (node.TryGetProperty("risk_code", out var code))
            {
                if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var number) || number < 0) return "verification_state_unknown";
                if (!Flag(number != 0)) return "verification_state_unknown";
            }
            if (node.TryGetProperty("is_risk", out var risk))
            { if (risk.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || !Flag(risk.GetBoolean())) return "verification_state_unknown"; }
            var parameters = new List<string>();
            foreach (var field in new[] { "gt", "challenge" })
            {
                if (!node.TryGetProperty(field, out var value)) { parameters.Add(""); continue; }
                anyField = true;
                if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 4096) return "verification_state_unknown";
                parameters.Add(value.GetString()!);
            }
            anyParameter |= parameters.Any(value => !string.IsNullOrWhiteSpace(value));
            complete |= parameters.All(value => !string.IsNullOrWhiteSpace(value));
        }
        if (required == false && anyParameter) return "verification_state_unknown";
        if (required == true) return complete ? "captcha_required" : "challenge_incomplete";
        return anyParameter || anyField && required != false ? "verification_state_unknown" : null;

        bool Flag(bool value)
        {
            if (required is { } previous && previous != value) return false;
            required = value;
            return true;
        }
    }
}

internal sealed record HoyoEndpoint(string ActId, string Info, string Sign, string SignGame, string GameBiz, string Referer);
internal static class HoyoEndpoints
{
    internal static HoyoEndpoint For(string platform, string game)
    {
        CheckInCatalog.Game(platform, game);
        if (platform == "os") return game switch {
            "gi" => new("e202102251931481", "https://sg-hk4e-api.hoyolab.com/event/sol/info", "https://sg-hk4e-api.hoyolab.com/event/sol/sign", "gi", "hk4e_global", "https://act.hoyolab.com/"),
            "hsr" => new("e202303301540311", "https://sg-public-api.hoyolab.com/event/luna/os/info", "https://sg-public-api.hoyolab.com/event/luna/os/sign", "hsr", "hkrpg_global", "https://act.hoyolab.com/"),
            "zzz" => new("e202406031448091", "https://sg-act-nap-api.hoyolab.com/event/luna/zzz/os/info", "https://sg-act-nap-api.hoyolab.com/event/luna/zzz/os/sign", "zzz", "nap_global", "https://act.hoyolab.com/"),
            "bh3" => new("e202110291205111", "https://sg-public-api.hoyolab.com/event/mani/info", "https://sg-public-api.hoyolab.com/event/mani/sign", "honkai3rd", "bh3_global", "https://act.hoyolab.com/"),
            _ => throw new CheckInFailure("checkin_game_unknown") };
        if (platform != "cn") throw new CheckInFailure("checkin_platform_unknown");
        var ordinary = "https://api-takumi.mihoyo.com/event/luna/";
        return game switch {
            "gi" => new("e202311201442471", ordinary + "info", ordinary + "sign", "hk4e", "hk4e_cn", "https://www.miyoushe.com/ys/"),
            "hsr" => new("e202304121516551", ordinary + "info", ordinary + "sign", "hkrpg", "hkrpg_cn", "https://www.miyoushe.com/ys/"),
            "zzz" => new("e202406242138391", "https://act-nap-api.mihoyo.com/event/luna/zzz/info", "https://act-nap-api.mihoyo.com/event/luna/zzz/sign", "zzz", "nap_cn", "https://www.miyoushe.com/ys/"),
            "bh3" => new("e202306201626331", ordinary + "info", ordinary + "sign", "bh3", "bh3_cn", "https://www.miyoushe.com/bh3/"),
            _ => throw new CheckInFailure("checkin_game_unknown") };
    }
}

internal static class SklandDeviceCodec
{
    internal const string Organization = "UWXspnCCJN4sfYlNfqps";
    internal const string PublicKey = "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQCmxMNr7n8ZeT0tE1R9j/mPixoinPkeM+k4VGIn/s0k7N5rJAfnZ0eMER+QhwFvshzo0LNmeUkpR8uIlU/GEVr8mN28sKmwd2gpygqj0ePnBmOW4v0ZVwbSYK+izkhVFk2V/doLoMbWy6b+UnA8mkjvg0iYWRByfRsK2gdl7llqCwIDAQAB";
    internal const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/129.0.0.0 Safari/537.36 Edg/129.0.0.0";
    private static readonly (string Field, string Key, string Alias)[] Fields = [
        ("appId", "uy7mzc4h", "xx"), ("canvas", "snrn887t", "yk"), ("clientSize", "cpmjjgsu", "zx"),
        ("organization", "78moqjfc", "dp"), ("os", "je6vk6t4", "pj"), ("platform", "pakxhcd2", "gm"),
        ("plugins", "v51m3pzl", "kq"), ("pmf", "2mdeslu3", "vw"), ("referer", "y7bmrjlc", "ab"),
        ("res", "whxqm2a7", "hf"), ("rtype", "x8o2h2bl", "lo"), ("sdkver", "9q3dcxp2", "sc"),
        ("status", "2jbrxxw4", "an"), ("subVersion", "eo3i2puh", "ns"), ("svm", "fzj3kaeh", "qr"),
        ("time", "q2t3odsk", "nb"), ("timezone", "1uv05lj5", "as"), ("tn", "x9nzj1bp", "py"),
        ("trees", "acfs0xo4", "pi"), ("ua", "k92crp1t", "bj"), ("url", "y95hjkoo", "cf"), ("vpw", "r9924ab5", "ca") ];
    internal static Dictionary<string, object?> Profile(DateTimeOffset now, Guid view, Guid tree, Guid identity)
    {
        var prefix = now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + Digest(identity.ToByteArray()) + "00";
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) {
            ["appId"] = "default", ["organization"] = Organization, ["os"] = "web", ["protocol"] = 102,
            ["version"] = "3.0.0", ["sdkver"] = "3.0.0", ["subVersion"] = "1.0.0", ["rtype"] = "all", ["box"] = "",
            ["smid"] = prefix + Digest(Encoding.UTF8.GetBytes("smsk_web_" + prefix))[..14] + "0", ["time"] = 0,
            ["ua"] = UserAgent, ["platform"] = "Win32", ["url"] = "https://www.skland.com/", ["referer"] = "",
            ["plugins"] = "MicrosoftEdgePDFPluginPortableDocumentFormatinternal-pdf-viewer1,MicrosoftEdgePDFViewermhjfbmdgcfjbbpaeojofohoefgiehjai1",
            ["canvas"] = "259ffe69", ["timezone"] = -480, ["res"] = "1920_1080_24_1.25", ["clientSize"] = "0_0_1080_1920_1920_1080_1920_1080",
            ["status"] = "0011", ["vpw"] = view.ToString("D"), ["trees"] = tree.ToString("D"), ["svm"] = now.ToUnixTimeMilliseconds(), ["pmf"] = now.ToUnixTimeMilliseconds() };
        values["tn"] = Tn(values); return values;
    }
    internal static string Tn(IReadOnlyDictionary<string, object?> values)
    {
        var text = new StringBuilder();
        foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            text.Append(pair.Value switch {
                int number => checked((long)number * 10000).ToString(CultureInfo.InvariantCulture),
                long number => checked(number * 10000).ToString(CultureInfo.InvariantCulture),
                IReadOnlyDictionary<string, object?> nested => Tn(nested), null => "", string value => value,
                _ => throw new CheckInFailure("checkin_device_profile_invalid") });
        return Digest(Encoding.UTF8.GetBytes(text.ToString()));
    }
    internal static byte[] Request(IReadOnlyDictionary<string, object?> values, ReadOnlySpan<byte> identity, RSA publicKey)
    {
        if (identity.Length != 16) throw new CheckInFailure("checkin_device_profile_invalid");
        var mapped = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in values)
        {
            var rule = Fields.SingleOrDefault(rule => rule.Field == pair.Key);
            var value = pair.Value switch { null => "", string item => item, int item => item.ToString(CultureInfo.InvariantCulture),
                long item => item.ToString(CultureInfo.InvariantCulture), _ => throw new CheckInFailure("checkin_device_profile_invalid") };
            if (rule.Field is null) mapped.Add(pair.Key == "box" ? "jf" : pair.Key, pair.Value);
            else
            {
                using var des = DES.Create(); des.Key = Encoding.ASCII.GetBytes(rule.Key);
                mapped.Add(rule.Alias, Convert.ToBase64String(des.EncryptEcb(Pad(Encoding.UTF8.GetBytes(value), 8), PaddingMode.None)));
            }
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(mapped, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(json);
        var input = Pad(Encoding.ASCII.GetBytes(Convert.ToBase64String(compressed.ToArray())), 16);
        using var aes = Aes.Create(); aes.Key = Encoding.ASCII.GetBytes(Digest(identity)[..16]);
        var encrypted = aes.EncryptCbc(input, Encoding.ASCII.GetBytes("0102030405060708"), PaddingMode.None);
        return JsonSerializer.SerializeToUtf8Bytes(new { appId = "default", compress = 2, data = Convert.ToHexStringLower(encrypted), encode = 5,
            ep = Convert.ToBase64String(publicKey.Encrypt(identity, RSAEncryptionPadding.Pkcs1)), organization = Organization, os = "web" });
    }
    private static byte[] Pad(byte[] input, int block)
    { var padded = new byte[checked((input.Length / block + 1) * block)]; input.CopyTo(padded, 0); return padded; }
    internal static string Digest(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(MD5.HashData(value));
}
