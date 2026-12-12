using System.Text.Json.Serialization;
using System.Text.Json;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class CheckInFrontend(CheckInTaskEditing editing, CheckInViews views, CheckInEditors editors,
    CheckInCredentials credentials, CheckInBrowserLogins browser, TajiduoLogins tajiduo)
{
    internal async ValueTask<object> InvokeAsync(string operation, Guid? operationId, CheckInClient client, ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        client.Require();
        switch (operation)
        {
            case "read-state": return await views.StateAsync(client, cancellationToken);
            case "read-publication":
                var publication = CheckInJson.Read<CheckInFrontendInputs.Publication>(payload);
                var commit = await editing.ReadPublicationAsync(client, publication.PublicationOperationId, cancellationToken);
                return new { operationId = publication.PublicationOperationId, committed = commit is not null, revision = commit?.Revision };
            case "open-editor":
                var open = CheckInJson.Read<CheckInFrontendInputs.Open>(payload);
                var opened = await editing.OpenAsync(client, open.TaskId, open.ExpectedRevision, cancellationToken);
                var task = opened.Task;
                return new CheckInEditorState(opened.Editor.EditorSessionId, opened.Editor.Revision, opened.Editor.Fields,
                    task is null ? null : new(task.Id, task.Name, task.Remark, task.Enabled, task.Games, task.Schedules, task.Notification));
            case "read-editor":
                var read = CheckInJson.Read<CheckInFrontendInputs.Editor>(payload); return editors.Get(client, read.EditorSessionId).View(client);
            case "discard-editor-logins":
                var discard = CheckInJson.Read<CheckInFrontendInputs.Editor>(payload);
                await browser.CloseEditorAsync(client, discard.EditorSessionId, cancellationToken);
                tajiduo.CloseEditor(client, discard.EditorSessionId);
                return editors.Get(client, discard.EditorSessionId).DiscardLogins(client);
            case "close-editor":
                var close = CheckInJson.Read<CheckInFrontendInputs.Editor>(payload);
                try { _ = editors.Get(client, close.EditorSessionId); }
                catch (CheckInFailure error) when (error.Code == "credential_editor_expired")
                { browser.ForgetEditor(client, close.EditorSessionId); tajiduo.ForgetEditor(client, close.EditorSessionId); return new { }; }
                await browser.CloseEditorAsync(client, close.EditorSessionId, cancellationToken);
                tajiduo.CloseEditor(client, close.EditorSessionId); editors.Close(client, close.EditorSessionId); return new { };
            case "read-reveal-grant":
                var grant = CheckInJson.Read<CheckInFrontendInputs.Editor>(payload); return new { confirmed = credentials.IsConfirmed(client, grant.EditorSessionId) };
            case "confirm-reveal":
                var confirm = CheckInJson.Read<CheckInFrontendInputs.Editor>(payload); credentials.Confirm(client, confirm.EditorSessionId); return new { };
            case "reveal-credential":
                var reveal = CheckInJson.Read<CheckInFrontendInputs.Field>(payload);
                return await credentials.RevealAsync(client, reveal.EditorSessionId, reveal.PlatformId, cancellationToken);
            case "begin-browser-login":
                var login = CheckInJson.Read<CheckInFrontendInputs.Browser>(payload);
                try { return await browser.BeginAsync(client, login.EditorSessionId, login.PlatformId, login.FieldGeneration, RequireOperation(operationId), cancellationToken); }
                catch (CheckInFailure failure) when (failure.Code == "credential_login_canceled")
                { return new { canceled = true, editor = editors.Get(client, login.EditorSessionId).View(client) }; }
            case "cancel-browser-login":
                var cancel = CheckInJson.Read<CheckInFrontendInputs.CancelBrowser>(payload);
                await browser.CancelAsync(client, cancel.EditorSessionId, cancel.PlatformId, RequireOperation(cancel.LoginAttemptId), cancellationToken); return new { };
            case "prepare-tajiduo":
                var prepare = CheckInJson.Read<CheckInFrontendInputs.PrepareTajiduo>(payload);
                return new { operationId = await tajiduo.PrepareAsync(client, prepare.EditorSessionId, prepare.FieldGeneration, cancellationToken) };
            case "send-tajiduo-code":
                var sms = CheckInJson.Read<CheckInFrontendInputs.Sms>(payload);
                await tajiduo.SendCodeAsync(client, sms.LoginOperationId, sms.Phone, cancellationToken); return new { };
            case "login-tajiduo":
                var native = CheckInFrontendInputs.NativeLogin(payload); using (var secret = new CredentialMaterial(native.Value, "manual", maskedAccount: null, web: null))
                    return new { candidateId = await tajiduo.LoginAsync(client, native.LoginOperationId, native.EditorSessionId, native.Mode,
                        native.Phone, secret, cancellationToken), platformId = "tajiduo" };
            case "cancel-tajiduo":
                var nativeCancel = CheckInJson.Read<CheckInFrontendInputs.CancelTajiduo>(payload);
                tajiduo.Cancel(client, nativeCancel.LoginOperationId, nativeCancel.EditorSessionId); return new { };
            case "run-task":
                var run = CheckInJson.Read<CheckInFrontendInputs.Run>(payload);
                await views.RunNowAsync(client, RequireOperation(operationId), run.TaskId, cancellationToken); return await views.StateAsync(client, cancellationToken);
            case "save-task": case "delete-task": case "reorder-tasks":
                return await MutateAsync(operation, RequireOperation(operationId), client, payload, cancellationToken);
            default: throw new CheckInFailure("checkin_operation_unknown");
        }
    }
    private async ValueTask<object> MutateAsync(string operation, Guid operationId, CheckInClient client, ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        switch (operation)
        {
            case "save-task":
                var save = CheckInJson.Read<CheckInFrontendInputs.Save>(payload);
                await editing.SaveAsync(client, operationId, save.EditorSessionId, save.Draft, CheckInFrontendInputs.ParseCredentialEditActions(save.Secrets), cancellationToken);
                browser.ForgetEditor(client, save.EditorSessionId); tajiduo.ForgetEditor(client, save.EditorSessionId); break;
            case "delete-task":
                var delete = CheckInJson.Read<CheckInFrontendInputs.Delete>(payload);
                await editing.DeleteAsync(client, operationId, delete.TaskId, delete.ExpectedRevision, cancellationToken); break;
            case "reorder-tasks":
                var reorder = CheckInJson.Read<CheckInFrontendInputs.Reorder>(payload);
                await editing.ReorderAsync(client, operationId, reorder.TaskIds, reorder.ExpectedRevision, cancellationToken); break;
            default: throw new CheckInFailure("checkin_operation_unknown");
        }
        try { return await views.StateAsync(client, cancellationToken); }
        catch (Exception error) when (error is not OutOfMemoryException) { throw new CheckInFailure("checkin_publication_unknown"); }
    }
    private static Guid RequireOperation(Guid? operationId) => operationId is { } value && value != Guid.Empty ? value :
        throw new CheckInFailure("checkin_operation_invalid");
}

