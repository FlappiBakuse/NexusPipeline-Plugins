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
            var resources = Read(source, path, sourceRoot, programInputs: false);
            BundleCases.Assert(source.Pages == 0 && source.Chunks == 0 &&
                resources.Directories.SequenceEqual([Path.GetFullPath(sourceDirectory)]) && !Directory.Exists(resources.ProjectRoot));
            File.WriteAllBytes(image, [37]);
            BundleCases.Assert(File.ReadAllBytes(image).SequenceEqual(new byte[] { 37 }));
        });
        run("program-inputs-materialize-pages-chunks-and-verify-before-launch", () => {
            var source = new Source(); var path = NewRoot();
            var resources = Read(source, path, NewRoot());
            BundleCases.Assert(source.Pages == 2 && source.Chunks > source.Contents.Count && resources.Directories.Count == 1);
            foreach (var item in source.Contents)
                BundleCases.Assert(File.ReadAllBytes(Path.Combine(resources.ProjectRoot, item.Key)).AsSpan().SequenceEqual(item.Value));
            var program = "pipeline/large.json";
            BundleCases.Assert(resources.VerifyProgram(program) == Path.Combine(resources.ProjectRoot, program.Replace('/', Path.DirectorySeparatorChar)));
            File.WriteAllText(Path.Combine(resources.ProjectRoot, program), "changed");
            try { resources.VerifyProgram(program); }
            catch (IOException) { return; }
            throw new InvalidOperationException("changed program was accepted");
        });
    }
    private static MaaFrozenResources Read(Source source, string path, string sourceRoot, bool programInputs = true)
    {
        Directory.CreateDirectory(Path.Combine(sourceRoot, "assets/resource"));
        return MaaFrozenResources.CreateAsync(source, source.Manifest(sourceRoot, programInputs), ["assets/resource"], path, default, programInputs).GetAwaiter().GetResult();
    }
    private sealed class Source : IMaaResourceSource
    {
        internal const string Fingerprint = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        internal int Pages { get; private set; }
        internal int Chunks { get; private set; }
        internal Dictionary<string, byte[]> Contents { get; } = Enumerable.Range(0, 17).ToDictionary(index =>
            "pipeline/file-" + index + ".json", index => new byte[] { (byte)index }, StringComparer.Ordinal);
        internal Source() { Contents.Add("pipeline/large.json", Enumerable.Range(0, 300000).Select(index => (byte)index).ToArray()); Contents.Add("empty", []); }
        private ExecutionProjectResponseEntriesItem[] Entries()
        {
            var entries = new[] { Row("", "directory", 0), Row("pipeline", "directory", 0) }.Concat(Contents.Select(pair =>
                Row(pair.Key, "file", pair.Value.LongLength, Hash(pair.Value)))).ToArray();
            return entries;
        }
        internal ExecutionProjectResponse Manifest(string sourceRoot, bool programInputs)
        {
            var tree = new ExecutionProjectResponseTreesItem { Name = "program-input", Path = "", EntryCount = Entries().Length };
            return Response("manifest") with { ReadOnlyResources = new() { SourceRoot = sourceRoot, Paths = ["assets/resource"] },
                Trees = programInputs ? [tree] : [] };
        }
        public Task<ExecutionProjectResponse> TreeAsync(string name, long index, CancellationToken cancellation)
        {
            Pages++;
            return Task.FromResult(Response("tree") with { Index = index, Entries = Entries().Skip(checked((int)index)).Take(16).ToArray() });
        }
        public Task<ExecutionProjectChunk> FileAsync(string name, string path, long offset, int maximum, CancellationToken cancellation)
        {
            Chunks++; var content = Contents[path]; var bytes = content.AsSpan(checked((int)offset), Math.Min(maximum, content.Length - checked((int)offset))).ToArray();
            return Task.FromResult(new ExecutionProjectChunk(Fingerprint, "file", offset, content.LongLength, Hash(content), bytes));
        }
        private static ExecutionProjectResponse Response(string kind) => new() { Kind = kind, Fingerprint = Fingerprint, Sequence = 1 };
        private static ExecutionProjectResponseEntriesItem Row(string path, string kind, long bytes, string? sha = null) =>
            new() { Path = path, Kind = kind, SizeBytes = bytes, Sha256 = sha };
        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
