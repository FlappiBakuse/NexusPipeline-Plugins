using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameActivities;
using NexusPipeline.Extensibility.State;
using NexusPipeline.Extensibility.Networking;
using System.Security.Cryptography;

internal sealed class TestClock : TimeProvider
{
    internal DateTimeOffset Now = DateTimeOffset.Parse("2026-10-25T12:00:00Z");
    public override DateTimeOffset GetUtcNow() => Now;
    internal void Advance(TimeSpan value) => Now += value;
}

internal sealed class TestDocuments : IActivityDocuments, IExtensionDocuments
{
    internal readonly Dictionary<string, ActivityDocument> Values = [];
    private readonly Dictionary<Guid, (string Name, long Expected, byte[] Json, ActivityDocumentCommit Commit)> commits = [];
    internal int Writes;
    internal bool LoseReply;
    internal Action<string>? BeforeRead;
    internal Action<string>? BeforeWrite;
    internal Func<DocumentCommit, DocumentCommit>? RewriteReceipt;
    public ValueTask<ActivityDocument?> ReadAsync(string name, CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); BeforeRead?.Invoke(name); lock (Values) return ValueTask.FromResult(Values.GetValueOrDefault(name)); }
    public ValueTask<ActivityDocumentCommit> WriteAsync(Guid id, string name, long expected, ReadOnlyMemory<byte> json, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeforeWrite?.Invoke(name);
        lock (Values)
        {
            if (commits.TryGetValue(id, out var replay))
            {
                if (replay.Name != name || replay.Expected != expected || !replay.Json.AsSpan().SequenceEqual(json.Span)) throw new InvalidOperationException("operation_mismatch");
                return ValueTask.FromResult(replay.Commit with { IsNew = false });
            }
            var revision = Values.GetValueOrDefault(name)?.Revision ?? 0;
            if (revision != expected) throw new InvalidOperationException("revision_conflict");
            if (json.Length > 1048576) throw new InvalidOperationException("document_too_large");
            var commit = new ActivityDocumentCommit(id, revision + 1, ActivityTimes.Hash(Encoding.UTF8.GetString(json.Span)), true);
            Values[name] = new(commit.Revision, json.ToArray()); commits[id] = (name, expected, json.ToArray(), commit); Writes++;
            if (LoseReply) { LoseReply = false; throw new IOException("lost_reply"); }
            return ValueTask.FromResult(commit);
        }
    }
    async ValueTask<ExtensionDocument?> IExtensionDocuments.ReadAsync(string name, CancellationToken cancellationToken)
    { var value = await ReadAsync(name, cancellationToken); return value is null ? null : new(value.Revision, ActivityTimes.Hash(Encoding.UTF8.GetString(value.Json.Span)), value.Json); }
    async ValueTask<DocumentCommit> IExtensionDocuments.WriteAsync(Guid operationId, string name, long expectedRevision, ReadOnlyMemory<byte> json, CancellationToken cancellationToken)
    {
        var result = await WriteAsync(operationId, name, expectedRevision, json, cancellationToken);
        var receipt = new DocumentCommit(result.OperationId, result.Revision, result.Sha256, result.IsNew);
        return RewriteReceipt?.Invoke(receipt) ?? receipt;
    }
    ValueTask<DocumentCommit?> IExtensionDocuments.ReadCommitAsync(Guid operationId, CancellationToken cancellationToken)
    {
        lock (Values) return ValueTask.FromResult(commits.TryGetValue(operationId, out var value) ?
            new DocumentCommit(value.Commit.OperationId, value.Commit.Revision, value.Commit.Sha256, false) : null);
    }
}

internal sealed class TestNetwork : IActivityNetwork, IExtensionHttp
{
    internal Func<Uri, CancellationToken, Task<ActivityResponse>> Handler = (_, _) => Task.FromResult(Feed());
    internal readonly List<Uri> Calls = [];
    internal int MaximumBytes;
    internal int Active, MaximumActive;
    public async ValueTask<ActivityResponse> GetAsync(Uri uri, int maximumBytes, CancellationToken cancellationToken)
    {
        lock (Calls) { Calls.Add(uri); Active++; MaximumActive = Math.Max(MaximumActive, Active); }
        MaximumBytes = maximumBytes;
        try { return await Handler(uri, cancellationToken); }
        finally { lock (Calls) Active--; }
    }
    async ValueTask<ExtensionHttpResponse> IExtensionHttp.SendAsync(ExtensionHttpRequest request, CancellationToken cancellationToken)
    {
        Check.That(request.Method == "GET" && request.Content.Length == 0 && request.Headers.Count == 0);
        var value = await GetAsync(request.Address, request.MaximumResponseBytes, cancellationToken);
        return new(value.StatusCode, value.Headers, value.Content);
    }
    internal static ActivityResponse Feed(string version = "1", string activities = "[]", string cover = "") =>
        new(200, new Dictionary<string, string[]>(), Encoding.UTF8.GetBytes("{\"version\":\"" + version + "\",\"cover\":\"" + cover + "\",\"activities\":" + activities + "}"));
    internal static ActivityResponse Image(byte[] bytes, string mime = "image/png") => new(200, new Dictionary<string, string[]> { ["Content-Type"] = [mime] }, bytes);
}

internal static class TestActivity
{
    internal static ActivitySettings Select(params string[] games) => new ActivitySettings { SelectedGames = games };
    internal static async Task<JsonElement> State(ActivityCoordinator service) => Check.Element(await service.StateAsync(default));
    internal static async Task Idle(ActivityCoordinator service)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        { if (!(await State(service)).GetProperty("refreshing").GetBoolean()) return; await Task.Delay(5); }
        throw new TimeoutException("refresh_did_not_finish");
    }
    internal static ActivityCache Cache(TestDocuments docs, string file = "ba-cn") => ActivityJson.Read<ActivityCache>(docs.Values["feed-" + file].Json);
}

internal sealed class TestImages(TestDocuments documents) : IExtensionImages
{
    internal readonly Dictionary<string, ExtensionImageContent> Assets = [];
    internal int Lists, Reads;
    private readonly Dictionary<string, string[]> references = [];
    public ValueTask<IReadOnlyList<ExtensionImageInfo>> ListAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lists++;
        return ValueTask.FromResult<IReadOnlyList<ExtensionImageInfo>>((references.GetValueOrDefault(name) ?? []).Select(id => Assets[id].Info).ToArray());
    }
    public ValueTask<ExtensionImageContent> ReadAsync(string id, CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); Reads++; return ValueTask.FromResult(Assets[id]); }
    public async ValueTask<DocumentCommit> WriteAsync(Guid operation, string name, long expected, ReadOnlyMemory<byte> json,
        IReadOnlyList<string> ids, ExtensionImageInput? addition, CancellationToken cancellationToken)
    {
        Check.That(ids.Count <= 32 && ids.Distinct().Count() == ids.Count);
        var image = addition is null ? null : new ExtensionImageContent(new(Convert.ToHexStringLower(SHA256.HashData(addition.Content.Span)),
            addition.ContentType, addition.Content.Length, 1, 1), addition.Content.ToArray());
        Check.That(image is null || ids.Contains(image.Info.Id));
        Check.That(ids.All(id => Assets.ContainsKey(id) || id == image?.Info.Id));
        var commit = await ((IExtensionDocuments)documents).WriteAsync(operation, name, expected, json, cancellationToken);
        if (image is not null) Assets[image.Info.Id] = image;
        references[name] = ids.ToArray();
        foreach (var id in Assets.Keys.Where(id => !references.Values.Any(values => values.Contains(id))).ToArray()) Assets.Remove(id);
        return commit;
    }
}
