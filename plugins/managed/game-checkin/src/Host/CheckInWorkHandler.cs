using NexusPipeline.Extensibility.Notifications;
using NexusPipeline.Extensibility.Protocol;
using NexusPipeline.Extensibility.Scheduling;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class CheckInWorkHandler(ICheckInPersistence persistence, CheckInRunner runner,
    SdkCheckInWork context, SdkCheckInNotifications notifications, SdkCheckInSubmission submissions) : IManualWorkHandler, IScheduledWorkPlanningHandler
{
    // The Host calls back into this handler for each ID and then for the plans during ReadAsync.
    // Share only metadata within that async call, never with execution or an independent plan scan.
    private sealed record Projection(CheckInTaskSnapshot Snapshot, string Zone, CheckInNotificationTarget[] Targets,
        Dictionary<Guid, CheckInTask> Tasks);
    private readonly AsyncLocal<Projection?> reading = new();

    internal async ValueTask<WorkTaskSnapshot> ReadBatchAsync(IWorkTasks tasks, Guid[] ids, CancellationToken cancellation)
    {
        var snapshot = await persistence.ReadTasksAsync(cancellation);
        var zone = await context.ReadTimeZoneAsync(cancellation);
        _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var targets = await notifications.ReadAsync(cancellation);
        var previous = reading.Value;
        reading.Value = new(snapshot, zone, targets, snapshot.Store.Tasks.ToDictionary(task => task.Id));
        try { return await tasks.ReadAsync(SdkCheckInWork.ProviderId, ids, cancellation); }
        finally { reading.Value = previous; }
    }

    public string IdentityVersion => "v1";
    public NexusPipeline.Extensibility.Secrets.SecretDraft ProjectIdentity(string field, NexusPipeline.Extensibility.Secrets.SecretDraft actualStoredMaterial) =>
        SdkCheckInIdentity.Project(field, actualStoredMaterial);
    public bool CanRotateIdentity(string field, NexusPipeline.Extensibility.Secrets.SecretDraft before, NexusPipeline.Extensibility.Secrets.SecretDraft after) =>
        SdkCheckInIdentity.CanRotate(field, before, after);
    public async ValueTask<ScheduledWorkPlans> ReadPlansAsync(CancellationToken cancellationToken)
    {
        var batch = reading.Value;
        var snapshot = batch?.Snapshot ?? await persistence.ReadTasksAsync(cancellationToken);
        var timeZone = batch?.Zone ?? await context.ReadTimeZoneAsync(cancellationToken);
        var targets = batch?.Targets ?? await notifications.ReadAsync(cancellationToken);
        var plans = CheckInPlans.Project(snapshot.Store, timeZone);
        var notificationsByTask = snapshot.Store.Tasks.ToDictionary(task => task.Id,
            task => SdkCheckInNotifications.Selected(task.Notification, targets));
        return new() { Format = "nexus.schedule.work-plans", Version = 1, Revision = snapshot.Revision,
            Tasks = plans.Select(plan => new ScheduledWorkPlansTask {
                TaskId = plan.PlanId.ToString("D"), OwnerTaskId = plan.BusinessTaskId.ToString("D"), Revision = plan.TaskRevision, IsEnabled = plan.IsEnabled,
                TimeZoneId = plan.TimeZoneId, Weekdays = plan.Weekdays.Select(day => (long)day).ToArray(),
                LocalMinute = plan.LocalMinute, TimeoutSeconds = plan.TimeoutSeconds,
                NotificationTaskIds = notificationsByTask[plan.BusinessTaskId]
            }).ToArray() };
    }

    public async ValueTask<ManualWorkTask?> ReadTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var batch = reading.Value;
        var task = batch is null
            ? (await persistence.ReadTasksAsync(cancellationToken)).Store.Tasks.SingleOrDefault(task => task.Id == taskId)
            : batch.Tasks.GetValueOrDefault(taskId);
        if (task is null) return null;
        var timeZone = batch?.Zone ?? await context.ReadTimeZoneAsync(cancellationToken);
        if (batch is null) _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var targets = batch?.Targets ?? await notifications.ReadAsync(cancellationToken);
        return new() { Format = "nexus.manual.work-task", Version = 1, TaskId = task.Id.ToString("D"), Revision = task.Revision,
            IsEnabled = true, TimeZoneId = timeZone, TimeoutSeconds = 1800,
            NotificationTaskIds = SdkCheckInNotifications.Selected(task.Notification, targets),
            ScheduledTaskIds = task.Schedules.Select(schedule => CheckInPlans.Identity(task.Id, schedule.Id).ToString("D")).ToArray() };
    }

    public async ValueTask<ScheduledWorkResult> ExecutePlannedAsync(ScheduledPlannedInvocation invocation, CancellationToken cancellationToken)
    {
        if (invocation.Format != "nexus.schedule.planned-invocation" || invocation.Version != 1)
            throw new CheckInFailure("checkin_invocation_invalid");
        var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        if (snapshot.Revision != invocation.PlansRevision) throw new CheckInFailure("checkin_plan_stale");
        var planId = Subject(invocation.Invocation);
        var task = CheckInPlans.Resolve(snapshot.Store, planId, invocation.TaskRevision);
        if (invocation.OwnerTaskId != task.Id.ToString("D")) throw new CheckInFailure("checkin_execution_owner_invalid");
        var schedule = task.Schedules.Single(schedule => CheckInPlans.Identity(task.Id, schedule.Id) == planId);
        if (!task.Enabled || !schedule.Enabled) throw new CheckInFailure("checkin_plan_disabled");
        return await ExecuteAsync(task, invocation.Invocation, "scheduled", cancellationToken);
    }

    public async ValueTask<ScheduledWorkResult> ExecuteManualAsync(ManualWorkInvocation invocation, CancellationToken cancellationToken)
    {
        if (invocation.Format != "nexus.manual.work-invocation" || invocation.Version != 1)
            throw new CheckInFailure("checkin_invocation_invalid");
        var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        var taskId = Subject(invocation.Invocation);
        var task = snapshot.Store.Tasks.SingleOrDefault(task => task.Id == taskId) ?? throw new CheckInFailure("checkin_task_not_found");
        if (task.Revision != invocation.TaskRevision) throw new CheckInFailure("checkin_task_revision_conflict");
        return await ExecuteAsync(task, invocation.Invocation, "manual", cancellationToken);
    }

    public ValueTask<ScheduledWorkResult> ExecuteAsync(ScheduledInvocation invocation, CancellationToken cancellationToken) =>
        ValueTask.FromException<ScheduledWorkResult>(new CheckInFailure("checkin_revision_required"));

    private async ValueTask<ScheduledWorkResult> ExecuteAsync(CheckInTask task, ScheduledInvocation invocation, string trigger, CancellationToken cancellationToken)
    {
        var identity = await context.ReadExecutionAsync(invocation, task, trigger, cancellationToken);
        var result = await runner.ExecuteAsync(task, identity, cancellationToken);
        var outcome = result.Results.Any(game => game.EffectState == "unknown") ? "unverified" : result.Status switch {
            "success" => "succeeded", "partial" => "partial", "failed" => "failed", "cancelled" => "cancelled", _ => "unverified" };
        var reason = "checkin_" + (outcome == "succeeded" ? "completed" : outcome);
        try { _ = await submissions.SubmitAsync(task, result, invocation, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CheckInDiagnostics.Failure(error, "notification-submission", operationId: null, secondary: null);
            reason = "checkin_notification_unknown";
        }
        return new() { Format = "nexus.schedule.work-result", Version = 1, Invocation = invocation,
            BusinessOutcome = outcome, ReasonCode = reason };
    }

    private static Guid Subject(ScheduledInvocation invocation)
    {
        if (invocation.Format != "nexus.schedule.invocation" || invocation.Version != 1 ||
            !Guid.TryParseExact(invocation.SubjectId, "D", out var id) || id == Guid.Empty)
            throw new CheckInFailure("checkin_invocation_invalid");
        return id;
    }
}

