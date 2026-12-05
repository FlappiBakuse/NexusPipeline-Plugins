using NexusPipeline.Extensibility.Protocol;
using NexusPipeline.Extensibility.Execution;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaFrozenResources : IDisposable
{
    private readonly MaaInputLease held = new();
    private readonly Action requireWorkspace;
    private readonly Dictionary<string, (long Bytes, string Sha256)> files = new(StringComparer.Ordinal);
    internal IReadOnlyList<string> Directories { get; }
    internal string ProjectRoot { get; }
    private MaaFrozenResources(Action requireWorkspace, string root, string[] directories)
    {
        this.requireWorkspace = requireWorkspace;
        ProjectRoot = Path.Combine(root, "project");
        Directories = Array.AsReadOnly(directories);
    }

    internal static async Task<MaaFrozenResources> CreateAsync(IMaaResourceSource source, ExecutionProjectResponse manifest, string fingerprint,
        IReadOnlyList<string> resourcePaths, string root, Action requireWorkspace, CancellationToken cancellation, bool programInputs)
    {
        if (manifest.Kind != "manifest" || manifest.Fingerprint != fingerprint || manifest.ReadOnlyResources is not { Paths: not null } grant ||
            resourcePaths.Count is < 1 or > 8 || resourcePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != resourcePaths.Count ||
            !resourcePaths.SequenceEqual(grant.Paths, StringComparer.Ordinal) || manifest.Trees is null ||
            manifest.Trees.Count != (programInputs ? 1 : 0))
            throw Invalid();
        cancellation.ThrowIfCancellationRequested();
        requireWorkspace(); MaaNativePath.Capture(root, true);
        var sourceRoot = MaaNativePath.Capture(grant.SourceRoot, true);
        var prefix = Path.TrimEndingDirectorySeparator(sourceRoot) + Path.DirectorySeparatorChar;
        var directories = resourcePaths.Select(relative => {
            Relative(relative);
            var path = MaaNativePath.Capture(Path.Combine(sourceRoot, relative.Replace('/', Path.DirectorySeparatorChar)), true);
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path : throw Invalid();
        }).ToArray();
        var result = new MaaFrozenResources(requireWorkspace, root, directories);
        try
        {
            if (programInputs)
            {
                var tree = manifest.Trees[0];
                if (tree.Name != "program-input" || tree.Path != "" || tree.EntryCount is < 1 or > 4096) throw Invalid();
                result.held.Create(result.ProjectRoot);
                await result.CopyProgramsAsync(source, fingerprint, tree, cancellation).ConfigureAwait(false);
            }
            result.RequireCurrent(); return result;
        }
        catch { result.Dispose(); throw; }
    }

    private async Task CopyProgramsAsync(IMaaResourceSource source, string fingerprint, ExecutionProjectResponseTreesItem tree,
        CancellationToken cancellation)
    {
        var entries = new Dictionary<string, ExecutionProjectResponseEntriesItem>(StringComparer.OrdinalIgnoreCase);
        for (long position = 0; position < tree.EntryCount;)
        {
            RequireCurrent(); cancellation.ThrowIfCancellationRequested();
            var page = await source.TreeAsync(tree.Name, position, cancellation).ConfigureAwait(false);
            if (page.Kind != "tree" || page.Fingerprint != fingerprint || page.Index != position || page.Entries is not { Count: > 0 and <= 16 } ||
                page.Entries.Count != Math.Min(16, tree.EntryCount - position)) throw Invalid();
            foreach (var item in page.Entries)
            {
                if (!entries.TryAdd(item.Path, item)) throw Invalid();
                if (item.Path.Length != 0) Relative(item.Path);
                if (item.Kind == "directory" ? item.SizeBytes != 0 || item.Sha256 is not null :
                    item.Kind != "file" || item.SizeBytes is < 0 or > 1073741824 || !Digest(item.Sha256)) throw Invalid();
            }
            position += page.Entries.Count;
        }
        if (!entries.TryGetValue("", out var root) || root.Kind != "directory") throw Invalid();
        foreach (var item in entries.Values.Where(item => item.Path.Length > 0))
        {
            var slash = item.Path.LastIndexOf('/'); var parent = slash < 0 ? "" : item.Path[..slash];
            if (!entries.TryGetValue(parent, out var ancestor) || ancestor.Kind != "directory" || ancestor.Path != parent) throw Invalid();
        }
        long totalBytes = 0;
        foreach (var item in entries.Values.Where(item => item.Path.Length > 0).OrderBy(item => item.Path.Count(character => character == '/')).ThenBy(item => item.Path, StringComparer.Ordinal))
        {
            RequireCurrent(); cancellation.ThrowIfCancellationRequested();
            var path = Path.Combine(ProjectRoot, item.Path.Replace('/', Path.DirectorySeparatorChar));
            if (item.Kind == "directory") held.Create(path);
            else
            {
                totalBytes = checked(totalBytes + item.SizeBytes); if (totalBytes > 1073741824) throw Invalid();
                await FileAsync(source, fingerprint, tree.Name, item, path, cancellation).ConfigureAwait(false);
                files.Add(item.Path, (item.SizeBytes, item.Sha256!));
            }
        }
    }

    private async Task FileAsync(IMaaResourceSource source, string fingerprint, string tree,
        ExecutionProjectResponseEntriesItem entry, string destination, CancellationToken cancellation)
    {
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
        {
            for (long offset = 0; offset < entry.SizeBytes;)
            {
                cancellation.ThrowIfCancellationRequested();
                var maximum = checked((int)Math.Min(131072, entry.SizeBytes - offset));
                var response = await source.FileAsync(tree, entry.Path, offset, maximum, cancellation).ConfigureAwait(false);
                RequireCurrent(); cancellation.ThrowIfCancellationRequested();
                if (response.Kind != "file" || response.Fingerprint != fingerprint || response.Offset != offset ||
                    response.SizeBytes != entry.SizeBytes || response.Sha256 != entry.Sha256) throw Invalid();
                var bytes = response.Content;
                if (bytes.Length != maximum) throw Invalid();
                await output.WriteAsync(bytes, cancellation).ConfigureAwait(false); offset += bytes.Length;
            }
            await output.FlushAsync(cancellation).ConfigureAwait(false);
        }
        RequireCurrent(); cancellation.ThrowIfCancellationRequested();
        held.HoldVerifiedFile(destination, entry.SizeBytes, entry.Sha256!);
    }

    private static void Relative(string path)
    {
        MaaSourceSet.Normalize(path);
        foreach (var part in path.Split('/'))
        {
            var stem = part.Split('.')[0].ToUpperInvariant();
            if (part.Length > 255 || part.Any(character => "<>\"|?*".Contains(character)) ||
                stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && stem[3] is >= '1' and <= '9' && stem[..3] is "COM" or "LPT") throw Invalid();
        }
    }
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    internal void RequireCurrent() { requireWorkspace(); held.RequireCurrent(); }
    internal (long Bytes, string Sha256) File(string relative)
    {
        RequireCurrent(); Relative(relative);
        return files.TryGetValue(relative, out var value) ? value : throw Invalid();
    }
    public void Dispose() => held.Dispose();
    private static IOException Invalid() => new("maa_resource_input_unbound");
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
