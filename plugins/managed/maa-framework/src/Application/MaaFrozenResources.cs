using System.Security.Cryptography;
using NexusPipeline.Extensibility.Protocol;
using NexusPipeline.Extensibility.Execution;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaFrozenResources(string projectRoot, IReadOnlyList<string> directories)
{
    private readonly Dictionary<string, (long Bytes, string Sha256)> files = new(StringComparer.Ordinal);
    internal IReadOnlyList<string> Directories { get; } = directories;
    internal string ProjectRoot { get; } = projectRoot;

    internal static async Task<MaaFrozenResources> CreateAsync(IMaaResourceSource source, ExecutionProjectResponse manifest,
        IReadOnlyList<string> resourcePaths, string root, CancellationToken cancellation, bool programInputs)
    {
        var grant = manifest.ReadOnlyResources ?? throw new IOException("maa_resource_input_unbound");
        if (!resourcePaths.SequenceEqual(grant.Paths, StringComparer.Ordinal))
            throw new IOException("maa_resource_input_unbound");
        var sourceRoot = MaaNativePath.Capture(grant.SourceRoot, true);
        var directories = resourcePaths.Select(relative => MaaNativePath.Capture(
            Path.Combine(sourceRoot, MaaSourceSet.Normalize(relative)), true)).ToArray();
        var result = new MaaFrozenResources(Path.Combine(root, "project"), directories);
        if (programInputs)
        {
            var tree = manifest.Trees?.Single(item => item.Name == "program-input") ?? throw new IOException("maa_program_tree_missing");
            Directory.CreateDirectory(result.ProjectRoot);
            for (long index = 0; index < tree.EntryCount;)
            {
                var page = await source.TreeAsync(tree.Name, index, cancellation);
                if (page.Entries is not { Count: > 0 } entries) throw new IOException("maa_program_tree_incomplete");
                foreach (var entry in entries)
                {
                    if (entry.Path == "") continue;
                    await result.CopyAsync(source, tree.Name, entry, cancellation);
                }
                index += entries.Count;
            }
        }
        return result;
    }

    private async Task CopyAsync(IMaaResourceSource source, string tree, ExecutionProjectResponseEntriesItem entry, CancellationToken cancellation)
    {
        var path = Resolve(entry.Path);
        if (entry.Kind == "directory")
        {
            Directory.CreateDirectory(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        for (long offset = 0; offset < entry.SizeBytes;)
        {
            var size = (int)Math.Min(131072, entry.SizeBytes - offset);
            var chunk = await source.FileAsync(tree, entry.Path, offset, size, cancellation);
            if (chunk.Content.Length != size) throw new IOException("maa_program_file_incomplete");
            await output.WriteAsync(chunk.Content, cancellation);
            offset += size;
        }
        files.Add(entry.Path, (entry.SizeBytes, entry.Sha256!));
    }

    private string Resolve(string path) => Path.Combine(ProjectRoot, MaaSourceSet.Normalize(path));

    internal (long Bytes, string Sha256) File(string path) => files[path];

    internal string VerifyProgram(string path)
    {
        var proof = File(path);
        var full = MaaNativePath.Capture(Resolve(path), false);
        using var stream = System.IO.File.OpenRead(full);
        if (stream.Length != proof.Bytes || Convert.ToHexStringLower(SHA256.HashData(stream)) != proof.Sha256)
            throw new IOException("maa_program_input_changed");
        return full;
    }
}

internal interface IMaaResourceSource
{
    Task<ExecutionProjectResponse> TreeAsync(string name, long index, CancellationToken cancellation);
    Task<ExecutionProjectChunk> FileAsync(string name, string path, long offset, int maximum, CancellationToken cancellation);
}

internal sealed class MaaResourceSource(ExecutionProjectReader reader) : IMaaResourceSource
{
    public Task<ExecutionProjectResponse> TreeAsync(string name, long index, CancellationToken cancellation) => reader.TreeAsync(name, index, cancellation);
    public Task<ExecutionProjectChunk> FileAsync(string name, string path, long offset, int maximum, CancellationToken cancellation) =>
        reader.ReadFileChunkAsync(name, path, offset, maximum, cancellation);
}
