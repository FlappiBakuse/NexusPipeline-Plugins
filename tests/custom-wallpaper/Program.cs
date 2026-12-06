using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using NexusPipeline.Extensibility.Assets;
using NexusPipeline.Extensibility.Frontend;
using NexusPipeline.Extensibility.Lifecycle;
using NexusPipeline.Extensibility.Media;
using NexusPipeline.Extensibility.Notifications;
using NexusPipeline.Extensibility.Scheduling;
using NexusPipeline.Extensibility.Secrets;
using NexusPipeline.Extensibility.State;
using NexusPipeline.Extensions.CustomWallpaper;

var store = new WallpaperStore();
var context = new ExtensionActivationContext(Unused<IScheduleRegistrationPort>(), Unused<IExtensionSecretPort>(),
    Unused<INotificationSubmissionPort>(), Unused<IMediaPreviewRegistrationPort>(), Unused<IRunScreenshotPort>(),
    Unused<IExtensionPackageAssets>(), Unused<IExtensionRuntimeOutputs>(), documents: store, images: store);
await using var service = new WallpaperService(context);
var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
var upload = await service.InvokeAsync(new("upload-asset", Guid.NewGuid(), "fixture", true, png)
    { FileName = "wallpaper.png", ContentType = "image/png" }, default);
using var uploaded = JsonDocument.Parse(upload.Content);
var assetId = uploaded.RootElement.GetProperty("assets")[0].GetProperty("id").GetString()!;
var stale = uploaded.RootElement.GetProperty("revision").GetInt64();
using var palette = await Invoke("save-palette", new { id = assetId, palette = new Dictionary<string, string> { ["--accent"] = "#123456" } });
var revision = palette.RootElement.GetProperty("revision").GetInt64();
Assert(revision == stale + 1);
try
{
    using var rejected = await Invoke("save-settings", new { revision = stale, patch = new { enabled = true } });
    throw new InvalidOperationException("Expected stale wallpaper settings to be rejected");
}
catch (IOException error) when (error.Message == "wallpaper_revision_conflict")
{
    Assert(store.Document?.Revision == revision);
}
using var saved = await Invoke("save-settings", new { revision, patch = new { enabled = true } });
Assert(saved.RootElement.GetProperty("revision").GetInt64() == revision + 1);
Assert(saved.RootElement.GetProperty("enabled").GetBoolean());
Assert(saved.RootElement.GetProperty("assets")[0].GetProperty("palette").GetProperty("--accent").GetString() == "#123456");
await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(new[]
{ new { name = "stale-settings-retry-preserves-palette", status = "PASS" } }));
Console.WriteLine("1 case");

async ValueTask<JsonDocument> Invoke(string operation, object input)
{
    var result = await service.InvokeAsync(new FrontendCall(operation, Guid.NewGuid(), "fixture", true,
        JsonSerializer.SerializeToUtf8Bytes(input)), default);
    return JsonDocument.Parse(result.Content);
}
static T Unused<T>() where T : class => DispatchProxy.Create<T, UnusedPort>();
static void Assert(bool value) { if (!value) throw new InvalidOperationException("wallpaper_assertion_failed"); }

public class UnusedPort : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        throw new InvalidOperationException("Unexpected SDK call: " + method?.Name);
}

internal sealed class WallpaperStore : IExtensionDocuments, IExtensionImages
{
    private ExtensionImageInfo? _image;
    internal ExtensionDocument? Document { get; private set; }

    public ValueTask<ExtensionDocument?> ReadAsync(string name, CancellationToken cancellationToken) => ValueTask.FromResult(Document);
    public ValueTask<DocumentCommit?> ReadCommitAsync(Guid operationId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected commit read");
    public ValueTask<DocumentCommit> WriteAsync(Guid operationId, string name, long expectedRevision, ReadOnlyMemory<byte> json,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Expected image and settings CAS");
    public ValueTask<IReadOnlyList<ExtensionImageInfo>> ListAsync(string documentName, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ExtensionImageInfo>>(_image is null ? [] : [_image]);
    ValueTask<ExtensionImageContent> IExtensionImages.ReadAsync(string imageId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected image content read");
    public ValueTask<DocumentCommit> WriteAsync(Guid operationId, string documentName, long expectedRevision, ReadOnlyMemory<byte> json,
        IReadOnlyList<string> imageIds, ExtensionImageInput? addition, CancellationToken cancellationToken)
    {
        if (expectedRevision != (Document?.Revision ?? 0)) throw new InvalidOperationException("Unexpected document revision");
        if (addition is not null) _image = new(imageIds.Single(), addition.ContentType, addition.Content.Length, 1, 1);
        var digest = Convert.ToHexStringLower(SHA256.HashData(json.Span));
        Document = new(expectedRevision + 1, digest, json.ToArray());
        return ValueTask.FromResult(new DocumentCommit(operationId, Document.Revision, digest, true));
    }
}
