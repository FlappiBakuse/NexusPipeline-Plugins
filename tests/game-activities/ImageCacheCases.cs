using NexusPipeline.Extensions.GameActivities;

internal static class ImageCacheCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("persistent-cover-reopens-offline-and-rejects-disabled-source", async () =>
        {
            var docs = new TestDocuments(); var assets = new TestImages(docs); var net = new TestNetwork(); var clock = new TestClock();
            const string url = "https://i0.hdslb.com/offline.png";
            var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aDXsAAAAASUVORK5CYII=");
            var id = ActivityCovers.Identity(url)!;
            net.Handler = (uri, _) => Task.FromResult(uri.Host == "i0.hdslb.com" ? TestNetwork.Image(bytes) : TestNetwork.Feed(cover: url));
            await using (var service = new ActivityCoordinator(docs, net, clock, new SdkActivityImages(docs, assets)))
            {
                await service.InitializeAsync(default);
                await service.SaveAsync(Guid.NewGuid(), 0, TestActivity.Select("blue-archive"), default); await TestActivity.Idle(service);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                net.Handler = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); return TestNetwork.Image(bytes); };
                using var first = new CancellationTokenSource();
                var cancelled = service.CoverAsync(id, first.Token);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var other = service.CoverAsync(id, default);
                first.Cancel();
                try { await cancelled; throw new InvalidOperationException(); }
                catch (OperationCanceledException) { }
                await Check.Reject(() => service.CachedCoverAsync(id, default), "not_cached");
                release.SetResult();
                Check.That((await other).Bytes.Span.SequenceEqual(bytes));
                Check.That(net.Calls.Count(uri => uri.Host == "i0.hdslb.com") == 1);
            }
            var offline = new TestNetwork { Handler = (_, _) => throw new IOException("offline") };
            clock.Advance(TimeSpan.FromDays(1));
            await using var restarted = new ActivityCoordinator(docs, offline, clock, new SdkActivityImages(docs, assets));
            await restarted.InitializeAsync(default);
            Check.That((await restarted.CachedCoverAsync(id, default)).Bytes.Span.SequenceEqual(bytes));
            Check.That((await restarted.CoverAsync(id, default)).Bytes.Span.SequenceEqual(bytes) && offline.Calls.Count == 0);
            await restarted.SaveAsync(Guid.NewGuid(), 1, new ActivitySettings(), default);
            await Check.Reject(() => restarted.CoverAsync(id, default), "unknown");
            await Check.Reject(() => restarted.CachedCoverAsync(id, default), "unknown");
        });
    }
}
