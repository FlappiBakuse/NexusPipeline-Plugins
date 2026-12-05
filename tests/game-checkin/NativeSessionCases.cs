using System.Text;
using NexusPipeline.Extensions.GameCheckIn;

internal static class NativeSessionCases
{
    internal static void Run(Action<string, Action> run)
    {
        void Assert(bool condition) { if (!condition) throw new InvalidOperationException("assertion_failed"); }
        void Reject(Action action, string code)
        { try { action(); } catch (CheckInFailure error) when (error.Code == code) { return; } throw new InvalidOperationException("expected_" + code); }
        CheckInClient Client() => new(Guid.NewGuid(), Guid.NewGuid(), default);
        run("native-login-requires-real-native-proof-before-preparing-field", () =>
        {
            var client = Client(); var clock = new DraftClock(); using var editors = new CheckInEditors();
            var editor = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            var network = new ClientNetwork(new TestEffects()) { RequireGameGate = false };
            using var logins = new TajiduoLogins(editors, new(network, clock), new NativeProof(false), clock);
            Reject(() => logins.PrepareAsync(client, editor.Id, 0, default).AsTask().GetAwaiter().GetResult(), "client_not_supported");
            Assert(editor.View(client).Fields["tajiduo"].FieldGeneration == 0 && network.Requests.Count == 0);
        });
        run("sms-cooldown-is-client-wide-across-new-editors-and-cancel", () =>
        {
            var client = Client(); var clock = new DraftClock(); using var editors = new CheckInEditors();
            var network = new ClientNetwork(new TestEffects(), "{\"code\":0}", "{\"code\":0}") { RequireGameGate = false };
            using var logins = new TajiduoLogins(editors, new(network, clock), new NativeProof(true), clock);
            var first = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            var operation = logins.PrepareAsync(client, first.Id, 0, default).Result;
            logins.SendCodeAsync(client, operation, "13800000000", default).AsTask().GetAwaiter().GetResult(); logins.Cancel(client, operation, first.Id);
            var second = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            operation = logins.PrepareAsync(client, second.Id, 0, default).Result;
            Reject(() => logins.SendCodeAsync(client, operation, "13800000000", default).AsTask().GetAwaiter().GetResult(), "tajiduo_sms_cooldown");
            Assert(network.Requests.Count == 1); clock.Advance(TimeSpan.FromSeconds(60));
            logins.SendCodeAsync(client, operation, "13800000000", default).AsTask().GetAwaiter().GetResult(); Assert(network.Requests.Count == 2);
        });
        run("native-operation-expiry-and-cross-client-deny-before-http", () =>
        {
            var client = Client(); var clock = new DraftClock(); using var editors = new CheckInEditors();
            var editor = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            var network = new ClientNetwork(new TestEffects()) { RequireGameGate = false };
            using var logins = new TajiduoLogins(editors, new(network, clock), new NativeProof(true), clock);
            var operation = logins.PrepareAsync(client, editor.Id, 0, default).Result;
            Reject(() => logins.SendCodeAsync(client with { ClientId = Guid.NewGuid() }, operation, "13800000000", default).AsTask().GetAwaiter().GetResult(), "credential_editor_owner_mismatch");
            clock.Advance(TimeSpan.FromMinutes(15));
            Reject(() => logins.SendCodeAsync(client, operation, "13800000000", default).AsTask().GetAwaiter().GetResult(), "tajiduo_login_expired"); Assert(network.Requests.Count == 0);
        });
        foreach (var pruneFirst in new[] { false, true })
            run(pruneFirst ? "native-cancel-after-prune-preserves-original-cas" : "native-cancel-at-expiry-before-prune-preserves-original-cas", () =>
            {
                var client = Client(); var task = Guid.NewGuid(); var clock = new DraftClock(); using var editors = new CheckInEditors();
                var saved = new Dictionary<string, SavedCredentialField> { ["tajiduo"] = new(5, true, "manual", null, Error: null) };
                var editor = editors.Add(client, task, 7, saved);
                var network = new ClientNetwork(new TestEffects()) { RequireGameGate = false };
                using var logins = new TajiduoLogins(editors, new(network, clock), new NativeProof(true), clock);
                var operation = logins.PrepareAsync(client, editor.Id, 0, default).Result;
                clock.Advance(TimeSpan.FromMinutes(15));
                if (pruneFirst) Reject(() => logins.SendCodeAsync(client, operation, "13800000000", default).GetAwaiter().GetResult(), "tajiduo_login_expired");
                logins.Cancel(client, operation, editor.Id);
                var view = editor.View(client); var generation = view.Fields["tajiduo"].FieldGeneration;
                Assert(view.EditorSessionId == editor.Id && editor.DocumentRevision == 7 && generation == 2 && network.Requests.Count == 0);
                var action = new Dictionary<string, CredentialAction> { ["tajiduo"] = new("clear", generation, Value: null, CandidateId: null) };
                using (var reservation = editor.Reserve(client, task, action, saved))
                    Assert(reservation.Changes.Single(change => change.Platform == "tajiduo").ExpectedRevision == 5);
                saved["tajiduo"] = new(6, true, "manual", null, Error: null);
                Reject(() => editor.Reserve(client, task, action, saved), "credential_saved_conflict");
                var retry = logins.PrepareAsync(client, editor.Id, generation, default).Result;
                logins.Cancel(client, operation, editor.Id);
                Assert(editor.View(client).Fields["tajiduo"].FieldGeneration == 3);
                logins.Cancel(client, retry, editor.Id);
            });
        foreach (var (code, replies) in new (string Code, string[] Replies)[]
        {
            ("tajiduo_sms_verification_rejected", ["{\"code\":1}"]),
            ("tajiduo_account_login_rejected", ["{\"code\":0}", "{\"code\":1}"]),
            ("tajiduo_community_login_rejected", ["{\"code\":0}", "{\"code\":0,\"result\":{\"token\":\"synthetic-sdk\",\"userId\":\"456789\"}}", "{\"code\":1}"])
        })
            run(code, () =>
            {
                var network = new ClientNetwork(new TestEffects(), replies) { RequireGameGate = false };
                using var secret = new CredentialMaterial("123456", "manual", maskedAccount: null, web: null);
                var authentication = new TajiduoAuthentication(network, new DraftClock());
                Reject(() => authentication.LoginAsync("sms", "13800000000", secret, "synthetic-device", default).GetAwaiter().GetResult(), code);
                Assert(network.Requests.Count == replies.Length);
            });
        foreach (var (code, access, refresh, uid) in new[]
        {
            ("tajiduo_native_access_token_empty", "", "synthetic-refresh", "123456"),
            ("tajiduo_native_refresh_token_invalid", "synthetic-access", "invalid token", "123456"),
            ("tajiduo_native_uid_invalid", "synthetic-access", "synthetic-refresh", "123abc")
        })
            run(code, () =>
            {
                var native = $"{{\"code\":0,\"data\":{{\"accessToken\":\"{access}\",\"refreshToken\":\"{refresh}\",\"uid\":\"{uid}\"}}}}";
                var network = new ClientNetwork(new TestEffects(), "{\"code\":0}",
                    "{\"code\":0,\"result\":{\"token\":\"synthetic-sdk\",\"userId\":\"456789\"}}", native) { RequireGameGate = false };
                using var secret = new CredentialMaterial("123456", "manual", maskedAccount: null, web: null);
                Reject(() => new TajiduoAuthentication(network, new DraftClock())
                    .LoginAsync("sms", "13800000000", secret, "synthetic-device", default).GetAwaiter().GetResult(), code);
                Assert(network.Requests.Count == 3);
            });
        run("native-accepted-candidate-can-be-cancelled-before-ui-acceptance", () =>
        {
            var client = Client(); var clock = new DraftClock(); using var editors = new CheckInEditors();
            var editor = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            var network = new ClientNetwork(new TestEffects(), "{\"code\":0,\"result\":{\"token\":\"synthetic-sdk\",\"userId\":\"456789\"}}",
                "{\"code\":0,\"data\":{\"accessToken\":\"synthetic-access\",\"refreshToken\":\"synthetic-refresh\",\"uid\":\"123456\"}}") { RequireGameGate = false };
            using var logins = new TajiduoLogins(editors, new(network, clock), new NativeProof(true), clock);
            var operation = logins.PrepareAsync(client, editor.Id, 0, default).Result; using var secret = new CredentialMaterial("synthetic-password", "manual", maskedAccount: null, web: null);
            var candidate = logins.LoginAsync(client, operation, editor.Id, "password", "13800000000", secret, default).Result;
            Assert(editor.View(client).Fields["tajiduo"].CandidateId == candidate);
            clock.Advance(TimeSpan.FromMinutes(15));
            Reject(() => logins.SendCodeAsync(client, operation, "13800000000", default).GetAwaiter().GetResult(), "tajiduo_login_expired");
            Assert(editor.View(client).Fields["tajiduo"].CandidateId == candidate);
            logins.Cancel(client, operation, editor.Id); Assert(editor.View(client).Fields["tajiduo"].CandidateId is null);
            Assert(network.Requests.Last().Address.EndsWith("/loginV2", StringComparison.Ordinal) && network.Requests.Last().Headers["appVersion"] == "1.2.7");
        });
        run("native-sms-accepts-an-empty-community-refresh-token", () =>
        {
            var clock = new DraftClock();
            var network = new ClientNetwork(new TestEffects(), "{\"code\":0}",
                "{\"code\":0,\"result\":{\"token\":\"synthetic-sdk\",\"userId\":\"456789\"}}",
                "{\"code\":0,\"data\":{\"accessToken\":\"synthetic-access\",\"refreshToken\":\"\",\"uid\":\"123456\"}}")
                { RequireGameGate = false };
            using var secret = new CredentialMaterial("123456", "manual", maskedAccount: null, web: null);
            using var candidate = new TajiduoAuthentication(network, clock)
                .LoginAsync("sms", "13800000000", secret, "synthetic-device", default).GetAwaiter().GetResult();
            var accepted = TajiduoCredential.Read(candidate);
            Assert(accepted.RefreshToken.Length == 0 && accepted.SdkToken == "synthetic-sdk" && accepted.SdkUid == "456789");
        });
        run("client-retirement-immediately-clears-candidate-memory", () =>
        {
            using var lifetime = new CancellationTokenSource(); var client = Client() with { Lifetime = lifetime.Token };
            var clock = new DraftClock(); using var editors = new CheckInEditors(); var editor = editors.Add(client, null, 0, new Dictionary<string, SavedCredentialField>());
            var binding = editor.Prepare(client, "kuro", 0); var material = new CredentialMaterial("synthetic-sensitive-canary", "browser", "kuro · 12**56", web: null);
            editor.Accept(client, binding, material); lifetime.Cancel();
            try { material.Use(_ => { }); throw new InvalidOperationException("candidate_not_cleared"); } catch (ObjectDisposedException) { }
        });
        run("fresh-native-credential-signs-with-the-saved-access-token", () =>
        {
            var effects = new TestEffects();
            var network = new ClientNetwork(effects, ClientFixtures.NativeRoles, ClientFixtures.NativeFalse, "{\"code\":0}", ClientFixtures.NativeTrue);
            using var material = new CredentialMaterial(ClientFixtures.Native.Replace("synthetic-refresh", "", StringComparison.Ordinal), "browser", maskedAccount: null, web: null);
            var result = new TajiduoCheckIn(network, effects, TimeProvider.System).SignAsync(material, default).GetAwaiter().GetResult();
            Assert(result.Success && network.Posts == 1 && network.Requests.Count == 4 &&
                network.Requests[0].Address.EndsWith("/v2/getGameRoles?gameId=1289", StringComparison.Ordinal) &&
                network.Requests[0].Headers["AuthorizationV2"] == "synthetic-access" &&
                network.Requests.Skip(1).All(request => request.Headers["Authorization"] == "synthetic-access"));
        });
        run("stored-json-without-sdk-credentials-is-rejected-before-network", () =>
        {
            const string old = "{\"accessToken\":\"synthetic-access\",\"refreshToken\":\"synthetic-refresh\",\"uid\":\"123456\",\"deviceId\":\"synthetic-device\"}";
            using var material = new CredentialMaterial(old, "manual", maskedAccount: null, web: null); var effects = new TestEffects(); var network = new ClientNetwork(effects);
            var result = new TajiduoCheckIn(network, effects, TimeProvider.System).SignAsync(material, default).GetAwaiter().GetResult();
            Assert(result.Code == "tajiduo_sdk_credential_required" && !result.Success && network.Requests.Count == 0);
            material.Use(value => Assert(value.SequenceEqual(old)));
        });
    }
    private sealed class NativeProof(bool available) : ICheckInNativeLogin
    {
        public ValueTask<CheckInNativeAvailability> ReadAsync(CheckInClient client, CancellationToken cancellationToken) => ValueTask.FromResult(new CheckInNativeAvailability(available, available));
        public ValueTask RequireAsync(CheckInClient client, CancellationToken cancellationToken)
        { client.Require(); if (!available) throw new CheckInFailure("client_not_supported"); return ValueTask.CompletedTask; }
    }
}