internal static class CheckInFrontendInputs
{
    internal sealed record Editor([property: JsonRequired] string EditorSessionId);
    internal sealed record Open([property: JsonRequired] Guid? TaskId, [property: JsonRequired] long ExpectedRevision);
    internal sealed record Save([property: JsonRequired] CheckInTaskDraft Draft, [property: JsonRequired] string EditorSessionId,
        [property: JsonRequired] JsonElement Secrets);
    internal sealed record Delete([property: JsonRequired] Guid TaskId, [property: JsonRequired] long ExpectedRevision);
    internal sealed record Reorder([property: JsonRequired] Guid[] TaskIds, [property: JsonRequired] long ExpectedRevision);
    internal sealed record Run([property: JsonRequired] Guid TaskId);
    internal sealed record Publication([property: JsonRequired] Guid PublicationOperationId);
    internal sealed record Field([property: JsonRequired] string PlatformId, [property: JsonRequired] string EditorSessionId);
    internal sealed record Browser([property: JsonRequired] string PlatformId, [property: JsonRequired] string EditorSessionId,
        [property: JsonRequired] long FieldGeneration);
    internal sealed record CancelBrowser([property: JsonRequired] string PlatformId, [property: JsonRequired] string EditorSessionId,
        [property: JsonRequired] Guid LoginAttemptId);
    internal sealed record PrepareTajiduo([property: JsonRequired] string EditorSessionId, [property: JsonRequired] long FieldGeneration);
    internal sealed record Sms([property: JsonRequired] Guid LoginOperationId, [property: JsonRequired] string Phone);
    internal sealed record CancelTajiduo([property: JsonRequired] Guid LoginOperationId, [property: JsonRequired] string EditorSessionId);
    internal sealed record LoginTajiduo(Guid LoginOperationId, string EditorSessionId, string Mode, [property: JsonIgnore] string Phone, [property: JsonIgnore] string Value)
    { public override string ToString() => "[native login input]"; }
    internal static Dictionary<string, CredentialAction> ParseCredentialEditActions(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() > 6) throw new CheckInFailure("credential_action_invalid");
        var actions = new Dictionary<string, CredentialAction>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            _ = CheckInCatalog.Platform(property.Name); var action = property.Value;
            if (action.ValueKind != JsonValueKind.Object || action.EnumerateObject().Any(field => field.Name is not ("action" or "fieldGeneration" or "value" or "candidateId")))
                throw new CheckInFailure("credential_action_invalid");
            var intent = CheckInJson.Property(action, "action", JsonValueKind.String).GetString()!;
            if (!CheckInJson.Property(action, "fieldGeneration", JsonValueKind.Number).TryGetInt64(out var generation) || generation is < 0 or > 9007199254740991)
                throw new CheckInFailure("credential_field_stale");
            string? Optional(string name) => !action.TryGetProperty(name, out var field) ? null : field.ValueKind == JsonValueKind.String
                ? field.GetString() : throw new CheckInFailure("credential_action_invalid");
            actions.Add(property.Name, new(intent, generation, Optional("value"), Optional("candidateId")));
        }
        return actions;
    }
    internal static LoginTajiduo NativeLogin(ReadOnlyMemory<byte> bytes)
    {
        using var json = CheckInJson.Parse(bytes, 32768); var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(property => property.Name is not ("loginOperationId" or "editorSessionId" or "mode" or "phone" or "value")))
            throw new CheckInFailure("tajiduo_login_input_invalid");
        string Text(string name) => CheckInJson.Property(root, name, JsonValueKind.String).GetString()!;
        if (!Guid.TryParse(Text("loginOperationId"), out var id) || id == Guid.Empty) throw new CheckInFailure("tajiduo_login_expired");
        return new(id, Text("editorSessionId"), Text("mode"), Text("phone"), Text("value"));
    }
}

