using NexusPipeline.Extensions.GameCheckIn;

internal static class CancellationCases
{
    internal static void Run(Action<string, Action> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        run("scope-stop-clears-all-client-drafts-despite-throwing-cancellation-callback", () =>
        {
            using var host = new CancellationTokenSource(); using var scope = new CancellationTokenSource(); using var clients = new CheckInClients(scope.Token);
            var first = clients.Get(Guid.NewGuid(), host.Token); var second = clients.Get(Guid.NewGuid(), host.Token);
            using var editors = new CheckInEditors(); var materials = new List<CredentialMaterial>();
            foreach (var client in new[] { first, second })
            {
                var editor = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
                var material = new CredentialMaterial("synthetic-sensitive-canary", "browser", "kuro · 12**56", web: null); materials.Add(material);
                editor.Accept(client, editor.Prepare(client, "kuro", 0), material);
            }
            using var throwing = first.Lifetime.Register(() => throw new InvalidOperationException("synthetic_callback_failure"));
            clients.Dispose(); Assert(first.Lifetime.IsCancellationRequested && second.Lifetime.IsCancellationRequested);
            foreach (var material in materials)
            { try { material.Use(_ => { }); throw new InvalidOperationException("draft_retained"); } catch (ObjectDisposedException) { } }
        });
        run("login-cancel-clears-pending-binding-despite-throwing-capture-cancellation", () =>
        {
            using var fixture = new FrontendFixture(true); var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            var capture = new ThrowingCapture(); using var browser = new CheckInBrowserLogins(fixture.Editors, new FrontendNativeProof(true), capture,
                (_, material, _) => Task.FromResult(material.Copy()));
            var attemptId = Guid.NewGuid();
            var login = browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, attemptId, default).AsTask();
            browser.CancelAsync(fixture.Client, editor.Id, "cn", attemptId, default).AsTask().GetAwaiter().GetResult();
            try { login.GetAwaiter().GetResult(); throw new InvalidOperationException("cancelled_login_accepted"); } catch (OperationCanceledException) { }
            var view = editor.View(fixture.Client).Fields["cn"]; Assert(view.CandidateId is null && capture.Cancels == 1);
            _ = editor.Prepare(fixture.Client, "cn", view.FieldGeneration);
        });
        run("cancel-before-browser-readiness-does-not-open-a-capture-or-change-generation", () =>
        {
            using var fixture = new FrontendFixture(true); using var owner = new CancellationTokenSource();
            var editor = fixture.Editors.Add(fixture.Client, null, 0, new Dictionary<string, SavedCredentialField>());
            var native = new DelayedNativeProof(); var capture = new UntouchedCapture();
            using var browser = new CheckInBrowserLogins(fixture.Editors, native, capture, (_, material, _) => Task.FromResult(material.Copy()));
            var attemptId = Guid.NewGuid();
            var login = browser.BeginAsync(fixture.Client, editor.Id, "cn", 0, attemptId, owner.Token).AsTask();
            owner.Cancel(); browser.CancelAsync(fixture.Client, editor.Id, "cn", attemptId, default).AsTask().GetAwaiter().GetResult();
            native.Ready.SetResult();
            try { login.GetAwaiter().GetResult(); throw new InvalidOperationException("cancelled_login_accepted"); } catch (OperationCanceledException) { }
            Assert(capture.Opens == 0 && editor.View(fixture.Client).Fields["cn"].FieldGeneration == 0);
        });
    }
    private sealed class DelayedNativeProof : ICheckInNativeLogin
    {
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<CheckInNativeAvailability> ReadAsync(CheckInClient client, CancellationToken cancellationToken) => new(new CheckInNativeAvailability(true, true));
        public ValueTask RequireAsync(CheckInClient client, CancellationToken cancellationToken) => new(Ready.Task);
    }
    private sealed class UntouchedCapture : ICheckInBrowserCapture
    {
        internal int Opens;
        public ValueTask<BrowserCredentialCapture> CaptureAsync(CheckInClient client, CheckInLoginPolicy policy, Guid nonce, Func<BrowserCredentialCapture, CancellationToken, ValueTask<bool>> validate, CancellationToken cancellationToken)
        { Opens++; cancellationToken.ThrowIfCancellationRequested(); throw new InvalidOperationException("unexpected_capture"); }
        public ValueTask CancelAsync(CheckInClient client, Guid nonce, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class ThrowingCapture : ICheckInBrowserCapture
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        private readonly TaskCompletionSource<BrowserCredentialCapture> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Cancels;
        public async ValueTask<BrowserCredentialCapture> CaptureAsync(CheckInClient client, CheckInLoginPolicy policy, Guid nonce, Func<BrowserCredentialCapture, CancellationToken, ValueTask<bool>> validate, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => throw new InvalidOperationException("synthetic_capture_cancel_failure"));
            return await pending.Task;
        }
        public ValueTask CancelAsync(CheckInClient client, Guid nonce, CancellationToken cancellationToken)
        { Cancels++; pending.TrySetCanceled(); return ValueTask.CompletedTask; }
    }
}
