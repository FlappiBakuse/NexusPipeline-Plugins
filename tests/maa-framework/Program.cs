using System.Text.Json;
using System.Text.Json.Nodes;
using NexusPipeline.Extensions.MaaFramework;

var cases = new List<object>();
var failed = false;
void Run(string name, Action action)
{ try { action(); cases.Add(new { name, status = "PASS" }); } catch (Exception error) { failed = true; cases.Add(new { name, status = "FAIL", error = error.ToString() }); } }
void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
Run("jsonc-bom-and-comment-like-string-retain-original-source-hash", () => {
    var pi = CompilerFixture.Interface(); pi["description"] = "https://example.test/a//b/*c*/";
    var input = CompilerFixture.Input("assets/interface.json", "\ufeff/* header */" + pi.ToJsonString()[..^1] + ",}"); var set = new MaaSourceSet([input], knownPaths: null, observationFingerprint: "", configurationBindings: null);
    var project = new MaaPiCompiler(set, clientKind: "project").Compile("assets/interface.json", language: "zh_cn", cancellationToken: CancellationToken.None); Assert(project.Sources.Single().Sha256 == input.Sha256 && project.Tasks.Length == 1);
});
Run("pi-import-full-options-late-override-group-dedupe-and-pretask-order", () => {
    var pi = CompilerFixture.Interface(); pi["import"] = new JsonArray("tasks/one.json", "tasks/two.json");
    pi["pretask"] = new JsonObject { ["name"] = "main", ["exec"] = "agent/main.exe" };
    var first = new JsonObject { ["group"] = new JsonArray(new JsonObject { ["name"] = "g", ["label"] = "first" }),
        ["option"] = new JsonObject { ["Mode"] = new JsonObject { ["type"] = "select", ["cases"] = new JsonArray(new JsonObject { ["name"] = "C" }) } },
        ["pretask"] = new JsonArray(new JsonObject { ["name"] = "one", ["exec"] = "agent/one.exe" }) };
    var second = new JsonObject { ["group"] = new JsonArray(new JsonObject { ["name"] = "g", ["label"] = "second" }),
        ["global_option"] = new JsonArray("Mode", "Mode"), ["pretask"] = new JsonObject { ["name"] = "two", ["exec"] = "agent/two.exe" } };
    var sources = new MaaSourceSet([CompilerFixture.Input("assets/interface.json", pi.ToJsonString()), CompilerFixture.Input("assets/tasks/one.json", first.ToJsonString()), CompilerFixture.Input("assets/tasks/two.json", second.ToJsonString())], knownPaths: null, observationFingerprint: "", configurationBindings: null);
    var project = new MaaPiCompiler(sources, clientKind: "project").Compile("assets/interface.json", language: "zh_cn", cancellationToken: CancellationToken.None);
    Assert(project.Sources.Length == 3 && project.Options["Mode"]!["cases"]![0]!["name"]!.GetValue<string>() == "C");
    Assert(project.Declaration["group"]![0]!["label"]!.GetValue<string>() == "first" && project.Declaration["global_option"]!.AsArray().Count == 1);
    Assert(MaaJson.Objects(project.Declaration["pretask"], true).Select(item => MaaJson.Required(item, "name")).SequenceEqual(new[] { "main", "one", "two" }));
});
SourceCases.Run(Run);
ProtectedCases.Run(Run);
BundleCases.Run(Run);
var report = args[^1];
ResourceCases.Run(Run, report);
if (args.Length > 1) CorpusCases.Run(Run, args[0], report + ".corpus.json");
await File.WriteAllBytesAsync(report, JsonSerializer.SerializeToUtf8Bytes(cases, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{cases.Count} cases");
return cases.Count > 0 && !failed ? 0 : 1;
