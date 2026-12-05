using System.Text.Json.Nodes;
using NexusPipeline.Extensibility.Compilation;
using NexusPipeline.Extensions.MaaFramework;
using System.Security.Cryptography;
using System.Text;

internal sealed class SelectedSourceFixture : ISelectedSource
{
    internal readonly Dictionary<string, MaaSourceInput> Files = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Directories = new(StringComparer.Ordinal) { "" };
    internal readonly List<string> Reads = [];
    internal readonly List<string> Lists = [];
    internal readonly List<SourceConfiguration> Mounts = [];
    public IReadOnlyList<SourceConfiguration> Configurations => Mounts.ToArray();
    internal Func<string, SourceFile, SourceFile>? ChangeFile;
    internal Func<string, SourceDirectory, SourceDirectory>? ChangeDirectory;
    internal static SelectedSourceFixture Create(bool large = false)
    {
        var result = new SelectedSourceFixture(); var pi = CompilerFixture.Interface();
        if (large) pi["description"] = new string('x', 530000);
        result.Add(CompilerFixture.Input("assets/interface.json", pi.ToJsonString()));
        result.Add(CompilerFixture.Input("config/mxu.json", CompilerFixture.Mxu().ToJsonString()));
        result.Add(CompilerFixture.Input("assets/resource/pipeline/unread.json", "{}"));
        result.Add(CompilerFixture.Input("assets/resource/image/unread.png", "not-an-image"));
        result.Add(CompilerFixture.Input("native/unread.dll", "not-a-library"));
        result.Mount("config/mxu.json", SourceEntryKind.File, "one");
        return result;
    }
    internal void Mount(string path, SourceEntryKind kind, string? instance)
    {
        Mounts.Add(new("saved-" + path.Replace('/', '-'), path, 1, 1, new string('a', 64), new string('b', 64), kind, instance is not null, instance));
    }
    internal void Add(MaaSourceInput input)
    {
        Files.Add(input.Path, input); var path = input.Path;
        while (path.LastIndexOf('/') is var slash && slash >= 0) { path = path[..slash]; Directories.Add(path); }
    }
    public async ValueTask<SourceDirectory> ListAsync(string relativeDirectory, CancellationToken cancellationToken)
    {
        await Task.Yield(); cancellationToken.ThrowIfCancellationRequested(); Lists.Add(relativeDirectory);
        var prefix = relativeDirectory.Length == 0 ? "" : relativeDirectory + "/";
        var entries = Directories.Where(path => path.StartsWith(prefix, StringComparison.Ordinal) && path != relativeDirectory &&
            !path[prefix.Length..].Contains('/')).Select(path => new SourceEntry(path[prefix.Length..], SourceEntryKind.Directory, "directory:" + path))
            .Concat(Files.Values.Where(file => file.Path.StartsWith(prefix, StringComparison.Ordinal) && !file.Path[prefix.Length..].Contains('/'))
                .Select(file => new SourceEntry(file.Path[prefix.Length..], SourceEntryKind.File, file.Identity)))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        var value = new SourceDirectory(Directories.Contains(relativeDirectory), entries);
        return ChangeDirectory?.Invoke(relativeDirectory, value) ?? value;
    }
    public async ValueTask<SourceFile?> ReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        await Task.Yield(); cancellationToken.ThrowIfCancellationRequested(); Reads.Add(relativePath);
        if (relativePath.Contains("/pipeline/", StringComparison.Ordinal) || relativePath.EndsWith(".png", StringComparison.Ordinal) || relativePath.EndsWith(".dll", StringComparison.Ordinal))
            throw new InvalidOperationException("fixture_forbidden_content_read");
        if (!Files.TryGetValue(relativePath, out var file)) return null;
        var value = new SourceFile(file.Path, file.Sha256, file.Identity, file.Content);
        return ChangeFile?.Invoke(relativePath, value) ?? value;
    }
}

