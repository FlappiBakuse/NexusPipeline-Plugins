using System.Text;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameCheckIn;

[JsonConverter(typeof(SensitiveCaptureConverter<CapturedCookie>))]
internal sealed record CapturedCookie(string Domain, string Path, string Name, string Value)
{ public override string ToString() => "[captured cookie]"; }
[JsonConverter(typeof(SensitiveCaptureConverter<CapturedStorage>))]
internal sealed record CapturedStorage(string Origin, string Storage, string Key, string Value)
{ public override string ToString() => "[captured storage]"; }
[JsonConverter(typeof(SensitiveCaptureConverter<CapturedJsonValue>))]
internal sealed record CapturedJsonValue(string Id, string Value)
{ public override string ToString() => "[captured JSON value]"; }
[JsonConverter(typeof(SensitiveCaptureConverter<BrowserCredentialCapture>))]
internal sealed record BrowserCredentialCapture(CapturedCookie[] Cookies, CapturedStorage[] Storage, CapturedJsonValue[] JsonValues)
{ public override string ToString() => "[browser credential capture]"; }

internal static class LoginCapture
{
    internal static CredentialMaterial Normalize(string platform, BrowserCredentialCapture capture)
    {
        var policy = LoginPolicies.For(platform);
        if (capture.Cookies is null || capture.Storage is null || capture.JsonValues is null || capture.Cookies.Length > policy.Cookies.Length || capture.Storage.Length > 2 || capture.JsonValues.Length > 1 ||
            capture.Cookies.Any(cookie => cookie is null || cookie.Value is null || cookie.Value.Length > 16384 || !policy.Cookies.Any(rule => rule.Domain == cookie.Domain && rule.Path == cookie.Path && rule.Name == cookie.Name)) ||
            capture.Storage.Any(storage => storage is null || storage.Value is null || storage.Value.Length > 32768 || !policy.Storage.Any(rule => rule.Origin == storage.Origin && rule.Storage == storage.Storage && rule.Key == storage.Key)) ||
            capture.JsonValues.Any(value => value is null || value.Value is null || value.Value.Length > 16384 || !policy.JsonRequests.Any(rule => rule.Id == value.Id)) ||
            capture.Cookies.Select(cookie => (cookie.Domain, cookie.Name)).Distinct().Count() != capture.Cookies.Length ||
            capture.Storage.Select(storage => (storage.Origin, storage.Key)).Distinct().Count() != capture.Storage.Length ||
            capture.JsonValues.Select(value => value.Id).Distinct().Count() != capture.JsonValues.Length)
            throw new CheckInFailure("credential_capture_invalid");
        return platform switch {
            "cn" or "os" => Cookie(platform, capture.Cookies),
            "kuro" => new(RawToken(capture.Storage.SingleOrDefault(storage => storage.Key == "auth_token")?.Value), "browser", web:
                new("kuro", DistinctId: capture.Storage.SingleOrDefault(storage => storage.Key == "distinct_id")?.Value, DeviceId: null), maskedAccount: null),
            "skland" or "skport" => Passport(platform, capture),
            _ => throw new CheckInFailure("credential_capture_invalid") };
    }
    private static CredentialMaterial Cookie(string platform, CapturedCookie[] cookies)
    {
        var grouped = cookies.Where(cookie => cookie.Value.Length > 0).GroupBy(cookie => cookie.Name, StringComparer.Ordinal).ToArray();
        if (grouped.Any(group => group.Select(cookie => cookie.Value).Distinct(StringComparer.Ordinal).Count() > 1))
            throw new CheckInFailure("credential_capture_ambiguous");
        var values = grouped.ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        if (values.Values.Any(value => !CredentialCharacters.Cookie(value)))
            throw new CheckInFailure("credential_value_invalid");
        var (token, account, mid) = LoginPolicies.HoyoCookieNames(platform);
        if (!cookies.Any(cookie => cookie.Name == token && cookie.Value.Length > 0 &&
            cookies.Any(other => other.Domain == cookie.Domain && other.Name == account && other.Value.Length > 0)))
            throw new CheckInFailure("credential_fields_missing");
        var identity = values[account];
        if (identity.Length > 32 || !identity.All(char.IsAsciiDigit)) throw new CheckInFailure("credential_capture_ambiguous");
        return new(string.Join("; ", new[] { token, account, mid }.Where(values.ContainsKey).Select(name => name + "=" + values[name])), "browser", maskedAccount: null, web: null);
    }
    private static CredentialMaterial Passport(string platform, BrowserCredentialCapture capture)
    {
        var value = RawToken(capture.JsonValues.SingleOrDefault()?.Value); CredentialWebSession? web = null;
        if (platform == "skland")
        {
            var device = capture.Storage.SingleOrDefault()?.Value ?? throw new CheckInFailure("credential_device_missing");
            using var document = CheckInJson.Parse(Encoding.UTF8.GetBytes(device), 32768);
            web = new("skland", CheckInJson.Property(document.RootElement, "id", System.Text.Json.JsonValueKind.String).GetString(), DistinctId: null);
            web.Validate();
        }
        return new(value, "browser", web: web, maskedAccount: null);
    }
    internal static string RawToken(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 16384 || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '~' or '+' or '/' or '-' or '=')))
            throw new CheckInFailure("credential_value_invalid");
        var unpadded = value.TrimEnd('=');
        if (unpadded.Length == 0 || value.Length - unpadded.Length > 2 || unpadded.Contains('=')) throw new CheckInFailure("credential_value_invalid");
        return value;
    }
}

