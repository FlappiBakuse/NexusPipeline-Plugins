using System.Text;
using NexusPipeline.Extensions.GameCheckIn;

internal static class CredentialIdentityCases
{
    internal static char[] Project(string field, CredentialMaterial material)
    {
        var bytes = material.Encode(); var characters = Encoding.UTF8.GetChars(bytes);
        try { return CredentialIdentity.Project(field, characters); }
        finally { Array.Clear(bytes); Array.Clear(characters); }
    }
    internal static void Run(Action<string, Action> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        static void Reject(Action action) { try { action(); } catch (CheckInFailure) { return; } throw new InvalidOperationException("rejection_expected"); }
        foreach (var field in new[] { "cn", "os" })
            run("credential-family-cookie-order-metadata-and-unused-keys-do-not-change-identity/" + field, () => {
                var token = field == "cn" ? "cookie_token" : "ltoken"; var uid = field == "cn" ? "account_id" : "ltuid";
                using var first = new CredentialMaterial(token + "_v2=synthetic%2BToken; " + uid + "_v2=123456; unused=one", "manual", "display-one", web: null);
                using var second = new CredentialMaterial("unused=two;  " + uid + "_v2=123456 ; " + token + "_v2=synthetic%2BToken;", "browser", "display-two", web: null);
                var a = Project(field, first); var b = Project(field, second);
                try { Assert(a.AsSpan().SequenceEqual(b)); } finally { Array.Clear(a); Array.Clear(b); }
            });
        run("credential-family-preserves-v2-projection-case-and-url-encoding", () => {
            using var first = new CredentialMaterial("cookie_token_v2=Token%2B; account_id_v2=123456", "manual", maskedAccount: null, web: null);
            using var reordered = new CredentialMaterial("account_id_v2=123456; cookie_token_v2=Token%2B", "browser", maskedAccount: null, web: null);
            using var lower = new CredentialMaterial("cookie_token_v2=token%2B; account_id_v2=123456", "manual", maskedAccount: null, web: null);
            using var decoded = new CredentialMaterial("cookie_token_v2=Token+; account_id_v2=123456", "manual", maskedAccount: null, web: null);
            var identities = new[] { Project("cn", first), Project("cn", reordered), Project("cn", lower), Project("cn", decoded) };
            try { Assert(identities[0].AsSpan().SequenceEqual("nexus.game-checkin.identity/1\ncn\nv2\n8:Token%2B6:123456") &&
                identities[0].AsSpan().SequenceEqual(identities[1]) && !identities[0].AsSpan().SequenceEqual(identities[2]) && !identities[0].AsSpan().SequenceEqual(identities[3])); }
            finally { foreach (var value in identities) Array.Clear(value); }
        });
        foreach (var (platform, legacy) in new[] { ("cn", "cookie_token=synthetic; account_id=123456"),
            ("os", "ltoken=synthetic; ltuid=123456") })
            run("credential-family-refuses-legacy-cookie-without-v2/" + platform, () =>
            {
                using var material = new CredentialMaterial(legacy, "manual", maskedAccount: null, web: null);
                Reject(() => Array.Clear(Project(platform, material)));
            });
        run("credential-family-cookie-duplicate-ambiguous-or-incomplete-material-is-rejected", () => {
            foreach (var cookie in new[] { "cookie_token_v2=one; cookie_token_v2=one; account_id_v2=123456", "cookie_token_v2=one; account_id_v2=123456; x=one; x=two",
                "cookie_token_v2=one; account_id_v2=123456; account_id=654321", "cookie_token_v2=one", "cookie_token=one; account_id=not-numeric" })
            { using var material = new CredentialMaterial(cookie, "manual", maskedAccount: null, web: null); Reject(() => Project("cn", material)); }
        });
        foreach (var field in new[] { "skland", "skport", "kuro" })
            run("credential-family-raw-token-excludes-source-mask-and-web-context/" + field, () => {
                using var first = new CredentialMaterial("synthetic-Token", "manual", "first", web: null);
                using var second = new CredentialMaterial("synthetic-Token", "browser", "other", field == "skland" ? new("skland", "Bsynthetic-dId", DistinctId: null) : field == "kuro" ? new("kuro", DistinctId: "synthetic-distinct", DeviceId: null) : null);
                using var changed = new CredentialMaterial("synthetic-token", "manual", maskedAccount: null, web: null);
                var a = Project(field, first); var b = Project(field, second); var c = Project(field, changed);
                try { Assert(a.AsSpan().SequenceEqual(b) && !a.AsSpan().SequenceEqual(c)); } finally { Array.Clear(a); Array.Clear(b); Array.Clear(c); }
            });
        run("credential-family-tajiduo-is-sdk-pair-stable-across-access-refresh-role-and-device-metadata", () => {
            using var first = new CredentialMaterial(ClientFixtures.Native, "manual", maskedAccount: null, web: null);
            using var rotated = new CredentialMaterial(ClientFixtures.Native.Replace("synthetic-access", "new-access", StringComparison.Ordinal).Replace("synthetic-refresh", "new-refresh", StringComparison.Ordinal).Replace("synthetic-device", "new-device", StringComparison.Ordinal), "browser", "other-mask", web: null);
            using var changed = new CredentialMaterial(ClientFixtures.Native.Replace("synthetic-sdk-token", "new-sdk-token", StringComparison.Ordinal), "manual", maskedAccount: null, web: null);
            var a = Project("tajiduo", first); var b = Project("tajiduo", rotated); var c = Project("tajiduo", changed);
            try { Assert(a.AsSpan().SequenceEqual(b) && !a.AsSpan().SequenceEqual(c)); } finally { Array.Clear(a); Array.Clear(b); Array.Clear(c); }
        });
        run("credential-family-legacy-native-and-unknown-outer-format-are-unavailable", () => {
            using var old = new CredentialMaterial("{\"accessToken\":\"a\",\"refreshToken\":\"b\",\"uid\":\"12345\",\"deviceId\":\"d\"}", "manual", maskedAccount: null, web: null);
            Reject(() => Project("tajiduo", old)); Reject(() => CredentialIdentity.Project("kuro", "{\"formatVersion\":9,\"value\":\"synthetic\"}"));
        });
        run("tajiduo-distinct-explicit-role-selection-shares-credential-family", () => {
            using var first = new CredentialMaterial(ClientFixtures.Native[..^1] + ",\"roleId\":\"111\"}", "manual", maskedAccount: null, web: null);
            using var second = new CredentialMaterial(ClientFixtures.Native[..^1] + ",\"roleId\":\"222\"}", "manual", maskedAccount: null, web: null);
            var a = Project("tajiduo", first); var b = Project("tajiduo", second);
            try { Assert(a.AsSpan().SequenceEqual(b)); } finally { Array.Clear(a); Array.Clear(b); }
        });
    }
}

