using System.Text.Json.Serialization;
using NexusPipeline.Extensibility.Frontend;
using NexusPipeline.Extensibility.Lifecycle;
using NexusPipeline.Extensibility.State;
using NexusPipeline.Extensibility.Networking;

namespace NexusPipeline.Extensions.GameActivities;

public sealed class GameActivitiesExtension(ExtensionActivationContext context) : IExtension, IExtensionFrontend
{
    private ActivityCoordinator? coordinator;
    public IReadOnlyList<FrontendOperation> Operations { get; } = [new("read-state", FrontendAccess.Read),
        new("read-feed", FrontendAccess.Read), new("read-cover", FrontendAccess.Read), new("read-cached-cover", FrontendAccess.Read),
        new("read-settings-result", FrontendAccess.Read), new("save-settings", FrontendAccess.Write), new("refresh-all", FrontendAccess.Write)];

    public async ValueTask ActivateAsync(IExtensionScope scope, CancellationToken cancellationToken)
    {
        if (coordinator is not null) throw new InvalidOperationException("activity_already_activated");
        var service = new ActivityCoordinator(new SdkActivityDocuments(context.Documents ?? throw new InvalidOperationException("activity_documents_required")),
            new SdkActivityNetwork(context.Http ?? throw new InvalidOperationException("activity_http_required")), TimeProvider.System,
            new SdkActivityImages(context.Documents, context.Images ?? throw new InvalidOperationException("activity_images_required")));
        var activation = context.Activation ?? throw new InvalidOperationException("activity_activation_required");
        await scope.OwnAsync(service);
        cancellationToken.ThrowIfCancellationRequested(); scope.Cancellation.ThrowIfCancellationRequested();
        coordinator = service; service.StartWhenReady(activation.WaitReadyAsync, scope.Cancellation);
    }
    public async ValueTask<FrontendResult> InvokeAsync(FrontendCall call, CancellationToken cancellationToken)
    {
        var service = coordinator ?? throw new InvalidOperationException("activity_not_activated");
        await service.WaitInitializedAsync(cancellationToken);
        object result;
        switch (call.Operation)
        {
            case "read-state": result = await service.StateAsync(cancellationToken); break;
            case "read-feed": result = await service.FeedAsync(ActivityJson.Read<FeedInput>(call.Payload).FeedId, cancellationToken); break;
            case "read-cached-cover":
                var cached = await service.CachedCoverAsync(ActivityJson.Read<CoverInput>(call.Payload).AssetId, cancellationToken);
                return new(cached.ContentType, cached.Bytes);
            case "read-cover":
                var image = await service.CoverAsync(ActivityJson.Read<CoverInput>(call.Payload).AssetId, cancellationToken);
                return new(image.ContentType, image.Bytes);
            case "read-settings-result":
                var id = ActivityJson.Read<SavedInput>(call.Payload).OperationId;
                if (id == Guid.Empty) throw new InvalidOperationException("activity_operation_id_required");
                var committed = await context.Documents!.ReadCommitAsync(id, cancellationToken);
                if (committed is not null) await service.ReloadSettingsAsync(cancellationToken);
                result = new { operationId = id, committed = committed is not null }; break;
            case "save-settings":
                var input = ActivityJson.Read<SaveInput>(call.Payload);
                await service.SaveAsync(OperationId(call), input.ExpectedRevision, input.Settings, cancellationToken);
                result = await service.StateAsync(cancellationToken); break;
            case "refresh-all":
                await service.RefreshAsync(OperationId(call), cancellationToken);
                result = await service.StateAsync(cancellationToken); break;
            default: throw new InvalidOperationException("activity_operation_unknown");
        }
        return new("application/json", ActivityJson.Bytes(result));
    }
    private static Guid OperationId(FrontendCall call) => call.OperationId is { } id && id != Guid.Empty ? id :
        throw new InvalidOperationException("activity_operation_id_required");
    private sealed record SavedInput([property: JsonRequired] Guid OperationId);
    private sealed record FeedInput([property: JsonRequired] string FeedId);
    private sealed record CoverInput([property: JsonRequired] string AssetId);
    private sealed record SaveInput([property: JsonRequired] long ExpectedRevision, [property: JsonRequired] ActivitySettings Settings);
}

internal sealed class SdkActivityDocuments(IExtensionDocuments documents) : IActivityDocuments
{
    public async ValueTask<ActivityDocument?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        var value = await documents.ReadAsync(name, cancellationToken);
        return value is null ? null : new(value.Revision, value.Json);
    }
    public async ValueTask<ActivityDocumentCommit> WriteAsync(Guid operationId, string name, long expectedRevision,
        ReadOnlyMemory<byte> json, CancellationToken cancellationToken)
    {
        var result = await documents.WriteAsync(operationId, name, expectedRevision, json, cancellationToken);
        return new(result.OperationId, result.Revision, result.Sha256, result.IsNew);
    }
}

internal sealed class SdkActivityNetwork(IExtensionHttp http) : IActivityNetwork
{
    private const int MaximumConcurrentHttpRequests = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim requests = new(MaximumConcurrentHttpRequests, MaximumConcurrentHttpRequests);
    public async ValueTask<ActivityResponse> GetAsync(Uri uri, int maximumBytes, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(RequestTimeout);
        await requests.WaitAsync(budget.Token);
        try
        {
            var result = await http.SendAsync(new(uri, "GET", new Dictionary<string, string>(), ReadOnlyMemory<byte>.Empty, null, maximumBytes), budget.Token);
            return new(result.StatusCode, result.Headers, result.Content);
        }
        finally { requests.Release(); }
    }
}
