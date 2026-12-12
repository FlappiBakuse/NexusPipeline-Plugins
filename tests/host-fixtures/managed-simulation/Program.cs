using System.Text.Json;
using NexusPipeline.Extensibility.Assets;
using NexusPipeline.Extensibility.Frontend;
using NexusPipeline.Extensibility.Lifecycle;
using NexusPipeline.Extensibility.Networking;
using NexusPipeline.Extensibility.Notifications;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Secrets;
using NexusPipeline.Extensibility.State;
using NexusPipeline.Extensions.CustomWallpaper;
using NexusPipeline.Extensions.GameActivities;
using NexusPipeline.Extensions.GameCheckIn;
using static FixtureStore;

await EmptyActivitiesAsync(new HttpRequestException("debug_mock_mode_blocked"));
await EmptyActivitiesAsync(new IOException("debug_mock_mode_blocked"));
foreach (var mode in new[] { "light", "heavy" })
{
    await WallpaperAsync(mode, mode == "light" ? 2 : 5);
    await ActivitiesAsync(mode, mode == "light" ? 3 : 8);
    await CheckInAsync(mode);
}

static async Task EmptyActivitiesAsync(Exception blocked)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var token = timeout.Token;
    var documents = new SdkActivityDocuments(new FixtureStore());
    var http = new BlockedActivityHttp(blocked);
    var network = new SdkActivityNetwork(http);
    var clock = new SimulationClock();
    var source = ActivitySources.Resolve("blue-archive/cn");
    await using var service = new ActivityCoordinator(documents, network, clock, null);
    await service.InitializeAsync(token);
    service.Start();
    await service.TickAsync(token);
    Require(http.Requests == 0, "empty activities idle before selection");
    await service.SaveAsync(Guid.NewGuid(), 0, new() { SelectedGames = [source.GameId] }, token);
    async Task<JsonElement> ReadStateAsync() => JsonSerializer.SerializeToElement(await service.StateAsync(token), ActivityJson.Options);
    while ((await ReadStateAsync()).GetProperty("refreshing").GetBoolean()) await Task.Delay(10, token);
    Require((await ReadStateAsync()).GetProperty("refreshOperation").GetProperty("status").GetString() == "succeeded",
        "blocked activity refresh succeeds offline");
    var saved = ActivityJson.Read<ActivityCache>((await documents.ReadAsync(source.DocumentName, token))!.Json);
    Require(saved.NextCheckAt == DateTimeOffset.MaxValue && saved.FailureCount == 0 && saved.Diagnostics.Length == 0 &&
        saved.Content?.Events.Single().Title == "Offline refresh preview", "offline activity refresh persisted");
    clock.Now = clock.Now.AddDays(30);
    await service.TickAsync(token);
    Require(!(await ReadStateAsync()).GetProperty("refreshing").GetBoolean(), "offline activity has no due retry");
    await service.RefreshAsync(Guid.NewGuid(), token);
    var refreshed = ActivityJson.Read<ActivityCache>((await documents.ReadAsync(source.DocumentName, token))!.Json);
    Require(refreshed.LastCheckedAt == clock.Now && refreshed.NextCheckAt == DateTimeOffset.MaxValue && http.Requests == 1,
        "manual refresh stays offline after the first block");
    Console.WriteLine($"PASS game-activities/empty ({blocked.GetType().Name}, persisted refresh, no retry)");
}