internal static class IdentityCases
{
    internal static void Run(Action<string, Action> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        foreach (var platform in new[] { "cn", "os", "skland", "skport", "kuro" })
            run("production-current-account-verification-does-not-claim-or-submit/" + platform, () =>
            {
                var replies = platform switch {
                    "cn" or "os" => new[] { "{\"retcode\":0,\"data\":{\"user_info\":{\"uid\":\"123456\"}}}" },
                    "kuro" => ["{\"code\":200,\"data\":{\"mine\":{\"userId\":\"123456\"}}}", "{\"code\":200,\"data\":[]}", "{\"code\":200,\"data\":[]}"],
                    _ => ["{\"status\":0,\"data\":{\"code\":\"synthetic-code\"}}", "{\"code\":0,\"data\":{\"cred\":\"synthetic-cred\",\"token\":\"synthetic-signkey\"}}",
                        platform == "skland" ? "{\"code\":0,\"data\":{\"user\":{\"id\":\"123456\"}}}" : "{\"code\":0,\"data\":{\"user\":{\"basicUser\":{\"id\":\"123456\"}}}}",
                        "{\"code\":0,\"data\":{\"list\":[]}}"] };
                var effects = new TestEffects(); var network = new ClientNetwork(effects, replies) { RequireGameGate = false }; var device = new TestDevice();
                var value = platform == "cn" ? "cookie_token_v2=synthetic; account_id_v2=123456" : platform == "os" ? "ltoken_v2=synthetic; ltuid_v2=123456" : "synthetic-token";
                using var captured = new CredentialMaterial(value, "browser", web: platform == "skland" ? new("skland", "Bsynthetic-web-device", DistinctId: null) : null, maskedAccount: null);
                using var verified = new CheckInIdentity(network, device, TimeProvider.System).VerifyAsync(platform, captured, default).GetAwaiter().GetResult();
                Assert(verified.MaskedAccount == platform + " · 12**56" && !effects.Began && network.Posts == 0 && device.Calls == 0);
                Assert(!network.Requests.Any(request => ClientNetwork.BusinessPost(new Uri(request.Address).AbsolutePath)));
            });
        run("current-account-role-mismatch-is-not-an-accepted-browser-candidate", () =>
        {
            var network = new ClientNetwork(new(), "{\"code\":200,\"data\":{\"mine\":{\"userId\":\"123456\"}}}",
                "{\"code\":200,\"data\":[{\"gameId\":\"3\",\"roleId\":\"789\",\"serverId\":\"1\",\"userId\":\"654321\"}]}") { RequireGameGate = false };
            using var capture = new CredentialMaterial("synthetic-token", "browser", maskedAccount: null, web: null);
            try { using var accepted = new CheckInIdentity(network, new TestDevice(), TimeProvider.System).VerifyAsync("kuro", capture, default).GetAwaiter().GetResult(); }
            catch (CheckInFailure error) when (error.Code == "credential_capture_ambiguous") { Assert(network.Posts == 0); return; }
            throw new InvalidOperationException("mismatched_role_accepted");
        });
    }
}

