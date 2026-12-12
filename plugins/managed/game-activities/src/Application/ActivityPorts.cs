namespace NexusPipeline.Extensions.GameActivities;

internal sealed record ActivityDocument(long Revision, ReadOnlyMemory<byte> Json);
internal sealed record ActivityDocumentCommit(long Revision, bool IsNew);
internal interface IActivityDocuments
{
    ValueTask<ActivityDocument?> ReadAsync(string name, CancellationToken cancellationToken);
    ValueTask<ActivityDocumentCommit> WriteAsync(Guid operationId, string name, long expectedRevision, ReadOnlyMemory<byte> json,
        CancellationToken cancellationToken);
}

internal sealed record ActivityResponse(int StatusCode, IReadOnlyDictionary<string, string[]> Headers, ReadOnlyMemory<byte> Content);
internal interface IActivityNetwork
{
    ValueTask<ActivityResponse> GetAsync(Uri uri, int maximumBytes, CancellationToken cancellationToken);
}

internal sealed record ActivityManualRequest(Guid OperationId, DateTimeOffset AcceptedAt, string[] FeedIds);
internal sealed record ActivityRefreshControl
{
    [System.Text.Json.Serialization.JsonRequired] public int FormatVersion { get; init; } = 1;
    public ActivityManualRequest[] Requests { get; init; } = [];
}

internal sealed class ActivityRefreshOperation
{
    internal string Status { get; set; } = "running";
    internal int Active { get; set; }
    internal int Checked { get; set; }
    internal int Changed { get; set; }
    internal int Failed { get; set; }
    internal Queue<ActivitySource> Pending { get; } = new();
    internal HashSet<string> FeedIds { get; } = new(StringComparer.Ordinal);
}

internal sealed class ActivityCachedSource(ActivitySource source)
{
    internal ActivitySource Source { get; } = source;
    internal long Revision { get; set; }
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    internal Dictionary<string, string> CoverUrls { get; } = new(StringComparer.Ordinal);
    internal string? CoverId(string? url) => url is null ? null : ids.GetValueOrDefault(url);
    private ActivityCache cache = new() { FeedId = source.Id };
    internal ActivityCache Cache
    {
        get => cache;
        set
        {
            var previous = cache.Content;
            cache = value;
            if (ReferenceEquals(previous, value.Content)) return;
            ids.Clear();
            CoverUrls.Clear();
            if (value.Content is not { } content) return;
            foreach (var url in content.Events.Select(item => item.CoverUrl).Prepend(content.Overview.CoverUrl))
                if (url is not null && !ids.ContainsKey(url) && ActivityCovers.Identity(url) is { } id)
                {
                    ids.Add(url, id);
                    CoverUrls[id] = url;
                }
        }
    }
    internal bool Loaded { get; set; }
    internal bool Unsupported { get; set; }
    internal DateTimeOffset RetryAt { get; set; }
}

internal sealed record ActivityImage(string ContentType, ReadOnlyMemory<byte> Bytes);
internal sealed record ActivityImageEntry(ActivityImage? Image, DateTimeOffset Expires);

internal interface IActivityImages
{
    ValueTask<ActivityImage?> ReadAsync(string coverId, CancellationToken cancellationToken);
    ValueTask SaveAsync(string coverId, ActivityImage image, IReadOnlySet<string> currentIds, CancellationToken cancellationToken);
}
