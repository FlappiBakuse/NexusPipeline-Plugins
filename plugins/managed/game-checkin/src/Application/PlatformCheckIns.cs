using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class HoyoCheckIn(ICheckInNetwork network, ICheckInEffects effects, TimeProvider clock)
{
    internal async Task<CredentialMaterial> ValidateAsync(string platform, CredentialMaterial captured, CancellationToken cancellationToken)
    {
        if (platform is not ("cn" or "os")) throw new CheckInFailure("checkin_platform_unknown");
        string cookie = ""; captured.Use(value => cookie = value.ToString());
        var address = platform == "cn" ? "https://bbs-api.miyoushe.com/user/wapi/getUserFullInfo?gids=2" :
            "https://bbs-api-os.hoyolab.com/community/painter/wapi/user/full";
        using var user = await ReadAsync(platform, HoyoEndpoints.For(platform, "gi"), address, cookie, Guid.NewGuid().ToString("D"), null, cancellationToken);
        return ReadOnlyIdentity.Verify(platform, user.RootElement, captured);
    }
    internal async Task<CheckInGameResult> SignAsync(string platform, string gameCode, CredentialMaterial material,
        string deviceId, CancellationToken cancellationToken)
    {
        var endpoint = HoyoEndpoints.For(platform, gameCode); string cookie = "";
        material.Use(value => cookie = value.ToString());
        try
        {
            var gate = await CheckInEffectGate.BeginAsync(effects, platform, gameCode, cancellationToken);
            if (gate.Result is not null) return gate.Result;
            CheckInRole[] roles;
            if (platform == "cn")
            {
                using var document = await ReadAsync(platform, endpoint,
                    "https://api-takumi.mihoyo.com/binding/api/getUserGameRolesByCookieToken?game_biz=" + Uri.EscapeDataString(endpoint.GameBiz),
                    cookie, deviceId, null, cancellationToken);
                var error = HoyoResponses.Error(document.RootElement);
                if (error is not null) return CheckInResults.Result(platform, gameCode, error, success: false, effectState: "notSubmitted");
                roles = CheckInRoles.Hoyo(document.RootElement);
            }
            else roles = [new("account", "global", "account")];
            var results = new List<CheckInGameResult>();
            foreach (var role in roles)
                results.Add(await SignRoleAsync(platform, gameCode, endpoint, role, cookie, deviceId, gate.MaySubmit, cancellationToken));
            var result = CheckInResults.Aggregate(platform, gameCode, results);
            return await CheckInEffectGate.FinishAsync(effects, gate, result, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (CheckInFailure error) { return CheckInResults.Result(platform, gameCode, error.Code, success: false, effectState: "notSubmitted"); }
        catch (Exception error) when (error is not OutOfMemoryException) { return CheckInResults.Result(platform, gameCode, CheckInDiagnostics.Failure(error, "HoyoCheckIn.prepare", operationId: null, secondary: null), success: false, effectState: "notSubmitted"); }
    }
    private async Task<CheckInGameResult> SignRoleAsync(string platform, string game, HoyoEndpoint endpoint,
        CheckInRole role, string cookie, string deviceId, bool maySubmit, CancellationToken cancellationToken)
    {
        var lease = await effects.AcquireAsync(new(platform, game, role.RoleId, role.ServerId), cancellationToken);
        if (lease.State == "confirmed") return CheckInResults.Result(platform, game, "already", true, "confirmed");
        if (lease.State is not ("new" or "unknown")) return CheckInResults.Result(platform, game, "effect_unavailable", success: false, effectState: "notSubmitted");
        var submitted = false;
        try
        {
            var infoUrl = endpoint.Info + "?lang=" + (platform == "cn" ? "zh-cn" : "en-us") + "&act_id=" + Uri.EscapeDataString(endpoint.ActId);
            if (platform == "cn") infoUrl += "&region=" + Uri.EscapeDataString(role.ServerId) + "&uid=" + Uri.EscapeDataString(role.RoleId);
            using var before = await ReadAsync(platform, endpoint, infoUrl, cookie, deviceId, null, cancellationToken);
            var error = HoyoResponses.Error(before.RootElement);
            if (error is not null) return CheckInResults.Result(platform, game, error, effectState: lease.State == "unknown" || !maySubmit ? "unknown" : "notSubmitted", success: false);
            if (HoyoResponses.Signed(before.RootElement) == true)
            {
                await effects.ConfirmedAsync(lease, "hoyo_status_signed", cancellationToken);
                return CheckInResults.Result(platform, game, "already", true, "confirmed");
            }
            if (lease.State == "unknown" || !maySubmit) return CheckInResults.Result(platform, game, "effect_unknown", effectState: "unknown", success: false);
            if (HoyoResponses.FirstBind(before.RootElement)) return CheckInResults.Result(platform, game, "first_bind", success: false, effectState: "notSubmitted");
            if (HoyoResponses.Signed(before.RootElement) != false) return CheckInResults.Result(platform, game, "verification_state_unknown", success: false, effectState: "notSubmitted");
            var body = platform == "cn" ? CheckInJson.Bytes(new { act_id = endpoint.ActId, region = role.ServerId, uid = role.RoleId }) :
                CheckInJson.Bytes(new { lang = "en-us", act_id = endpoint.ActId });
            submitted = true; await effects.SubmittedAsync(lease, cancellationToken);
            using var sign = await ReadAsync(platform, endpoint, endpoint.Sign, cookie, deviceId, body, cancellationToken);
            error = HoyoResponses.Error(sign.RootElement);
            if (error is not null && error != "success_unconfirmed") return CheckInResults.Result(platform, game, error, effectState: "unknown", success: false);
            using var after = await ReadAsync(platform, endpoint, infoUrl, cookie, deviceId, null, cancellationToken);
            if (HoyoResponses.Error(after.RootElement) is null && HoyoResponses.Signed(after.RootElement) == true)
            {
                await effects.ConfirmedAsync(lease, "hoyo_post_status_signed", cancellationToken);
                return CheckInResults.Result(platform, game, "success", true, "confirmed");
            }
            return CheckInResults.Result(platform, game, "success_unconfirmed", effectState: "unknown", success: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return CheckInResults.Result(platform, game, submitted || lease.State == "unknown" || !maySubmit ? "success_unconfirmed" : CheckInDiagnostics.Failure(error, "HoyoCheckIn.submit", operationId: null, secondary: null),
            effectState: submitted || lease.State == "unknown" || !maySubmit ? "unknown" : "notSubmitted", success: false); }
    }
    private Task<JsonDocument> ReadAsync(string platform, HoyoEndpoint endpoint, string url, string cookie, string deviceId,
        byte[]? content, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["Cookie"] = cookie, ["Accept"] = "application/json", ["Referer"] = endpoint.Referer,
            ["Origin"] = platform == "cn" ? "https://www.miyoushe.com" : "https://act.hoyolab.com",
            ["x-rpc-signgame"] = endpoint.SignGame,
            ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36" };
        if (new Uri(url).Host == "bbs-api-os.hoyolab.com")
        { headers["Origin"] = "https://www.hoyolab.com"; headers["Referer"] = "https://www.hoyolab.com/"; headers["x-rpc-language"] = "en-us"; }
        if (platform == "cn")
        {
            if (!Guid.TryParse(deviceId, out var device)) throw new CheckInFailure("checkin_device_id_invalid");
            headers["DS"] = Signature(clock.GetUtcNow().ToUnixTimeSeconds(), RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 6));
            headers["x-rpc-device_id"] = device.ToString("D"); headers["x-rpc-app_version"] = "2.109.0";
            headers["x-rpc-channel"] = "miyousheluodi"; headers["x-rpc-client_type"] = "5"; headers["X-Requested-With"] = "com.mihoyo.hyperion";
        }
        return CheckInHttp.ReadAsync(network, new(new(url), content is null ? "GET" : "POST", headers, content ?? [], content is null ? null : "application/json"), cancellationToken);
    }
    internal static string Signature(long unixSeconds, string nonce)
    {
        if (nonce.Length != 6 || nonce.Any(character => !char.IsAsciiLetterOrDigit(character))) throw new CheckInFailure("checkin_nonce_invalid");
        var time = unixSeconds.ToString(CultureInfo.InvariantCulture);
        var checksum = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes("salt=d9200c846b10886e8c874fc33c8f308b&t=" + time + "&r=" + nonce)));
        return time + "," + nonce + "," + checksum;
    }
}

