using NexusPipeline.Extensibility.Frontend;
using NexusPipeline.Extensibility.Lifecycle;
using NexusPipeline.Extensibility.Scheduling;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class CheckInServices : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime;
    private readonly CheckInClients clients;
    private readonly CheckInEditors editors;
    private readonly CredentialRevealGrants grants;
    private readonly CheckInBrowserLogins browser;
    private readonly ICheckInBrowserCapture capture;
    private readonly TajiduoLogins tajiduo;
    private readonly SklandDeviceProvider devices;
    private readonly Task initialized;
    private int disposed;
    internal SdkCheckInFrontend Frontend { get; }
    internal CheckInWorkHandler Work { get; }

    internal CheckInServices(ExtensionActivationContext context, ICheckInNativeLogin native, ICheckInBrowserCapture capture,
        CancellationToken scopeCancellation)
    {
        ArgumentNullException.ThrowIfNull(native); ArgumentNullException.ThrowIfNull(capture);
        this.capture = capture;
        var documents = context.Documents ?? throw new CheckInFailure("checkin_documents_required");
        var atomic = context.SecretDocuments ?? throw new CheckInFailure("checkin_atomic_required");
        var http = context.Http ?? throw new CheckInFailure("checkin_http_required");
        var work = context.WorkTasks ?? throw new CheckInFailure("checkin_work_required");
        var effects = context.WorkEffects ?? throw new CheckInFailure("checkin_effects_required");
        var targetPort = context.NotificationTargets ?? throw new CheckInFailure("checkin_targets_required");
        var activation = context.Activation ?? throw new CheckInFailure("checkin_activation_required");
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(scopeCancellation);
        var clock = TimeProvider.System; clients = new(lifetime.Token); editors = new(); grants = new(clock);
        var persistence = new SdkCheckInPersistence(documents, context.Secrets, atomic); var network = new SdkCheckInNetwork(http);
        devices = new(network, clock); var verifier = new CheckInIdentity(network, devices, clock);
        browser = new(editors, native, capture, verifier.VerifyAsync); tajiduo = new(editors, new(network, clock), native, clock);
        var control = new SdkCheckInWork(work); var targets = new SdkCheckInNotifications(targetPort);
        var execution = new SdkCheckInExecution(work, effects);
        var protocols = new CheckInProtocols(network, execution, devices, clock); var runner = new CheckInRunner(persistence, protocols, execution, clock);
        Work = new(persistence, runner, control, targets, new(context.Notifications, targets));
        var runtime = new SdkCheckInRuntime(work, persistence, control, targets, Work);
        var simulation = new SdkCheckInSimulation(documents, persistence, work);
        var application = new CheckInFrontend(new(persistence, editors, runtime), new(persistence, runtime, native, simulation.RunAsync), editors,
            new(persistence, editors, grants), browser, tajiduo);
        var initializationCancellation = lifetime.Token;
        async Task InitializeAsync()
        {
            await activation.WaitReadyAsync(initializationCancellation);
            _ = await persistence.ReadTasksAsync(initializationCancellation);
        }
        // Initialization outlives activation's call frame and must use the extension's own consumption context.
        if (ExecutionContext.IsFlowSuppressed()) initialized = Task.Run(InitializeAsync);
        else { using (ExecutionContext.SuppressFlow()) initialized = Task.Run(InitializeAsync); }
        Frontend = new(application, clients, initialized);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        CheckInCancellation.Stop(lifetime);
        clients.Dispose(); browser.Dispose(); tajiduo.Dispose();
        await capture.DisposeAsync(); editors.Dispose(); grants.Dispose();
        try { await initialized; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        await devices.DisposeAsync();
    }
}

public sealed class CheckInExtension(ExtensionActivationContext context) : IExtension, IExtensionFrontend
{
    private CheckInServices? services;
    public IReadOnlyList<FrontendOperation> Operations => SdkCheckInFrontend.Declarations;
    public async ValueTask ActivateAsync(IExtensionScope scope, CancellationToken cancellationToken)
    {
        if (services is not null) throw new CheckInFailure("checkin_already_activated");
        var current = new CheckInServices(context, new SdkCheckInNative(context.Desktop), new SdkCheckInBrowser(context.Desktop), scope.Cancellation);
        await scope.OwnAsync(current);
        cancellationToken.ThrowIfCancellationRequested(); scope.Cancellation.ThrowIfCancellationRequested();
        await context.Schedules.RegisterAsync(SdkCheckInWork.ProviderId, current.Work, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested(); scope.Cancellation.ThrowIfCancellationRequested();
        services = current;
    }
    public ValueTask<FrontendResult> InvokeAsync(FrontendCall call, CancellationToken cancellationToken) =>
        services is { } current ? current.Frontend.InvokeAsync(call, cancellationToken) :
        ValueTask.FromException<FrontendResult>(new CheckInFailure("checkin_not_activated"));
}

internal sealed class SdkCheckInRuntime(IWorkTasks tasks, ICheckInPersistence persistence,
    SdkCheckInWork control, SdkCheckInNotifications notifications, CheckInWorkHandler handler) : ICheckInRuntime
{
    public async ValueTask<CheckInRuntimeSnapshot> ReadAsync(CheckInTaskStore store, CancellationToken cancellationToken)
    {
        var facts = new List<CheckInTaskFact>(); string? zone = null;
        foreach (var batch in store.Tasks.Chunk(128))
        {
            var ids = batch.Select(task => task.Id).ToArray();
            var snapshot = await handler.ReadBatchAsync(tasks, ids, cancellationToken);
            var byId = new Dictionary<Guid, WorkTaskInfo>(snapshot.Tasks.Count);
            foreach (var task in snapshot.Tasks)
                if (!byId.TryAdd(task.TaskId, task)) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
            if (byId.Count != ids.Length) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
            if (zone is not null && zone != snapshot.Clock.TimeZoneId) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
            zone = snapshot.Clock.TimeZoneId;
            foreach (var saved in batch)
            {
                if (!byId.TryGetValue(saved.Id, out var actual)) throw new CheckInFailure("checkin_runtime_snapshot_invalid");
                if (actual.Revision != saved.Revision) throw new CheckInFailure("checkin_configuration_conflict");
                var cache = await persistence.ReadRunAsync(saved.Id, cancellationToken);
                var runs = Project(actual, cache);
                facts.Add(new(saved.Id, actual.IsRunning, actual.NextRunAt, runs.FirstOrDefault(), runs));
            }
        }
        zone ??= await control.ReadTimeZoneAsync(cancellationToken);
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
            var status = Status(actual);
            if (cached is not null && cached.Id == actual.RunId.ToString("D") && cached.AttemptId == actual.AttemptId.ToString("D") && cached.TaskRevision == actual.TaskRevision)
                return CheckInRunFacts.Merge(cached, new(actual.RunId, actual.AttemptId, actual.TaskRevision, status, actual.CompletedAtUtc));
            return new CheckInRun(actual.RunId.ToString("D"), actual.Trigger == "manual" ? "manual" : "scheduled", status,
                actual.AcceptedAtUtc, actual.CompletedAtUtc, [], actual.AttemptId.ToString("D"), actual.TaskRevision);
        }).ToArray();
    }
    private static string Status(WorkRunFact run) => run.Completion != "returned" ? "unknown" : run.BusinessOutcome switch {
        "succeeded" => "success", "partial" => "partial", "failed" => "failed", "cancelled" => "cancelled", _ => "unknown" };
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
