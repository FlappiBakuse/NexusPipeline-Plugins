using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;

internal static class FrontendCases
{
    internal static void Run(Action<string, Action> run, string viewModel)
    {
        void Assert(bool condition) { if (!condition) throw new InvalidOperationException("assertion_failed"); }
        run("frontend-read-state-projections-do-not-expose-protocol-or-secret-fields", () =>
        {
            using var fixture = new FrontendFixture();
            var initial = (CheckInState)fixture.Invoke("read-state", "{}");
            var task = FrontendFixture.Task("one"); fixture.Persistence.Store = new() { Tasks = [task] }; fixture.Runtime.Running = true;
            var state = (CheckInState)fixture.Invoke("read-state", "{}"); var bytes = CheckInJson.Bytes(state); var json = Encoding.UTF8.GetString(bytes);
            Assert(state.Tasks.Single().IsRunning && state.Platforms.Sum(platform => platform.Games.Length) == 14 && state.ConfigurationRevision == 0);
            Assert(!json.Contains("protocol", StringComparison.OrdinalIgnoreCase) && !json.Contains(task.Protocol.CnDeviceId.ToString("D"), StringComparison.Ordinal));
            Assert(state.NotificationTasks.Single().Id == "target-one" && !state.Platforms.Any(platform => platform.BrowserLogin.Ready));
            Assert(((CheckInState)fixture.Invoke("read-state", "{}")).Revision == state.Revision);
            fixture.Runtime.Running = false;
            Assert(((CheckInState)fixture.Invoke("read-state", "{}")).Revision > state.Revision);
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
    }
}