internal sealed class SdkCheckInEffects(IWorkEffects effects, string platform, long revision) : ICheckInEffects
{
    private Guid activityId;

    public async ValueTask<CheckInEffectLease> BeginGameAsync(string field, string game, CancellationToken cancellationToken)
    {
        if (field != platform || activityId != Guid.Empty) throw new CheckInFailure("checkin_effect_scope_invalid");
        var lease = await effects.BeginAsync(field, revision, game, cancellationToken);
        activityId = lease.Id;
        return Project(lease);
    }

    public async ValueTask<CheckInEffectLease> AcquireAsync(CheckInEffectScope scope, CancellationToken cancellationToken) =>
        Project(await effects.AcquireAsync(activityId, scope.RoleId, scope.ServerId, cancellationToken));

    public ValueTask SubmittedAsync(CheckInEffectLease lease, CancellationToken cancellationToken) =>
        effects.SubmittedAsync(Guid.Parse(lease.Id), cancellationToken);

    public ValueTask ConfirmedAsync(CheckInEffectLease lease, string evidenceCode, CancellationToken cancellationToken) =>
        effects.ConfirmedAsync(Guid.Parse(lease.Id), evidenceCode, cancellationToken);

    public ValueTask GameConfirmedAsync(CheckInEffectLease lease, CancellationToken cancellationToken) =>
        effects.CompleteAsync(Guid.Parse(lease.Id), cancellationToken);

