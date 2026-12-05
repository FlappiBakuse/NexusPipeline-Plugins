using System.Text;
using NexusPipeline.Extensions.GameCheckIn;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Secrets;

internal static class RotationCases
{
    private const string Native = "{\"accessToken\":\"synthetic-access\",\"refreshToken\":\"synthetic-refresh\",\"uid\":\"123456\",\"deviceId\":\"synthetic-device\",\"sdkToken\":\"synthetic-sdk\",\"sdkUid\":\"456789\"}";
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        await run("actual-manual-provider-rotation-preserves-borrowed-drafts-and-rejects-non-taji", () => {
            IManualWorkHandler handler = new CheckInWorkHandler(null!, null!, null!, null!, null!);
            using var before = Material(); using var after = Material(true); using var original = Draft(before); using var replacement = Draft(after);
            Assert(handler.CanRotateIdentity("tajiduo", original, replacement) && !handler.CanRotateIdentity("kuro", original, replacement));
            original.Use(value => Assert(value.Length > 0)); replacement.Use(value => Assert(value.Length > 0));
            using var changed = new CredentialMaterial(Native.Replace("synthetic-device", "other-device", StringComparison.Ordinal), "manual", maskedAccount: null, web: null); using var bad = Draft(changed);
            Assert(!handler.CanRotateIdentity("tajiduo", original, bad)); return Task.CompletedTask;
        });
        await run("actual-sdk-historical-writer-query-forwards-exact-owner-run-attempt", async () => {
            var taskId = Guid.NewGuid(); var runId = Guid.NewGuid(); var attemptId = Guid.NewGuid();
            var work = new Work(taskId); var adapter = new SdkCheckInExecution(work, null!);
            Assert(!await adapter.IsStoppedAsync(taskId, runId, attemptId, default));
            Assert(work.Stopped == ("checkin", taskId, runId, attemptId));
        });
    }
    private static CredentialMaterial Material(bool replacement = false) => new(replacement ? Native.Replace("synthetic-access", "replacement-access", StringComparison.Ordinal).Replace("synthetic-refresh", "replacement-refresh", StringComparison.Ordinal) : Native, "manual", maskedAccount: null, web: null);
    private static SecretDraft Draft(CredentialMaterial value)
    {
        var bytes = value.Encode(); var characters = Encoding.UTF8.GetChars(bytes);
        try { return new(characters); } finally { Array.Clear(bytes); Array.Clear(characters); }
    }
    private sealed class Work(Guid taskId) : IWorkTasks
    {
        internal WorkInvocation Current = new(Guid.NewGuid(), Guid.NewGuid(), taskId, taskId, 3, new(2026, 10, 25), "UTC", DateTimeOffset.UtcNow.AddMinutes(30));
        internal (string, Guid, Guid, Guid) Stopped;
        public ValueTask<WorkInvocation> ReadCurrentAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Current);
        public ValueTask<bool> HasStoppedAsync(string providerId, Guid id, Guid runId, Guid attemptId, CancellationToken cancellationToken)
        { Stopped = (providerId, id, runId, attemptId); return ValueTask.FromResult(false); }
        public ValueTask<WorkClock> ReadClockAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<WorkTaskSnapshot> ReadAsync(string providerId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<ManualRunReceipt> RunAsync(string providerId, Guid id, long revision, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IAsyncDisposable> QuiesceAsync(string providerId, Guid id, long revision, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
