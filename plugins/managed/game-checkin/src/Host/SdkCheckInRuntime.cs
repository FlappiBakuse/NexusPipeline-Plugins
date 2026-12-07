using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Lifecycle;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class SdkCheckInRuntime(IWorkTasks tasks, ICheckInPersistence persistence,
    SdkCheckInWork control, SdkCheckInNotifications notifications) : ICheckInRuntime
{
    public async ValueTask<CheckInRuntimeSnapshot> ReadAsync(CheckInTaskStore store, CancellationToken cancellationToken)
    {
        var facts = new List<CheckInTaskFact>(); string? zone = null;
        foreach (var batch in store.Tasks.Chunk(128))
        {
            var ids = batch.Select(task => task.Id).ToArray(); var snapshot = await tasks.ReadAsync(SdkCheckInWork.ProviderId, ids, cancellationToken);
            var requested = ids.ToHashSet();
            if (snapshot.Tasks is null || snapshot.Tasks.Count != ids.Length || snapshot.Tasks.Select(task => task.TaskId).Distinct().Count() != ids.Length ||
                snapshot.Tasks.Any(task => !requested.Contains(task.TaskId) || task.Revision is < 1 or > 9007199254740991 ||
                    task.NextRunAt is { Offset: var offset } && offset != TimeSpan.Zero)) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
            var byId = snapshot.Tasks.ToDictionary(task => task.TaskId);
            if (zone is not null && zone != snapshot.Clock.TimeZoneId) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
            zone = snapshot.Clock.TimeZoneId;
            foreach (var saved in batch)
            {
                var actual = byId[saved.Id];
                if (actual.Revision != saved.Revision) throw new CheckInFailure("checkin_configuration_conflict");
                var cache = await persistence.ReadRunAsync(saved.Id, cancellationToken);
                var runs = Project(actual, cache);
                facts.Add(new(saved.Id, actual.IsRunning, actual.NextRunAt, runs.FirstOrDefault(), runs));
            }
        }
        zone ??= (await control.ReadClockAsync(cancellationToken)).TimeZoneId;
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(zone); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { throw new CheckInFailure("checkin_runtime_snapshot_invalid"); }
        return new(zone, facts.ToArray(), await notifications.ReadAsync(cancellationToken));
    }
    public ValueTask RunNowAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken) => control.RunNowAsync(taskId, expectedTaskRevision, cancellationToken);
    public ValueTask<IAsyncDisposable> HoldAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken) => control.HoldAsync(taskId, expectedTaskRevision, cancellationToken);
    private static CheckInRun[] Project(WorkTaskInfo task, CheckInRecentRunSnapshot cache)
    {
        var cached = cache.Run;
        if (task.Runs is { Count: 0 } && cached is not null && cache.PreviousRuns is { } previous
            && cached.TaskRevision == task.Revision && previous.All(run => run.TaskRevision == task.Revision))
            return [cached, .. previous];
        if (task.Runs is null || task.Runs.Count > 16 || task.Runs.Select(run => (run.RunId, run.AttemptId)).Distinct().Count() != task.Runs.Count)
            throw new CheckInFailure("checkin_runtime_snapshot_invalid");
        return task.Runs.Select(actual => {
            Validate(actual); var status = Status(actual);
            if (cached is not null && cached.Id == actual.RunId.ToString("D") && cached.AttemptId == actual.AttemptId.ToString("D") && cached.TaskRevision == actual.TaskRevision)
                return CheckInRunFacts.Merge(cached, new(actual.RunId, actual.AttemptId, actual.TaskRevision, status, actual.CompletedAtUtc));
            return new CheckInRun(actual.RunId.ToString("D"), actual.Trigger == "manual" ? "manual" : "scheduled", status,
                actual.AcceptedAtUtc, actual.CompletedAtUtc, [], actual.AttemptId.ToString("D"), actual.TaskRevision);
        }).ToArray();
    }
    private static string Status(WorkRunFact run) => run.Completion != "returned" ? "unknown" : run.BusinessOutcome switch {
        "succeeded" => "success", "partial" => "partial", "failed" => "failed", "cancelled" => "cancelled", _ => "unknown" };
    private static void Validate(WorkRunFact run)
    {
        if (run.OperationId == Guid.Empty || run.RunId == Guid.Empty || run.AttemptId == Guid.Empty || run.TaskRevision is < 1 or > 9007199254740991 ||
            run.Trigger is not ("manual" or "schedule") || run.Completion is not ("accepted" or "running" or "notStarted" or "returned" or "unknown") ||
            run.BusinessOutcome is not (null or "succeeded" or "partial" or "failed" or "cancelled" or "unverified" or "notApplicable") ||
            (run.Completion == "returned") != (run.BusinessOutcome is not null) || run.Completion == "returned" && run.CompletedAtUtc is null ||
            run.CompletedAtUtc < run.AcceptedAtUtc) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
    }
}

