using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameCheckIn;

[JsonConverter(typeof(SensitiveCaptureConverter<TajiduoCredential>))]
internal sealed record TajiduoCredential(string AccessToken, string RefreshToken, string Uid, string DeviceId,
    string SdkToken, string SdkUid, string? RoleId)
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