internal sealed record CheckInTaskDraft([property: JsonRequired] Guid? Id, [property: JsonRequired] string Name,
    [property: JsonRequired] string Remark, [property: JsonRequired] bool Enabled, [property: JsonRequired] Dictionary<string, string[]> Games,
    [property: JsonRequired] CheckInSchedule[] Schedules, [property: JsonRequired] CheckInNotification Notification);
internal sealed record CheckInEditorOpened(CredentialEditorView Editor, CheckInTask? Task);

internal sealed class CheckInTaskEditing(ICheckInPersistence persistence, CheckInEditors editors, ICheckInTaskQuiescence quiescence)
{
    internal async ValueTask<CheckInPublication?> ReadPublicationAsync(CheckInClient client, Guid operationId, CancellationToken cancellationToken)
    {
        client.Require(); RequireOperation(operationId);
        return await persistence.ReadPublicationAsync(operationId, cancellationToken);
    }
    internal async ValueTask<CheckInEditorOpened> OpenAsync(CheckInClient client, Guid? taskId, long expectedRevision, CancellationToken cancellationToken)
    {
        client.Require(); var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        RequireRevision(snapshot.Revision, expectedRevision);
        var task = taskId is null ? null : snapshot.Store.Tasks.SingleOrDefault(task => task.Id == taskId) ??
            throw new CheckInFailure("checkin_task_not_found");
        var saved = taskId is null ? new Dictionary<string, SavedCredentialField>() : await ReadFieldsAsync(taskId.Value, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested(); client.Require();
        var editor = editors.Add(client, taskId, snapshot.Revision, saved);
        return new(editor.View(client), task);
    }
    internal async ValueTask<CheckInTaskSnapshot> SaveAsync(CheckInClient client, Guid operationId, string editorId,
        CheckInTaskDraft draft, IReadOnlyDictionary<string, CredentialAction> actions, CancellationToken cancellationToken)
    {
        client.Require(); RequireOperation(operationId);
        var editor = editors.Get(client, editorId);
        if (draft.Id != editor.TaskId) throw new CheckInFailure("credential_task_mismatch");
        var snapshot = await persistence.ReadTasksAsync(cancellationToken); RequireRevision(snapshot.Revision, editor.DocumentRevision);
        var task = new CheckInTask { Id = editor.TargetId, Revision = 1, Name = draft.Name, Remark = draft.Remark,
            Enabled = draft.Enabled, Games = draft.Games, Schedules = draft.Schedules, Notification = draft.Notification, Protocol = editor.NewProtocol };
        var proposed = CheckInEdits.Save(snapshot.Store, task);
        var expectedTaskRevision = snapshot.Store.Tasks.SingleOrDefault(task => task.Id == editor.TargetId)?.Revision ?? 0;
        await using var hold = await quiescence.HoldAsync(editor.TargetId, expectedTaskRevision, cancellationToken);
        using var reservation = editor.Reserve(client, draft.Id, actions);
        var publication = await PublishAsync(operationId, snapshot.Revision, proposed, editor.TargetId, reservation.Changes, cancellationToken);
        reservation.Committed = true; editors.RemoveCommitted(editor.Id);
        return new(publication.Revision, proposed);
    }
    internal async ValueTask<CheckInTaskSnapshot> DeleteAsync(CheckInClient client, Guid operationId, Guid taskId,
        long expectedRevision, CancellationToken cancellationToken)
    {
        client.Require(); RequireOperation(operationId);
        var snapshot = await persistence.ReadTasksAsync(cancellationToken); RequireRevision(snapshot.Revision, expectedRevision);
        var proposed = CheckInEdits.Delete(snapshot.Store, taskId);
        await using var hold = await quiescence.HoldAsync(taskId, snapshot.Store.Tasks.Single(task => task.Id == taskId).Revision, cancellationToken);
        var fields = await ReadFieldsAsync(taskId, cancellationToken);
        var changes = fields.Select(pair => new CredentialMutation(pair.Key, pair.Value.Revision, "clear", null)).ToArray();
        var publication = await PublishAsync(operationId, snapshot.Revision, proposed, taskId, changes, cancellationToken);
        return new(publication.Revision, proposed);
    }
    internal async ValueTask<CheckInTaskSnapshot> ReorderAsync(CheckInClient client, Guid operationId, Guid[] ids,
        long expectedRevision, CancellationToken cancellationToken)
    {
        client.Require(); RequireOperation(operationId);
        var snapshot = await persistence.ReadTasksAsync(cancellationToken); RequireRevision(snapshot.Revision, expectedRevision);
        var proposed = CheckInEdits.Reorder(snapshot.Store, ids);
        var publication = await PublishAsync(operationId, snapshot.Revision, proposed, null, [], cancellationToken);
        return new(publication.Revision, proposed);
    }
    private async ValueTask<CheckInPublication> PublishAsync(Guid operationId, long revision, CheckInTaskStore proposed,
        Guid? taskId, IReadOnlyList<CredentialMutation> changes, CancellationToken cancellationToken)
    {
        var document = CheckInJson.Bytes(proposed);
        try { return await persistence.PublishAsync(operationId, revision, document, taskId, changes, cancellationToken); }
        catch (Exception error) when (error is not (CheckInFailure or OutOfMemoryException))
        {
            try
            {
                if (await persistence.ReadPublicationAsync(operationId, cancellationToken) is { } commit) return commit;
            }
            catch (Exception lookup) when (lookup is not OutOfMemoryException)
            {
                CheckInDiagnostics.Failure(error, "task-publication", operationId, lookup);
                throw new CheckInFailure("checkin_publication_unknown");
            }
            CheckInDiagnostics.Failure(error, "task-publication", operationId, null);
            throw new CheckInFailure("checkin_publication_unknown");
        }
    }
    private async ValueTask<Dictionary<string, SavedCredentialField>> ReadFieldsAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, SavedCredentialField>(StringComparer.Ordinal);
        foreach (var platform in CheckInCatalog.Platforms)
        {
            using var field = await persistence.ReadCredentialAsync(taskId, platform.Id, cancellationToken);
            result.Add(platform.Id, new(field.Revision, field.Configured, field.Material?.Source, field.Material?.MaskedAccount, field.Error));
        }
        return result;
    }
    private static void RequireRevision(long actual, long expected)
    { if (actual != expected) throw new CheckInFailure("checkin_configuration_conflict"); }
    private static void RequireOperation(Guid id)
    { if (id == Guid.Empty) throw new CheckInFailure("checkin_operation_invalid"); }
}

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

