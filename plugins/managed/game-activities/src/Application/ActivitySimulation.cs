namespace NexusPipeline.Extensions.GameActivities;

internal static class ActivitySimulation
{
    internal static ActivityCache Refresh(ActivityCache cache, DateTimeOffset now)
    {
        static ActivityTimePoint Point(DateTimeOffset time) => new(time, time.ToString("O"), "explicit", null);

        var content = cache.Content;
        var id = ActivityTimes.Hash(cache.FeedId + "/offline-refresh");
        var events = content?.Events.Where(item => item.Id != id).ToArray() ?? [];
        var overview = content is not null && events.Length != 0 ? content.Overview :
            new ActivityOverview("Offline activity preview", "1.0", Point(now.AddDays(-2)), Point(now.AddDays(14)), null);
        var sample = new ActivityEvent(id, "Offline refresh preview", "Synthetic activity updated by the offline refresh.",
            "challenge", Point(now), Point(now.AddDays(7)), overview.CoverUrl);
        var refreshed = new ActivityContent(cache.FeedId, "", overview, [sample, .. events]);
        return cache with
        {
            Content = refreshed with { SnapshotId = ActivityTimes.Hash(ActivityJson.Bytes(refreshed)) },
            LastGoodAt = now,
            LastCheckedAt = now,
            NextCheckAt = DateTimeOffset.MaxValue,
            FailureCount = 0,
            Diagnostics = []
        };
    }
}