internal static class CompilerFixture
{
    internal static JsonObject Interface() => new() { ["interface_version"] = 2, ["name"] = "fixture", ["version"] = "1.0",
        ["controller"] = new JsonArray(new JsonObject { ["name"] = "PC", ["type"] = "Win32", ["option"] = new JsonArray("Mode") }),
        ["resource"] = new JsonArray(new JsonObject { ["name"] = "Official", ["path"] = new JsonArray("resource") }),
        ["task"] = new JsonArray(new JsonObject { ["name"] = "Daily", ["entry"] = "DailyEntry", ["default_check"] = true,
            ["repeatable"] = true, ["option"] = new JsonArray("Mode") }),
        ["option"] = new JsonObject { ["Mode"] = new JsonObject { ["type"] = "select", ["default_case"] = "A",
            ["cases"] = new JsonArray(new JsonObject { ["name"] = "A" }, new JsonObject { ["name"] = "B" }) } } };
    internal static JsonObject Mxu() => new() { ["version"] = "1.0", ["instances"] = new JsonArray(new JsonObject { ["id"] = "one", ["name"] = "same label",
        ["controllerName"] = "PC", ["resourceName"] = "Official", ["tasks"] = new JsonArray(new JsonObject { ["id"] = "task-1", ["taskName"] = "Daily",
            ["enabled"] = true, ["enabledByController"] = new JsonObject { ["PC"] = true },
            ["optionValues"] = new JsonObject { ["Mode"] = new JsonObject { ["type"] = "select", ["caseName"] = "B" } } }) }) };
    internal static JsonObject Mfa() => new() { ["CurrentControllerName"] = "PC", ["CurrentController"] = "Win32", ["Resource"] = "Official",
        ["TaskItems"] = new JsonArray(new JsonObject { ["name"] = "Daily", ["entry"] = "DailyEntry", ["default_check"] = true, ["repeat_count"] = 2,
            ["option"] = new JsonArray(new JsonObject { ["name"] = "Mode", ["index"] = 1 }) }), ["CurrentTasks"] = new JsonArray("Daily<|||>DailyEntry"),
        ["BeforeTask"] = "None", ["AfterTask"] = "None", ["SoftwarePath"] = "D:\\Games\\unused.exe" };
    internal static JsonObject Cli() => new() { ["controller"] = new JsonObject { ["name"] = "PC" }, ["resource"] = "Official",
        ["task"] = new JsonArray(new JsonObject { ["name"] = "Daily", ["option"] = new JsonArray(new JsonObject { ["name"] = "Mode", ["value"] = "B" }) }) };
    internal static JsonObject Cfa() => new() { ["item_id"] = "one", ["bundle"] = "Bundle", ["tasks"] = new JsonArray(
        new JsonObject { ["item_id"] = "Controller", ["is_checked"] = true, ["task_option"] = new JsonObject { ["controller_type"] = "PC" } },
        new JsonObject { ["item_id"] = "Resource", ["is_checked"] = true, ["task_option"] = new JsonObject { ["resource"] = "Official" } },
        new JsonObject { ["item_id"] = "task-1", ["name"] = "Daily", ["is_checked"] = true, ["task_option"] = new JsonObject {
            ["Mode"] = new JsonObject { ["value"] = "B", ["hidden"] = false }, ["_speedrun_config"] = new JsonObject { ["enabled"] = false } } }) };
    internal static MaaSourceInput Input(string path, string content)
    { var bytes = Encoding.UTF8.GetBytes(content); return new(path, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), "fixture:" + path); }
    internal static MaaSourceSet Sources(params (string Path, JsonObject Value)[] additions) => new(new[] { Input("assets/interface.json", Interface().ToJsonString()) }
        .Concat(additions.Select(item => Input(item.Path, item.Value.ToJsonString()))).ToArray(), knownPaths: null, observationFingerprint: "", configurationBindings: null);
    internal static (MaaSourceSet Sources, MaaPiProject Project) Project(params (string Path, JsonObject Value)[] additions)
    { var sources = Sources(additions); return (sources, new MaaPiCompiler(sources, clientKind: "project").Compile("assets/interface.json", language: "zh_cn", cancellationToken: CancellationToken.None)); }
}
