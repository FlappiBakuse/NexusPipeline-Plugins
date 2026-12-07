

namespace NexusPipeline.Extensions.GameCheckIn;

internal interface ICheckInBrowserCapture : IAsyncDisposable
{
    ValueTask<BrowserCredentialCapture> CaptureAsync(CheckInClient client, CheckInLoginPolicy policy, Guid nonce, Func<BrowserCredentialCapture, CancellationToken, ValueTask<bool>> validate, CancellationToken cancellationToken);
    ValueTask CancelAsync(CheckInClient client, Guid nonce, CancellationToken cancellationToken);
}
internal sealed record CheckInLoginCandidate(string CandidateId, long FieldGeneration);
internal sealed class CheckInBrowserLogins(CheckInEditors editors, ICheckInNativeLogin native, ICheckInBrowserCapture capture,
    Func<string, CredentialMaterial, CancellationToken, Task<CredentialMaterial>> verify) : IDisposable
{
    private sealed class Session(CheckInClient client, CredentialLoginBinding binding, Guid attemptId) : IDisposable
    {
        internal readonly CheckInClient Client = client;
        internal readonly CredentialLoginBinding Binding = binding;
        internal readonly Guid AttemptId = attemptId;
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(client.Lifetime);
        internal bool Accepted;
        private int disposed;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) CheckInCancellation.Stop(Cancellation); }
    }
    private readonly Dictionary<(Guid Client, string Editor, string Platform), Session> sessions = [];
    private bool disposed;
    internal async ValueTask<CheckInLoginCandidate> BeginAsync(CheckInClient client, string editorId, string platform,
        long generation, Guid attemptId, CancellationToken cancellationToken)
    {
        client.Require(); var policy = LoginPolicies.For(platform); await native.RequireAsync(client, cancellationToken);
        var key = (client.ClientId, editorId, platform); Session session;
        lock (sessions)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var old in sessions.Where(pair => pair.Value.Client.Lifetime.IsCancellationRequested).Select(pair => pair.Key).ToArray())
            { sessions[old].Dispose(); sessions.Remove(old); }
            if (sessions.TryGetValue(key, out var previous))
            {
                if (!previous.Accepted) throw new CheckInFailure("credential_login_busy");
                previous.Dispose(); sessions.Remove(key);
            }
            if (sessions.Count >= 256) throw new CheckInFailure("credential_login_limit");
            session = new(client, editors.Get(client, editorId).Prepare(client, platform, generation), attemptId); sessions.Add(key, session);
        }
        CredentialMaterial? validated = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Cancellation.Token);
            _ = await capture.CaptureAsync(client, policy, session.Binding.Nonce, async (result, token) =>
            {
                using var captured = LoginCapture.Normalize(platform, result);
                try { validated = await verify(platform, captured, token); return true; }
                catch (CheckInFailure) { return false; }
            }, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            var verified = validated ?? throw new CheckInFailure("credential_login_validation_required");
            validated = null;
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                lock (sessions)
                {
                    if (disposed || sessions.GetValueOrDefault(key) != session) throw new CheckInFailure("credential_binding_stale");
                    var editor = editors.Get(client, editorId);
                    var candidate = editor.Accept(client, session.Binding, verified); session.Accepted = true;
                    return new(candidate, editor.View(client).Fields[platform].FieldGeneration);
                }
            }
            catch { verified.Dispose(); throw; }
        }
        catch
        {
            validated?.Dispose();
            lock (sessions)
            {
                if (sessions.GetValueOrDefault(key) == session)
                {
                    sessions.Remove(key);
                    try { editors.Get(client, editorId).CancelBoundLogin(client, session.Binding); }
                    catch (CheckInFailure) { }
                }
                session.Dispose();
            }
            throw;
        }
    }
    internal ValueTask CancelAsync(CheckInClient client, string editorId, string platform, Guid attemptId, CancellationToken cancellationToken) =>
        CancelSessionAsync(client, editorId, platform, attemptId, cancellationToken);
    private async ValueTask CancelSessionAsync(CheckInClient client, string editorId, string platform, Guid? attemptId, CancellationToken cancellationToken)
    {
        Session? session; var key = (client.ClientId, editorId, platform);
        lock (sessions)
        {
            client.Require(); _ = editors.Get(client, editorId);
            session = sessions.GetValueOrDefault(key);
            if (session is null) return;
            if (session.Client.ActivationScopeId != client.ActivationScopeId) throw new CheckInFailure("credential_editor_owner_mismatch");
            if (attemptId is { } expected && session.AttemptId != expected) return;
            sessions.Remove(key); session.Dispose();
            editors.Get(client, editorId).CancelBoundLogin(client, session.Binding);
        }
        await capture.CancelAsync(client, session.Binding.Nonce, cancellationToken);
    }
    internal async ValueTask CloseEditorAsync(CheckInClient client, string editorId, CancellationToken cancellationToken)
    {
        _ = editors.Get(client, editorId);
        foreach (var platform in CheckInCatalog.Platforms.Where(platform => platform.Id != "tajiduo"))
            await CancelSessionAsync(client, editorId, platform.Id, null, cancellationToken);
    }
    internal void ForgetEditor(CheckInClient client, string editorId)
    {
        lock (sessions)
            foreach (var key in sessions.Where(pair => pair.Key.Client == client.ClientId && pair.Key.Editor == editorId &&
                pair.Value.Client.ActivationScopeId == client.ActivationScopeId).Select(pair => pair.Key).ToArray())
            { sessions[key].Dispose(); sessions.Remove(key); }
    }
    public void Dispose()
    {
        lock (sessions)
        { if (disposed) return; disposed = true; foreach (var session in sessions.Values) session.Dispose(); sessions.Clear(); }
    }
}

