namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed record CheckInNotificationTarget(string Id, string Name, string Type, bool Enabled, bool Configured);
internal sealed record CheckInTaskFact(Guid TaskId, bool IsRunning, DateTimeOffset? NextRunAt, CheckInRun? RecentRun, CheckInRun[] Runs);
internal sealed record CheckInRuntimeSnapshot(string TimeZoneId, CheckInTaskFact[] Tasks, CheckInNotificationTarget[] NotificationTasks);
internal interface ICheckInTaskQuiescence
{
    ValueTask<IAsyncDisposable> HoldAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken);
}
internal interface ICheckInRuntime : ICheckInTaskQuiescence
{
    ValueTask<CheckInRuntimeSnapshot> ReadAsync(CheckInTaskStore store, CancellationToken cancellationToken);
    ValueTask RunNowAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken);
}
internal sealed record CheckInTaskView(Guid Id, string Name, string Remark, bool Enabled, Dictionary<string, string[]> Games,
    CheckInSchedule[] Schedules, CheckInNotification Notification, bool IsRunning, DateTimeOffset? NextRunAt, CheckInRun? RecentRun, CheckInRun[] Runs);
internal sealed record CheckInPlatformView(string Id, string Name, CheckInGameView[] Games, CheckInBrowserAvailability BrowserLogin);
internal sealed record CheckInGameView(string Id, string Name);
internal sealed record CheckInBrowserAvailability(bool Ready, string Status);
internal sealed record CheckInState(long Revision, long ConfigurationRevision, string TimeZoneId, CheckInTaskView[] Tasks,
    CheckInPlatformView[] Platforms, CheckInNotificationTarget[] NotificationTasks);
internal sealed record CheckInEditorState(string EditorSessionId, long Revision, Dictionary<string, CredentialFieldView> Fields, CheckInTaskDraft? Task);

internal sealed class CheckInViews(ICheckInPersistence persistence, ICheckInRuntime runtime, ICheckInNativeLogin native)
{
    private long revision;
    private readonly Dictionary<CheckInClient, (string Json, long Revision)> states = [];
    internal async ValueTask<CheckInState> StateAsync(CheckInClient client, CancellationToken cancellationToken)
    {
        client.Require(); var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        var facts = await runtime.ReadAsync(snapshot.Store, cancellationToken);
        var byId = facts.Tasks.ToDictionary(fact => fact.TaskId);
        var availability = await native.ReadAsync(client, cancellationToken);
        var platforms = CheckInCatalog.Platforms.Select(platform => {
            var ready = platform.Id == "tajiduo" ? availability.NativeReady : availability.NativeReady && availability.BrowserReady;
            return new CheckInPlatformView(platform.Id, platform.Name, platform.Games.Select(game => new CheckInGameView(game.Code, game.Name)).ToArray(),
                new(ready, ready ? "ready" : "manualOnly"));
        }).ToArray();
        client.Require();
        var state = new CheckInState(0, snapshot.Revision, facts.TimeZoneId,
            snapshot.Store.Tasks.Select(task => View(task, byId[task.Id])).ToArray(), platforms, facts.NotificationTasks);
        var json = System.Text.Json.JsonSerializer.Serialize(state);
        lock (states)
        {
            foreach (var expired in states.Keys.Where(owner => owner.Lifetime.IsCancellationRequested).ToArray()) states.Remove(expired);
            if (states.TryGetValue(client, out var prior) && prior.Json == json) return state with { Revision = prior.Revision };
            if (!states.ContainsKey(client) && states.Count == 16) states.Remove(states.Keys.First());
            var current = checked(++revision); states[client] = (json, current);
            return state with { Revision = current };
        }
    }
    internal async ValueTask RunNowAsync(CheckInClient client, Guid taskId, CancellationToken cancellationToken)
    {
        client.Require(); var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        var task = snapshot.Store.Tasks.SingleOrDefault(task => task.Id == taskId) ?? throw new CheckInFailure("checkin_task_not_found");
        await runtime.RunNowAsync(task.Id, task.Revision, cancellationToken);
    }
    internal static CheckInTaskView View(CheckInTask task, CheckInTaskFact? fact) => new(task.Id, task.Name, task.Remark, task.Enabled,
        task.Games, task.Schedules, task.Notification, fact?.IsRunning ?? false, fact?.NextRunAt, fact?.RecentRun, fact?.Runs ?? []);
}

internal sealed class CheckInIdentity(ICheckInNetwork network, ICheckInPassportDevice devices, TimeProvider clock)
{
    private static readonly ICheckInEffects ReadOnly = new ReadOnlyEffects();
    internal Task<CredentialMaterial> VerifyAsync(string platform, CredentialMaterial captured, CancellationToken cancellationToken) => platform switch {
        "cn" or "os" => new HoyoCheckIn(network, ReadOnly, clock).ValidateAsync(platform, captured, cancellationToken),
        "skland" or "skport" => new PassportCheckIn(network, ReadOnly, devices, clock).ValidateAsync(platform, captured, cancellationToken),
        "kuro" => new KuroCheckIn(network, ReadOnly).ValidateAsync(captured, cancellationToken),
        _ => Task.FromException<CredentialMaterial>(new CheckInFailure("credential_native_login_proof_required")) };

    private sealed class ReadOnlyEffects : ICheckInEffects
    {
        private static CheckInFailure Rejected() => new("checkin_readonly_violation");
        public ValueTask<CheckInEffectLease> BeginGameAsync(string platform, string gameCode, CancellationToken cancellationToken) =>
            ValueTask.FromException<CheckInEffectLease>(Rejected());
        public ValueTask GameConfirmedAsync(CheckInEffectLease lease, CancellationToken cancellationToken) => ValueTask.FromException(Rejected());
        public ValueTask<CheckInEffectLease> AcquireAsync(CheckInEffectScope scope, CancellationToken cancellationToken) =>
            ValueTask.FromException<CheckInEffectLease>(Rejected());
        public ValueTask SubmittedAsync(CheckInEffectLease lease, CancellationToken cancellationToken) => ValueTask.FromException(Rejected());
        public ValueTask ConfirmedAsync(CheckInEffectLease lease, string evidenceCode, CancellationToken cancellationToken) => ValueTask.FromException(Rejected());
    }
}