static async Task WallpaperAsync(string mode, int count)
{
    var store = FixtureStore.Read("custom-wallpaper", mode, count);
    var context = new ExtensionActivationContext(Unused<IScheduleRegistrationPort>(), Unused<IExtensionSecretPort>(),
        Unused<INotificationSubmissionPort>(), Unused<IExtensionPackageAssets>(), Unused<IExtensionRuntimeOutputs>(),
        documents: store, images: store);
    await using var service = new WallpaperService(context);
    var result = await service.InvokeAsync(new("read-state", null, "fixture", true, "{}"u8.ToArray()), default);
    using var state = JsonDocument.Parse(result.Content);
    Require(!state.RootElement.TryGetProperty("currentId", out _) && !state.RootElement.GetProperty("enabled").GetBoolean() &&
        !state.RootElement.GetProperty("effectiveEnabled").GetBoolean() && state.RootElement.GetProperty("assets").GetArrayLength() == count, "wallpaper library");
    var seeded = WallpaperJson.Read((await store.ReadAsync("settings", default))!.Json);
    var preview = await service.InvokeAsync(new("read-asset", null, "fixture", true, JsonSerializer.SerializeToUtf8Bytes(new { assetId = seeded.Order[0] })), default);
    Require(preview.ContentType == "image/png" && preview.Content.Length > 100, "wallpaper preview");
    if (mode == "heavy")
    {
        var cursor = new WallpaperCursor();
        var start = DateTimeOffset.FromUnixTimeMilliseconds(seeded.Rotation.EpochUnixMs);
        var first = cursor.Resolve(seeded with { Enabled = true }, null, start);
        var second = cursor.Resolve(seeded with { Enabled = true }, null, start.AddMinutes(seeded.Rotation.IntervalMinutes));
        Require(first.Next is not null && second.Current != first.Current, "wallpaper timed rotation");
    }
    var id = seeded.Order[^1];
    var request = new { revision = 1, patch = new { enabled = true, selectedId = id, order = seeded.Order.Reverse(), rotation = new { mode = "off", intervalMinutes = 15 } } };
    var reply = await service.InvokeAsync(new("save-settings", Guid.NewGuid(), "fixture", true, JsonSerializer.SerializeToUtf8Bytes(request)), default);
    using var applied = JsonDocument.Parse(reply.Content);
    Require(applied.RootElement.GetProperty("currentId").GetString() == id && applied.RootElement.GetProperty("order")[0].GetString() == id, "wallpaper apply");
    Console.WriteLine($"PASS custom-wallpaper/{mode}");
}

static async Task ActivitiesAsync(string mode, int count)
{
    var store = FixtureStore.Read("game-activities", mode);
    var clock = new SimulationClock();
    var documents = new SdkActivityDocuments(store);
    var network = Unused<IActivityNetwork>();
    var images = new SdkActivityImages(store, store);
    await using var service = new ActivityCoordinator(documents, network, clock, images);
    await service.InitializeAsync(default);
    service.Start();
    await service.TickAsync(default);
    var id = Guid.NewGuid();
    await service.RefreshAsync(id, default);
    clock.Now = clock.Now.AddSeconds(1);
    await service.RefreshAsync(id, default);
    const string feedId = "blue-archive/cn";
    async Task<JsonElement> FeedAsync(ActivityCoordinator coordinator) =>
        JsonSerializer.SerializeToElement(await coordinator.FeedAsync(feedId, default), ActivityJson.Options).GetProperty("feed");
    var replay = await FeedAsync(service);
    Require(replay.GetProperty("lastCheckedAt").GetDateTimeOffset() == clock.Now.AddSeconds(-1), "activity refresh replay");
    await service.RefreshAsync(Guid.NewGuid(), default);
    var state = JsonSerializer.SerializeToElement(await service.StateAsync(default), ActivityJson.Options);
    var refresh = state.GetProperty("refreshOperation");
    Require(refresh.GetProperty("status").GetString() == "succeeded" &&
        refresh.GetProperty("checkedFeedCount").GetInt32() == count && !state.GetProperty("refreshing").GetBoolean(), "activity offline refresh");
    var feed = await FeedAsync(service);
    var cover = await service.CoverAsync(feed.GetProperty("overview").GetProperty("coverId").GetString()!, default);
    Require(cover.ContentType == "image/png" && feed.GetProperty("lastCheckedAt").GetDateTimeOffset() == clock.Now &&
        feed.GetProperty("events").EnumerateArray().Count(item => item.GetProperty("title").GetString() == "Offline refresh preview") == 1,
        "activity refreshed list and cached cover");
    await using var restarted = new ActivityCoordinator(documents, network, clock, images);
    await restarted.InitializeAsync(default);
    Require((await FeedAsync(restarted)).GetProperty("lastCheckedAt").GetDateTimeOffset() == clock.Now, "activity persisted refresh");
    Console.WriteLine($"PASS game-activities/{mode}");
}

