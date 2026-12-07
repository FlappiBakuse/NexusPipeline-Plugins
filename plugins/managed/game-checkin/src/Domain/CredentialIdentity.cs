using System.Globalization;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class CredentialIdentity
{
    internal static char[] Project(string field, ReadOnlySpan<char> stored)
    {
        using var material = CredentialMaterial.Decode(stored);
        char[]? result = null;
        material.Use(value => {
            if (field is "cn" or "os")
            {
                var (token, account) = RequireHoyoCookie(field, value);
                result = Canonical(field, "v2", value[token], value[account]);
            }
            else if (field == "tajiduo")
            {
                var credential = TajiduoCredential.Parse(value);
                result = Canonical(field, "sdk", credential.SdkToken, credential.SdkUid);
            }
            else result = Canonical(field, "raw", value, []);
        });
        return result!;
    }

    internal static (Range Token, Range Account) RequireHoyoCookie(string field, ReadOnlySpan<char> cookie)
    {
        var (token, account, _) = LoginPolicies.HoyoCookieNames(field);
        var fields = new Dictionary<string, Range>(StringComparer.Ordinal);
        foreach (var segment in cookie.Split(';'))
        {
            var part = cookie[segment];
            var trimmed = part.Trim();
            if (trimmed.IsEmpty) continue;
            var equals = trimmed.IndexOf('=');
            if (equals < 1) throw new CheckInFailure("credential_value_invalid");
            var start = segment.Start.Value + part.IndexOf(trimmed, StringComparison.Ordinal);
            if (!fields.TryAdd(trimmed[..equals].ToString(), (start + equals + 1)..(start + trimmed.Length)))
                throw new CheckInFailure("credential_capture_ambiguous");
        }
        if (!fields.TryGetValue(token, out var authentication) || !fields.TryGetValue(account, out var identity))
            throw new CheckInFailure("credential_fields_missing");
        if (fields.ContainsKey(token[..^3]) || fields.ContainsKey(account[..^3]))
            throw new CheckInFailure("credential_capture_ambiguous");
        if (!IsCookieValue(cookie[authentication]) || cookie[identity] is not { Length: > 0 and <= 32 }
            || cookie[identity].ContainsAnyExceptInRange('0', '9'))
            throw new CheckInFailure("credential_value_invalid");
        return (authentication, identity);
    }

    internal static bool IsCookieValue(ReadOnlySpan<char> value) => !value.IsEmpty
        && !value.ContainsAnyExceptInRange('!', '~') && !value.ContainsAny("\"\\,;");

    private static char[] Canonical(string field, string kind, ReadOnlySpan<char> token, ReadOnlySpan<char> account)
    {
        var prefix = $"nexus.game-checkin.identity/1\n{field}\n{kind}\n{token.Length.ToString(CultureInfo.InvariantCulture)}:";
        var middle = account.Length.ToString(CultureInfo.InvariantCulture) + ":";
        var result = new char[prefix.Length + token.Length + middle.Length + account.Length];
        prefix.AsSpan().CopyTo(result);
        token.CopyTo(result.AsSpan(prefix.Length));
        middle.AsSpan().CopyTo(result.AsSpan(prefix.Length + token.Length));
        account.CopyTo(result.AsSpan(result.Length - account.Length));
        return result;
    }

    internal static bool CanRotate(string field, ReadOnlySpan<char> before, ReadOnlySpan<char> after)
    {
        if (field != "tajiduo") return false;
        try
        {
            using var previous = CredentialMaterial.Decode(before);
            using var replacement = CredentialMaterial.Decode(after);
            var old = TajiduoCredential.Read(previous);
            var next = TajiduoCredential.Read(replacement);
            return previous.Web is null && replacement.Web is null && previous.Source == replacement.Source && previous.MaskedAccount == replacement.MaskedAccount
                && old.Uid == next.Uid && old.DeviceId == next.DeviceId && old.RoleId == next.RoleId
                && old.SdkToken == next.SdkToken && old.SdkUid == next.SdkUid;
        }
        catch (Exception error) when (error is CheckInFailure or System.Text.Json.JsonException) { return false; }
    }
}
