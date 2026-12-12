using System.Text.Json;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Notifications;
using NexusPipeline.Extensions.GameCheckIn;

var cases = new List<object>();
try
{
    using var backend = new PersistencePorts();
    var persistence = new SdkCheckInPersistence(backend, backend, backend);
    var taskOne = Guid.NewGuid();
    var taskTwo = Guid.NewGuid();
    var document = CheckInJson.Bytes(new CheckInTaskStore());
    using var first = new CredentialMaterial("fixture-one", "manual", null, null);
    using var second = new CredentialMaterial("fixture-two", "manual", null, null);
    await persistence.PublishAsync(Guid.NewGuid(), 0, document, taskOne, [new("kuro", 0, "set", first)], default);
    await persistence.PublishAsync(Guid.NewGuid(), 1, document, taskTwo, [new("kuro", 0, "set", second)], default);
    await Read(taskOne, "fixture-one", 1);
    await Read(taskTwo, "fixture-two", 1);
    await persistence.PublishAsync(Guid.NewGuid(), 2, document, taskOne, [new("kuro", 1, "clear", null)], default);
    using var cleared = await persistence.ReadCredentialAsync(taskOne, "kuro", default);
    if (cleared.Configured || cleared.Revision != 2) throw new InvalidOperationException("Task credential was not cleared");
    await Read(taskTwo, "fixture-two", 1);
    cases.Add(new { name = "atomic-per-task-credential-save-read-clear", status = "PASS" });

    foreach (var count in new[] { 1, 16, 128, 129 })
    {
        var store = new CheckInTaskStore { Tasks = Enumerable.Range(0, count).Select(i =>
            new CheckInTask { Id = Guid.NewGuid(), Name = $"task-{i}", Revision = 1, Games = new() { ["kuro"] = ["ww"] } }).ToArray() };
        await persistence.PublishAsync(Guid.NewGuid(), backend.Document!.Revision, CheckInJson.Bytes(store), taskOne, [], default);
        backend.TaskReads = 0;
        var host = new BatchHost();
        var work = new SdkCheckInWork(host);
        var targets = new SdkCheckInNotifications(host);
        host.Handler = new CheckInWorkHandler(persistence, null!, work, targets, null!);
        var runtime = new SdkCheckInRuntime(host, persistence, work, targets, host.Handler);
        var snapshot = await runtime.ReadAsync(store, default);
        var batches = (count + 127) / 128;
        if (backend.TaskReads != batches || host.ClockReads != batches || host.TargetReads != batches + 1 ||
            !snapshot.Tasks.Select(task => task.TaskId).SequenceEqual(store.Tasks.Select(task => task.Id)))
            throw new InvalidOperationException("checkin_batch_read_count");
        _ = await host.Handler.ReadTaskAsync(store.Tasks[0].Id, default);
        if (backend.TaskReads != batches + 1) throw new InvalidOperationException("checkin_read_scope_leaked");
        cases.Add(new { name = $"metadata-read-{count}", status = "PASS", batches });
    }

    async Task Read(Guid task, string expected, long revision)
    {
        using var stored = await persistence.ReadCredentialAsync(task, "kuro", default);
        if (!stored.Configured || stored.Revision != revision || stored.Material is null)
            throw new InvalidOperationException("Task credential revision does not match");
        stored.Material.Use(value => {
            if (!value.SequenceEqual(expected)) throw new InvalidOperationException("Task credential was not isolated");
        });
    }
}
catch (Exception error)
{
    cases.Add(new { name = "atomic-per-task-credential-save-read-clear", status = "FAIL", error = error.ToString() });
    await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases));
    return 1;
}
await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases));
return 0;

internal sealed class BatchHost : IWorkTasks, INotificationTargets
{
    internal CheckInWorkHandler Handler = null!;
    internal int ClockReads, TargetReads;
    public async ValueTask<WorkTaskSnapshot> ReadAsync(string provider, IReadOnlyList<Guid> ids, CancellationToken token)
    {
        var rows = new List<WorkTaskInfo>();
        foreach (var id in ids)
        {
            var item = await Handler.ReadTaskAsync(id, token) ?? throw new InvalidOperationException();
            rows.Add(new(id, item.Revision, false, null, []));
        }
        _ = await Handler.ReadPlansAsync(token);
        return new(new(DateTimeOffset.UtcNow, "UTC"), rows);
    }
    public ValueTask<WorkClock> ReadClockAsync(CancellationToken token)
    { ClockReads++; return ValueTask.FromResult(new WorkClock(DateTimeOffset.UtcNow, "UTC")); }
    public ValueTask<NotificationTargets> ReadAsync(CancellationToken token)
    { TargetReads++; return ValueTask.FromResult(new NotificationTargets(1, [])); }
    public ValueTask<bool> HasStoppedAsync(string provider, Guid task, Guid run, Guid attempt, CancellationToken token) => throw new NotSupportedException();
    public ValueTask<WorkInvocation> ReadCurrentAsync(CancellationToken token) => throw new NotSupportedException();
    public ValueTask<ManualRunReceipt> RunAsync(string provider, Guid task, long revision, CancellationToken token) => throw new NotSupportedException();
    public ValueTask<IAsyncDisposable> QuiesceAsync(string provider, Guid task, long revision, CancellationToken token) => throw new NotSupportedException();
}
