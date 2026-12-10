using System.Text.Json;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.State;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class SdkCheckInSimulation(IExtensionDocuments documents, ICheckInPersistence persistence, IWorkTasks work)
{
    private readonly SemaphoreSlim writes = new(1, 1);

    internal async ValueTask RunAsync(Guid operationId, CheckInTask task, CancellationToken cancellationToken)
    {
        await writes.WaitAsync(cancellationToken);
        try
        {
            if (await documents.ReadCommitAsync(operationId, cancellationToken) is not null)
            {
                var saved = await persistence.ReadRunAsync(task.Id, cancellationToken);
                var runId = operationId.ToString("D");
                bool Matches(CheckInRun run) => run.Id == runId && run.TaskRevision == task.Revision;
                if (saved.Run is { } run && Matches(run) || saved.PreviousRuns?.Any(Matches) == true) return;
                throw new CheckInFailure("checkin_operation_conflict");
            }
            var current = await persistence.ReadTasksAsync(cancellationToken);
            if (!current.Store.Tasks.Any(saved => saved.Id == task.Id && saved.Revision == task.Revision))
                throw new CheckInFailure("checkin_task_revision_conflict");
            var clock = await work.ReadClockAsync(cancellationToken);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(clock.TimeZoneId);
            var history = await persistence.ReadRunAsync(task.Id, cancellationToken);
            var document = Complete(operationId, task, history, clock.UtcNow, zone);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, CheckInJson.Options);
            await documents.WriteAsync(operationId, SdkCheckInPersistence.RunName(task.Id), history.Revision, bytes, cancellationToken);
        }
        finally { writes.Release(); }
    }

    internal static CheckInRunDocument Complete(Guid operationId, CheckInTask task, CheckInRecentRunSnapshot history,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        DateOnly LocalDate(DateTimeOffset time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone).DateTime);
        var previous = (history.Run is { } latest ? new[] { latest }.Concat(history.PreviousRuns ?? []) : [])
            .Where(run => run.TaskRevision == task.Revision).Take(2).ToArray();
        var confirmed = previous.Where(run => run.CompletedAt is { } completed && LocalDate(completed) == LocalDate(now))
            .SelectMany(run => run.Results).Where(result => result.Success)
            .Select(result => (result.Platform, result.GameCode)).ToHashSet();
        var results = task.Games.SelectMany(platform => platform.Value.Select(game =>
        {
            var code = confirmed.Contains((platform.Key, game)) ? "already"
                : (platform.Key, game) == ("kuro", "ww") ? "rate_limited" : "success";
            var success = code != "rate_limited";
            var message = code switch
            {
                "already" => "模拟签到：今日已签到",
                "rate_limited" => "模拟签到：请求限流",
                _ => "模拟签到：签到成功"
            };
            return new CheckInGameResult(platform.Key, game, code, message, success, success ? "confirmed" : "notSubmitted");
        })).ToArray();
        var status = results.All(result => result.Success) ? "success" : results.Any(result => result.Success) ? "partial" : "failed";
        return new() { Run = new(operationId.ToString("D"), "manual", status, now, now, results,
            Guid.NewGuid().ToString("D"), task.Revision), PreviousRuns = previous };
    }
}
