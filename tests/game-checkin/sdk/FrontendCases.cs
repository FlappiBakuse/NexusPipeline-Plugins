using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;
using NexusPipeline.Extensibility.Frontend;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Secrets;

internal static class FrontendCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        await run("read-state-keeps-a-stable-version-until-visible-facts-change", async () => {
            using var fixture = new Fixture();
            async Task<long> ReadVersion() {
                using var json = JsonDocument.Parse((await fixture.Host.InvokeAsync(fixture.Call("read-state"), default)).Content);
                Assert(json.RootElement.GetProperty("ok").GetBoolean());
                return json.RootElement.GetProperty("value").GetProperty("revision").GetInt64();
            }
            var first = await ReadVersion(); Assert(first == await ReadVersion());
            fixture.EnableBrowser(); var changed = await ReadVersion();
            Assert(changed > first && changed == await ReadVersion());
        });
        await run("actual-sdk-frontend-waits-for-readiness-before-document-read", async () => {
            using var fixture = new Fixture(false); var pending = fixture.Host.InvokeAsync(fixture.Call("read-state"), default).AsTask();
            Assert(!pending.IsCompleted && fixture.Ports.DocumentReads == 0); fixture.Ready.SetResult();
            using var json = JsonDocument.Parse((await pending).Content); var state = json.RootElement.GetProperty("value");
            Assert(json.RootElement.GetProperty("ok").GetBoolean() && state.GetProperty("platforms").EnumerateArray().Sum(platform => platform.GetProperty("games").GetArrayLength()) == 14);
        });
        await run("actual-sdk-frontend-declares-privacy-desktop-and-write-access-distinctly", () => {
            using var fixture = new Fixture(); var operations = fixture.Host.Operations;
            Assert(operations.Select(operation => operation.Name).Distinct().Count() == operations.Count);
            foreach (var name in new[] { "read-reveal-grant", "confirm-reveal", "reveal-credential" }) Assert(operations.Single(operation => operation.Name == name).Access == FrontendAccess.RevealSecret);
            foreach (var name in new[] { "begin-browser-login", "prepare-tajiduo", "send-tajiduo-code", "login-tajiduo" }) Assert(operations.Single(operation => operation.Name == name).Access == FrontendAccess.Desktop);
            foreach (var name in new[] { "cancel-browser-login", "discard-editor-logins" }) Assert(operations.Single(operation => operation.Name == name).Access == FrontendAccess.Write);
            return Task.CompletedTask;
        });
        await run("actual-sdk-frontend-rejects-missing-client-and-operation-id-without-private-read", async () => {
            using var fixture = new Fixture();
            foreach (var (call, code) in new[] { (fixture.Call("read-state") with { ClientId = null }, "client_session_required"),
                (fixture.Call("reveal-credential") with { OperationId = null }, "checkin_operation_invalid"),
                (fixture.Call("read-state") with { OperationId = Guid.NewGuid() }, "checkin_operation_invalid") })
            {
                using var json = JsonDocument.Parse((await fixture.Host.InvokeAsync(call, default)).Content);
                Assert(!json.RootElement.GetProperty("ok").GetBoolean() && json.RootElement.GetProperty("error").GetProperty("code").GetString() == code);
            }
            Assert(fixture.Ports.DocumentReads == 0);
        });
        await run("actual-sdk-frontend-same-subject-different-host-client-cannot-read-editor", async () => {
            using var fixture = new Fixture();
            using var opened = JsonDocument.Parse((await fixture.Host.InvokeAsync(fixture.Call("open-editor", "{\"taskId\":null,\"expectedRevision\":0}"), default)).Content);
            var id = opened.RootElement.GetProperty("value").GetProperty("editorSessionId").GetString();
            var call = fixture.Call("read-editor", JsonSerializer.Serialize(new { editorSessionId = id })) with { ClientId = Guid.NewGuid() };
            using var denied = JsonDocument.Parse((await fixture.Host.InvokeAsync(call, default)).Content);
            Assert(denied.RootElement.GetProperty("error").GetProperty("code").GetString() == "credential_editor_owner_mismatch");
        });
        await run("actual-sdk-frontend-retired-client-cannot-produce-private-state", async () => {
            using var fixture = new Fixture(); var call = fixture.Call("read-state"); fixture.Client.Cancel();
            try { await fixture.Host.InvokeAsync(call, default); } catch (OperationCanceledException) { Assert(fixture.Ports.DocumentReads == 0); return; }
            throw new InvalidOperationException("retired_client_accepted");
        });
        await run("actual-sdk-frontend-initialization-failure-does-not-become-empty-state", async () => {
            using var fixture = new Fixture(false); fixture.Ready.SetException(new IOException("synthetic_unknown_document"));
            try { await fixture.Host.InvokeAsync(fixture.Call("read-state"), default); } catch (IOException) { Assert(fixture.Ports.DocumentReads == 0); return; }
            throw new InvalidOperationException("initialization_failure_hidden");
        });
        await run("actual-sdk-read-state-distinguishes-native-taji-from-browser-capture-without-require", async () => {
            using var fixture = new Fixture();
            using var json = JsonDocument.Parse((await fixture.Host.InvokeAsync(fixture.Call("read-state"), default)).Content);
            var platforms = json.RootElement.GetProperty("value").GetProperty("platforms").EnumerateArray().ToArray();
            Assert(platforms.Single(platform => platform.GetProperty("id").GetString() == "tajiduo").GetProperty("browserLogin").GetProperty("ready").GetBoolean());
            Assert(platforms.Where(platform => platform.GetProperty("id").GetString() != "tajiduo").All(platform => !platform.GetProperty("browserLogin").GetProperty("ready").GetBoolean()));
        });
    }
    private sealed class Fixture : IDisposable
    {
        internal readonly PersistencePorts Ports = new();
        internal readonly CancellationTokenSource Scope = new(), Client = new();
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly SdkCheckInFrontend Host;
        private readonly CheckInClients clients;
        private readonly CheckInEditors editors = new();
        private readonly CredentialRevealGrants grants = new(TimeProvider.System);
        private readonly CheckInBrowserLogins browser;
        private readonly TajiduoLogins tajiduo;
        private readonly Guid clientId = Guid.NewGuid();
        private readonly Native native = new();
        internal void EnableBrowser() => native.Ready = true;
        internal Fixture(bool ready = true)
        {
            if (ready) Ready.SetResult(); clients = new(Scope.Token); var persistence = new SdkCheckInPersistence(Ports, Ports, Ports); var runtime = new Runtime();
            browser = new(editors, native, new Capture(), (_, _, _) => throw new InvalidOperationException("unexpected_verification"));
            tajiduo = new(editors, new(null!, TimeProvider.System), native, TimeProvider.System);
            var application = new CheckInFrontend(new(persistence, editors, runtime), new(persistence, runtime, native), editors, new(persistence, editors, grants), browser, tajiduo);
            Host = new(application, clients, Ready.Task);
        }
        internal FrontendCall Call(string operation, string input = "{}") => new(operation, operation is "read-state" or "read-editor" or "read-publication" ? null : Guid.NewGuid(),
            "same-subject", true, Encoding.UTF8.GetBytes(input)) { ClientId = clientId, ClientLifetime = Client.Token };
        public void Dispose() { Scope.Cancel(); clients.Dispose(); browser.Dispose(); tajiduo.Dispose(); editors.Dispose(); grants.Dispose(); Ports.Dispose(); Client.Dispose(); Scope.Dispose(); }
    }
    private sealed class Native : ICheckInNativeLogin
    {
        internal bool Ready;
        public ValueTask<CheckInNativeAvailability> ReadAsync(CheckInClient client, CancellationToken cancellationToken) => ValueTask.FromResult(new CheckInNativeAvailability(true, Ready));
        public ValueTask RequireAsync(CheckInClient client, CancellationToken cancellationToken) => throw new InvalidOperationException("read_state_requested_desktop_effect_authority");
    }
    private sealed class Capture : ICheckInBrowserCapture
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public ValueTask<BrowserCredentialCapture> CaptureAsync(CheckInClient client, CheckInLoginPolicy policy, Guid nonce, Func<BrowserCredentialCapture, CancellationToken, ValueTask<bool>> validate, CancellationToken cancellationToken) => throw new InvalidOperationException("unexpected_capture");
        public ValueTask CancelAsync(CheckInClient client, Guid nonce, CancellationToken cancellationToken) => throw new InvalidOperationException("unexpected_cancel");
    }
    private sealed class Runtime : ICheckInRuntime
    {
        public ValueTask<CheckInRuntimeSnapshot> ReadAsync(CheckInTaskStore store, CancellationToken cancellationToken) => ValueTask.FromResult(new CheckInRuntimeSnapshot("UTC", [], []));
        public ValueTask RunNowAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken) => throw new InvalidOperationException("unexpected_run");
        public ValueTask<IAsyncDisposable> HoldAsync(Guid taskId, long expectedTaskRevision, CancellationToken cancellationToken) => throw new InvalidOperationException("unexpected_hold");
    }
}

