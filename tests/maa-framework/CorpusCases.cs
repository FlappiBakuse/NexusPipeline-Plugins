using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexusPipeline.Extensions.MaaFramework;

internal static class CorpusCases
{
    internal static void Run(Action<string, Action> run, string manifest, string reportPath)
    {
        var rows = new List<object>();
        foreach (var source in JsonNode.Parse(File.ReadAllBytes(manifest))!.AsArray().Select(node => node!.AsObject()))
        {
            var name = source["project"]!.GetValue<string>();
            run("explicit-local-source-corpus/" + name, () =>
            {
                var root = Path.GetFullPath(source["root"]!.GetValue<string>());
                var main = source["interface"]!.GetValue<string>();
                var inventory = JsonNode.Parse(File.ReadAllBytes(source["inventory"]!.GetValue<string>()))!.AsObject();
                var expected = inventory["files"]!.AsObject(); var used = new Dictionary<string, MaaSourceInput>(StringComparer.OrdinalIgnoreCase);
                void Capture(string relative)
                {
                    relative = MaaSourceSet.Normalize(relative); if (used.ContainsKey(relative)) return;
                    var path = Path.GetFullPath(Path.Combine(root, relative));
                    if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("corpus_path_escape");
                    for (var current = new FileInfo(path) as FileSystemInfo; current is not null && !current.FullName.Equals(root, StringComparison.OrdinalIgnoreCase);
                         current = current is FileInfo file ? file.Directory : ((DirectoryInfo)current).Parent)
                        if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("corpus_link_rejected");
                    var bytes = File.ReadAllBytes(path); var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    if (expected[relative]?.GetValue<string>() != sha) throw new InvalidDataException("corpus_inventory_mismatch");
                    used.Add(relative, new(relative, bytes, sha, "inventory:" + sha));
                    var document = MaaJson.Read(bytes);
                    foreach (var import in MaaJson.Strings(document["import"])) Capture(MaaSourceSet.Relative(main, import));
                }
                Capture(main);
                var head = MaaJson.Read(used[main].Content);
                if (head["languages"] is JsonObject languages && languages["zh_cn"] is JsonValue locale)
                    Capture(MaaSourceSet.Relative(main, locale.GetValue<string>()));
                var inputs = new MaaSourceSet(used.Values.ToArray(), knownPaths: null, observationFingerprint: "", configurationBindings: null); var project = new MaaPiCompiler(inputs, name == "MaaStellaSora" ? "mfa" : "mxu").Compile(main, language: "zh_cn", cancellationToken: CancellationToken.None);
                var taskCount = source["taskCount"]!.GetValue<int>();
                if (project.Tasks.Length != taskCount) throw new InvalidDataException($"corpus_task_count_mismatch:{taskCount}:{project.Tasks.Length}");
                var json = JsonSerializer.SerializeToUtf8Bytes(project.Declaration);
                var bundle = CorpusBundle.Build(name, project, used.Values, expected, source["blockingDiagnostic"]?.GetValue<string>());
                var projection = bundle.Pi;
                if (!JsonNode.DeepEquals(MaaJson.Read(projection.Artifact)["declaration"], project.Declaration))
                    throw new InvalidDataException("corpus_full_declaration_changed");
                var artifacts = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(reportPath)!, "..", "..", "projection-artifacts"));
                Directory.CreateDirectory(artifacts);
                void Save(string sha, byte[] content)
                {
                    var destination = Path.Combine(artifacts, sha + ".json");
                    if (File.Exists(destination))
                    { if (!File.ReadAllBytes(destination).AsSpan().SequenceEqual(content)) throw new InvalidDataException("corpus_artifact_conflict"); }
                    else { using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write); output.Write(content); }
                }
                Save(projection.ArtifactSha256, projection.Artifact); Save(projection.ViewSha256, projection.View);
                foreach (var page in projection.Pages) Save(page.Key, page.Value);
                Save(bundle.ArtifactSha256, bundle.Artifact); Save(bundle.ExecutionSha256, bundle.Execution); Save(bundle.IndexSha256, bundle.Index);
                var editor = MaaEditorProjection.Build(bundle, maximumIndexBytes: 524288); var publicEditor = MaaJson.Read(editor.Index);
                var schema = publicEditor["schema"]!;
                int SchemaCount(string member) => schema["value"] is JsonObject inline ? CountMembers(inline[member]!) :
                    PackedCount(editor.Pages, PageRows(editor.Pages, schema).Single(row => row!["name"]!.GetValue<string>() == member)!["node"]!);
                BundleCases.Assert(SchemaCount("task") == project.Tasks.Length && SchemaCount("option") == project.Options.Count &&
                    PackedCount(editor.Pages, publicEditor["profile"]!["Tasks"]!) == project.Tasks.Length);
                Save(editor.IndexSha256, editor.Index); foreach (var page in editor.Pages) Save(page.Key, page.Value);
                rows.Add(new { project = name, status = "PASS", files = used.Count, rawBytes = used.Values.Sum(input => input.Content.Length),
                    largestInput = used.Values.Max(input => input.Content.Length), tasks = project.Tasks.Length, options = project.Options.Count,
                    compiledDeclarationBytes = json.Length, compiledDeclarationSha256 = Convert.ToHexStringLower(SHA256.HashData(json)),
                    project.SourceFingerprint, project.ClientKind, project.CompilationFingerprint, project.Sources,
                    projectionArtifactBytes = projection.Artifact.Length, projection.ArtifactSha256, projectionViewBytes = projection.View.Length,
                    projection.ViewSha256, externalizedPipelines = projection.Bindings.Length, fullDeclarationPreserved = true, projectionDirectory = artifacts,
                    projectionPages = projection.Pages.Count, projectionPageBytes = projection.Pages.Values.Sum(page => page.Length),
                    largestProjectionPage = projection.Pages.Count == 0 ? 0 : projection.Pages.Values.Max(page => page.Length),
                    bundleArtifactBytes = bundle.Artifact.Length, bundleArtifactSha256 = bundle.ArtifactSha256, executionBytes = bundle.Execution.Length,
                    bundleIndexBytes = bundle.Index.Length, bundle.IndexSha256,
                    bundle.ExecutionSha256, bundle.SemanticFingerprint, bundleSnapshotFingerprint = bundle.SnapshotFingerprint,
                    editorIndexBytes = editor.Index.Length, editorIndexSha256 = editor.IndexSha256, editorPages = editor.Pages.Count,
                    editorPageBytes = editor.Pages.Values.Sum(page => page.Length), editorTranslationCount = PackedCount(editor.Pages, publicEditor["translations"]!),
                    bundle.CanExecute, bundle.BlockingDiagnostics,
                    qualification = "Read-only PI and SDK compilation with a synthetic saved profile and one enabled task" });
            });
        }
        File.WriteAllText(reportPath, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    internal static int PackedCount(IReadOnlyDictionary<string, byte[]> pages, JsonNode node)
    {
        if (node["value"] is JsonNode inline) return CountMembers(inline);
        var count = PageRows(pages, node).Count();
        BundleCases.Assert(count == node["count"]!.GetValue<int>());
        return count;
    }

    private static IEnumerable<JsonNode?> PageRows(IReadOnlyDictionary<string, byte[]> pages, JsonNode node) =>
        node["pages"]!.AsArray().SelectMany(reference => JsonNode.Parse(pages[reference!["sha256"]!.GetValue<string>()])!.AsArray());

    private static int CountMembers(JsonNode node) => node is JsonArray rows ? rows.Count : node.AsObject().Count;
}
