using System.Security.Cryptography;
using System.Text.Json;

namespace NexusPipeline.Extensions.GameCheckIn;

internal interface ICheckInExecutionPorts
{
    ICheckInEffects Effects(Guid taskId, string platform, long expectedSecretRevision);
    ValueTask<bool> IsStoppedAsync(Guid taskId, Guid runId, Guid attemptId, CancellationToken cancellationToken);
}
internal sealed class CheckInInterrupted(bool unknown) : OperationCanceledException
{ internal bool Unknown { get; } = unknown; }
internal sealed class CheckInProtocols(ICheckInNetwork network, ICheckInExecutionPorts ports, ICheckInPassportDevice devices, TimeProvider clock)
{
    internal async Task<CheckInGameResult> SignAsync(CheckInTask task, string platform, string game, CheckInCredentialRead credential,
        DateOnly localDate, CancellationToken cancellationToken)
    {
        var effects = new ObservedEffects(ports.Effects(task.Id, platform, credential.Revision));
        try
        {
            var result = platform switch {
                "cn" or "os" => await new HoyoCheckIn(network, effects, clock).SignAsync(platform, game, credential.Material!, task.Protocol.CnDeviceId.ToString("D"), cancellationToken),
                "skland" or "skport" => await new PassportCheckIn(network, effects, devices, clock).SignAsync(platform, game, credential.Material!, cancellationToken),
                "kuro" => await new KuroCheckIn(network, effects).SignAsync(game, credential.Material!, task.Protocol.KuroDeviceId.ToString("D"),
                    task.Protocol.KuroDistinctId.ToString("D"), localDate, cancellationToken),
                "tajiduo" => await new TajiduoCheckIn(network, effects, clock).SignAsync(credential.Material!, cancellationToken),
                _ => throw new CheckInFailure("checkin_platform_unknown") };
            return effects.Uncertain && !result.Success ? result with { EffectState = "unknown" } : result;
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        { throw new CheckInInterrupted(effects.Uncertain || error is CheckInInterrupted { Unknown: true }); }
    }
    private sealed class ObservedEffects(ICheckInEffects inner) : ICheckInEffects
    {
        private readonly HashSet<string> uncertain = [];
        internal bool Uncertain => uncertain.Count > 0;
        public async ValueTask<CheckInEffectLease> BeginGameAsync(string platform, string gameCode, CancellationToken cancellationToken)
        { var lease = await inner.BeginGameAsync(platform, gameCode, cancellationToken); if (lease.State is "unknown" or "busy") uncertain.Add(lease.Id); return lease; }
        public async ValueTask GameConfirmedAsync(CheckInEffectLease lease, CancellationToken cancellationToken)
        { await inner.GameConfirmedAsync(lease, cancellationToken); uncertain.Remove(lease.Id); }
        public async ValueTask<CheckInEffectLease> AcquireAsync(CheckInEffectScope scope, CancellationToken cancellationToken)
        { var lease = await inner.AcquireAsync(scope, cancellationToken); if (lease.State is "unknown" or "busy") uncertain.Add(lease.Id); return lease; }
        public ValueTask SubmittedAsync(CheckInEffectLease lease, CancellationToken cancellationToken)
        { uncertain.Add(lease.Id); return inner.SubmittedAsync(lease, cancellationToken); }
        public async ValueTask ConfirmedAsync(CheckInEffectLease lease, string evidenceCode, CancellationToken cancellationToken)
        { await inner.ConfirmedAsync(lease, evidenceCode, cancellationToken); uncertain.Remove(lease.Id); }
    }
}

internal sealed class CheckInClients(CancellationToken scopeLifetime) : IDisposable
{
    private sealed record Entry(CancellationToken HostLifetime, CancellationTokenSource Combined);
    private readonly Guid scopeId = Guid.NewGuid();
    private readonly Dictionary<Guid, Entry> clients = [];
    private bool disposed;
    internal CheckInClient Get(Guid? id, CancellationToken hostLifetime)
    {
        if (id is null || id == Guid.Empty || !hostLifetime.CanBeCanceled) throw new CheckInFailure("client_session_required");
        hostLifetime.ThrowIfCancellationRequested(); scopeLifetime.ThrowIfCancellationRequested();
        lock (clients)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (var old in clients.Where(pair => pair.Value.Combined.IsCancellationRequested).Select(pair => pair.Key).ToArray())
            { clients[old].Combined.Dispose(); clients.Remove(old); }
            if (!clients.TryGetValue(id.Value, out var entry))
            {
                if (clients.Count >= 256) throw new CheckInFailure("client_session_limit");
                entry = new(hostLifetime, CancellationTokenSource.CreateLinkedTokenSource(hostLifetime, scopeLifetime)); clients.Add(id.Value, entry);
            }
            if (entry.HostLifetime != hostLifetime) throw new CheckInFailure("client_session_required");
            return new(scopeId, id.Value, entry.Combined.Token);
        }
    }
    public void Dispose()
    {
        lock (clients)
        { if (disposed) return; disposed = true; foreach (var entry in clients.Values) CheckInCancellation.Stop(entry.Combined); clients.Clear(); }
    }
}

internal sealed class SklandDeviceProvider(ICheckInNetwork network, TimeProvider clock) : ICheckInPassportDevice, IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? cached;
    private bool disposed;
    public async ValueTask<string> GetAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (cached is not null) return cached;
            using var rsa = RSA.Create(); rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(SklandDeviceCodec.PublicKey), out _);
            var profile = SklandDeviceCodec.Profile(clock.GetUtcNow(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var body = SklandDeviceCodec.Request(profile, Guid.NewGuid().ToByteArray(), rsa);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["User-Agent"] = SklandDeviceCodec.UserAgent,
                ["Origin"] = "https://www.skland.com", ["Referer"] = "https://www.skland.com/" };
            using var response = await CheckInHttp.ReadAsync(network, new(new("https://fp-it.portal101.cn/deviceprofile/v4"), "POST", headers, body, "application/json"), cancellationToken);
            var code = CheckInJson.Property(response.RootElement, "code", JsonValueKind.Number);
            if (!code.TryGetInt32(out var value) || value != 1100) throw new CheckInFailure("checkin_device_unavailable");
            var device = CheckInJson.Property(CheckInJson.Property(response.RootElement, "detail", JsonValueKind.Object), "deviceId", JsonValueKind.String).GetString();
            if (!CredentialWebSession.Header(device, 16383)) throw new CheckInFailure("checkin_device_unavailable");
            cancellationToken.ThrowIfCancellationRequested(); cached = "B" + device; return cached;
        }
        finally { gate.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try { disposed = true; cached = null; }
        finally { gate.Release(); }
    }
}