internal static class ProjectionCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        await run("actual-manual-handler-projection-is-v1-and-needs-no-host-port", () =>
        {
            IManualWorkHandler handler = new CheckInWorkHandler(null!, null!, null!, null!, null!);
            using var material = new CredentialMaterial("synthetic-Token", "manual", maskedAccount: null, web: null); var bytes = material.Encode(); var characters = Encoding.UTF8.GetChars(bytes);
            try
            {
                using var actual = new SecretDraft(characters); using var projected = handler.ProjectIdentity("kuro", actual);
                Assert(handler.IdentityVersion == "v1" && projected.ToString() == "[secret draft]");
                projected.Use(value => Assert(value.StartsWith("nexus.game-checkin.identity/1\nkuro\nraw\n")));
                actual.Use(value => Assert(value.SequenceEqual(characters)));
                try { JsonSerializer.Serialize(projected); throw new InvalidOperationException("identity_serialized"); } catch (NotSupportedException) { }
                projected.Dispose(); try { projected.Use(_ => { }); throw new InvalidOperationException("identity_not_cleared"); } catch (ObjectDisposedException) { }
            }
            finally { Array.Clear(bytes); Array.Clear(characters); }
            return Task.CompletedTask;
        });
        await run("actual-handler-long-cookie-projection-remains-bounded-without-json-escape-expansion", () =>
        {
            IManualWorkHandler handler = new CheckInWorkHandler(null!, null!, null!, null!, null!);
            using var material = new CredentialMaterial("cookie_token_v2=" + new string('+', 10000) + "; account_id_v2=123456", "manual", maskedAccount: null, web: null);
            var bytes = material.Encode(); var text = Encoding.UTF8.GetChars(bytes);
            try { using var actual = new SecretDraft(text); using var projected = handler.ProjectIdentity("cn", actual); projected.Use(value => Assert(value.Length < 17000)); }
            finally { Array.Clear(bytes); Array.Clear(text); }
            return Task.CompletedTask;
        });
    }
}
