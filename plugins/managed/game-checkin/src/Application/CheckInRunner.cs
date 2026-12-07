using System.Security.Cryptography;
using System.Text;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed record CheckInExecutionIdentity(Guid RunId, Guid AttemptId, string Trigger, DateOnly LocalDate);
internal sealed class CheckInRunner(ICheckInPersistence persistence, CheckInProtocols protocols, ICheckInExecutionPorts ports, TimeProvider clock)
{
    internal async Task<CheckInRun> ExecuteAsync(CheckInTask task, CheckInExecutionIdentity identity, CancellationToken cancellationToken)
    {
        if (identity.RunId == Guid.Empty || identity.AttemptId == Guid.Empty || identity.Trigger is not ("manual" or "scheduled"))
            throw new CheckInFailure("checkin_execution_identity_invalid");
        var taskId = task.Id;
        var selected = CheckInCatalog.Platforms.SelectMany(platform => platform.Games.Where(game => task.Games.GetValueOrDefault(platform.Id)?.Contains(game.Code) == true)
            .Select(game => (Platform: platform.Id, Game: game.Code))).ToArray();
        var results = selected.Select(game => CheckInResults.Result(game.Platform, game.Game, "pending", success: false, effectState: "notSubmitted")).ToArray();
        var run = new CheckInRun(identity.RunId.ToString("D"), identity.Trigger, "running", clock.GetUtcNow(), null, results,
            identity.AttemptId.ToString("D"), task.Revision);
        var previous = await persistence.ReadRunAsync(taskId, cancellationToken);
        if (previous.Run is { } old)
        {
            if (old.AttemptId == identity.AttemptId.ToString("D")) throw new CheckInFailure("checkin_attempt_already_recorded");
            if (!await ports.IsStoppedAsync(taskId, Guid.Parse(old.Id), Guid.Parse(old.AttemptId), cancellationToken))
                throw new CheckInFailure("checkin_run_writer_active");
        }
        var revision = previous.Revision;
        async Task SaveAsync(int stage)
        {
            cancellationToken.ThrowIfCancellationRequested();
            revision = await persistence.WriteRunAsync(Operation(identity.AttemptId, stage), taskId, revision,
                run with { Results = results.ToArray() }, cancellationToken);
        }
        // Keep the existing stage identity of every durable checkpoint that is still written.
        if (selected.Length == 0) await SaveAsync(0);
        for (var index = 0; index < selected.Length; index++)
        {
            var game = selected[index]; cancellationToken.ThrowIfCancellationRequested();
            results[index] = CheckInResults.Result(game.Platform, game.Game, "running", success: false, effectState: "notSubmitted");
            await SaveAsync(2 * index + 1);
            try
            {
                using var credential = await persistence.ReadCredentialAsync(taskId, game.Platform, cancellationToken);
                if (!credential.Configured || credential.Material is null || credential.Error is not null)
                    results[index] = CheckInResults.Result(game.Platform, game.Game, credential.Error ?? "credential_not_configured", success: false, effectState: "notSubmitted");
                else results[index] = await protocols.SignAsync(task, game.Platform, game.Game, credential, identity.LocalDate, cancellationToken);
            }
            catch (CheckInInterrupted interrupted)
            {
                results[index] = CheckInResults.Result(game.Platform, game.Game, "cancelled", effectState: interrupted.Unknown ? "unknown" : "notSubmitted", success: false);
                for (var pending = index + 1; pending < selected.Length; pending++) results[pending] = CheckInResults.Result(selected[pending].Platform, selected[pending].Game, "cancelled", success: false, effectState: "notSubmitted");
                return run with { Status = "cancelled", CompletedAt = clock.GetUtcNow(), Results = results };
            }
            if (index + 1 < selected.Length) await SaveAsync(2 * index + 2);
        }
        run = run with { Status = results.Any(result => result.EffectState == "unknown") ? "unknown" :
                results.All(result => result.Success) ? "success" : results.Any(result => result.Success) ? "partial" : "failed",
            CompletedAt = clock.GetUtcNow(), Results = results };
        await SaveAsync(2 * selected.Length + 1);
        return run;
    }
    private static Guid Operation(Guid attemptId, int stage)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes("nexus.game-checkin.result/1\n" + attemptId.ToString("D") + "\n" + stage.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        digest[6] = (byte)((digest[6] & 15) | 128); digest[8] = (byte)((digest[8] & 63) | 128); return new(digest.AsSpan(0, 16), bigEndian: true);
    }
}

