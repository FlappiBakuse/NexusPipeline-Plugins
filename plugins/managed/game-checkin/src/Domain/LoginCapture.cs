using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class ReadOnlyIdentity
{
    internal static CredentialMaterial Verify(string platform, JsonElement response, CredentialMaterial captured)
    {
        CheckInCatalog.Platform(platform);
        if (captured.Web is not null && captured.Web.Platform != platform) throw new CheckInFailure("credential_web_context_invalid");
        var codeName = platform is "cn" or "os" ? "retcode" : "code";
        var success = platform == "kuro" ? 200 : 0;
        var code = CheckInJson.Property(response, codeName, JsonValueKind.Number);
        if (!code.TryGetInt32(out var number) || number != success) throw new CheckInFailure("credential_not_authenticated");
        if (platform is "cn" or "os" && HoyoResponses.Error(response) is not null) throw new CheckInFailure("credential_rejected");
        var data = CheckInJson.Property(response, "data", JsonValueKind.Object);
        var account = platform switch {
            "cn" or "os" => CheckInJson.Property(data, "user_info", JsonValueKind.Object),
            "skland" => CheckInJson.Property(data, "user", JsonValueKind.Object),
            "skport" => CheckInJson.Property(CheckInJson.Property(data, "user", JsonValueKind.Object), "basicUser", JsonValueKind.Object),
            "kuro" => CheckInJson.Property(data, "mine", JsonValueKind.Object),
            _ => throw new CheckInFailure("credential_native_login_proof_required") };
        var id = CheckInJson.Id(account, platform is "cn" or "os" ? "uid" : platform == "kuro" ? "userId" : "id", limit: 128);
        if (platform is "cn" or "os")
        {
            if (id.Length > 32 || !id.All(char.IsAsciiDigit)) throw new CheckInFailure("credential_identity_invalid");
            captured.Use(value => {
                var (_, accountRange) = CredentialIdentity.RequireHoyoCookie(platform, value);
                if (!value[accountRange].SequenceEqual(id)) throw new CheckInFailure("credential_capture_ambiguous");
            });
        }
        else if (platform == "kuro" && !id.All(char.IsAsciiDigit)) throw new CheckInFailure("credential_identity_invalid");
        if (id.Length < 4) throw new CheckInFailure("credential_identity_invalid");
        var visible = id.Length >= 6 ? 2 : 1;
        var masked = platform + " · " + id[..visible] + new string('*', Math.Min(12, id.Length - visible * 2)) + id[^visible..];
        CredentialMaterial? verified = null;
        captured.Use(value => verified = new(value, "browser", masked, captured.Web));
        return verified!;
    }
}

internal sealed record CapturedCookie(string Domain, string Path, string Name, [property: JsonIgnore] string Value)
{ public override string ToString() => "[captured cookie]"; }
internal sealed record CapturedStorage(string Origin, string Storage, string Key, [property: JsonIgnore] string Value)
{ public override string ToString() => "[captured storage]"; }
internal sealed record CapturedJsonValue(string Id, [property: JsonIgnore] string Value)
{ public override string ToString() => "[captured JSON value]"; }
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
        if (values.Values.Any(value => !CredentialIdentity.IsCookieValue(value)))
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

internal sealed record TajiduoCredential([property: JsonIgnore] string AccessToken, [property: JsonIgnore] string RefreshToken, string Uid, [property: JsonIgnore] string DeviceId,
    [property: JsonIgnore] string SdkToken, string SdkUid, string? RoleId)
{
    internal static TajiduoCredential Parse(ReadOnlyMemory<byte> json)
    {
        using var document = CheckInJson.Parse(json, 16384); var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(property => property.Name is not ("accessToken" or "refreshToken" or "uid" or "deviceId" or "roleId" or "sdkToken" or "sdkUid")))
            throw new CheckInFailure("tajiduo_native_credential_required");
        string Text(string name) => CheckInJson.Property(root, name, JsonValueKind.String).GetString()!;
        if (root.TryGetProperty("roleId", out var roleValue) && roleValue.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            throw new CheckInFailure("tajiduo_native_credential_required");
        var sdkToken = Optional("sdkToken");
        var sdkUid = Optional("sdkUid");
        if (!CredentialWebSession.Header(sdkToken, 4096) || !Numeric(sdkUid))
            throw new CheckInFailure("tajiduo_sdk_credential_required");
        var credential = new TajiduoCredential(Text("accessToken"), Text("refreshToken"), Text("uid"), Text("deviceId"),
            sdkToken!, sdkUid!, Optional("roleId"));
        if (credential.NativeFieldError() is not null)
            throw new CheckInFailure("tajiduo_native_credential_required");
        return credential;

        string? Optional(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    }
    internal static TajiduoCredential Parse(ReadOnlySpan<char> value)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(value)];
        Encoding.UTF8.GetBytes(value, bytes);
        try { return Parse(bytes); }
        finally { Array.Clear(bytes); }
    }
    internal static TajiduoCredential Read(CredentialMaterial material)
    {
        TajiduoCredential? credential = null;
        material.Use(value => credential = Parse(value));
        return credential!;
    }
    internal static bool Numeric(string? value) => value is { Length: > 0 and <= 40 } && value.All(char.IsAsciiDigit);
    internal string? NativeFieldError() =>
        HeaderError(AccessToken, "access_token") ??
        (RefreshToken.Length == 0 ? null : HeaderError(RefreshToken, "refresh_token")) ??
        HeaderError(DeviceId, "device_id") ?? (!Numeric(Uid) ? "tajiduo_native_uid_invalid" :
            RoleId is not null && !Numeric(RoleId) ? "tajiduo_native_role_id_invalid" : null);

    private static string? HeaderError(string value, string field)
    {
        if (CredentialWebSession.Header(value, 4096)) return null;
        var reason = value.Length switch { 0 => "empty", > 4096 => "too_long", _ => "invalid" };
        return $"tajiduo_native_{field}_{reason}";
    }

    internal byte[] Encode() => CheckInJson.Bytes(new { AccessToken, RefreshToken, Uid, DeviceId, RoleId, SdkToken, SdkUid });
    public override string ToString() => "[Tajiduo native credential]";
}
internal static class ManualCredentials
{
    internal static CredentialMaterial Prepare(string platform, string value)
    {
        CheckInCatalog.Platform(platform);
        if (platform is "skland" or "skport" or "kuro") LoginCapture.RawToken(value);
        else if (platform is "cn" or "os") _ = CredentialIdentity.RequireHoyoCookie(platform, value);
        else _ = TajiduoCredential.Parse(value.AsSpan());
        return new(value, "manual", maskedAccount: null, web: null);
    }
}
