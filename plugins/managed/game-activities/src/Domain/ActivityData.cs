using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameActivities;

internal sealed record ActivityTimePoint(DateTimeOffset? InstantUtc, string RawValue, string TimeBasis, string? SourceZone);
internal sealed record ActivityOverview(string Title, string? Number, ActivityTimePoint? Start, ActivityTimePoint? End, string? CoverUrl);
internal sealed record ActivityEvent(string Id, string Title, string? Summary, string? Kind, ActivityTimePoint? Start,
    ActivityTimePoint? PlayEnd, string? CoverUrl);
internal sealed record ActivityContent(string FeedId, string SnapshotId, ActivityOverview Overview, ActivityEvent[] Events);
internal sealed record ActivityCache
{
    [JsonRequired] public int FormatVersion { get; init; } = 1;
    [JsonRequired] public string FeedId { get; init; } = "";
    public ActivityContent? Content { get; init; }
    public DateTimeOffset? LastGoodAt { get; init; }
    public DateTimeOffset? LastCheckedAt { get; init; }
    public DateTimeOffset NextCheckAt { get; init; }
    public int FailureCount { get; init; }
    public string[] Diagnostics { get; init; } = [];
    public Dictionary<string, DateTimeOffset> BoundaryChecks { get; init; } = new(StringComparer.Ordinal);
    internal ActivityCache Validate(ActivitySource source)
    {
        if (FormatVersion != 1 || FeedId != source.Id || BoundaryChecks is null || Diagnostics is null ||
            Content is { } content && (content.FeedId != source.Id || content.Overview is null || content.Events is null))
            throw new ActivityFailure("activity_cache_format_unsupported", retryAfter: null);
        return this;
    }
}

internal static class ActivityJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = false, MaxDepth = 32 };
    internal static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    internal static T Read<T>(ReadOnlyMemory<byte> bytes) =>
        JsonSerializer.Deserialize<T>(bytes.Span, Options) ?? throw new ActivityFailure("activity_document_invalid", retryAfter: null);
}
