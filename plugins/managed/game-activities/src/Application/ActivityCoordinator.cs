using System.Globalization;
using System.Text.Json;

namespace NexusPipeline.Extensions.GameActivities;

internal sealed class ActivityCoordinator(IActivityDocuments documents, IActivityNetwork network,
    TimeProvider clock, IActivityImages? imageStore) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim downloads = new(4, 4);
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource selection = new();
    private readonly Dictionary<string, ActivityCachedSource> feeds = ActivitySources.All.ToDictionary(s => s.Id, s => new ActivityCachedSource(s));
    private readonly Dictionary<string, ActivityImageEntry> covers = new(StringComparer.Ordinal);
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Task> workers = [];
    private ActivitySettings settings = new();
    private ActivityRefreshOperation? operation;
    private Task? initialization, scheduler;
    private long settingsRevision, revision = 1;
    private int imageFailures;
    private bool offlineSimulation;
    private CancellationTokenRegistration activationCancellation;

    internal void StartWhenReady(Func<CancellationToken, ValueTask> ready, CancellationToken scopeCancellation)
    {
        activationCancellation = scopeCancellation.Register(lifetime.Cancel);
        initialization = Background(async () => {
            await ready(lifetime.Token);
            await InitializeAsync(lifetime.Token);
            Start();
        });
    }

    internal Task WaitInitializedAsync(CancellationToken cancellationToken) => initialization!.WaitAsync(cancellationToken);
    internal Task InitializeAsync(CancellationToken cancellationToken) => ReadSettingsAsync(cancellationToken, initialize: true);

    internal void Start()
    {
        if (!offlineSimulation) scheduler = ScheduleAsync();
    }

    private async Task ScheduleAsync()
    {
        var token = lifetime.Token;
        try
        {
            while (true)
            {
                Task wake;
                DateTimeOffset? deadline;
                await gate.WaitAsync(token);
                try
                {
                    if (offlineSimulation) return;
                    Tick();
                    wake = changed.Task;
                    deadline = operation?.Status == "running" ? null
                        : Selected().Where(source => !feeds[source.Id].Unsupported).Select(source => (DateTimeOffset?)NextCheck(source)).Min();
                }
                finally { gate.Release(); }

                if (deadline is null) await wake.WaitAsync(token);
                else if (deadline - clock.GetUtcNow() is { } delay && delay > TimeSpan.Zero)
                {
                    try { await wake.WaitAsync(delay, clock, token); }
                    catch (TimeoutException) { }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void Notify()
    {
        changed.TrySetResult();
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private ActivitySource[] Selected() => ActivitySources.Selected(settings);
    private DateTimeOffset NextCheck(ActivitySource source)
    {
        var entry = feeds[source.Id];
        var check = ActivityTimes.NextCheck(source, entry.Cache, clock.GetUtcNow());
        return entry.RetryAt > check ? entry.RetryAt : check;
    }

    internal Task TickAsync(CancellationToken token) => Locked(() => { Tick(); return Task.CompletedTask; }, token);
    private void Tick()
    {
        if (offlineSimulation || operation?.Status == "running") return;
        var due = Selected().Where(source => !feeds[source.Id].Unsupported && NextCheck(source) <= clock.GetUtcNow()).ToArray();
        if (due.Length > 0) QueueRefresh(due);
    }

    internal Task SaveAsync(Guid operationId, long expectedRevision, ActivitySettings proposed, CancellationToken token) =>
        Locked(async () => {
            proposed = (proposed with { OfflineSimulation = offlineSimulation }).Validate();
            var commit = await documents.WriteAsync(operationId, "settings", expectedRevision, ActivityJson.Bytes(proposed), token);
            if (commit.IsNew) await SelectAsync(proposed, commit.Revision, token);
            else await ReadSettingsAsync(token);
            Tick();
        }, token);

    internal Task ReloadSettingsAsync(CancellationToken token) => Locked(() => ReadSettingsAsync(token), token);
    private async Task ReadSettingsAsync(CancellationToken token, bool initialize = false)
    {
        if (await documents.ReadAsync("settings", token) is not { } saved || saved.Revision <= settingsRevision) return;
        var loaded = ActivityJson.Read<ActivitySettings>(saved.Json).Validate();
        if (initialize) offlineSimulation = loaded.OfflineSimulation;
        await SelectAsync(loaded, saved.Revision, token);
    }

    private async Task SelectAsync(ActivitySettings value, long documentRevision, CancellationToken token)
    {
        var simulatedRefresh = offlineSimulation && await documents.ReadAsync("refresh-control", token) is { } control
            ? ActivityJson.Read<ActivityRefreshControl>(control.Json) : null;
        foreach (var source in ActivitySources.Selected(value))
        {
            var entry = feeds[source.Id];
            if (entry.Loaded) continue;
            var saved = await documents.ReadAsync(source.DocumentName, token);
            if (saved is not null)
            {
                entry.Revision = saved.Revision;
                try { entry.Cache = ActivityJson.Read<ActivityCache>(saved.Json).Validate(source); }
                catch (Exception error) when (error is ActivityFailure or JsonException) { entry.Unsupported = true; Report(error); }
            }
            var refreshed = simulatedRefresh?.Requests.LastOrDefault(request => request.FeedIds.Contains(source.Id));
            if (refreshed is not null && !entry.Unsupported && refreshed.AcceptedAt >= (entry.Cache.LastCheckedAt ?? DateTimeOffset.MinValue))
                entry.Cache = ActivitySimulation.Refresh(entry.Cache, refreshed.AcceptedAt);
            entry.Loaded = true;
        }
        selection.Cancel();
        selection.Dispose();
        selection = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        settings = value;
        settingsRevision = documentRevision;
        operation = null;
        revision++;
        Notify();
    }

    internal Task RefreshAsync(Guid operationId, CancellationToken token) => Locked(async () => {
        var document = await documents.ReadAsync("refresh-control", token);
        var control = document is null ? new ActivityRefreshControl() : ActivityJson.Read<ActivityRefreshControl>(document.Json);
        if (control.Requests.Any(request => request.OperationId == operationId)) return;
        var now = clock.GetUtcNow();
        if (!offlineSimulation && control.Requests.Any(request => now - request.AcceptedAt < TimeSpan.FromMinutes(1)))
            throw new ActivityFailure("activity_manual_refresh_rate_limited", retryAfter: null);
        var sources = Selected().Where(source => !feeds[source.Id].Unsupported).ToArray();
        var requests = control.Requests.Where(request => offlineSimulation || now - request.AcceptedAt < TimeSpan.FromHours(1)).TakeLast(31)
            .Append(new(operationId, now, sources.Select(source => source.Id).ToArray())).ToArray();
        await documents.WriteAsync(operationId, "refresh-control", document?.Revision ?? 0, ActivityJson.Bytes(control with { Requests = requests }), token);
        foreach (var id in covers.Where(pair => pair.Value.Image is null).Select(pair => pair.Key).ToArray()) covers.Remove(id);
        if (offlineSimulation) await RefreshSimulationAsync(sources, now, token);
        else QueueRefresh(sources);
    }, token);

    private async Task RefreshSimulationAsync(IEnumerable<ActivitySource> sources, DateTimeOffset now, CancellationToken token)
    {
        var refresh = new ActivityRefreshOperation();
        operation = refresh;
        foreach (var source in sources)
        {
            var entry = feeds[source.Id];
            var cache = ActivitySimulation.Refresh(entry.Cache, now);
            refresh.Checked++;
            if (await SaveCacheAsync(entry, cache, now, token)) refresh.Changed++;
            else refresh.Failed++;
        }
        Dispatch(refresh);
    }

    private void QueueRefresh(ActivitySource[] sources)
    {
        if (operation?.Status != "running")
        {
            operation = new();
            revision++;
            Notify();
        }
        foreach (var source in sources)
            if (operation.FeedIds.Add(source.Id)) operation.Pending.Enqueue(source);
        Dispatch(operation);
    }

    private void Dispatch(ActivityRefreshOperation refresh)
    {
        var token = selection.Token;
        workers.RemoveAll(task => task.IsCompleted);
        while (refresh.Active < 4 && refresh.Pending.TryDequeue(out var source))
        {
            var current = source;
            refresh.Active++;
            workers.Add(Background(async () => {
                try { await FetchFeedAsync(refresh, current, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }));
        }
        if (refresh.Active != 0) return;
        refresh.Status = refresh.Failed == 0 ? "succeeded" : refresh.Failed == refresh.Checked ? "failed" : "partial";
        revision++;
        Notify();
    }

    private async Task FetchFeedAsync(ActivityRefreshOperation refresh, ActivitySource source, CancellationToken token)
    {
        ActivityContent? content = null;
        string[] diagnostics;
        DateTimeOffset? retry = null;
        try
        {
            var response = await network.GetAsync(source.Endpoint, 4194304, token);
            if (response.StatusCode != 200)
                throw new ActivityFailure("activity_http_" + response.StatusCode, RetryAfter(response));
            (content, diagnostics) = SraFeed.Parse(source, response.Content);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException &&
            error.Message.Contains("debug_mock_mode_blocked", StringComparison.Ordinal))
        {
            await Locked(async () => {
                if (offlineSimulation) return;
                offlineSimulation = true;
                await RefreshSimulationAsync(refresh.FeedIds.Select(id => feeds[id].Source), clock.GetUtcNow(), token);
            }, token);
            return;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            var failure = error as ActivityFailure;
            diagnostics = [failure?.Code ?? "activity_feed_read_failed"];
            retry = failure?.RetryAfter;
            Report(error);
        }
        await Locked(async () => {
            if (offlineSimulation) return;
            var entry = feeds[source.Id];
            var previous = entry.Cache;
            var now = clock.GetUtcNow();
            var markers = previous.BoundaryChecks.Where(pair => now - pair.Value < TimeSpan.FromDays(2)).ToDictionary();
            foreach (var key in ActivityTimes.DueBoundaries(source, previous with { Content = content ?? previous.Content }, now)) markers[key] = now;
            var failures = content is null ? Math.Min(previous.FailureCount + 1, 1000) : 0;
            var minutes = content is not null ? 360 : retry is { } time ? Math.Clamp((time - now).TotalMinutes, 1, 1440)
                : failures switch { 1 => 1, 2 => 5, 3 => 30, _ => 120 };
            var cache = previous with { Content = content ?? previous.Content, LastGoodAt = content is null ? previous.LastGoodAt : now,
                LastCheckedAt = now, NextCheckAt = now.AddMinutes(minutes), FailureCount = failures, Diagnostics = diagnostics,
                BoundaryChecks = markers.OrderByDescending(pair => pair.Value).Take(1024).ToDictionary() };
            refresh.Checked++;
            if (!await SaveCacheAsync(entry, cache, now, token) || content is null) refresh.Failed++;
            else if (content.SnapshotId != previous.Content?.SnapshotId) refresh.Changed++;
            revision++;
            refresh.Active--;
            Dispatch(refresh);
        }, token);
    }

    private async Task<bool> SaveCacheAsync(ActivityCachedSource entry, ActivityCache cache, DateTimeOffset now, CancellationToken token)
    {
        try
        {
            var commit = await documents.WriteAsync(Guid.NewGuid(), entry.Source.DocumentName, entry.Revision, ActivityJson.Bytes(cache), token);
            entry.Revision = commit.Revision;
            entry.Cache = cache;
            entry.RetryAt = default;
            return true;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            entry.RetryAt = offlineSimulation ? default : now.AddMinutes(1);
            entry.Loaded = false;
            Report(error);
            try
            {
                if (await documents.ReadAsync(entry.Source.DocumentName, token) is { } winner)
                {
                    entry.Revision = winner.Revision;
                    entry.Cache = ActivityJson.Read<ActivityCache>(winner.Json).Validate(entry.Source);
                    entry.Loaded = true;
                }
            }
            catch (Exception lookup) when (!token.IsCancellationRequested && lookup is not OutOfMemoryException) { Report(lookup); }
            return false;
        }
    }

    private DateTimeOffset? RetryAfter(ActivityResponse response)
    {
        var value = Header(response, "Retry-After");
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return clock.GetUtcNow().AddSeconds(seconds);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    private readonly SemaphoreSlim imageWrites = new(1, 1);
    private readonly Dictionary<(CancellationToken, string, bool), Task<ActivityImage>> pendingImages = [];

    private string SelectedCover(string id)
    {
        foreach (var source in Selected())
            if (feeds[source.Id].CoverUrls.TryGetValue(id, out var url)) return url;
        throw new ActivityFailure("activity_cover_unknown", retryAfter: null);
    }

    internal Task<ActivityImage> CachedCoverAsync(string id, CancellationToken token) => ReadCoverAsync(id, false, token);
    internal Task<ActivityImage> CoverAsync(string id, CancellationToken token) => ReadCoverAsync(id, true, token);
    private async Task<ActivityImage> ReadCoverAsync(string id, bool allowNetwork, CancellationToken token)
    {
        Task<ActivityImage> pending;
        await gate.WaitAsync(token);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var url = SelectedCover(id);
            if (covers.TryGetValue(id, out var item) && item.Expires > clock.GetUtcNow() && (item.Image is not null || allowNetwork))
                return item.Image ?? throw new ActivityFailure("activity_cover_unavailable", retryAfter: null);
            var owner = selection.Token;
            var key = (owner, id, allowNetwork);
            if (!pendingImages.TryGetValue(key, out pending!))
            {
                var result = new TaskCompletionSource<ActivityImage>(TaskCreationOptions.RunContinuationsAsynchronously);
                pendingImages.Add(key, pending = result.Task);
                workers.RemoveAll(task => task.IsCompleted);
                workers.Add(Background(async () => {
                    try { result.SetResult(await LoadImageAsync(id, url, allowNetwork, owner)); }
                    catch (OperationCanceledException) when (owner.IsCancellationRequested) { result.SetCanceled(owner); }
                    catch (Exception error) { result.SetException(error); }
                    finally
                    {
                        await gate.WaitAsync();
                        try { pendingImages.Remove(key); }
                        finally { gate.Release(); }
                    }
                }));
            }
        }
        finally { gate.Release(); }
        return await pending.WaitAsync(token);
    }

    private async Task<ActivityImage> LoadImageAsync(string id, string url, bool allowNetwork, CancellationToken active)
    {
        await downloads.WaitAsync(active);
        try
        {
            if (imageStore is not null)
            {
                await imageWrites.WaitAsync(active);
                ActivityImage? saved;
                try { saved = await imageStore.ReadAsync(id, active); }
                finally { imageWrites.Release(); }
                if (saved is not null) return await PublishAsync(saved);
            }
            if (!allowNetwork || offlineSimulation) throw new ActivityFailure("activity_cover_not_cached", retryAfter: null);
            try
            {
                var response = await network.GetAsync(new Uri(url), 8388608, active);
                var type = Header(response, "Content-Type")?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
                if (response.StatusCode != 200 || response.Content.Length is < 1 or > 8388608 || ActivityCovers.MediaType(response.Content.Span, type) is null)
                    throw new ActivityFailure("activity_cover_content_invalid", retryAfter: null);
                var image = new ActivityImage(type, response.Content.ToArray());
                if (imageStore is not null)
                {
                    await imageWrites.WaitAsync(active);
                    try
                    {
                        var ids = await Locked(() => {
                            SelectedCover(id);
                            return Task.FromResult(feeds.Values.SelectMany(feed => feed.CoverUrls.Keys).ToHashSet(StringComparer.Ordinal));
                        }, active);
                        await imageStore.SaveAsync(id, image, ids, active);
                    }
                    finally { imageWrites.Release(); }
                }
                return await PublishAsync(image);
            }
            catch (Exception error) when (!active.IsCancellationRequested && error is not OutOfMemoryException)
            {
                await Locked(() => {
                    SelectedCover(id);
                    Remember(id, null);
                    imageFailures++;
                    revision++;
                    return Task.CompletedTask;
                }, active);
                Report(error);
                throw new ActivityFailure("activity_cover_unavailable", retryAfter: null);
            }
        }
        finally { downloads.Release(); }

        Task<ActivityImage> PublishAsync(ActivityImage image) => Locked(() => {
            SelectedCover(id);
            Remember(id, image);
            return Task.FromResult(image);
        }, active);
    }

    private void Remember(string id, ActivityImage? image)
    {
        covers.Remove(id);
        while (covers.Count >= 128 || covers.Values.Sum(item => item.Image?.Bytes.Length ?? 0) + (image?.Bytes.Length ?? 0) > 33554432)
            covers.Remove(covers.MinBy(pair => pair.Value.Expires).Key);
        covers[id] = new(image, clock.GetUtcNow().AddMinutes(image is null ? 1 : 30));
    }

    private static string? Header(ActivityResponse response, string name) =>
        response.Headers.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();

    internal Task<object> StateAsync(CancellationToken token) => Locked(() => Task.FromResult<object>(new {
        revision, settingsRevision, feeds = ActivitySources.All.Select(source => Feed(source, false)).ToArray(),
        selectedFeedIds = Selected().Select(source => source.Id).ToArray(), settings.GameOrder, settings.Progressions, settings.RotationSeconds,
        settings.PauseOnInteraction, pauseOnHover = true, pauseWhenHidden = true, refreshing = operation?.Status == "running",
        refreshStatus = operation?.Status is "partial" or "failed" ? operation.Status : "idle",
        refreshOperation = operation is null ? null : new { operation.Status, checkedFeedCount = operation.Checked,
            changedFeedCount = operation.Changed, failedFeedCount = operation.Failed, imageFailureCount = imageFailures },
        serverNowUtc = clock.GetUtcNow(), progressionOptions = new Dictionary<string, object> {
            ["blue-archive"] = new[] { new { value = "cn", label = "国服" }, new { value = "jp", label = "日服" }, new { value = "global", label = "国际服" } },
            ["neverness-to-everness"] = new[] { new { value = "cn", label = "国服" }, new { value = "global", label = "国际服" } } }
    }), token);

    internal Task<object> FeedAsync(string id, CancellationToken token) =>
        Locked(() => Task.FromResult<object>(new { revision, feed = Feed(ActivitySources.Resolve(id), true) }), token);

    private object Feed(ActivitySource source, bool includeEvents)
    {
        var entry = feeds[source.Id];
        var cache = entry.Cache;
        var content = cache.Content;
        var overview = content?.Overview;
        var enabled = Selected().Any(item => item.Id == source.Id);
        return new { id = source.Id, game = source.GameId, source.Server, source.ProgressionId, contentLocale = source.Locale, enabled,
            overview = new { title = overview?.Title ?? "", number = overview?.Number, coverId = entry.CoverId(overview?.CoverUrl),
                start = overview?.Start, end = overview?.End },
            events = includeEvents && enabled ? content?.Events.Select(item => new { item.Id, item.Title, item.Summary, item.Kind,
                item.Start, item.PlayEnd, coverId = entry.CoverId(item.CoverUrl) }).ToArray() : null,
            cacheState = entry.Unsupported ? "failed" : content is null ? (cache.FailureCount > 0 ? "failed" : "missing") :
                cache.FailureCount > 0 || cache.NextCheckAt <= clock.GetUtcNow() ? "stale" : "fresh",
            cache.LastGoodAt, cache.LastCheckedAt, cache.NextCheckAt, diagnostics = entry.Unsupported ? ["activity_cache_format_unsupported"] : cache.Diagnostics };
    }

    private async Task Locked(Func<Task> action, CancellationToken token) =>
        await Locked(async () => { await action(); return true; }, token);

    private async Task<T> Locked<T>(Func<Task<T>> action, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { token.ThrowIfCancellationRequested(); return await action(); }
        finally { gate.Release(); }
    }

    private static Task Background(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Scope-owned work acquires its own SDK lease after the frontend invocation ends.
        ThreadPool.UnsafeQueueUserWorkItem(async _ => {
            try { await action(); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }, 0, preferLocal: false);
        return completion.Task;
    }

    private static void Report(Exception error) => Console.Error.WriteLine($"activity.failure {error.GetType().Name}");

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        selection.Cancel();
        try { if (initialization is not null) await initialization; }
        catch (OperationCanceledException) { }
        if (scheduler is not null) await scheduler;
        var active = await Locked(() => Task.FromResult(workers.ToArray()), CancellationToken.None);
        await Task.WhenAll(active);
        for (var index = 0; index < 4; index++) await downloads.WaitAsync();
        activationCancellation.Dispose();
        selection.Dispose();
        lifetime.Dispose();
        imageWrites.Dispose();
        downloads.Dispose();
        gate.Dispose();
    }
}