internal sealed record LoginCookieRule(string Domain, string Path, string Name);
internal sealed record LoginStorageRule(string Origin, string Storage, string Key);
internal sealed record LoginJsonRule(string Id, string Origin, string Endpoint, string Method, string[] Selector);
internal sealed record CheckInLoginPolicy(string Platform, string StartUrl, string[] Origins, string[] PopupOrigins,
    LoginCookieRule[] Cookies, LoginStorageRule[] Storage, LoginJsonRule[] JsonRequests);
internal static class LoginPolicies
{
    internal static readonly CheckInLoginPolicy[] Browser = [
        new("cn", "https://www.miyoushe.com/ys/", ["https://www.miyoushe.com", "https://user.mihoyo.com", "https://user.miyoushe.com"], ["https://user.mihoyo.com"],
            HoyoCookieRules("cn", ".mihoyo.com", ".miyoushe.com"), [], []),
        new("os", "https://www.hoyolab.com/", ["https://www.hoyolab.com", "https://account.hoyoverse.com", "https://account.hoyolab.com"], [],
            HoyoCookieRules("os", ".hoyolab.com"), [], []),
        new("skland", "https://www.skland.com/", ["https://www.skland.com", "https://user.hypergryph.com"], ["https://user.hypergryph.com"], [],
            [new("https://www.skland.com", "localStorage", "SK_SHUMEI_DEVICE_ID_KEY")],
            [new("passport-token", "https://www.skland.com", "https://web-api.skland.com/account/info/hg/check", "POST", ["data", "content"])]),
        new("skport", "https://www.skport.com/", ["https://www.skport.com", "https://user.gryphline.com"], ["https://user.gryphline.com"], [], [],
            [new("passport-token", "https://www.skport.com", "https://web-api.skport.com/cookie_store/account_token", "GET", ["data", "content"])]),
        new("kuro", "https://www.kurobbs.com/mc/home/9", ["https://www.kurobbs.com"], [], [],
            [new("https://www.kurobbs.com", "localStorage", "auth_token"), new("https://www.kurobbs.com", "localStorage", "distinct_id")], [])
    ];
    internal static (string Token, string Account, string Mid) HoyoCookieNames(string platform) => platform switch {
        "cn" => ("cookie_token_v2", "account_id_v2", "account_mid_v2"),
        "os" => ("ltoken_v2", "ltuid_v2", "ltmid_v2"),
        _ => throw new CheckInFailure("checkin_platform_unknown") };
    private static LoginCookieRule[] HoyoCookieRules(string platform, params string[] domains)
    {
        var (token, account, mid) = HoyoCookieNames(platform);
        return domains.SelectMany(domain => new[] { token, account, mid }.Select(name => new LoginCookieRule(domain, "/", name))).ToArray();
    }
    internal static CheckInLoginPolicy For(string platform) => Browser.SingleOrDefault(policy => policy.Platform == platform)
        ?? throw new CheckInFailure("checkin_browser_platform_unavailable");
}