    private static CheckInEffectLease Project(WorkEffectLease lease) => new(lease.Id.ToString("D"), lease.State switch {
        WorkEffectState.New => "new", WorkEffectState.Unknown => "unknown", WorkEffectState.Confirmed => "confirmed",
        _ => "busy"
    });
}

internal sealed class SdkCheckInSubmission(INotificationSubmissionPort submissions, SdkCheckInNotifications targets)
{
    internal async ValueTask<NotificationAcceptance?> SubmitAsync(CheckInTask task, CheckInRun run, ScheduledInvocation invocation, CancellationToken cancellationToken)
    {
        if (run.Id != invocation.RunId || run.AttemptId != invocation.AttemptId || run.TaskRevision != task.Revision ||
            !Guid.TryParseExact(invocation.NotificationOperationId, "D", out var operationId) || operationId == Guid.Empty)
            throw new CheckInFailure("checkin_notification_identity_invalid");
        var current = await targets.ReadAsync(cancellationToken);
        var selected = SdkCheckInNotifications.Selected(task.Notification, current)
            .Where(id => invocation.NotificationTaskIds.Contains(id, StringComparer.Ordinal)).ToArray();
        if (selected.Length == 0) return null;
        var summary = CheckInSummary.Create(task, run);
        var accepted = await submissions.SubmitAsync(new() { Format = "nexus.notification.submission", Version = 1, Invocation = invocation,
            OperationId = operationId.ToString("D"), NotificationTaskIds = selected, Title = summary.Title, Body = summary.Body }, cancellationToken);
        if (accepted.OperationId != operationId || accepted.AcceptanceId == Guid.Empty) throw new CheckInFailure("checkin_notification_acceptance_unknown");
        return accepted;
    }
}

internal sealed class SdkCheckInNotifications(INotificationTargets targets)
{
    internal async ValueTask<CheckInNotificationTarget[]> ReadAsync(CancellationToken cancellationToken)
    {
        var snapshot = await targets.ReadAsync(cancellationToken);
        return snapshot.Items.Select(item => new CheckInNotificationTarget(item.TaskId.ToString("D"), item.Name, item.Kind,
            item.IsEnabled, item.IsConfigured)).ToArray();
    }
    internal static string[] Selected(CheckInNotification choice, IReadOnlyList<CheckInNotificationTarget> current) => !choice.Enabled ? [] :
        choice.NotificationTaskIds.Where(id => current.Any(target => target.Id == id && target.Enabled && target.Configured)).ToArray();
}

internal sealed class SdkCheckInWork(IWorkTasks tasks) : ICheckInTaskQuiescence
{
    internal const string ProviderId = "checkin";
    internal async ValueTask<string> ReadTimeZoneAsync(CancellationToken cancellationToken) =>
        (await tasks.ReadClockAsync(cancellationToken)).TimeZoneId;

    internal async ValueTask<CheckInExecutionIdentity> ReadExecutionAsync(ScheduledInvocation invocation, CheckInTask task,
        string trigger, CancellationToken cancellationToken)
    {
        var actual = await tasks.ReadCurrentAsync(cancellationToken);
        if (actual.TaskId != task.Id || actual.TaskRevision != task.Revision || actual.SubjectId.ToString("D") != invocation.SubjectId ||
            actual.RunId.ToString("D") != invocation.RunId || actual.AttemptId.ToString("D") != invocation.AttemptId)
            throw new CheckInFailure("checkin_execution_identity_invalid");
        return new(actual.RunId, actual.AttemptId, trigger, actual.LocalDate);
    }
    public ValueTask<IAsyncDisposable> HoldAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken) =>
        tasks.QuiesceAsync(ProviderId, taskId, expectedTaskRevision, cancellationToken);
    internal async ValueTask RunNowAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken)
    {
        try { _ = await tasks.RunAsync(ProviderId, taskId, expectedTaskRevision, cancellationToken); }
        catch (IOException error) when (error.Message is "manual_work_revision_conflict" or "manual_work_task_missing")
        { throw new CheckInFailure("checkin_task_revision_conflict"); }
    }
}

internal sealed class SdkCheckInExecution(IWorkTasks tasks, IWorkEffects effects) : ICheckInExecutionPorts
{
    public ICheckInEffects Effects(Guid taskId, string platform, long expectedSecretRevision)
    {
        if (taskId == Guid.Empty) throw new CheckInFailure("checkin_task_not_found");
        return new SdkCheckInEffects(effects, platform, expectedSecretRevision);
    }
    public ValueTask<bool> IsStoppedAsync(Guid taskId, Guid runId, Guid attemptId, CancellationToken cancellationToken) =>
        tasks.HasStoppedAsync(SdkCheckInWork.ProviderId, taskId, runId, attemptId, cancellationToken);
}
