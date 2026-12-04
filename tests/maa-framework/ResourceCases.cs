using System.Security.Cryptography;
using NexusPipeline.Extensibility.Execution;
using NexusPipeline.Extensibility.Protocol;
using NexusPipeline.Extensions.MaaFramework;

internal static class ResourceCases
{
    internal static void Run(Action<string, Action> run, string output)
    {
        var root = output + ".resources"; Directory.CreateDirectory(root);
        string NewRoot() { var path = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
        run("read-only-resource-source-uses-no-pages-chunks-or-working-copy", () => {
            var source = new Source();
            var path = NewRoot();
            var sourceRoot = NewRoot();
            var sourceDirectory = Path.Combine(sourceRoot, "assets/resource");
            Directory.CreateDirectory(sourceDirectory);
            var image = Path.Combine(sourceDirectory, "large.png");
            File.WriteAllBytes(image, new byte[300000]);
            using var resources = Read(source, path, sourceRoot, programInputs: false);
            BundleCases.Assert(source.Pages == 0 && source.Chunks == 0 &&
                resources.Directories.SequenceEqual([Path.GetFullPath(sourceDirectory)]) && !Directory.Exists(resources.ProjectRoot));
            File.WriteAllBytes(image, [37]);
            BundleCases.Assert(File.ReadAllBytes(image).SequenceEqual(new byte[] { 37 }));
        });
        run("program-inputs-materialize-complete-pages-chunks-empty-files-and-hold-original-bytes", () => {
            var source = new Source(); var path = NewRoot();
            using var resources = Read(source, path, NewRoot());
            BundleCases.Assert(source.Pages == 2 && source.Chunks > source.Contents.Count && resources.Directories.Count == 1);
            foreach (var item in source.Contents)
                BundleCases.Assert(File.ReadAllBytes(Path.Combine(resources.ProjectRoot, item.Key)).AsSpan().SequenceEqual(item.Value));
            Denied(() => File.WriteAllText(Path.Combine(resources.ProjectRoot, "pipeline/large.json"), "changed"));
            Denied(() => Directory.Move(resources.ProjectRoot, resources.ProjectRoot + ".moved"));
            Denied(() => Read(new Source(), path, NewRoot()).Dispose());
            resources.RequireCurrent(); resources.Dispose(); Denied(resources.RequireCurrent);
        });
        foreach (var fault in new[] { "fingerprint", "tree-path", "extra-tree", "tree-name", "count", "page-index", "page-fingerprint",
            "case-alias", "escape", "device-name", "stream", "missing-parent", "root-file", "file-digest", "empty-digest",
            "chunk", "offset", "chunk-fingerprint", "file-length", "budget" })
            run("program-inputs-reject-unbound-" + fault, () => Denied(() => Read(new Source { Fault = fault }, NewRoot(), NewRoot()).Dispose()));
        run("resources-stop-workspace-admission-before-further-file-reads", () => {
            var source = new Source(); var count = 0;
            var sourceRoot = NewRoot();
            Directory.CreateDirectory(Path.Combine(sourceRoot, "assets/resource"));
            Denied(() => MaaFrozenResources.CreateAsync(source, source.Manifest(sourceRoot, true), Source.Fingerprint, ["assets/resource"], NewRoot(),
                () => { if (++count > 5) throw new OperationCanceledException(); }, default, programInputs: true).GetAwaiter().GetResult().Dispose());
            BundleCases.Assert(source.Chunks < source.Contents.Count);
        });
        run("resources-recheck-workspace-after-a-file-chunk-arrives", () => {
            var current = true;
            var source = new Source { BeforeChunkReturn = () => current = false };
            var path = NewRoot();
            var sourceRoot = NewRoot();
            Directory.CreateDirectory(Path.Combine(sourceRoot, "assets/resource"));
            Denied(() => MaaFrozenResources.CreateAsync(source, source.Manifest(sourceRoot, true), Source.Fingerprint, ["assets/resource"], path,
                () => { if (!current) throw new IOException("resource_workspace_revoked"); }, default, programInputs: true).GetAwaiter().GetResult().Dispose());
            BundleCases.Assert(source.Chunks == 1);
            BundleCases.Assert(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).All(file => new FileInfo(file).Length == 0));
        });
    }
    private static MaaFrozenResources Read(Source source, string path, string sourceRoot, bool programInputs = true)
    {
        Directory.CreateDirectory(Path.Combine(sourceRoot, "assets/resource"));
        return MaaFrozenResources.CreateAsync(source, source.Manifest(sourceRoot, programInputs), Source.Fingerprint,
            ["assets/resource"], path, () => { }, default, programInputs).GetAwaiter().GetResult();
    }
    private static void Denied(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or MaaInputFailure or OperationCanceledException or ObjectDisposedException) { return; }
        throw new InvalidOperationException("resource_rejection_expected");
    }
    private sealed class Source : IMaaResourceSource
    {
        internal const string Fingerprint = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        internal string? Fault { get; init; }
        internal Action? BeforeChunkReturn { get; init; }
        internal int Pages { get; private set; }
        internal int Chunks { get; private set; }
        internal Dictionary<string, byte[]> Contents { get; } = Enumerable.Range(0, 17).ToDictionary(index =>
            "pipeline/file-" + index + ".json", index => new byte[] { (byte)index }, StringComparer.Ordinal);
        internal Source() { Contents.Add("pipeline/large.json", Enumerable.Range(0, 300000).Select(index => (byte)index).ToArray()); Contents.Add("empty", []); }
        private ExecutionProjectResponseEntriesItem[] Entries()
        {
            var entries = new[] { Row("", "directory", 0), Row("pipeline", "directory", 0) }.Concat(Contents.Select(pair =>
                Row(pair.Key, "file", pair.Value.LongLength, Hash(pair.Value)))).ToArray();
            switch (Fault)
            {
                case "case-alias": entries[3] = entries[2] with { Path = entries[2].Path.ToUpperInvariant() }; break;
                case "escape": entries[2] = entries[2] with { Path = "../outside" }; break;
                case "device-name": entries[2] = entries[2] with { Path = "pipeline/CON.json" }; break;
                case "stream": entries[2] = entries[2] with { Path = "pipeline/file:extra" }; break;
                case "missing-parent": entries[2] = entries[2] with { Path = "missing/file" }; break;
                case "root-file": entries[0] = Row("", "file", 0, Hash([])); break;
                case "file-digest": entries[2] = entries[2] with { Sha256 = new string('0', 64) }; break;
                case "empty-digest": entries[^1] = entries[^1] with { Sha256 = new string('0', 64) }; break;
                case "budget": entries[2] = entries[2] with { SizeBytes = 1073741824 }; break;
            }
            return entries;
        }
        internal ExecutionProjectResponse Manifest(string sourceRoot, bool programInputs)
        {
            var tree = new ExecutionProjectResponseTreesItem { Name = Fault == "tree-name" ? "different" : "program-input",
                Path = Fault == "tree-path" ? "other" : "", EntryCount = Entries().Length + (Fault == "count" ? 1 : 0) };
            return Response("manifest") with { Fingerprint = Fault == "fingerprint" ? new string('e', 64) : Fingerprint,
                ReadOnlyResources = new() { SourceRoot = sourceRoot, Paths = ["assets/resource"] },
                Trees = !programInputs ? [] : Fault == "extra-tree" ? [tree, tree with { Name = "other" }] : [tree] };
        }
        public Task<ExecutionProjectResponse> TreeAsync(string name, long index, CancellationToken cancellation)
        {
            Pages++;
            return Task.FromResult(Response("tree") with { Index = index + (Fault == "page-index" ? 1 : 0),
                Fingerprint = Fault == "page-fingerprint" ? new string('e', 64) : Fingerprint,
                Entries = Entries().Skip(checked((int)index)).Take(16).ToArray() });
        }
        public Task<ExecutionProjectChunk> FileAsync(string name, string path, long offset, int maximum, CancellationToken cancellation)
        {
            Chunks++; var content = Contents[path]; var bytes = content.AsSpan(checked((int)offset), Math.Min(maximum, content.Length - checked((int)offset))).ToArray();
            if (Fault == "chunk" && bytes.Length > 0) bytes[0] ^= 1;
            BeforeChunkReturn?.Invoke();
            return Task.FromResult(new ExecutionProjectChunk(Fault == "chunk-fingerprint" ? new string('e', 64) : Fingerprint, "file",
                offset + (Fault == "offset" ? 1 : 0), content.LongLength + (Fault == "file-length" ? 1 : 0), Hash(content), bytes));
        }
        private static ExecutionProjectResponse Response(string kind) => new() { Kind = kind, Fingerprint = Fingerprint, Sequence = 1 };
        private static ExecutionProjectResponseEntriesItem Row(string path, string kind, long bytes, string? sha = null) =>
            new() { Path = path, Kind = kind, SizeBytes = bytes, Sha256 = sha };
        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