internal sealed record CheckInEffectScope(string Platform, string GameCode, string RoleId, string ServerId);
internal sealed record CheckInEffectLease(string Id, string State);
internal interface ICheckInEffects
{
    ValueTask<CheckInEffectLease> BeginGameAsync(string platform, string gameCode, CancellationToken cancellationToken);
    ValueTask GameConfirmedAsync(CheckInEffectLease lease, CancellationToken cancellationToken);
    ValueTask<CheckInEffectLease> AcquireAsync(CheckInEffectScope scope, CancellationToken cancellationToken);
    ValueTask SubmittedAsync(CheckInEffectLease lease, CancellationToken cancellationToken);
    ValueTask ConfirmedAsync(CheckInEffectLease lease, string evidenceCode, CancellationToken cancellationToken);
}
internal sealed record CheckInGameGate(CheckInEffectLease Lease, bool MaySubmit, CheckInGameResult? Result);
internal static class CheckInEffectGate
{
    internal static async Task<CheckInGameResult> RunAsync(ICheckInEffects effects, string platform, string game,
        string phase, Func<bool, Task<CheckInGameResult>> run, CancellationToken token, bool reconcileUnknown = false)
    {
        try
        {
            var gate = await BeginAsync(effects, platform, game, token);
            if (gate.Result is not null) return gate.Result;
            if (!gate.MaySubmit && !reconcileUnknown)
                return CheckInResults.Result(platform, game, "effect_unknown", success: false, effectState: "unknown");
            return await FinishAsync(effects, gate, await run(gate.MaySubmit), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (CheckInFailure error) { return CheckInResults.Result(platform, game, error.Code, success: false, effectState: "notSubmitted"); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return CheckInResults.Result(platform, game, CheckInDiagnostics.Failure(error, phase, operationId: null, secondary: null),
                success: false, effectState: "notSubmitted");
        }
    }

    internal static async Task<CheckInGameResult> SubmitRoleAsync(ICheckInEffects effects, string platform, string game,
        CheckInRole role, Func<Task<(string Code, string? Evidence)>> submit, CancellationToken token)
    {
        var lease = await effects.AcquireAsync(new(platform, game, role.RoleId, role.ServerId), token);
        if (lease.State == "confirmed") return CheckInResults.Result(platform, game, "already", true, "confirmed");
        if (lease.State != "new") return CheckInResults.Result(platform, game, "effect_unknown", success: false, effectState: "unknown");
        try
        {
            await effects.SubmittedAsync(lease, token);
            var (code, evidence) = await submit();
            if (evidence is null) return CheckInResults.Result(platform, game, code, success: false, effectState: "unknown");
            await effects.ConfirmedAsync(lease, evidence, token);
            return CheckInResults.Result(platform, game, code, true, "confirmed");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return CheckInResults.Result(platform, game, "success_unconfirmed", success: false, effectState: "unknown"); }
    }

    internal static async ValueTask<CheckInGameGate> BeginAsync(ICheckInEffects effects, string platform, string game, CancellationToken cancellationToken)
    {
        var lease = await effects.BeginGameAsync(platform, game, cancellationToken);
        return lease.State switch {
            "new" => new(lease, true, null), "unknown" => new(lease, false, null),
            "confirmed" => new(lease, false, CheckInResults.Result(platform, game, "already", true, "confirmed")),
            "busy" => new(lease, false, CheckInResults.Result(platform, game, "effect_busy", effectState: "unknown", success: false)),
            _ => new(lease, false, CheckInResults.Result(platform, game, "effect_unavailable", success: false, effectState: "notSubmitted")) };
    }
    internal static async Task<CheckInGameResult> FinishAsync(ICheckInEffects effects, CheckInGameGate gate, CheckInGameResult result, CancellationToken cancellationToken)
    {
        if (!result.Success) return result;
        try { await effects.GameConfirmedAsync(gate.Lease, cancellationToken); return result; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CheckInDiagnostics.Failure(error, "game-confirmation", operationId: null, secondary: null);
            return CheckInResults.Result(result.Platform, result.GameCode, "success_unconfirmed", effectState: "unknown", success: false);
        }
    }
}

internal sealed record CheckInTaskSnapshot(long Revision, CheckInTaskStore Store);
internal sealed record CheckInPublication(Guid OperationId, long Revision, bool IsNew, string Sha256);
internal sealed record CheckInRecentRunSnapshot(long Revision, CheckInRun? Run, CheckInRun[]? PreviousRuns = null);
internal sealed record CheckInCredentialRead(long Revision, bool Configured, CredentialMaterial? Material, string? Error) : IDisposable
{
    public void Dispose() => Material?.Dispose();
    public override string ToString() => "[saved check-in credential]";
}
internal interface ICheckInPersistence
{
    ValueTask<CheckInTaskSnapshot> ReadTasksAsync(CancellationToken cancellationToken);
    ValueTask<CheckInCredentialRead> ReadCredentialAsync(Guid taskId, string platform, CancellationToken cancellationToken);
    ValueTask<CheckInPublication> PublishAsync(Guid operationId, long expectedDocumentRevision, ReadOnlyMemory<byte> document,
        Guid? secretSubjectId, IReadOnlyList<CredentialMutation> changes, CancellationToken cancellationToken);
    ValueTask<CheckInPublication?> ReadPublicationAsync(Guid operationId, CancellationToken cancellationToken);
    ValueTask<CheckInRecentRunSnapshot> ReadRunAsync(Guid taskId, CancellationToken cancellationToken);
    ValueTask<long> WriteRunAsync(Guid operationId, Guid taskId, long expectedRevision, CheckInRun run, CancellationToken cancellationToken);
}