internal sealed class KuroCheckIn(ICheckInNetwork network, ICheckInEffects effects)
{
    internal async Task<CredentialMaterial> ValidateAsync(CredentialMaterial captured, CancellationToken cancellationToken)
    {
        using var user = await RequestAsync("/user/mineV2", captured, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("D"),
            new() { ["type"] = "1", ["searchType"] = "2" }, cancellationToken);
        var verified = ReadOnlyIdentity.Verify("kuro", user.RootElement, captured);
        try
        {
            var accountId = CheckInJson.Id(CheckInJson.Property(CheckInJson.Property(user.RootElement, "data", JsonValueKind.Object), "mine", JsonValueKind.Object), "userId", limit: 128);
            foreach (var game in CheckInCatalog.Platform("kuro").Games)
            {
                using var roles = await RequestAsync("/user/role/findRoleList", captured, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("D"),
                    new() { ["gameId"] = game.ExternalGameId! }, cancellationToken);
                if (Code(roles.RootElement) != 200) throw new CheckInFailure("credential_not_authenticated");
                if (CheckInRoles.Kuro(roles.RootElement, game.ExternalGameId!).Any(role => role.UserId != accountId))
                    throw new CheckInFailure("credential_capture_ambiguous");
            }
            return verified;
        }
        catch { verified.Dispose(); throw; }
    }
    internal async Task<CheckInGameResult> SignAsync(string gameCode, CredentialMaterial material, string deviceId, string distinctId,
        DateOnly localDate, CancellationToken cancellationToken)
    {
        var game = CheckInCatalog.Game("kuro", gameCode);
        try
        {
            var gate = await CheckInEffectGate.BeginAsync(effects, "kuro", gameCode, cancellationToken);
            if (gate.Result is not null) return gate.Result;
            if (!gate.MaySubmit) return CheckInResults.Result("kuro", gameCode, "effect_unknown", effectState: "unknown", success: false);
            using var response = await RequestAsync("/user/role/findRoleList", material, deviceId, distinctId,
                new() { ["gameId"] = game.ExternalGameId! }, cancellationToken);
            if (Code(response.RootElement) != 200) return Failure(gameCode, Code(response.RootElement));
            var roles = CheckInRoles.Kuro(response.RootElement, game.ExternalGameId!); var results = new List<CheckInGameResult>();
            foreach (var role in roles) results.Add(await SignRoleAsync(game, material, role, deviceId, distinctId, localDate, cancellationToken));
            var result = CheckInResults.Aggregate("kuro", gameCode, results);
            return await CheckInEffectGate.FinishAsync(effects, gate, result, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (CheckInFailure error) { return CheckInResults.Result("kuro", gameCode, error.Code, success: false, effectState: "notSubmitted"); }
        catch (Exception error) when (error is not OutOfMemoryException) { return CheckInResults.Result("kuro", gameCode, CheckInDiagnostics.Failure(error, "KuroCheckIn.prepare", operationId: null, secondary: null), success: false, effectState: "notSubmitted"); }
    }
    private async Task<CheckInGameResult> SignRoleAsync(CheckInGame game, CredentialMaterial material, CheckInRole role, string device,
        string distinct, DateOnly date, CancellationToken cancellationToken)
    {
        var lease = await effects.AcquireAsync(new("kuro", game.Code, role.RoleId, role.ServerId), cancellationToken);
        if (lease.State == "confirmed") return CheckInResults.Result("kuro", game.Code, "already", true, "confirmed");
        if (lease.State != "new") return CheckInResults.Result("kuro", game.Code, "effect_unknown", effectState: "unknown", success: false);
        var submitted = false;
        try
        {
            submitted = true; await effects.SubmittedAsync(lease, cancellationToken);
            using var response = await RequestAsync("/encourage/signIn/v2", material, device, distinct, new() {
                ["gameId"] = game.ExternalGameId!, ["serverId"] = role.ServerId, ["roleId"] = role.RoleId, ["userId"] = role.UserId,
                ["reqMonth"] = date.ToString("MM", CultureInfo.InvariantCulture) }, cancellationToken);
            var code = Code(response.RootElement);
            if (code is not (200 or 1511)) return Failure(game.Code, code) with { EffectState = "unknown" };
            await effects.ConfirmedAsync(lease, "kuro_attendance_" + code, cancellationToken);
            return CheckInResults.Result("kuro", game.Code, code == 200 ? "success" : "already", true, "confirmed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return CheckInResults.Result("kuro", game.Code, submitted ? "success_unconfirmed" : "effect_unavailable", effectState: submitted ? "unknown" : "notSubmitted", success: false); }
    }
    private Task<JsonDocument> RequestAsync(string path, CredentialMaterial material, string deviceId, string distinctId,
        Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(deviceId, out _) || !Guid.TryParse(distinctId, out var distinct)) throw new CheckInFailure("checkin_device_id_invalid");
        var web = material.Web;
        if (web is not null) { web.Validate(); if (web.Platform != "kuro") throw new CheckInFailure("credential_web_context_invalid"); }
        string token = ""; material.Use(value => token = LoginCapture.RawToken(value.ToString()));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["Accept"] = "application/json", ["token"] = token, ["source"] = web is null ? "android" : "h5", ["lang"] = "zh-Hans",
            ["devcode"] = deviceId, ["distinct_id"] = web?.DistinctId ?? distinct.ToString("D"), ["countrycode"] = "CN", ["version"] = "2.2.0",
            ["User-Agent"] = web is null ? "Mozilla/5.0 (Linux; Android 14; NexusPipeline) AppleWebKit/537.36 Chrome/126.0 Mobile Safari/537.36 Kuro/2.2.0 KuroGameBox/2.2.0" :
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36" };
        if (web is null) { headers["model"] = "NexusPipeline"; headers["versioncode"] = "2200"; headers["x-requested-with"] = "com.kurogame.kjq"; }
        else { headers["Origin"] = "https://www.kurobbs.com"; headers["Referer"] = "https://www.kurobbs.com/"; }
        var encoded = string.Join("&", fields.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return CheckInHttp.ReadAsync(network, new(new("https://api.kurobbs.com" + path), "POST", headers, Encoding.UTF8.GetBytes(encoded),
            "application/x-www-form-urlencoded"), cancellationToken);
    }
    private static int Code(JsonElement root) => CheckInJson.Property(root, "code", JsonValueKind.Number).TryGetInt32(out var code)
        ? code : throw new CheckInFailure("verification_state_unknown");
    private static CheckInGameResult Failure(string game, int code) => CheckInResults.Result("kuro", game,
        code is 220 or 230 ? "credential_expired" : code == 1513 ? "manual_action_required" : "api_error", success: false, effectState: "notSubmitted");
}

internal interface ICheckInPassportDevice
{
    ValueTask<string> GetAsync(CancellationToken cancellationToken);
}
internal sealed class PassportCheckIn(ICheckInNetwork network, ICheckInEffects effects, ICheckInPassportDevice devices, TimeProvider clock)
{
    private sealed record Profile(string Platform, string AuthOrigin, string ApiOrigin, string AppCode, string ClientPlatform, string Version, bool Browser)
    {
        internal string Origin => Platform == "skland" ? "https://www.skland.com" : "https://www.skport.com";
    }
    private sealed record Session(string Credential, string SigningKey, Profile Profile, string Device)
    { public override string ToString() => "[passport session]"; }
    private static Profile Configuration(string platform, bool endfield, bool browser) => platform switch {
        "skland" => new(platform, "https://as.hypergryph.com", "https://zonai.skland.com", "4ca99fa6b56cc2ba",
            endfield || browser ? "3" : "1", endfield || browser ? "1.0.0" : "1.5.1", browser),
        "skport" => new(platform, "https://as.gryphline.com", "https://zonai.skport.com", "6eb76d4e13aa36e6", "3", "1.0.0", true),
        _ => throw new CheckInFailure("checkin_platform_unknown") };
    internal async Task<CredentialMaterial> ValidateAsync(string platform, CredentialMaterial captured, CancellationToken cancellationToken)
    {
        var session = await AuthenticateAsync(platform, true, captured, cancellationToken);
        var url = session.Profile.ApiOrigin + (platform == "skport" ? "/web/v2/user" : "/web/v1/user");
        using var user = await SignedAsync(session, url, null, null, cancellationToken);
        using var bindings = await SignedAsync(session, session.Profile.ApiOrigin + "/api/v1/game/player/binding", null, null, cancellationToken);
        RequireCode(bindings.RootElement, "code", 0);
        CheckInJson.Property(CheckInJson.Property(bindings.RootElement, "data", JsonValueKind.Object), "list", JsonValueKind.Array);
        return ReadOnlyIdentity.Verify(platform, user.RootElement, captured);
    }
    internal async Task<CheckInGameResult> SignAsync(string platform, string gameCode, CredentialMaterial material, CancellationToken cancellationToken)
    {
        CheckInCatalog.Game(platform, gameCode); var endfield = gameCode == "endfield";
        try
        {
            var gate = await CheckInEffectGate.BeginAsync(effects, platform, gameCode, cancellationToken);
            if (gate.Result is not null) return gate.Result;
            if (!gate.MaySubmit) return CheckInResults.Result(platform, gameCode, "effect_unknown", effectState: "unknown", success: false);
            var session = await AuthenticateAsync(platform, endfield, material, cancellationToken);
            if (endfield && material.Web is null && platform == "skland") session = session with { Device = "" };
            using var bindings = await SignedAsync(session, session.Profile.ApiOrigin + "/api/v1/game/player/binding", null, null, cancellationToken);
            RequireCode(bindings.RootElement, "code", 0);
            var roles = CheckInRoles.Passport(bindings.RootElement, endfield); var results = new List<CheckInGameResult>();
            foreach (var role in roles) results.Add(await AttendanceAsync(platform, gameCode, session, role, endfield, cancellationToken));
            var result = CheckInResults.Aggregate(platform, gameCode, results);
            return await CheckInEffectGate.FinishAsync(effects, gate, result, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (CheckInFailure error) { return CheckInResults.Result(platform, gameCode, error.Code, success: false, effectState: "notSubmitted"); }
        catch (Exception error) when (error is not OutOfMemoryException) { return CheckInResults.Result(platform, gameCode, CheckInDiagnostics.Failure(error, "PassportCheckIn.prepare", operationId: null, secondary: null), success: false, effectState: "notSubmitted"); }
    }
    private async Task<CheckInGameResult> AttendanceAsync(string platform, string game, Session session, CheckInRole role,
        bool endfield, CancellationToken cancellationToken)
    {
        var lease = await effects.AcquireAsync(new(platform, game, role.RoleId, role.ServerId), cancellationToken);
        if (lease.State == "confirmed") return CheckInResults.Result(platform, game, "already", true, "confirmed");
        if (lease.State != "new") return CheckInResults.Result(platform, game, "effect_unknown", effectState: "unknown", success: false);
        var submitted = false;
        try
        {
            var body = endfield ? Array.Empty<byte>() : CheckInJson.Bytes(new { uid = role.UserId, gameId = "1" });
            Dictionary<string, string>? extra = endfield ? new() { ["sk-game-role"] = "3_" + role.RoleId + "_" + role.ServerId } : null;
            submitted = true; await effects.SubmittedAsync(lease, cancellationToken);
            using var response = await SignedAsync(session, session.Profile.ApiOrigin + "/api/v1/game/" + (endfield ? "endfield/attendance" : "attendance"), body, extra, cancellationToken);
            var code = Code(response.RootElement, "code");
            if (code is 0 or 10001)
            {
                await effects.ConfirmedAsync(lease, "passport_attendance_" + code, cancellationToken);
                return CheckInResults.Result(platform, game, code == 0 ? "success" : "already", true, "confirmed");
            }
            return CheckInResults.Result(platform, game, code is 401 or 10002 ? "credential_expired" : "api_error", effectState: "unknown", success: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return CheckInResults.Result(platform, game, submitted ? "success_unconfirmed" : "effect_unavailable", effectState: submitted ? "unknown" : "notSubmitted", success: false); }
    }
    private async Task<Session> AuthenticateAsync(string platform, bool endfield, CredentialMaterial material, CancellationToken cancellationToken)
    {
        var profile = Configuration(platform, endfield, material.Web is not null); var device = "";
        if (material.Web is { } web)
        { web.Validate(); if (web.Platform != platform) throw new CheckInFailure("credential_web_context_invalid"); device = web.DeviceId ?? ""; }
        else if (platform == "skland") device = await devices.GetAsync(cancellationToken);
        if (platform == "skland" && !CredentialWebSession.Header(device, 16384)) throw new CheckInFailure("credential_device_missing");
        string token = ""; material.Use(value => token = LoginCapture.RawToken(value.ToString()));
        using var grant = await UnsignedAsync(profile, device, profile.AuthOrigin + "/user/oauth2/v2/grant",
            CheckInJson.Bytes(new { token, appCode = profile.AppCode, type = 0 }), cancellationToken);
        RequireCode(grant.RootElement, "status", 0);
        var code = CheckInJson.Property(CheckInJson.Property(grant.RootElement, "data", JsonValueKind.Object), "code", JsonValueKind.String).GetString();
        LoginCapture.RawToken(code);
        using var exchange = await UnsignedAsync(profile, device, profile.ApiOrigin + "/web/v1/user/auth/generate_cred_by_code",
            CheckInJson.Bytes(new { kind = 1, code }), cancellationToken);
        RequireCode(exchange.RootElement, "code", 0);
        var data = CheckInJson.Property(exchange.RootElement, "data", JsonValueKind.Object);
        return new(LoginCapture.RawToken(CheckInJson.Property(data, "cred", JsonValueKind.String).GetString()),
            LoginCapture.RawToken(CheckInJson.Property(data, "token", JsonValueKind.String).GetString()), profile, device);
    }
    private Dictionary<string, string> Headers(Profile profile, string device)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept"] = "application/json",
            ["platform"] = profile.ClientPlatform, ["vName"] = profile.Version, ["dId"] = device,
            ["timestamp"] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["User-Agent"] = profile.Browser ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36" :
                "Skland/1.5.1 (com.hypergryph.skland; build:100501001; Android 34; ) Okhttp/4.11.0" };
        if (profile.Browser) { headers["Origin"] = profile.Origin; headers["Referer"] = profile.Origin + "/"; }
        else headers["X-Requested-With"] = "com.hypergryph.skland";
        return headers;
    }
    private Task<JsonDocument> UnsignedAsync(Profile profile, string device, string url, byte[] body, CancellationToken cancellationToken) =>
        CheckInHttp.ReadAsync(network, new(new(url), "POST", Headers(profile, device), body, "application/json"), cancellationToken);
    private Task<JsonDocument> SignedAsync(Session session, string url, byte[]? body, Dictionary<string, string>? extra, CancellationToken cancellationToken)
    {
        var uri = new Uri(url); var headers = Headers(session.Profile, session.Device); headers["cred"] = session.Credential;
        headers["sign"] = Signature(session.SigningKey, uri.AbsolutePath, body ?? [], headers["timestamp"], session.Device, session.Profile.ClientPlatform, session.Profile.Version);
        if (extra is not null) foreach (var pair in extra) headers[pair.Key] = pair.Value;
        return CheckInHttp.ReadAsync(network, new(uri, body is null ? "GET" : "POST", headers, body ?? [], body is null ? null : "application/json"), cancellationToken);
    }
    internal static string Signature(string token, string path, ReadOnlySpan<byte> body, string timestamp, string device, string platform, string version)
    {
        var header = JsonSerializer.Serialize(new { platform, timestamp, dId = device, vName = version },
            new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var message = Encoding.UTF8.GetBytes(path + Encoding.UTF8.GetString(body) + timestamp + header);
        var key = Encoding.UTF8.GetBytes(token);
        try
        {
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, message));
            return Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(signature)));
        }
        finally { Array.Clear(key); Array.Clear(message); }
    }
    private static int Code(JsonElement root, string name) => CheckInJson.Property(root, name, JsonValueKind.Number).TryGetInt32(out var code)
        ? code : throw new CheckInFailure("verification_state_unknown");
    private static void RequireCode(JsonElement root, string field, int success)
    {
        var code = Code(root, field);
        if (code != success) throw new CheckInFailure(code is 1 or 401 or 10000 or 10002 ? "credential_expired" : "api_error");
    }
}

internal sealed class TajiduoCheckIn(ICheckInNetwork network, ICheckInEffects effects, TimeProvider clock)
{
    internal async Task<CheckInGameResult> SignAsync(CredentialMaterial material, CancellationToken cancellationToken)
    {
        var submitted = false;
        try
        {
            var credential = TajiduoCredential.Read(material);
            var gate = await CheckInEffectGate.BeginAsync(effects, "tajiduo", "nte", cancellationToken);
            if (gate.Result is not null) return gate.Result;
            using var roles = await RequestAsync(credential, "/usercenter/api/v2/getGameRoles?gameId=1289", false, true, null, cancellationToken);
            if (Code(roles.RootElement) != 0) return Result("api_error", success: false, effect: "notSubmitted");
            var roleId = CheckInRoles.Tajiduo(roles.RootElement, credential.RoleId);
            var lease = await effects.AcquireAsync(new("tajiduo", "nte", roleId, "1289"), cancellationToken);
            if (lease.State == "confirmed") return await CheckInEffectGate.FinishAsync(effects, gate, Result("already", true, "confirmed"), cancellationToken);
            if (lease.State is not ("new" or "unknown")) return Result("effect_unavailable", success: false, effect: "notSubmitted");
            using var before = await RequestAsync(credential, "/apihub/awapi/signin/state?gameId=1289", false, false, null, cancellationToken);
            var signed = Signed(before.RootElement);
            if (signed == true)
            {
                await effects.ConfirmedAsync(lease, "tajiduo_status_signed", cancellationToken);
                return await CheckInEffectGate.FinishAsync(effects, gate, Result("already", true, "confirmed"), cancellationToken);
            }
            if (lease.State == "unknown" || !gate.MaySubmit) return Result("effect_unknown", effect: "unknown", success: false);
            if (signed != false) return Result("verification_state_unknown", success: false, effect: "notSubmitted");
            submitted = true; await effects.SubmittedAsync(lease, cancellationToken);
            using var sign = await RequestAsync(credential, "/apihub/awapi/sign", true, false,
                new() { ["gameId"] = "1289", ["roleId"] = roleId }, cancellationToken);
            using var after = await RequestAsync(credential, "/apihub/awapi/signin/state?gameId=1289", false, false, null, cancellationToken);
            if (Signed(after.RootElement) == true)
            {
                await effects.ConfirmedAsync(lease, "tajiduo_post_status_signed", cancellationToken);
                return await CheckInEffectGate.FinishAsync(effects, gate, Result("success", true, "confirmed"), cancellationToken);
            }
            return Result("success_unconfirmed", effect: "unknown", success: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { if (submitted) throw new CheckInInterrupted(true); throw; }
        catch (CheckInFailure error)
        {
            if (submitted) return Result("success_unconfirmed", effect: "unknown", success: false);
            return Result(error.Code == "credential_not_authenticated" ? "credential_expired" : error.Code, success: false, effect: "notSubmitted");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return Result(submitted ? "success_unconfirmed" : CheckInDiagnostics.Failure(error, "TajiduoCheckIn.submit", operationId: null, secondary: null), effect: submitted ? "unknown" : "notSubmitted", success: false); }
    }
    private Task<JsonDocument> RequestAsync(TajiduoCredential credential, string route, bool post, bool native,
        Dictionary<string, string>? fields, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept"] = "application/json" };
        headers[native ? "AuthorizationV2" : "Authorization"] = credential.AccessToken;
        if (native) AddNativeHeaders(headers, credential.Uid, credential.DeviceId, clock.GetUtcNow().ToUnixTimeSeconds(), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)));
        else
        {
            headers["Origin"] = "https://webstatic.tajiduo.com"; headers["Referer"] = "https://webstatic.tajiduo.com/";
        }
        var form = fields is null ? "" : string.Join("&", fields.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return CheckInHttp.ReadAsync(network, new(new("https://bbs-api.tajiduo.com" + route), post ? "POST" : "GET", headers,
            post ? Encoding.UTF8.GetBytes(form) : [], post ? "application/x-www-form-urlencoded" : null), cancellationToken);
    }
    internal static void AddNativeHeaders(Dictionary<string, string> headers, string uid, string device, long timestamp, string nonce)
    {
        if (!TajiduoCredential.Numeric(uid) || !CredentialWebSession.Header(device, 4096)) throw new CheckInFailure("tajiduo_native_credential_required");
        headers["appVersion"] = "1.2.7"; headers["platform"] = "android"; headers["uid"] = uid;
        headers["deviceId"] = device; headers["Referer"] = "https://app.tajiduo.com/"; headers["ds"] = Signature(timestamp, nonce); headers["User-Agent"] = "okhttp/4.12.0";
    }
    internal static string Signature(long timestamp, string nonce) => timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + nonce + "," +
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + nonce + "1.2.7pUds3dfMkl")));
    private static int Code(JsonElement root)
    {
        if (!CheckInJson.Property(root, "code", JsonValueKind.Number).TryGetInt32(out var code))
            throw new CheckInFailure("verification_state_unknown");
        if (code is 401 or 402 or 4011) throw new CheckInFailure("credential_expired");
        return code;
    }
    private static bool? Signed(JsonElement root) => Code(root) == 0 && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty("todaySign", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
    private static CheckInGameResult Result(string code, bool success, string effect) => CheckInResults.Result("tajiduo", "nte", code, success, effect);
}

internal sealed class TajiduoAuthentication(ICheckInNetwork network, TimeProvider clock)
{
    private const string SdkKey = "89155cc4e8634ec5b1b6364013b23e3e";
    internal async Task SendCodeAsync(string phone, string device, CancellationToken cancellationToken)
    {
        Validate("send", phone, "");
        var fields = Fields(device, true); fields["cellphone"] = phone; fields["areaCodeId"] = "1"; fields["type"] = "16";
        using var response = await SdkAsync("/m/newApi/sendPhoneCaptchaWithOutLogin", fields, false, "tajiduo_sms_send_rejected", cancellationToken);
    }
    internal async Task<CredentialMaterial> LoginAsync(string mode, string phone, CredentialMaterial authenticationSecret,
        string device, CancellationToken cancellationToken)
    {
        if (mode is not ("sms" or "password")) throw new CheckInFailure("tajiduo_login_input_invalid");
        string value = ""; authenticationSecret.Use(characters => value = characters.ToString()); Validate(mode, phone, value);
        if (mode == "sms")
        {
            var check = Fields(device, true); check["cellphone"] = phone; check["captcha"] = value;
            using var response = await SdkAsync("/m/newApi/checkPhoneCaptchaWithOutLogin", check, false, "tajiduo_sms_verification_rejected", cancellationToken);
        }
        var fields = Fields(device, false);
        if (mode == "password") { fields["username"] = Encrypt(phone); fields["password"] = Encrypt(value); }
        else { fields["areaCodeId"] = "1"; fields["captcha"] = Encrypt(value); fields["cellphone"] = Encrypt(phone); fields["type"] = "16"; }
        using var login = await SdkAsync(mode == "password" ? "/openApi/secureLogin" : "/openApi/sms/new/login", fields, true,
            "tajiduo_account_login_rejected", cancellationToken);
        var result = CheckInJson.Property(login.RootElement, "result", JsonValueKind.Object);
        var sdkToken = CheckInJson.Property(result, "token", JsonValueKind.String).GetString(); var identity = CheckInJson.Id(result, "userId", 40);
        if (!CredentialWebSession.Header(sdkToken, 4096) || !TajiduoCredential.Numeric(identity)) throw new CheckInFailure("credential_identity_invalid");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept"] = "application/json", ["AuthorizationV2"] = "" };
        TajiduoCheckIn.AddNativeHeaders(headers, "0", device, clock.GetUtcNow().ToUnixTimeSeconds(), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)));
        var form = EncodeForm(new() { ["token"] = sdkToken!, ["userIdentity"] = identity, ["appId"] = "10551" });
        using var native = await ReadCheckedAsync(new(new("https://bbs-api.tajiduo.com/usercenter/api/loginV2"), "POST", headers, form,
            "application/x-www-form-urlencoded"), "tajiduo_community_login_rejected", cancellationToken);
        var data = CheckInJson.Property(native.RootElement, "data", JsonValueKind.Object);
        var credential = new TajiduoCredential(CheckInJson.Property(data, "accessToken", JsonValueKind.String).GetString()!,
            CheckInJson.Property(data, "refreshToken", JsonValueKind.String).GetString()!, CheckInJson.Id(data, "uid", 40), device, sdkToken!, identity, RoleId: null);
        if (credential.NativeFieldError() is { } error) throw new CheckInFailure(error);
        var bytes = credential.Encode(); var characters = Encoding.UTF8.GetChars(bytes);
        try
        {
            _ = TajiduoCredential.Parse(bytes); var uid = credential.Uid;
            if (uid.Length < 4) throw new CheckInFailure("credential_identity_invalid");
            var visible = uid.Length >= 6 ? 2 : 1;
            return new(characters, "browser", "tajiduo · " + uid[..visible] + new string('*', Math.Min(12, uid.Length - visible * 2)) + uid[^visible..], web: null);
        }
        finally { Array.Clear(bytes); Array.Clear(characters); }
    }
    internal static void Validate(string mode, string phone, string value)
    {
        if (mode is not ("send" or "sms" or "password") || phone.Length != 11 || !phone.All(char.IsAsciiDigit) ||
            mode == "sms" && (value.Length is < 4 or > 8 || !value.All(char.IsAsciiDigit)) ||
            mode == "password" && (value.Length is < 1 or > 512 || value.Any(char.IsControl))) throw new CheckInFailure("tajiduo_login_input_invalid");
    }
    private Dictionary<string, string> Fields(string device, bool seconds)
    {
        if (!CredentialWebSession.Header(device, 4096)) throw new CheckInFailure("checkin_device_id_invalid");
        return new() { ["adm"] = "", ["appId"] = "10550", ["bid"] = "com.pwrd.htassistant", ["channelId"] = "1", ["deviceId"] = device,
            ["deviceModel"] = "Pixel 6", ["deviceName"] = "Pixel 6", ["deviceSys"] = "14", ["deviceType"] = "Pixel 6", ["idfa"] = "",
            ["sdkVersion"] = "4.327.0", ["t"] = (seconds ? clock.GetUtcNow().ToUnixTimeSeconds() : clock.GetUtcNow().ToUnixTimeMilliseconds()).ToString(System.Globalization.CultureInfo.InvariantCulture),
            [seconds ? "imei" : "mac"] = "", [seconds ? "versionCode" : "version"] = "19" };
    }
    private async Task<JsonDocument> SdkAsync(string route, Dictionary<string, string> fields, bool keepEmpty,
        string rejectionCode, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["User-Agent"] = "LaohuSDK/4.327.0 (android os 14;mobile manufacturer Google; model Pixel 6)" };
        if (route == "/openApi/secureLogin") headers["robot-auth-type"] = "2";
        fields["sign"] = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(string.Concat(fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value)) + SdkKey)));
        try
        {
            return await ReadCheckedAsync(new(new("https://user.laohu.com" + route), "POST", headers,
                EncodeForm(fields.Where(pair => keepEmpty || pair.Value.Length > 0).ToDictionary()), "application/x-www-form-urlencoded"),
                rejectionCode, cancellationToken);
        }
        finally { fields.Clear(); }
    }
    private async Task<JsonDocument> ReadCheckedAsync(CheckInRequest request, string rejectionCode, CancellationToken cancellationToken)
    {
        JsonDocument result;
        try { result = await CheckInHttp.ReadAsync(network, request, cancellationToken); }
        catch (CheckInFailure error) when (error.Code == "credential_not_authenticated") { throw new CheckInFailure(rejectionCode); }
        try
        {
            if (!CheckInJson.Property(result.RootElement, "code", JsonValueKind.Number).TryGetInt32(out var code) || code != 0)
                throw new CheckInFailure(rejectionCode);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    private static byte[] EncodeForm(Dictionary<string, string> values) => Encoding.UTF8.GetBytes(string.Join("&",
        values.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))));
    private static string Encrypt(string value)
    {
        using var aes = Aes.Create(); aes.Key = Encoding.ASCII.GetBytes(SdkKey[^16..]); var bytes = Encoding.UTF8.GetBytes(value);
        try { return Convert.ToBase64String(aes.EncryptEcb(bytes, PaddingMode.PKCS7)); }
        finally { Array.Clear(bytes); }
    }
}
