using System.Security.Cryptography;
using NexusPipeline.Extensions.MaaFramework;

internal sealed class FixtureOutputScope(string root) : IMaaOutputScope
{
    public string Root => root;
    public void RequireCurrent() { }

    public ValueTask<MaaOutputSnapshot> FreezeAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var files = new List<MaaOutputFile>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "screencap")))
        {
            using var stream = File.OpenRead(path);
            files.Add(new(Path.GetFileName(path), stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream))));
        }
        return ValueTask.FromResult(new MaaOutputSnapshot(files, files.Sum(file => file.SizeBytes), true, true, false));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
