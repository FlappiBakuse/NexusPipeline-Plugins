using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using NexusPipeline.Extensibility.State;

internal sealed class FixtureStore : IExtensionDocuments, IExtensionImages
{
    private readonly Dictionary<string, ExtensionDocument> documents = [];
    private readonly Dictionary<string, ExtensionImageContent> images = [];
    private readonly Dictionary<Guid, DocumentCommit> commits = [];

    internal static FixtureStore Read(string id, string mode, int? imageCount = null)
    {
        var folder = Path.Combine("plugins", "managed", id, "debug-fixtures");
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, mode + ".json")));
        var envelope = fixture.RootElement;
        Require(envelope.GetProperty("format").GetString() == "nexus.extension.debug-fixtures" &&
            envelope.GetProperty("version").GetInt32() == 1 && envelope.GetProperty("extensionId").GetString() == id, id + "/envelope");
        var store = new FixtureStore();
        foreach (var entry in envelope.GetProperty("documents").EnumerateArray())
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(entry.GetProperty("content"));
            store.documents.Add(entry.GetProperty("name").GetString()!, new(1, Digest(data), data));
        }
        foreach (var entry in envelope.GetProperty("images").EnumerateArray())
        {
            var data = File.ReadAllBytes(Path.Combine(folder, entry.GetProperty("file").GetString()!));
            var assetId = entry.GetProperty("assetId").GetString()!;
            Require(assetId == Digest(data), id + "/image digest");
            store.images.Add(assetId, new(new(assetId, entry.GetProperty("contentType").GetString()!, data.Length, 160, 90), data));
        }
        Require(imageCount is null || store.images.Count == imageCount, id + "/image count");
        return store;
    }

    internal static void Require(bool valid, string assertion)
    {
        if (!valid) throw new InvalidOperationException(assertion);
    }

    internal static T Unused<T>() where T : class => DispatchProxy.Create<T, UnusedPort>();
    private static string Digest(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public ValueTask<ExtensionDocument?> ReadAsync(string name, CancellationToken cancellationToken) =>
        ValueTask.FromResult(documents.GetValueOrDefault(name));
    public ValueTask<DocumentCommit?> ReadCommitAsync(Guid operationId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(commits.GetValueOrDefault(operationId));
    public ValueTask<DocumentCommit> WriteAsync(Guid operationId, string name, long expectedRevision, ReadOnlyMemory<byte> json,
        CancellationToken cancellationToken)
    {
        Require((documents.GetValueOrDefault(name)?.Revision ?? 0) == expectedRevision, "document CAS");
        var commit = new DocumentCommit(operationId, expectedRevision + 1, Digest(json.Span), true);
        commits.Add(operationId, commit);
        documents[name] = new(commit.Revision, commit.Sha256, json.ToArray());
        return ValueTask.FromResult(commit);
    }

    ValueTask<ExtensionImageContent> IExtensionImages.ReadAsync(string id, CancellationToken cancellationToken) =>
        ValueTask.FromResult(images[id]);
    public ValueTask<IReadOnlyList<ExtensionImageInfo>> ListAsync(string name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ExtensionImageInfo>>(images.Values.Select(image => image.Info).ToArray());
    public ValueTask<DocumentCommit> WriteAsync(Guid operationId, string name, long expectedRevision, ReadOnlyMemory<byte> json,
        IReadOnlyList<string> imageIds, ExtensionImageInput? addition, CancellationToken cancellationToken)
    {
        Require(addition is null && imageIds.All(images.ContainsKey), "fixture image references");
        return WriteAsync(operationId, name, expectedRevision, json, cancellationToken);
    }
}

public class UnusedPort : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        throw new InvalidOperationException("Unexpected SDK call: " + method?.Name);
}