internal sealed class SdkCheckInNative(IExtensionDesktop? desktop) : ICheckInNativeLogin
{
    public async ValueTask<CheckInNativeAvailability> ReadAsync(CheckInClient client, CancellationToken cancellationToken)
    {
        client.Require();
        if (desktop is null) return new(false, false);
        var actual = await desktop.ReadClientAsync(cancellationToken); client.Require();
        return new(actual.IsBound, actual.IsBound && actual.CanCapture);
    }
    public async ValueTask RequireAsync(CheckInClient client, CancellationToken cancellationToken)
    {
        client.Require();
        if (desktop is null) throw new CheckInFailure("client_not_supported");
        try { await desktop.RequireClientAsync(cancellationToken); }
        catch (NotSupportedException) { throw new CheckInFailure("client_not_supported"); }
        client.Require();
    }
}

internal static class SdkCheckInPageActions
{
    private const string Dialog = "[role=\"dialog\"]";
    private const string MiAvatar = "a.header__avatar";
    private const string KuroAvatar = ".right-section button.personal-center-btn";
    private const string SklandEntry = ".header-right .header-button";
    private const string SkportAvatar = "header .header-right [class*=\"Header__AvatarWrapper\"]";
    private const string SkportMenu = ".tooltip-modal [class*=\"HAvatar__PopoverWrapper\"] [class*=\"HAvatar__ItemBlock\"]";

    internal static LoginPageActions For(string platform) => platform switch
    {
        "cn" => new([
            Match("#mihoyo-login-platform-iframe, iframe[src*=\"user.miyoushe.com\"], iframe[src*=\"user.mihoyo.com\"], .mhy-login-dialog, " + Dialog, kind: "visible"),
            Match(MiAvatar, "account-link")
        ], [Click(MiAvatar, kind: "visible")]),
        "kuro" => new([Match(Dialog + ", iframe[src*=\"login\"]", kind: "visible"), Match(KuroAvatar, "other-text")], [Click(KuroAvatar, kind: "visible")]),
        "skland" => new([
            Match("iframe[src*=\"hypergryph.com\"], " + Dialog + ", .hg-sdk-base-vars", kind: "visible"),
            Match(SklandEntry, "other-text"),
            Match(".header-right:not(:has(.header-button)) [class*=\"Avatar\"]", kind: "visible")
        ], [Click(SklandEntry, "login-text")]),
        "skport" => new([
            Match("iframe[src*=\"gryphline.com\"], " + Dialog, kind: "visible"),
            Match(".hg-sdk-base-vars", "absolute"),
            Match(SkportAvatar + ":has(img[src]:not([src=\"\"]))", kind: "visible"),
            new(SkportMenu, "label", ["logout", "log out", "sign out", "退出登录", "退出登錄", "退出", "登出", "注销", "註銷", "ログアウト", "로그아웃"])
        ], [
            new(new(SkportMenu, "label", ["login", "log in", "sign in", "登录", "登錄", "登入", "ログイン", "로그인"]), true, SkportAvatar, ""),
            new(Match(SkportAvatar, kind: "visible"), false, "", SkportMenu)
        ]),
        "os" => new([], []),
        _ => throw new CheckInFailure("credential_capture_policy_invalid")
    };

    private static LoginPageClick Click(string selector, string kind) => new(Match(selector, kind), false, "", "");
    private static LoginPageMatch Match(string selector, string kind) => new(selector, kind, []);
}