internal sealed class CheckInViews(ICheckInPersistence persistence, ICheckInRuntime runtime, ICheckInNativeLogin native,
    Func<Guid, CheckInTask, CancellationToken, ValueTask>? simulateManualRun = null)
{
    private long revision;
    private sealed record Published(long Revision, long Configuration, CheckInNativeAvailability Availability, CheckInRuntimeSnapshot Facts);
    private readonly Dictionary<CheckInClient, Published> states = [];

    // Configuration revision covers the stored task fields. Runtime facts and client capabilities vary independently.
    private static bool SameFacts(CheckInRuntimeSnapshot left, CheckInRuntimeSnapshot right)
    {
        if (left.TimeZoneId != right.TimeZoneId || !left.NotificationTasks.AsSpan().SequenceEqual(right.NotificationTasks) ||
            left.Tasks.Length != right.Tasks.Length) return false;
        for (var i = 0; i < left.Tasks.Length; i++)
        {
            var a = left.Tasks[i]; var b = right.Tasks[i];
            if (a.TaskId != b.TaskId || a.IsRunning != b.IsRunning || a.NextRunAt != b.NextRunAt ||
                a.Runs.Length != b.Runs.Length || !SameRun(a.RecentRun, b.RecentRun)) return false;
            for (var j = 0; j < a.Runs.Length; j++)
                if (!SameRun(a.Runs[j], b.Runs[j])) return false;
        }
        return true;
    }

    private static bool SameRun(CheckInRun? a, CheckInRun? b) => ReferenceEquals(a, b) ||
        a is not null && b is not null && a.Id == b.Id && a.Trigger == b.Trigger && a.Status == b.Status &&
        a.StartedAt.EqualsExact(b.StartedAt) && a.CompletedAt == b.CompletedAt && a.AttemptId == b.AttemptId &&
        a.TaskRevision == b.TaskRevision && a.Results.AsSpan().SequenceEqual(b.Results);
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
        lock (states)
        {
            foreach (var expired in states.Keys.Where(owner => owner.Lifetime.IsCancellationRequested).ToArray()) states.Remove(expired);
            if (states.TryGetValue(client, out var prior) && prior.Configuration == snapshot.Revision &&
                prior.Availability == availability && SameFacts(prior.Facts, facts)) return state with { Revision = prior.Revision };
            if (!states.ContainsKey(client) && states.Count == 16) states.Remove(states.Keys.First());
            var current = checked(++revision); states[client] = new(current, snapshot.Revision, availability, facts);
            return state with { Revision = current };
        }
    }
    internal async ValueTask RunNowAsync(CheckInClient client, Guid operationId, Guid taskId, CancellationToken cancellationToken)
    {
        client.Require(); var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        var task = snapshot.Store.Tasks.SingleOrDefault(task => task.Id == taskId) ?? throw new CheckInFailure("checkin_task_not_found");
        try { await runtime.RunNowAsync(task.Id, task.Revision, cancellationToken); }
        catch (IOException error) when (error.Message == "debug_mock_mode_blocked" && simulateManualRun is not null)
        { await simulateManualRun(operationId, task, cancellationToken); }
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
