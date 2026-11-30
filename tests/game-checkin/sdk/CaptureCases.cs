using NexusPipeline.Extensions.GameCheckIn;
using NexusPipeline.Extensibility.Lifecycle;
using NexusPipeline.Extensibility.Secrets;

internal static class CaptureCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        foreach (var platform in new[] { "cn", "os", "skland", "skport", "kuro" })
            await run("actual-capture-sdk-frozen-selectors-final-normalize-and-draft-disposal/" + platform, async () => {
                var desktop = new Desktop { Platform = platform }; await using var capture = new SdkCheckInBrowser(desktop);
                var result = await capture.CaptureAsync(Client(), LoginPolicies.For(platform), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default);
                using var material = LoginCapture.Normalize(platform, result);
                var policy = desktop.Policy ?? throw new InvalidOperationException("capture_policy_missing");
                Assert(material.Source == "browser" && desktop.Calls == 1 && policy.Id == "checkin-" + platform + "-v1");
                if (platform == "skland") Assert(material.Web?.DeviceId == "synthetic-device");
                if (platform == "kuro") Assert(material.Web?.DistinctId == "synthetic-distinct");
                if (platform is "cn" or "os")
                {
                    var token = platform == "cn" ? "cookie_token_v2" : "ltoken_v2"; var id = platform == "cn" ? "account_id_v2" : "ltuid_v2";
                    material.Use(value => Assert(value.SequenceEqual(token + "=synthetic-token; " + id + "=123456")));
                    var mid = platform == "cn" ? "account_mid_v2" : "ltmid_v2";
                    var domains = policy.Cookies.GroupBy(rule => rule.Domain).ToArray();
                    Assert(domains.Length == (platform == "cn" ? 2 : 1) && policy.ReadySets.Count == domains.Length);
                    foreach (var domain in domains)
                    {
                        Assert(domain.Select(rule => rule.Name).ToHashSet().SetEquals([token, id, mid]));
                        var pair = domain.Where(rule => rule.Name != mid).Select(rule => rule.Id).ToHashSet();
                        Assert(policy.ReadySets.Any(set => pair.SetEquals(set)));
                    }
                    Assert(policy.EqualSets.Count == (platform == "cn" ? 3 : 0));
                }
                foreach (var draft in desktop.Drafts) Cleared(draft);
                Assert(policy.JsonRequests.All(rule => rule.Method == (platform == "skland" ? "POST" : "GET")));
                Assert(policy.PageActions.Clicks.Count == (platform == "os" ? 0 : platform == "skport" ? 2 : 1));
                if (platform == "cn") Assert(policy.Origins.Contains("https://user.miyoushe.com") && !policy.PopupOrigins.Contains("https://user.miyoushe.com"));
                if (platform == "skport")
                {
                    var clicks = policy.PageActions.Clicks;
                    Assert(clicks[0].Unique && clicks[0].Target.Labels.Contains("登入") && clicks[0].RequiresSelector == clicks[1].Target.Selector &&
                        clicks[1].UnlessSelector == clicks[0].Target.Selector);
                    Assert(policy.PageActions.StopWhen.Any(rule => rule.Selector == clicks[0].Target.Selector && rule.Labels.Contains("登出")));
                }
            });
        await run("actual-capture-sdk-unknown-selector-rejected-and-every-draft-cleared", async () => {
            var desktop = new Desktop { Platform = "kuro", Foreign = true }; await using var capture = new SdkCheckInBrowser(desktop);
            await RejectAsync(() => capture.CaptureAsync(Client(), LoginPolicies.For("kuro"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default).AsTask(), "credential_capture_invalid");
            foreach (var draft in desktop.Drafts) Cleared(draft);
        });
        await run("actual-capture-sdk-policy-copy-cannot-change-official-origins", async () => {
            var desktop = new Desktop(); await using var capture = new SdkCheckInBrowser(desktop);
            await RejectAsync(() => capture.CaptureAsync(Client(), LoginPolicies.For("cn") with { Origins = ["https://evil.test"] }, Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default).AsTask(), "credential_capture_policy_invalid");
            Assert(desktop.Calls == 0);
        });
        await run("actual-capture-sdk-null-desktop-preserves-manual-only", async () => {
            await using var capture = new SdkCheckInBrowser(null);
            await RejectAsync(() => capture.CaptureAsync(Client(), LoginPolicies.For("cn"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default).AsTask(), "client_not_supported");
        });
        await run("actual-capture-sdk-distinguishes-native-dismissal-from-failure", async () => {
            static async Task Start(string failure)
            {
                await using var capture = new SdkCheckInBrowser(new Desktop { Failure = failure });
                await capture.CaptureAsync(Client(), LoginPolicies.For("cn"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default);
            }
            await RejectAsync(() => Start("browser_login_canceled"), "credential_login_canceled");
            try { await Start("browser_login_failed"); throw new InvalidOperationException("expected_browser_login_failed"); }
            catch (IOException error) when (error.Message == "browser_login_failed") { }
        });
        await run("actual-capture-sdk-cancel-waits-host-cleanup-before-completing", async () => {
            var desktop = new Desktop { Hold = true }; await using var capture = new SdkCheckInBrowser(desktop); var client = Client(); var nonce = Guid.NewGuid();
            var pending = capture.CaptureAsync(client, LoginPolicies.For("cn"), nonce, (_, _) => ValueTask.FromResult(true), default).AsTask(); await desktop.Entered.Task;
            var cancel = capture.CancelAsync(client, nonce, default).AsTask(); await desktop.Cancelled.Task;
            Assert(!pending.IsCompleted && !cancel.IsCompleted); desktop.Cleanup.SetResult(); await cancel; await CancelledAsync(pending);
        });
        await run("actual-capture-sdk-scope-stop-and-repeat-dispose-wait-same-cleanup", async () => {
            var desktop = new Desktop { Hold = true }; var capture = new SdkCheckInBrowser(desktop);
            var pending = capture.CaptureAsync(Client(), LoginPolicies.For("cn"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default).AsTask(); await desktop.Entered.Task;
            var first = capture.DisposeAsync().AsTask(); await desktop.Cancelled.Task; var second = capture.DisposeAsync().AsTask();
            Assert(!first.IsCompleted && !second.IsCompleted && !pending.IsCompleted); desktop.Cleanup.SetResult(); await Task.WhenAll(first, second); await CancelledAsync(pending);
            try { await capture.CaptureAsync(Client(), LoginPolicies.For("cn"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default); }
            catch (ObjectDisposedException) { return; }
            throw new InvalidOperationException("disposed_capture_reused");
        });
        await run("actual-capture-sdk-cross-client-cancel-cannot-close-original-session", async () => {
            var desktop = new Desktop { Hold = true }; await using var capture = new SdkCheckInBrowser(desktop); var client = Client(); var nonce = Guid.NewGuid();
            var pending = capture.CaptureAsync(client, LoginPolicies.For("cn"), nonce, (_, _) => ValueTask.FromResult(true), default).AsTask(); await desktop.Entered.Task;
            await capture.CancelAsync(Client(), nonce, default); Assert(!desktop.Cancelled.Task.IsCompleted);
            await RejectAsync(() => capture.CancelAsync(client with { ActivationScopeId = Guid.NewGuid() }, nonce, default).AsTask(), "credential_editor_owner_mismatch");
            var cancel = capture.CancelAsync(client, nonce, default).AsTask(); await desktop.Cancelled.Task; desktop.Cleanup.SetResult(); await cancel; await CancelledAsync(pending);
        });
        await run("actual-capture-sdk-client-retirement-cancels-before-candidate-can-escape", async () => {
            using var lifetime = new CancellationTokenSource(); var desktop = new Desktop { Hold = true }; await using var capture = new SdkCheckInBrowser(desktop);
            var pending = capture.CaptureAsync(Client() with { Lifetime = lifetime.Token }, LoginPolicies.For("cn"), Guid.NewGuid(), (_, _) => ValueTask.FromResult(true), default).AsTask(); await desktop.Entered.Task;
            lifetime.Cancel(); await desktop.Cancelled.Task; Assert(!pending.IsCompleted); desktop.Cleanup.SetResult(); await CancelledAsync(pending);
        });
    }
    private static CheckInClient Client() => new(Guid.NewGuid(), Guid.NewGuid(), default);
    private static void Cleared(SecretDraft draft)
    { try { draft.Use(_ => { }); } catch (ObjectDisposedException) { return; } throw new InvalidOperationException("captured_draft_not_cleared"); }
    private static async Task RejectAsync(Func<Task> action, string code)
    { try { await action(); } catch (CheckInFailure error) when (error.Code == code) { return; } throw new InvalidOperationException("expected_" + code); }
    private static async Task CancelledAsync(Task task)
    { try { await task; } catch (OperationCanceledException) { return; } throw new InvalidOperationException("expected_capture_cancelled"); }
    private sealed class Desktop : IExtensionDesktop
    {
        internal string Platform = "cn";
        internal bool Hold, Foreign;
        internal string? Failure;
        internal int Calls;
        internal BrowserLoginPolicy? Policy;
        internal readonly List<SecretDraft> Drafts = [];
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously), Cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<Guid?> ReadSessionAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("session_is_not_capture_authority");
        public async ValueTask<BrowserLoginCapture> CaptureValidatedAsync(BrowserLoginPolicy policy,
            Func<BrowserLoginCapture, CancellationToken, ValueTask<bool>> validate, CancellationToken cancellationToken)
        {
            Calls++; Policy = policy; Entered.SetResult();
            if (Failure is { } failure) throw new IOException(failure);
            if (Hold)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                finally { Cancelled.SetResult(); await Cleanup.Task; }
            }
            var values = new Dictionary<string, SecretDraft>(StringComparer.Ordinal);
            void Add(string id, string value) { var draft = new SecretDraft(value); Drafts.Add(draft); values.Add(id, draft); }
            if (Platform is "cn" or "os")
            {
                var token = Platform == "cn" ? "cookie_token_v2" : "ltoken_v2"; var account = Platform == "cn" ? "account_id_v2" : "ltuid_v2";
                Add(policy.Cookies.First(rule => rule.Name == token).Id, "synthetic-token"); Add(policy.Cookies.First(rule => rule.Name == account).Id, "123456");
            }
            else if (Platform is "skland" or "skport")
            { Add("passport-token", "synthetic-token"); if (Platform == "skland") Add("device", "{\"id\":\"synthetic-device\"}"); }
            else { Add("auth-token", "synthetic-token"); Add("distinct-id", "synthetic-distinct"); }
            if (Foreign) Add("unrequested-selector", "synthetic-foreign");
            var candidate = values.ToDictionary(pair => pair.Key, pair => {
                string text = ""; pair.Value.Use(value => text = value.ToString());
                var copy = new SecretDraft(text); Drafts.Add(copy); return copy;
            });
            try
            {
                if (!await validate(new(candidate), cancellationToken)) throw new CheckInFailure("credential_login_validation_rejected");
                return new(values);
            }
            catch { foreach (var value in values.Values) value.Dispose(); throw; }
            finally { foreach (var value in candidate.Values) value.Dispose(); }
        }
    }
}
