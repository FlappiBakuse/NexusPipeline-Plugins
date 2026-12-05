using System.Text.Json;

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
        var flags = new List<bool>(); var anyField = false; var anyParameter = false; var complete = false;
        foreach (var node in nodes)
        {
            if (node.TryGetProperty("risk_code", out var code))
            {
                if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var number) || number < 0) return "verification_state_unknown";
                flags.Add(number != 0);
            }
            if (node.TryGetProperty("is_risk", out var risk))
            { if (risk.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return "verification_state_unknown"; flags.Add(risk.GetBoolean()); }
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
        if (flags.Distinct().Count() > 1 || flags.Contains(false) && anyParameter) return "verification_state_unknown";
        if (flags.Contains(true)) return complete ? "captcha_required" : "challenge_incomplete";
        return anyParameter || anyField && !flags.Contains(false) ? "verification_state_unknown" : null;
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
