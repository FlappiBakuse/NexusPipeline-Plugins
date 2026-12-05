using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;

internal static class FrontendCases
{
    internal static void Run(Action<string, Action> run, string viewModel)
    {
        void Assert(bool condition) { if (!condition) throw new InvalidOperationException("assertion_failed"); }
        void Reject(Action action, string code)
        { try { action(); } catch (CheckInFailure error) when (error.Code == code) { return; } throw new InvalidOperationException("expected_" + code); }
        run("host-client-lifetime-and-scope-retirement-bind-private-memory", () =>
        {
            using var scope = new CancellationTokenSource(); using var host = new CancellationTokenSource(); using var other = new CancellationTokenSource();
            using var clients = new CheckInClients(scope.Token); var id = Guid.NewGuid(); var client = clients.Get(id, host.Token);
            Assert(client.ActivationScopeId != Guid.Empty && client.ClientId == id && clients.Get(id, host.Token).Lifetime == client.Lifetime);
            Reject(() => clients.Get(null, host.Token), "client_session_required"); Reject(() => clients.Get(id, default), "client_session_required");
            Reject(() => clients.Get(id, other.Token), "client_session_required"); scope.Cancel(); Assert(client.Lifetime.IsCancellationRequested);
        });
        run("frontend-read-state-projections-do-not-expose-protocol-or-secret-fields", () =>
        {
            using var fixture = new FrontendFixture();
            var initial = (CheckInState)fixture.Invoke("read-state", "{}");
            var task = FrontendFixture.Task("one"); fixture.Persistence.Store = new() { Tasks = [task] }; fixture.Runtime.Running = true;
            var state = (CheckInState)fixture.Invoke("read-state", "{}"); var bytes = CheckInJson.Bytes(state); var json = Encoding.UTF8.GetString(bytes);
            Assert(state.Tasks.Single().IsRunning && state.Platforms.Sum(platform => platform.Games.Length) == 14 && state.ConfigurationRevision == 0);
            Assert(!json.Contains("protocol", StringComparison.OrdinalIgnoreCase) && !json.Contains(task.Protocol.CnDeviceId.ToString("D"), StringComparison.Ordinal));
            Assert(state.NotificationTasks.Single().Id == "target-one" && !state.Platforms.Any(platform => platform.BrowserLogin.Ready));
            File.WriteAllBytes(viewModel, CheckInJson.Bytes(initial));
        });
        run("frontend-new-editor-save-reorder-delete-use-real-application-cas", () =>
        {
            using var fixture = new FrontendFixture(); var opened = (CheckInEditorState)fixture.Invoke("open-editor", "{\"taskId\":null,\"expectedRevision\":0}");
            var payload = CheckInJson.Bytes(new { draft = new { id = (string?)null, name = "new", remark = "", enabled = true,
                games = new { kuro = new[] { "ww" } }, schedules = Array.Empty<object>(), notification = new { enabled = false, notificationTaskIds = Array.Empty<string>() } },
                editorSessionId = opened.EditorSessionId, secrets = new { kuro = new { action = "set", fieldGeneration = 0, value = "synthetic-token" } } });
            var operationId = Guid.NewGuid();
            var saved = (CheckInState)fixture.Frontend.InvokeAsync("save-task", operationId, fixture.Client, payload, default).Result;
            Assert(saved.Tasks.Single().Name == "new" && saved.ConfigurationRevision == 1 && fixture.Persistence.Mutations.Count(change => change.Action == "set") == 1);
            var observed = JsonSerializer.SerializeToElement(fixture.Invoke("read-publication", JsonSerializer.Serialize(new { publicationOperationId = operationId })));
            Assert(observed.GetProperty("operationId").GetGuid() == operationId && observed.GetProperty("committed").GetBoolean() &&
                observed.GetProperty("revision").GetInt64() == 1 && fixture.Persistence.Writes == 1);
            var id = saved.Tasks.Single().Id;
            var reordered = (CheckInState)fixture.Invoke("reorder-tasks", JsonSerializer.Serialize(new { taskIds = new[] { id }, expectedRevision = 1 }));
            Assert(reordered.ConfigurationRevision == 2 && fixture.Persistence.Mutations.Length == 0);
            var deleted = (CheckInState)fixture.Invoke("delete-task", JsonSerializer.Serialize(new { taskId = id, expectedRevision = 2 }));
            Assert(deleted.Tasks.Length == 0 && fixture.Persistence.Mutations.All(change => change.Action == "clear"));
            _ = fixture.Invoke("close-editor", JsonSerializer.Serialize(new { editorSessionId = opened.EditorSessionId }));
        });
        run("frontend-editor-reads-only-editable-task-and-rechecks-the-document-after-credentials", () =>
        {
            using var fixture = new FrontendFixture();
            var tasks = Enumerable.Range(0, 128).Select(index => FrontendFixture.Task($"task {index}")).ToArray();
            var target = tasks[^1];
            fixture.Persistence.Store = new() { Tasks = tasks };
            var input = JsonSerializer.Serialize(new { taskId = target.Id, expectedRevision = 0 });
            var editor = (CheckInEditorState)fixture.Invoke("open-editor", input);
            Assert(editor.Task?.Id == target.Id && editor.Task.Name == target.Name && editor.Task.Games["kuro"].Single() == "ww");
            Assert(fixture.Runtime.Reads == 0 && fixture.Persistence.SecretReads == CheckInCatalog.Platforms.Length);
            var newTask = (CheckInEditorState)fixture.Invoke("open-editor", "{\"taskId\":null,\"expectedRevision\":0}");
            Assert(newTask.Task is null && fixture.Runtime.Reads == 0 && fixture.Persistence.SecretReads == CheckInCatalog.Platforms.Length);
            fixture.Persistence.ReadCredential = () => fixture.Persistence.Revision = 1;
            Reject(() => fixture.Invoke("open-editor", input), "checkin_configuration_conflict");
            Assert(fixture.Runtime.Reads == 0 && fixture.Persistence.Writes == 0);
        });
        run("frontend-private-editor-isolation-and-untrusted-task-membership", () =>
        {
            using var fixture = new FrontendFixture(); var opened = (CheckInEditorState)fixture.Invoke("open-editor", "{\"taskId\":null,\"expectedRevision\":0}");
            Reject(() => fixture.Frontend.InvokeAsync("read-editor", null, fixture.Client with { ClientId = Guid.NewGuid() },
                CheckInJson.Bytes(new { editorSessionId = opened.EditorSessionId }), default).AsTask().GetAwaiter().GetResult(), "credential_editor_owner_mismatch");
            Reject(() => fixture.Invoke("run-task", JsonSerializer.Serialize(new { taskId = Guid.NewGuid() })), "checkin_task_not_found");
            Assert(fixture.Runtime.Runs == 0 && fixture.Persistence.SecretReads == 0);
        });
        run("frontend-secret-action-parser-rejects-aliases-extra-fields-and-noninteger-generations", () =>
        {
            foreach (var body in new[] { "{\"kuro\":{\"Action\":\"set\",\"fieldGeneration\":0,\"value\":\"synthetic\"}}",
                "{\"kuro\":{\"action\":\"set\",\"fieldGeneration\":0.5,\"value\":\"synthetic\"}}",
                "{\"kuro\":{\"action\":\"keep\",\"fieldGeneration\":0,\"password\":\"synthetic\"}}" })
            {
                using var json = CheckInJson.Parse(Encoding.UTF8.GetBytes(body), limit: 262144);
                try { CheckInFrontendInputs.ParseCredentialEditActions(json.RootElement); throw new InvalidOperationException("rejection_expected"); } catch (CheckInFailure) { }
            }
        });
        run("editor-save-blocks-pending-login-without-closing-draft", () =>
        {
            using var fixture = new FrontendFixture(); var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            var binding = editor.Prepare(fixture.Client, "kuro", 0);
            Reject(() => editor.Reserve(fixture.Client, null, new Dictionary<string, CredentialAction>(), new Dictionary<string, SavedCredentialField>()), "credential_login_busy");
            editor.CancelBoundLogin(fixture.Client, binding);
            using var reservation = editor.Reserve(fixture.Client, null, new Dictionary<string, CredentialAction>(), new Dictionary<string, SavedCredentialField>());
            Assert(reservation.Changes.Length == 6 && fixture.Persistence.Writes == 0);
        });
        run("browser-capture-current-account-verification-before-candidate", () =>
        {
            using var fixture = new FrontendFixture(native: true); var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            fixture.Capture.Reply = FrontendFixture.CaptureCn();
            var attemptId = Guid.NewGuid();
            var accepted = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, attemptId, default).Result;
            var field = editor.View(fixture.Client).Fields["cn"];
            Assert(field.MaskedAccount == "cn · 12**56" && field.CandidateId == accepted.CandidateId && fixture.Persistence.Writes == 0);
            fixture.Browser.CancelAsync(fixture.Client, editor.Id, "cn", attemptId, default).GetAwaiter().GetResult();
            Assert(editor.View(fixture.Client).Fields["cn"].CandidateId is null && fixture.Capture.Cancels == 1);
        });
        run("discard-editor-logins-clears-previous-candidate-and-preserves-original-cas", () =>
        {
            using var fixture = new FrontendFixture(native: true); var task = Guid.NewGuid();
            var saved = new Dictionary<string, SavedCredentialField> { ["cn"] = new(4, true, "manual", "cn · 12**56", Error: null) };
            var editor = fixture.Editors.Add(fixture.Client, task, 9, saved);
            fixture.Capture.Reply = FrontendFixture.CaptureCn();
            var first = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, Guid.NewGuid(), default).Result;
            _ = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", first.FieldGeneration, Guid.NewGuid(), default).Result;
            var payload = CheckInJson.Bytes(new { editorSessionId = editor.Id });
            Reject(() => fixture.Frontend.InvokeAsync("discard-editor-logins", Guid.NewGuid(), fixture.Client with { ClientId = Guid.NewGuid() },
                payload, default).AsTask().GetAwaiter().GetResult(), "credential_editor_owner_mismatch");
            var restored = (CredentialEditorView)fixture.Frontend.InvokeAsync("discard-editor-logins", Guid.NewGuid(), fixture.Client, payload, default).Result;
            var field = restored.Fields["cn"];
            Assert(restored.EditorSessionId == editor.Id && editor.DocumentRevision == 9 && field.Configured &&
                field.Source == "manual" && field.CandidateId is null && fixture.Persistence.Writes == 0);
            var clear = new Dictionary<string, CredentialAction> { ["cn"] = new("clear", field.FieldGeneration, null, null) };
            saved["cn"] = new(5, true, "manual", "cn · 12**56", Error: null);
            Reject(() => editor.Reserve(fixture.Client, task, clear, saved), "credential_saved_conflict");
        });
        run("browser-late-capture-after-cancel-cannot-replace-new-flow", () =>
        {
            using var fixture = new FrontendFixture(native: true); var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            fixture.Capture.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var attemptId = Guid.NewGuid();
            var late = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, attemptId, default).AsTask();
            fixture.Browser.CancelAsync(fixture.Client, editor.Id, "cn", attemptId, default).GetAwaiter().GetResult();
            var pending = fixture.Capture.Pending; fixture.Capture.Pending = null; fixture.Capture.Reply = FrontendFixture.CaptureCn();
            var current = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", editor.View(fixture.Client).Fields["cn"].FieldGeneration, Guid.NewGuid(), default).Result;
            pending.SetResult(FrontendFixture.CaptureCn());
            try { late.GetAwaiter().GetResult(); throw new InvalidOperationException("late_capture_accepted"); } catch (OperationCanceledException) { }
            var field = editor.View(fixture.Client).Fields["cn"];
            Assert(field.CandidateId == current.CandidateId && field.FieldGeneration == current.FieldGeneration && fixture.Persistence.Writes == 0);
        });
        run("browser-native-dismissal-returns-restored-editor-and-can-be-reopened", () =>
        {
            using var fixture = new FrontendFixture(native: true);
            var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            fixture.Capture.Reply = FrontendFixture.CaptureCn();
            var accepted = fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, Guid.NewGuid(), default).Result;
            fixture.Capture.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var payload = CheckInJson.Bytes(new { editorSessionId = editor.Id, platformId = "cn", fieldGeneration = accepted.FieldGeneration });
            var pending = fixture.Frontend.InvokeAsync("begin-browser-login", Guid.NewGuid(), fixture.Client, payload, default).AsTask();
            fixture.Capture.Pending.SetException(new CheckInFailure("credential_login_canceled"));
            using var reply = CheckInJson.Parse(CheckInJson.Bytes(pending.GetAwaiter().GetResult()), limit: 262144);
            var result = reply.RootElement;
            var field = result.GetProperty("editor").GetProperty("fields").GetProperty("cn");
            Assert(result.GetProperty("canceled").GetBoolean() && field.GetProperty("candidateId").GetString() == accepted.CandidateId);
            var current = field.GetProperty("fieldGeneration").GetInt64();
            Assert(current > accepted.FieldGeneration && fixture.Persistence.Writes == 0);
            fixture.Capture.Pending = null;
            Assert(fixture.Browser.BeginAsync(fixture.Client, editor.Id, "cn", current, Guid.NewGuid(), default).Result.FieldGeneration > current);
        });
        run("late-browser-cancel-only-targets-the-original-login-attempt", () =>
        {
            using var fixture = new FrontendFixture(native: true);
            var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
            byte[] Begin(long generation) => CheckInJson.Bytes(new { editorSessionId = editor.Id, platformId = "cn", fieldGeneration = generation });
            void Cancel(Guid attemptId) => fixture.Frontend.InvokeAsync("cancel-browser-login", Guid.NewGuid(), fixture.Client,
                CheckInJson.Bytes(new { editorSessionId = editor.Id, platformId = "cn", loginAttemptId = attemptId }), default).GetAwaiter().GetResult();
            fixture.Capture.Reply = FrontendFixture.CaptureCn();
            var first = (CheckInLoginCandidate)fixture.Frontend.InvokeAsync("begin-browser-login", firstId, fixture.Client, Begin(0), default).Result;
            fixture.Capture.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = fixture.Frontend.InvokeAsync("begin-browser-login", secondId, fixture.Client, Begin(first.FieldGeneration), default).AsTask();
            Cancel(firstId);
            fixture.Capture.Pending.SetResult(FrontendFixture.CaptureCn());
            var second = (CheckInLoginCandidate)pending.GetAwaiter().GetResult();
            Assert(fixture.Capture.Cancels == 0 && editor.View(fixture.Client).Fields["cn"].CandidateId == second.CandidateId);
            Cancel(secondId);
            Assert(fixture.Capture.Cancels == 1 && editor.View(fixture.Client).Fields["cn"].CandidateId == first.CandidateId);
        });
        run("reveal-candidate-requires-same-client-confirmation-and-no-document-write", () =>
        {
            using var fixture = new FrontendFixture(); var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            var binding = editor.Prepare(fixture.Client, "kuro", 0); editor.Accept(fixture.Client, binding, new("synthetic-sensitive-canary", "browser", "kuro · 12**56", web: null));
            var payload = JsonSerializer.Serialize(new { platformId = "kuro", editorSessionId = editor.Id });
            Reject(() => fixture.Invoke("reveal-credential", payload), "reveal_confirmation_required");
            string EditorInput(string id) => JsonSerializer.Serialize(new { editorSessionId = id });
            bool Confirmed(string id) {
                using var status = CheckInJson.Parse(CheckInJson.Bytes(fixture.Invoke("read-reveal-grant", EditorInput(id))), limit: 262144);
                return status.RootElement.GetProperty("confirmed").GetBoolean();
            }
            Assert(!Confirmed(editor.Id));
            fixture.Invoke("confirm-reveal", EditorInput(editor.Id));
            var reopened = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            Assert(Confirmed(editor.Id) && Confirmed(reopened.Id) && fixture.Persistence.SecretReads == 0);
            var revealed = (CheckInRevealed)fixture.Invoke("reveal-credential", payload);
            Assert(revealed.Value == "synthetic-sensitive-canary" && revealed.RemainingSeconds == 86400 && fixture.Persistence.Writes == 0);
        });
    }
}