static async Task CheckInAsync(string mode)
{
    var store = FixtureStore.Read("game-checkin", mode);
    var persistence = new SdkCheckInPersistence(store, Unused<IExtensionSecretPort>(), Unused<ISecretDocuments>());
    var tasks = (await persistence.ReadTasksAsync(default)).Store.Tasks;
    Require(tasks.All(item => item.Games.Values.Any(games => games.Length > 0)), "check-in requires a game");
    var task = tasks.First(item => item.Games.GetValueOrDefault("kuro")?.Contains("ww") == true &&
        item.Games.Values.Sum(games => games.Length) > 1);
    var work = new SimulationWork(tasks);
    var control = new SdkCheckInWork(work);
    var runtime = new SdkCheckInRuntime(work, persistence, control, new(work));
    var simulation = new SdkCheckInSimulation(store, persistence, work);
    var views = new CheckInViews(persistence, runtime, new SdkCheckInNative(null), simulation.RunAsync);
    var client = new CheckInClient(Guid.NewGuid(), Guid.NewGuid(), default);
    var operation = Guid.NewGuid();
    await views.RunNowAsync(client, operation, task.Id, default);
    await views.RunNowAsync(client, operation, task.Id, default);
    var initial = (await views.StateAsync(client, default)).Tasks.Single(view => view.Id == task.Id);
    Require(initial.RecentRun is { Status: "partial" } first && first.Id == operation.ToString("D") &&
        first.Results.Any(row => row.Code == "success") && first.Results.Any(row => row.Code == "rate_limited") &&
        initial.NextRunAt is not null && initial.Runs.Count(run => run.Id == first.Id) == 1, "check-in offline state and single recorded run");
    async Task RequireConflictAsync(CheckInTask conflicting)
    {
        try { await simulation.RunAsync(operation, conflicting, default); }
        catch (CheckInFailure error) when (error.Code == "checkin_operation_conflict") { return; }
        throw new InvalidOperationException("Expected check-in operation conflict");
    }
    await RequireConflictAsync(tasks.First(other => other.Id != task.Id));
    await RequireConflictAsync(task with { Revision = task.Revision + 1 });
    await views.RunNowAsync(client, Guid.NewGuid(), task.Id, default);
    await views.RunNowAsync(client, operation, task.Id, default);
    var repeated = (await views.StateAsync(client, default)).Tasks.Single(view => view.Id == task.Id);
    Require(repeated.RecentRun!.Results.Any(row => row.Code == "already") && repeated.Runs.Count(run => run.Id == operation.ToString("D")) == 1 &&
        repeated.Runs[1].Id == operation.ToString("D"), "check-in duplicate operation and history");
    Console.WriteLine($"PASS game-checkin/{mode} (idempotent replay, conflicting task and revision rejected)");
}

internal sealed class BlockedActivityHttp(Exception blocked) : IExtensionHttp
{
    private int requests;
    internal int Requests => Volatile.Read(ref requests);

    public ValueTask<ExtensionHttpResponse> SendAsync(ExtensionHttpRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref requests);
        return ValueTask.FromException<ExtensionHttpResponse>(blocked);
    }
}

internal sealed class SimulationClock : TimeProvider
{
    internal DateTimeOffset Now { get; set; } = new(2026, 12, 10, 1, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class SimulationWork(CheckInTask[] saved) : IWorkTasks, INotificationTargets
{
    private readonly WorkClock clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero), "UTC");
    public ValueTask<WorkClock> ReadClockAsync(CancellationToken cancellationToken) => ValueTask.FromResult(clock);
    public ValueTask<ManualRunReceipt> RunAsync(string providerId, Guid taskId, long expectedRevision, CancellationToken cancellationToken) =>
        ValueTask.FromException<ManualRunReceipt>(new IOException("debug_mock_mode_blocked"));
    public ValueTask<WorkTaskSnapshot> ReadAsync(string providerId, IReadOnlyList<Guid> taskIds, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new WorkTaskSnapshot(clock, taskIds.Select(id =>
            new WorkTaskInfo(id, saved.Single(task => task.Id == id).Revision, false, clock.UtcNow.AddHours(1), [])).ToArray()));
    public ValueTask<bool> HasStoppedAsync(string providerId, Guid taskId, Guid runId, Guid attemptId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected work callback");
    public ValueTask<WorkInvocation> ReadCurrentAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected work callback");
    public ValueTask<IAsyncDisposable> QuiesceAsync(string providerId, Guid taskId, long expectedRevision, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected work hold");
    public ValueTask<NotificationTargets> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new NotificationTargets(0, []));
}
