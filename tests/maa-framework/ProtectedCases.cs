using System.Text.Json.Nodes;
using NexusPipeline.Extensions.MaaFramework;

internal static class ProtectedCases
{
    internal static void Run(Action<string, Action> run)
    {
        static void Check(bool value) { if (!value) throw new InvalidOperationException("protected_assertion_failed"); }
        static void Reject(Action action)
        { try { action(); } catch (MaaInputFailure) { return; } throw new InvalidOperationException("protected_rejection_expected"); }
        var definition = new JsonObject { ["type"] = "input", ["inputs"] = new JsonArray(new JsonObject
            { ["name"] = "token", ["password"] = true, ["pipeline_type"] = "string" }) };
        var key = MaaProtectedInput.Key("GlobalOptions", "Credentials", "token");
        run("protected-input-compiles-without-reading-material-and-expands-only-on-demand", () =>
        {
            var fields = MaaInputValues.Read(definition, new JsonObject { ["token"] = MaaProtectedInput.Binding(key) }, "Win32", raw: false);
            var pipeline = MaaJson.Object(MaaPipeline.Expand(new JsonObject { ["Node"] = new JsonObject
                { ["exact"] = "{token}", ["embedded"] = "prefix-{token}-suffix" } }, fields));
            Check(MaaProtectedInput.Keys(pipeline).SequenceEqual(new[] { key }));
            Check(!pipeline.ToJsonString().Contains("PRIVATE_SENTINEL", StringComparison.Ordinal));
            var reads = 0;
            var expanded = MaaProtectedPipeline.Resolve(pipeline, requested =>
            { Check(requested == key); reads++; return "PRIVATE_SENTINEL"; });
            Check(reads == 2 && expanded["Node"]!["exact"]!.GetValue<string>() == "PRIVATE_SENTINEL" &&
                expanded["Node"]!["embedded"]!.GetValue<string>() == "prefix-PRIVATE_SENTINEL-suffix");
            Check(!pipeline.ToJsonString().Contains("PRIVATE_SENTINEL", StringComparison.Ordinal));
            var expression = MaaJson.Object(MaaPipeline.Expand(new JsonObject { ["Node"] = new JsonObject
                { ["value"] = "{token}-{runtime}" } }, fields));
            Check(MaaProtectedPipeline.Resolve(expression, _ => "{literal}")["Node"]!["value"]!.GetValue<string>() == "{literal}-{runtime}");
        });
        run("protected-input-retains-conversion-and-never-accepts-source-password-material", () =>
        {
            var input = definition.DeepClone().AsObject(); input["inputs"]![0]!["pipeline_type"] = "int";
            var fields = MaaInputValues.Read(input, new JsonObject { ["token"] = MaaProtectedInput.Binding(key) }, "Win32", raw: false);
            var pipeline = new JsonObject { ["Node"] = new JsonObject { ["number"] = fields["token"]!.DeepClone() } };
            Check(MaaProtectedPipeline.Resolve(pipeline, _ => "42")["Node"]!["number"]!.GetValue<long>() == 42);
            Reject(() => MaaProtectedPipeline.Resolve(pipeline, _ => "not-a-number"));
            Reject(() => MaaInputValues.Read(input, new JsonObject { ["token"] = "raw-password" }, "Win32", raw: false));
            Reject(() => MaaSavedOptions.Inputs(input, new JsonObject { ["token"] = "raw-password" }));
            input["inputs"]![0]!["default"] = "raw-default";
            Reject(() => MaaInputValues.Read(input, new JsonObject { ["token"] = MaaProtectedInput.Binding(key) }, "Win32", raw: false));
        });
        run("protected-runtime-markers-cannot-be-injected-as-ordinary-pipeline", () =>
        {
            var source = new JsonObject { ["Node"] = new JsonObject { ["value"] = MaaProtectedInput.Deferred(key,
                definition["inputs"]![0]!.AsObject(), "Win32", part: null, raw: false) } };
            Reject(() => MaaPipeline.Apply(new JsonObject(), source, true, protectedExpansion: false));
            Reject(() => MaaProtectedInput.RequireOrdinary(new JsonObject { ["nested"] = new JsonArray(MaaProtectedInput.Binding(key)) }));
        });
        run("protected-profile-is-editable-while-missing-and-retains-only-a-typed-public-binding-after-set", () =>
        {
            var pi = CompilerFixture.Interface();
            pi["global_option"] = new JsonArray("Credentials");
            pi["option"]!["Credentials"] = definition.DeepClone();
            pi["option"]!["Credentials"]!["pipeline_override"] = new JsonObject { ["Entry"] = new JsonObject { ["text"] = "{token}" } };
            var sources = new MaaSourceSet([CompilerFixture.Input("assets/interface.json", pi.ToJsonString()), CompilerFixture.Input("config/mxu.json", CompilerFixture.Mxu().ToJsonString())], knownPaths: null, observationFingerprint: "", configurationBindings: null);
            var selection = new MaaCompilationSelection("assets/interface.json", "mxu", "zh_cn", new("mxu", "config/mxu.json", "one"));
            var missing = MaaCompilationBundle.Build(sources, selection, maximumExecutionBytes: 262144, cancellationToken: CancellationToken.None);
            Check(!missing.CanExecute && missing.BlockingDiagnostics.Any(issue => issue.Code == "maa_password_binding_required"));
            var binding = MaaProtectedInput.Key(missing.Pi.CompilationFingerprint + "/GlobalOptions", "Credentials", "token");
            var draft = new JsonObject { ["GlobalOptions"] = new JsonObject { ["Credentials"] = new JsonObject { ["token"] = MaaProtectedInput.Binding(binding) } } };
            var bound = MaaCompilationBundle.Build(sources, selection with { Profile = draft }, maximumExecutionBytes: 262144, cancellationToken: CancellationToken.None);
            Check(bound.CanExecute);
            var editor = MaaJson.Read(MaaEditorProjection.Build(bound, maximumIndexBytes: 524288).Index);
            Check(MaaProtectedInput.ReadBinding(editor["profile"]!["GlobalOptions"]!["Credentials"]!["token"]) == binding);
            Check(!editor["privacy"]!["protectedInputValuesAvailable"]!.GetValue<bool>());
            var paged = MaaEditorProjection.Build(bound, maximumIndexBytes: 128);
            Check(paged.Pages.Length > 0 && JsonNode.DeepEquals(editor,
                MaaJson.Read(paged.Pages.SelectMany(page => System.Text.Json.JsonSerializer.Deserialize<byte[]>(page)!).ToArray())));
            draft["GlobalOptions"]!["Credentials"]!["token"] = "secret:opaque-token";
            Reject(() => MaaCompilationBundle.Build(sources, selection with { Profile = draft }, maximumExecutionBytes: 262144, cancellationToken: CancellationToken.None));
        });
    }
}
