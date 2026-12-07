using NexusPipeline.Extensibility.Execution;
using NexusPipeline.Extensibility.Protocol;
using System.Text.Json.Nodes;
using System.Text.Json;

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

internal sealed class MaaWorkerProject
{
    private readonly string[] selected;
    private readonly string[] business;
    private readonly string[] native;
    private readonly string[] preparation;
    private readonly Dictionary<string, int> completed = new(StringComparer.Ordinal);
    internal MaaRuntimePlan Plan { get; }
    internal string ConsumerExtensionId { get; }
    internal Guid BindingId { get; }
    internal bool IsInitialization { get; }
    internal IReadOnlyList<string> InitializationOccurrences => IsInitialization ? selected.ToArray() : [];
    internal IReadOnlyList<string> PreparationOccurrences => IsInitialization ? [] : preparation.ToArray();
    internal MaaWorkerProject(MaaRuntimePlan plan, string consumerExtensionId, string bindingId, IReadOnlyList<string> selectedTaskIds,
        IReadOnlyList<string>? executionTaskIds, bool initialize,
        IReadOnlyDictionary<string, int>? repetitionOffsets)
    {
        if (consumerExtensionId is not { Length: > 0 and <= 80 } || consumerExtensionId[0] is not (>= 'a' and <= 'z') ||
            consumerExtensionId.Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) ||
            !Guid.TryParseExact(bindingId, "D", out var binding) || binding == Guid.Empty)
            throw new MaaInputFailure("maa_runtime_consumer_unbound");
        business = selectedTaskIds.ToArray(); selected = (executionTaskIds ?? selectedTaskIds).ToArray();
        if (business.Length != selected.Length || business.Length is < 1 or > 4096 ||
            business.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 120 || id.Any(char.IsControl)) ||
            business.Distinct(StringComparer.Ordinal).Count() != business.Length) throw new MaaInputFailure("maa_runtime_selection_invalid");
        Plan = plan; ConsumerExtensionId = consumerExtensionId; BindingId = binding;
        IsInitialization = initialize;
        var programs = plan.Programs.Where(program => program.Kind == "pretask").Select(program => program.OccurrenceId).ToArray();
        preparation = programs.Where(selected.Contains).ToArray();
        native = selected.Where(id => !programs.Contains(id, StringComparer.Ordinal)).ToArray();
        if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Length)
            throw new MaaInputFailure("maa_runtime_selection_invalid");
        if (initialize)
        {
            var expected = plan.Programs.Where(program => program.Kind == "pretask").Select(program => program.OccurrenceId);
            if (!selected.SequenceEqual(expected) || !business.SequenceEqual(selected))
                throw new MaaInputFailure("maa_initialization_selection_unbound");
        }
        else
        {
            if (!selected.Take(preparation.Length).SequenceEqual(preparation))
                throw new MaaInputFailure("maa_runtime_preparation_order_invalid");
            _ = plan.Select(native);
        }
        foreach (var offset in repetitionOffsets ?? new Dictionary<string, int>())
        {
            var index = Array.IndexOf(business, offset.Key);
            var task = index < 0 ? null : Tasks.SingleOrDefault(task => task.OccurrenceId == selected[index]);
            if (initialize || task is null || offset.Value < 0 || offset.Value >= task.RepeatCount ||
                !completed.TryAdd(task.OccurrenceId, offset.Value)) throw new MaaInputFailure("maa_runtime_repetition_unbound");
        }
    }
    internal MaaCompiledTask[] Tasks => IsInitialization ? [] : Plan.Select(native);
    internal int CompletedRepetitions(string occurrenceId) => completed.GetValueOrDefault(occurrenceId);
    internal string BusinessId(string occurrenceId)
    {
        var index = Array.IndexOf(selected, occurrenceId);
        return index < 0 ? throw new MaaInputFailure("maa_runtime_selection_unmapped") : business[index];
    }
}

internal static class MaaWorkerPolicy
{
    internal static void Require(MaaWorkerProject project, string targetKind)
    {
        var plan = project.Plan;
        if (project.IsInitialization)
        {
            if (targetKind != "" || project.InitializationOccurrences.Count == 0)
                throw new MaaInputFailure("maa_initialization_selection_unbound");
            return;
        }
        var controller = plan.Controller;
        if (targetKind == "android" && MaaJson.Required(controller, "type") == "Adb")
        {
            if (controller["adb"] is not null && controller["adb"] is not JsonObject { Count: 0 })
                throw new MaaInputFailure("maa_controller_methods_unavailable");
        }
        else if (targetKind != "pc" || MaaJson.Required(controller, "type") != "Win32" || controller["win32"] is not JsonObject win32 ||
            MaaJson.Required(win32, "screencap") is not ("PrintWindow" or "GDI" or "ScreenDC" or "FramePool") ||
            MaaJson.Required(win32, "mouse") is not ("SendMessage" or "PostMessage" or "SendMessageWithCursorPos" or "Seize") ||
            MaaJson.Required(win32, "keyboard") is not ("SendMessage" or "PostMessage" or "SendMessageWithCursorPos" or "Seize")) throw new MaaInputFailure("maa_controller_methods_unavailable");
        if (project.Tasks.Any(task => task.Kind is not ("native" or "mfa-wait"))) throw new MaaInputFailure("maa_task_kind_unavailable");
    }
}
