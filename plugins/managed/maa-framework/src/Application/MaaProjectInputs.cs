using System.Text.Json;
using NexusPipeline.Extensibility.Execution;
using NexusPipeline.Extensibility.Protocol;

namespace NexusPipeline.Extensions.MaaFramework;

internal static class MaaProjectInputs
{
    internal static async Task<MaaWorkerProject> ReadAsync(ExecutionProjectReader reader, ExecutionProjectResponse manifest,
        CancellationToken cancellation, bool initialize)
    {
        if (manifest.RootIndex != "project" || manifest.AssetCount is not > 0 || manifest.View is null || manifest.Selection is null)
            throw new MaaInputFailure("maa_runtime_manifest_invalid");

        var asset = await FindBundleAsync();
        if (asset.SizeBytes is < 1 or > MaaCompilationBundle.MaximumBundleBytes)
            throw new MaaInputFailure("maa_runtime_plan_budget");
        var artifact = new byte[checked((int)asset.SizeBytes)];
        for (var offset = 0; offset < artifact.Length;)
        {
            var length = Math.Min(131072, artifact.Length - offset);
            var response = await reader.ReadAssetChunkAsync(asset.Name, offset, length, cancellation);
            if (response.Content.Length != length) throw new MaaInputFailure("maa_runtime_content_invalid");
            response.Content.CopyTo(artifact.AsMemory(offset, length));
            offset += length;
        }
        var view = JsonSerializer.SerializeToElement(manifest.View);
        var selection = manifest.Selection;
        return new(MaaRuntimePlan.Read(artifact, view, cancellation), selection.ConsumerExtensionId,
            selection.BindingId, selection.SelectedTaskIds, selection.ExecutionTaskIds, initialize,
            selection.RepetitionOffsets?.ToDictionary(item => item.TaskId, item => checked((int)item.CompletedRepetitions), StringComparer.Ordinal));

        async Task<ExecutionProjectResponseAssetsItem> FindBundleAsync()
        {
            for (long index = 0; index < manifest.AssetCount;)
            {
                var page = await reader.AssetsAsync(index, cancellation);
                if (page.Assets is not { Count: > 0 } rows) break;
                if (rows.FirstOrDefault(row => row.Name == "bundle-artifact") is { } bundle) return bundle;
                index += rows.Count;
            }
            throw new MaaInputFailure("maa_runtime_asset_missing");
        }
    }
}
