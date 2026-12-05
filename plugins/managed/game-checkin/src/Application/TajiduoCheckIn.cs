using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexusPipeline.Extensions.GameCheckIn;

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
