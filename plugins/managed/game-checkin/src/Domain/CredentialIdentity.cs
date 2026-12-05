using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class CredentialIdentity
{
    internal static char[] Project(string field, ReadOnlySpan<char> stored)
    {
        _ = CheckInCatalog.Platform(field);
        var bytes = new byte[Encoding.UTF8.GetByteCount(stored)]; Encoding.UTF8.GetBytes(stored, bytes);
        try
        {
            using var material = CredentialMaterial.Decode(bytes);
            if (material.Web is not null && material.Web.Platform != field) throw new CheckInFailure("credential_web_context_invalid");
            char[]? result = null;
            material.Use(value => {
                if (field is "cn" or "os") result = Cookie(field, value);
                else if (field == "tajiduo") result = Tajiduo(value);
                else
                {
                    _ = LoginCapture.RawToken(value.ToString()); result = Canonical(field, "raw", value, []);
                }
            });
            return result!;
        }
        finally { Array.Clear(bytes); }
    }
    private static char[] Cookie(string field, ReadOnlySpan<char> cookie)
    {
        var (token, account) = RequireHoyoCookie(field, cookie);
        return Canonical(field, "v2", cookie[token], cookie[account]);
    }
    internal static (Range Token, Range Account) RequireHoyoCookie(string field, ReadOnlySpan<char> cookie)
    {
        foreach (var character in cookie) if (character is < ' ' or > '~') throw new CheckInFailure("credential_identity_invalid");
        var fields = new Dictionary<string, (int Start, int Length)>(StringComparer.Ordinal);
        for (var start = 0; start <= cookie.Length;)
        {
            var separator = cookie[start..].IndexOf(';'); var end = separator < 0 ? cookie.Length : start + separator;
            var left = start; var right = end;
            while (left < right && cookie[left] == ' ') left++;
            while (right > left && cookie[right - 1] == ' ') right--;
            if (left < right)
            {
                var equals = cookie[left..right].IndexOf('=');
                if (equals <= 0) throw new CheckInFailure("credential_identity_invalid");
                var key = cookie.Slice(left, equals);
                foreach (var character in key)
                    if (!char.IsAsciiLetterOrDigit(character) && "!#$%&'*+-.^_`|~".IndexOf(character) < 0) throw new CheckInFailure("credential_identity_invalid");
                if (!fields.TryAdd(key.ToString(), (left + equals + 1, right - left - equals - 1))) throw new CheckInFailure("credential_identity_duplicate");
            }
            if (separator < 0) break; start = end + 1;
        }
        var (token, account, _) = LoginPolicies.HoyoCookieNames(field);
        if (!fields.TryGetValue(token, out var authentication) || authentication.Length == 0 ||
            !fields.TryGetValue(account, out var identity) || identity.Length == 0)
            throw new CheckInFailure("credential_fields_missing");
        // Retired authentication keys must never reach the upstream endpoint alongside the selected v2 identity.
        if (fields.ContainsKey(token[..^3]) || fields.ContainsKey(account[..^3]))
            throw new CheckInFailure("credential_capture_ambiguous");
        if (identity.Length > 32 || !CredentialCharacters.Cookie(cookie.Slice(authentication.Start, authentication.Length)))
            throw new CheckInFailure("credential_identity_invalid");
        foreach (var character in cookie.Slice(identity.Start, identity.Length))
            if (!char.IsAsciiDigit(character)) throw new CheckInFailure("credential_identity_invalid");
        return (authentication.Start..(authentication.Start + authentication.Length), identity.Start..(identity.Start + identity.Length));
    }
    private static char[] Tajiduo(ReadOnlySpan<char> value)
    {
        var credential = TajiduoCredential.Parse(value);
        return Canonical("tajiduo", "sdk", credential.SdkToken, credential.SdkUid);
    }
    private static char[] Canonical(string field, string kind, ReadOnlySpan<char> token, ReadOnlySpan<char> account)
    {
        var prefix = "nexus.game-checkin.identity/1\n" + field + "\n" + kind + "\n" + token.Length.ToString(CultureInfo.InvariantCulture) + ":";
        var middle = account.Length.ToString(CultureInfo.InvariantCulture) + ":";
        var result = new char[prefix.Length + token.Length + middle.Length + account.Length]; var offset = 0;
        prefix.AsSpan().CopyTo(result); offset += prefix.Length; token.CopyTo(result.AsSpan(offset)); offset += token.Length;
        middle.AsSpan().CopyTo(result.AsSpan(offset)); account.CopyTo(result.AsSpan(offset + middle.Length)); return result;
    }
}

internal static class CredentialRotation
{
    internal static bool CanRotate(string field, ReadOnlySpan<char> before, ReadOnlySpan<char> after)
    {
        if (field != "tajiduo") return false;
        var previousBytes = new byte[Encoding.UTF8.GetByteCount(before)]; Encoding.UTF8.GetBytes(before, previousBytes);
        var replacementBytes = new byte[Encoding.UTF8.GetByteCount(after)]; Encoding.UTF8.GetBytes(after, replacementBytes);
        try
        {
            using var previous = CredentialMaterial.Decode(previousBytes); using var replacement = CredentialMaterial.Decode(replacementBytes);
            if (previous.Source != replacement.Source || previous.MaskedAccount != replacement.MaskedAccount || previous.Web != replacement.Web || previous.Web is not null) return false;
            var old = TajiduoCredential.Read(previous); var next = TajiduoCredential.Read(replacement);
            return old.Uid == next.Uid && old.DeviceId == next.DeviceId && old.RoleId == next.RoleId &&
                old.SdkToken == next.SdkToken && old.SdkUid == next.SdkUid;
        }
        catch (Exception error) when (error is CheckInFailure or System.Text.Json.JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException) { return false; }
        finally { Array.Clear(previousBytes); Array.Clear(replacementBytes); }
    }
}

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