internal static class CredentialRotationCases
{
    internal static void Run(Action<string, Action> run)
    {
        static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
        bool Allowed(string field, CredentialMaterial before, CredentialMaterial after)
        {
            var a = before.Encode(); var b = after.Encode(); var x = Encoding.UTF8.GetChars(a); var y = Encoding.UTF8.GetChars(b);
            try { return CredentialRotation.CanRotate(field, x, y); }
            finally { Array.Clear(a); Array.Clear(b); Array.Clear(x); Array.Clear(y); }
        }
        run("tajiduo-rotation-allows-only-valid-access-refresh-changes-with-stable-sdk-pair", () => {
            using var before = new CredentialMaterial(ClientFixtures.Native, "browser", "same-mask", web: null);
            using var after = new CredentialMaterial(ClientFixtures.Native.Replace("synthetic-access", "new-access", StringComparison.Ordinal).Replace("synthetic-refresh", "new-refresh", StringComparison.Ordinal), "browser", "same-mask", web: null);
            Assert(Allowed("tajiduo", before, after) && Allowed("tajiduo", before, before));
        });
        foreach (var field in new[] { "uid", "deviceId", "roleId", "sdkToken", "sdkUid", "source", "mask" })
            run("tajiduo-rotation-denies-changed-invariant/" + field, () => {
                var value = ClientFixtures.Native[..^1] + ",\"roleId\":\"789123\"}";
                using var before = new CredentialMaterial(value, "browser", "same-mask", web: null);
                var changed = field switch { "uid" => value.Replace("123456", "123457", StringComparison.Ordinal), "deviceId" => value.Replace("synthetic-device", "new-device", StringComparison.Ordinal),
                    "roleId" => value.Replace("789123", "789124", StringComparison.Ordinal), "sdkToken" => value.Replace("synthetic-sdk-token", "new-sdk-token", StringComparison.Ordinal),
                    "sdkUid" => value.Replace("456789", "456788", StringComparison.Ordinal), _ => value };
                using var after = new CredentialMaterial(changed, field == "source" ? "manual" : "browser", field == "mask" ? "changed-mask" : "same-mask", web: null);
                Assert(!Allowed("tajiduo", before, after));
            });
        run("rotation-is-unavailable-for-other-platforms-or-malformed-format", () => {
            using var before = new CredentialMaterial("synthetic", "manual", maskedAccount: null, web: null);
            foreach (var field in new[] { "cn", "os", "skland", "skport", "kuro" }) Assert(!Allowed(field, before, before));
            Assert(!CredentialRotation.CanRotate("tajiduo", "{\"formatVersion\":9}", "{}"));
        });
    }
}
