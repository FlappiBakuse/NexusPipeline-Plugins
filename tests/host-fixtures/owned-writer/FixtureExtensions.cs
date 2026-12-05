using System.Diagnostics;
using System.Text.Json;
using NexusPipeline.Platform.Processes;

internal static partial class FixtureExtensions
{
    static partial void Dispatch(string[] args, ref Task<int?>? result) => result = RouteAsync(args);
    private static async Task<int?> RouteAsync(string[] args)
    {
        if (args is ["--pretask", "LaunchGamePC"] && File.Exists(Path.Combine(AppContext.BaseDirectory, "maa-startup-fixture.json")))
            return await MaaStartupFixture.RunAsync();
        if (args is ["bettergi-plugin", .. var bettergiArgs]) return await BetterGiPluginFixture.RunAsync(bettergiArgs);
        if (args is ["bettergi-plugin-harness", .. var bettergiHarnessArgs]) return await PluginSliceHarness.RunAsync(bettergiHarnessArgs, "bettergi-plugin");

        if (args is not ["process-output", .. var output]) return null;
        args = output;
        if (args is ["bettergi-restart", var bettergiConfiguration, var bettergiLog])
            return await BetterGiRetryOutput.RunAsync(bettergiConfiguration, bettergiLog);
        if (args is [var adapterMode, var configuration, var adapterLog] && adapterMode.StartsWith("bettergi-", StringComparison.Ordinal))
            return await BetterGiOutput.RunAsync(adapterMode, configuration, adapterLog);
        if (args is [var marchMode, var marchConfiguration, var marchLog] && marchMode.StartsWith("march7th-", StringComparison.Ordinal))
            return await March7thOutput.RunAsync(marchMode, marchConfiguration, marchLog);
        if (args is ["baah-restart", var baahConfiguration, var baahLog])
            return await BaahOutput.RunAsync(baahConfiguration, baahLog);
        if (args is ["baah-unknown", var unknownConfiguration, var unknownLog])
            return await BaahOutput.RunAsync(unknownConfiguration, unknownLog, failFirst: false);
        if (args is ["oknte-restart", var oknteConfiguration, var oknteLog])
            return await OkNteOutput.RunAsync(oknteConfiguration, oknteLog);
        if (args is ["native-resume", var extension, var resumeConfiguration, var resumeLog])
            return await NativeResumeOutput.RunAsync(extension, resumeConfiguration, resumeLog);
        return null;
    }
}

internal static class MaaStartupFixture
{
    internal static async Task<int> RunAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "maa-startup-fixture.json");
        OwnedFixtureEvidence.RequirePath(path);
        using var input = JsonDocument.Parse(File.ReadAllBytes(path));
        var executable = input.RootElement.GetProperty("executable").GetString()!;
        var marker = input.RootElement.GetProperty("marker").GetString()!;
        OwnedFixtureEvidence.RequirePath(executable); OwnedFixtureEvidence.RequirePath(marker);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var value in new[] { "capture-window-fixture", marker, "retry-static-frame" }) start.ArgumentList.Add(value);
        using var child = Process.Start(start) ?? throw new IOException("fixture_child_missing");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!File.Exists(marker + "." + child.Id))
        {
            if (child.HasExited) throw new IOException("fixture_child_exited");
            await Task.Delay(10, deadline.Token);
        }
        File.AppendAllText(marker + ".pc-starts", JsonSerializer.Serialize(ProcessIdentityReader.Read(child.Id)) + "\n");
        File.AppendAllText(marker + ".agent", "login\n");
        return 0;
    }
}