internal sealed record CheckInNativeAvailability(bool NativeReady, bool BrowserReady);
internal interface ICheckInNativeLogin
{
    ValueTask<CheckInNativeAvailability> ReadAsync(CheckInClient client, CancellationToken cancellationToken);
    ValueTask RequireAsync(CheckInClient client, CancellationToken cancellationToken);
}
internal sealed class TajiduoLogins(CheckInEditors editors, TajiduoAuthentication authentication, ICheckInNativeLogin native, TimeProvider clock) : IDisposable
{
    private sealed class Session(CheckInClient owner, CredentialLoginBinding binding, long start) : IDisposable
    {
        internal CheckInClient Owner = owner;
        internal CredentialLoginBinding Binding = binding;
        internal long Start = start;
        internal readonly string Device = Guid.NewGuid().ToString("D");
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        internal bool Busy, Accepted;
        private int disposed;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) CheckInCancellation.Stop(Cancellation); }
    }
    private readonly Dictionary<Guid, Session> sessions = [];
    private readonly Dictionary<(Guid Scope, Guid Client), (long Sent, CancellationToken Lifetime)> smsSent = [];
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(15);
    private bool disposed;
    internal async ValueTask<Guid> PrepareAsync(CheckInClient client, string editorId, long fieldGeneration, CancellationToken cancellationToken)
    {
        client.Require(); await native.RequireAsync(client, cancellationToken);
        lock (sessions)
        {
            ObjectDisposedException.ThrowIf(disposed, this); cancellationToken.ThrowIfCancellationRequested(); Prune();
            foreach (var previous in sessions.Where(pair => pair.Value.Accepted && Same(pair.Value.Owner, client) && pair.Value.Binding.EditorSessionId == editorId).Select(pair => pair.Key).ToArray())
            { sessions[previous].Dispose(); sessions.Remove(previous); }
            if (sessions.Count >= 256) throw new CheckInFailure("tajiduo_login_limit");
            if (sessions.Values.Any(session => Same(session.Owner, client) && session.Binding.EditorSessionId == editorId))
                throw new CheckInFailure("tajiduo_login_busy");
            var binding = editors.Get(client, editorId).Prepare(client, "tajiduo", fieldGeneration);
            var id = Guid.NewGuid(); sessions.Add(id, new(client, binding, clock.GetTimestamp())); return id;
        }
    }
    internal async ValueTask SendCodeAsync(CheckInClient client, Guid id, string phone, CancellationToken cancellationToken)
    {
        TajiduoAuthentication.Validate("send", phone, "");
        var session = Enter(client, id, null);
        try
        {
            await native.RequireAsync(client, cancellationToken);
            lock (sessions)
            {
                var key = (client.ActivationScopeId, client.ClientId);
                if (smsSent.TryGetValue(key, out var previous) && clock.GetElapsedTime(previous.Sent) < TimeSpan.FromSeconds(60))
                    throw new CheckInFailure("tajiduo_sms_cooldown");
                if (!smsSent.ContainsKey(key) && smsSent.Count >= 256) throw new CheckInFailure("tajiduo_login_limit");
                smsSent[key] = (clock.GetTimestamp(), client.Lifetime);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Cancellation.Token);
            await authentication.SendCodeAsync(phone, session.Device, linked.Token);
        }
        finally { Exit(session); }
    }
    internal async ValueTask<string> LoginAsync(CheckInClient client, Guid id, string editorId, string mode, string phone,
        CredentialMaterial secret, CancellationToken cancellationToken)
    {
        var session = Enter(client, id, editorId);
        try
        {
            await native.RequireAsync(client, cancellationToken);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Cancellation.Token);
            var candidate = await authentication.LoginAsync(mode, phone, secret, session.Device, linked.Token);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                lock (sessions)
                {
                    _ = Require(client, id, editorId);
                    var accepted = editors.Get(client, editorId).Accept(client, session.Binding, candidate);
                    session.Accepted = true; session.Dispose(); return accepted;
                }
            }
            catch { candidate.Dispose(); throw; }
        }
        finally { Exit(session); }
    }
    internal void Cancel(CheckInClient client, Guid id, string editorId)
    {
        lock (sessions)
        {
            var editor = editors.Get(client, editorId);
            if (!sessions.TryGetValue(id, out var session)) return;
            if (!Same(session.Owner, client) || editorId != session.Binding.EditorSessionId)
                throw new CheckInFailure("credential_editor_owner_mismatch");
            sessions.Remove(id); session.Dispose();
            editor.CancelBoundLogin(client, session.Binding);
        }
    }
    internal void CloseEditor(CheckInClient client, string editorId)
    {
        lock (sessions)
        {
            _ = editors.Get(client, editorId);
            foreach (var id in sessions.Where(pair => Same(pair.Value.Owner, client) && pair.Value.Binding.EditorSessionId == editorId).Select(pair => pair.Key).ToArray())
            { var session = sessions[id]; sessions.Remove(id); session.Dispose(); }
        }
    }
    internal void ForgetEditor(CheckInClient client, string editorId)
    {
        lock (sessions)
            foreach (var id in sessions.Where(pair => Same(pair.Value.Owner, client) && pair.Value.Binding.EditorSessionId == editorId).Select(pair => pair.Key).ToArray())
            { sessions[id].Dispose(); sessions.Remove(id); }
    }
    private Session Enter(CheckInClient client, Guid id, string? editorId)
    {
        lock (sessions)
        {
            var session = Require(client, id, editorId);
            if (session.Busy || session.Accepted) throw new CheckInFailure("tajiduo_login_busy");
            session.Busy = true; return session;
        }
    }
    private void Exit(Session session) { lock (sessions) session.Busy = false; }
    private Session Require(CheckInClient client, Guid id, string? editorId)
    {
        ObjectDisposedException.ThrowIf(disposed, this); client.Require(); Prune();
        if (!sessions.TryGetValue(id, out var session)) throw new CheckInFailure("tajiduo_login_expired");
        if (!Same(session.Owner, client) || editorId is not null && editorId != session.Binding.EditorSessionId)
            throw new CheckInFailure("credential_editor_owner_mismatch");
        if (clock.GetElapsedTime(session.Start) >= SessionLifetime) throw new CheckInFailure("tajiduo_login_expired");
        _ = editors.Get(client, session.Binding.EditorSessionId); return session;
    }
    private void Prune()
    {
        foreach (var (id, session) in sessions.Where(pair => pair.Value.Owner.Lifetime.IsCancellationRequested ||
            !pair.Value.Accepted && clock.GetElapsedTime(pair.Value.Start) >= SessionLifetime).ToArray())
        {
            sessions.Remove(id); session.Dispose();
            if (session.Owner.Lifetime.IsCancellationRequested) continue;
            try { editors.Get(session.Owner, session.Binding.EditorSessionId).CancelBoundLogin(session.Owner, session.Binding); }
            catch (CheckInFailure error) when (error.Code is "credential_editor_expired" or "client_session_required") { }
        }
        foreach (var key in smsSent.Where(pair => pair.Value.Lifetime.IsCancellationRequested || clock.GetElapsedTime(pair.Value.Sent) >= TimeSpan.FromSeconds(60)).Select(pair => pair.Key).ToArray())
            smsSent.Remove(key);
    }
    private static bool Same(CheckInClient left, CheckInClient right) => left.ActivationScopeId == right.ActivationScopeId && left.ClientId == right.ClientId;
    public void Dispose()
    {
        lock (sessions)
        { if (disposed) return; disposed = true; foreach (var session in sessions.Values) session.Dispose(); sessions.Clear(); smsSent.Clear(); }
    }
}
