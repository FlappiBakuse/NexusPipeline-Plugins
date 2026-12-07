using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed record CredentialWebSession(string Platform, [property: JsonIgnore] string? DeviceId, [property: JsonIgnore] string? DistinctId)
{
    internal static bool Header(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum
        && value.All(character => character is >= '!' and <= '~');

    internal void Validate()
    {
        if (Platform == "skland" && Header(DeviceId, 16384) && DistinctId is null) return;
        if (Platform == "kuro" && DeviceId is null && (DistinctId is null || Header(DistinctId, 256))) return;
        throw new CheckInFailure("credential_web_context_invalid");
    }

    public override string ToString() => "[credential web context]";
}

internal delegate void CredentialReader(ReadOnlySpan<char> value);

internal sealed class CredentialMaterial : IDisposable
{
    private char[]? characters;
    internal string Source { get; }
    internal string? MaskedAccount { get; }
    internal CredentialWebSession? Web { get; }

    internal CredentialMaterial(ReadOnlySpan<char> value, string source, string? maskedAccount, CredentialWebSession? web)
    {
        if (value.IsWhiteSpace() || Encoding.UTF8.GetByteCount(value) > 16384 || value.Contains('\r') || value.Contains('\n'))
            throw new CheckInFailure("credential_value_invalid");
        web?.Validate();
        characters = value.ToArray();
        Source = source;
        MaskedAccount = maskedAccount;
        Web = web;
    }

    internal void Use(CredentialReader reader)
    {
        lock (this)
        {
            ObjectDisposedException.ThrowIf(characters is null, this);
            reader(characters);
        }
    }

    internal CredentialMaterial Copy()
    {
        lock (this)
        {
            ObjectDisposedException.ThrowIf(characters is null, this);
            return new(characters, Source, MaskedAccount, Web);
        }
    }

    internal byte[] Encode()
    {
        byte[]? encoded = null;
        var web = Web is { } context ? new StoredWeb(context.Platform, context.DeviceId, context.DistinctId) : null;
        Use(value => encoded = JsonSerializer.SerializeToUtf8Bytes(new StoredCredential(1, Source, new string(value), MaskedAccount, web),
            CheckInJson.Options));
        return encoded!;
    }

    internal static CredentialMaterial Decode(ReadOnlyMemory<byte> bytes)
    {
        var saved = JsonSerializer.Deserialize<StoredCredential>(bytes.Span, CheckInJson.Options);
        if (saved is not { FormatVersion: 1, Source: "manual" or "browser", Value: not null })
            throw new CheckInFailure("credential_format_unsupported");
        return new(saved.Value, saved.Source, saved.MaskedAccount, saved.Web is { } web ? new(web.Platform, web.DeviceId, web.DistinctId) : null);
    }

    internal static CredentialMaterial Decode(ReadOnlySpan<char> value)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(value)];
        Encoding.UTF8.GetBytes(value, bytes);
        try { return Decode(bytes.AsMemory()); }
        finally { Array.Clear(bytes); }
    }

    public void Dispose()
    {
        lock (this)
        {
            if (characters is not null) Array.Clear(characters);
            characters = null;
        }
    }

    public override string ToString() => "[credential material]";

    private sealed record StoredCredential(int FormatVersion, string Source, string Value, string? MaskedAccount, StoredWeb? Web);
    private sealed record StoredWeb(string Platform, string? DeviceId, string? DistinctId);
}
