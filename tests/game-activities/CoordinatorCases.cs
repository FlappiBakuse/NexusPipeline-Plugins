using NexusPipeline.Extensions.GameActivities;

internal static class CoordinatorCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("cache-six-hour-success-and-empty-replacement", async () =>
        {
            var docs = new TestDocuments(); var net = new TestNetwork(); var clock = new TestClock();
            net.Handler = (_, _) => Task.FromResult(TestNetwork.Feed("1", "[{\"name\":\"event\"}]"));
            await using var service = new ActivityCoordinator(docs, net, clock, imageStore: null); await service.InitializeAsync(default);
            await service.SaveAsync(Guid.NewGuid(), 0, TestActivity.Select("blue-archive"), default); await TestActivity.Idle(service);
            Check.That(TestActivity.Cache(docs).Content?.Events.Length == 1);
            clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1)); await service.TickAsync(default); Check.That(net.Calls.Count == 1);
            net.Handler = (_, _) => Task.FromResult(TestNetwork.Feed("2")); clock.Advance(TimeSpan.FromSeconds(1));
            await service.TickAsync(default); await TestActivity.Idle(service);
            Check.That(TestActivity.Cache(docs).Content is { Events.Length: 0, Overview.Number: "2" } && net.Calls.Count == 2);
        });
        await run("failure-retains-good-and-retry-after-backoff", async () =>
        {
            var docs = new TestDocuments(); var net = new TestNetwork(); var clock = new TestClock();
            await using var service = new ActivityCoordinator(docs, net, clock, imageStore: null); await service.InitializeAsync(default);
            await service.SaveAsync(Guid.NewGuid(), 0, TestActivity.Select("blue-archive"), default); await TestActivity.Idle(service);
            var original = TestActivity.Cache(docs); clock.Advance(TimeSpan.FromHours(6));
            net.Handler = (_, _) => Task.FromResult(new ActivityResponse(429, new Dictionary<string, string[]> { ["Retry-After"] = ["600"] }, ReadOnlyMemory<byte>.Empty));
            await service.TickAsync(default); await TestActivity.Idle(service);
            var failed = TestActivity.Cache(docs);
            Check.That(failed.Content?.SnapshotId == original.Content?.SnapshotId && failed.LastGoodAt == original.LastGoodAt && failed.FailureCount == 1 && failed.NextCheckAt == clock.Now.AddMinutes(10));
            clock.Advance(TimeSpan.FromMinutes(9)); await service.TickAsync(default); Check.That(net.Calls.Count == 2);
        });
        await run("late-uncooperative-response-after-unsubscribe-is-discarded", async () =>
        {
            var docs = new TestDocuments(); var net = new TestNetwork(); var pending = new TaskCompletionSource<ActivityResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            net.Handler = (_, _) => pending.Task;
            await using var service = new ActivityCoordinator(docs, net, new TestClock(), imageStore: null); await service.InitializeAsync(default);
            await service.SaveAsync(Guid.NewGuid(), 0, TestActivity.Select("blue-archive"), default);
            while (net.Calls.Count == 0) await Task.Delay(1);
            await service.SaveAsync(Guid.NewGuid(), 1, new ActivitySettings(), default); pending.SetResult(TestNetwork.Feed());
            await Task.Delay(20);
            Check.That(!docs.Values.ContainsKey("feed-ba-cn") && !(await TestActivity.State(service)).GetProperty("refreshing").GetBoolean());
        });
    }
}
