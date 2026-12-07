using System.Text.Json;
using NexusPipeline.Extensions.MaaFramework;

internal static class OutputCases
{
    internal static async Task<CaseResult> Run(string mode, string fixture)
    {
        try
        {
            var input = new FixtureInputs(fixture, [Path.Combine(fixture, "screenshots")]);
            var port = new NoInputController(File.ReadAllBytes(Path.Combine(fixture, "base/image/sample.png")));
            var root = Environment.CurrentDirectory;
            Directory.CreateDirectory(Path.Combine(root, "screencap"));
            await using var output = new FixtureOutputScope(root);
            await using var session = new MaaTaskSession(input, port, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5),
                output, clock: null, payloadFactory: null, agents: null);
            await session.InitializeAsync(default);
            var row = new MaaSessionTask("occurrence", "source", "Screenshot", "{}"u8.ToArray(), 1);
            var facts = await session.RunAsync([row], default);
            var action = session.ReadAction("Screenshot");
            using var detail = JsonDocument.Parse(action.DetailJson);
            var path = detail.RootElement.GetProperty("filepath").GetString()!;
            await session.StopAsync();
            var file = session.Outputs!.Files.Single();
            if (facts.Single().Status != 3000 || !action.Success || !session.IsDrained ||
                !string.Equals(Path.GetFullPath(path), Path.Combine(root, "screencap", file.Name), StringComparison.OrdinalIgnoreCase) ||
                file.SizeBytes == 0 || detail.RootElement.GetProperty("format").GetString() != "png")
                throw new IOException("Unexpected native screenshot output");
            return new(mode, "PASS", null);
        }
        catch (Exception failure) { return new(mode, "FAIL", failure.ToString()); }
    }
}
