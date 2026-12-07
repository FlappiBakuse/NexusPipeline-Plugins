using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NexusPipeline.Extensions.GameActivities;

internal static class ActivityTimes
{
    private static readonly Regex IsoTime = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Offset = new(@"(?:Z|[+-]\d{2}:?\d{2})$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
    internal static ActivityTimePoint? Parse(string? raw, ActivitySource? source)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Length > 256) throw new ActivityFailure("activity_time_too_long", retryAfter: null);
        var text = raw.Trim();
        var explicitOffset = Offset.IsMatch(text);
        var fallback = source?.DefaultOffsetMinutes;
        if (!IsoTime.IsMatch(text) || !explicitOffset && fallback is null)
            return new(null, raw, "unknown", null);
        var suffix = fallback is { } minutes ? (minutes >= 0 ? "+" : "-") +
            TimeSpan.FromMinutes(Math.Abs(minutes)).ToString(@"hh\:mm", CultureInfo.InvariantCulture) : "";
        if (!DateTimeOffset.TryParse(explicitOffset ? text : text + suffix, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
            return new(null, raw, "unknown", null);
        return new(instant.ToUniversalTime(), raw, explicitOffset ? "explicit" : "source-default",
            explicitOffset ? null : fallback == 480 ? "UTC+8" : "UTC" + suffix);
    }
    internal static string Hash(string value) => Hash(Encoding.UTF8.GetBytes(value));
    internal static string Hash(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static readonly TimeSpan BoundaryWindow = TimeSpan.FromMinutes(15);

    private static IEnumerable<(string Key, DateTimeOffset Due)> Boundaries(ActivitySource source, ActivityCache cache, DateTimeOffset now)
    {
        if (cache.Content is not { } content) yield break;
        var points = content.Events.SelectMany(item => new[] { (item.Id + "/start", item.Start), (item.Id + "/end", item.PlayEnd) })
            .Concat([("overview/start", content.Overview.Start), ("overview/end", content.Overview.End)]);
        foreach (var (name, point) in points)
        {
            if (point?.InstantUtc is not { } instant || now - instant > BoundaryWindow) continue;
            var key = source.Id + "/" + name + "/" + instant.ToString("O", CultureInfo.InvariantCulture);
            if (instant > now)
                yield return (Hash(key + "/pre"), instant - now > BoundaryWindow ? instant - BoundaryWindow : now);
            yield return (Hash(key + "/post"), instant > now ? instant : now);
        }
    }

    internal static IEnumerable<string> DueBoundaries(ActivitySource source, ActivityCache cache, DateTimeOffset now) =>
        Boundaries(source, cache, now).Where(item => item.Due <= now).Select(item => item.Key);

    internal static DateTimeOffset NextCheck(ActivitySource source, ActivityCache cache, DateTimeOffset now) =>
        cache.FailureCount != 0 ? cache.NextCheckAt : Boundaries(source, cache, now)
            .Where(item => !cache.BoundaryChecks.ContainsKey(item.Key)).Select(item => item.Due).Append(cache.NextCheckAt).Min();
}

internal static class ActivityCovers
{
    internal static readonly string[] Origins = ["https://resource.starrailassistant.top", "https://web.hycdn.cn", "https://i0.hdslb.com",
        "https://prod-alicdn-community.kurobbs.com", "https://webusstatic.yo-star.com", "https://fastcdn.mihoyo.com", "https://sdk.hoyoverse.com", "https://yh.wanmei.com"];
    internal static bool Allowed(string? text) => text is { Length: > 0 and <= 2048 } && text == text.Trim() &&
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && Origins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase);
    internal static string? Identity(string? text) => Allowed(text) ? ActivityTimes.Hash(text!) : null;
    internal static string? MediaType(ReadOnlySpan<byte> bytes, string mime)
    {
        if (mime == "image/png" && bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return mime;
        if (mime == "image/jpeg" && bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255) return mime;
        if (mime == "image/webp" && bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return mime;
        return null;
    }
}
