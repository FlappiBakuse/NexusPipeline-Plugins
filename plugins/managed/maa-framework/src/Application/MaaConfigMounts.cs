using NexusPipeline.Extensibility.Compilation;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaConfigMounts(ISelectedSource source, string instance)
{
    internal IReadOnlyList<SourceConfiguration> Metadata { get; } = source.Configurations.ToArray();

    internal void Require(string path) => Find(path);

    internal MaaConfigBinding Bind(string path, string sha)
    {
        var mount = Find(path);
        return new(path, mount.ResourceId, mount.Revision, sha, mount.Kind == SourceEntryKind.File ? "" : path[(mount.Path.Length + 1)..],
            mount.ContractRevision, mount.ContractSha256, mount.SnapshotSha256);
    }

    private SourceConfiguration Find(string path)
    {
        var mount = Metadata.SingleOrDefault(item => item.Kind == SourceEntryKind.File ? path == item.Path :
            path.StartsWith(item.Path + "/", StringComparison.Ordinal));
        if (mount is null || mount.RequiresInstance && mount.InstanceKey != instance)
            throw new MaaInputFailure("maa_saved_configuration_required:" + path);
        return mount;
    }
}
