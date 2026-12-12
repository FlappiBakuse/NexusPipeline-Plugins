using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.MaaFramework;

if (args is ["agent-child", .. var agentArguments])
{
    try { return AgentChild.Run(agentArguments); }
    catch (Exception error)
    {
        if (agentArguments.Length == 4) File.WriteAllText(agentArguments[1] + ".error", error.ToString());
        return 4;
    }
}
if (args.Length is < 2 or > 3) throw new ArgumentException("fixture-root result-path [output-mode]");
if (args.Length == 3 && args[2] == "output-native-detail")
{
    var result = await OutputCases.Run(args[2], args[0]);
    await File.WriteAllTextAsync(args[1], JsonSerializer.Serialize(new[] { result }) + "\n");
    return result.Status == "PASS" ? 0 : 1;
}
if (args.Length == 3) throw new ArgumentException("Unknown output mode");
var suite = new NativeCases(args[0]);
await suite.RunAsync();
await File.WriteAllTextAsync(args[1], JsonSerializer.Serialize(suite.Results, new JsonSerializerOptions { WriteIndented = true }) + "\n");
return suite.Results.Count > 0 && suite.Results.All(result => result.Status == "PASS") ? 0 : 1;

internal sealed record CaseResult(string Name, string Status, string? Error);
internal sealed class NativeCases(string root)
{
    internal List<CaseResult> Results { get; } = [];
    private readonly string[]? selectedCases = Environment.GetEnvironmentVariable("NEXUS_NATIVE_CASES") is { } selection
        ? JsonSerializer.Deserialize<string[]>(selection) : null;
    private readonly byte[] image = File.ReadAllBytes(Path.Combine(root, "base/image/sample.png"));
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);
    internal async Task RunAsync()
    {
        foreach (var payload in PayloadCases.All(root)) await Case(payload.Name, payload.Run);
        foreach (var agent in AgentCases.All(root)) await Case(agent.Name, agent.Run);
        await Case("repeat-order-status-events-drain", Repeats);
        await Case("repeat-resumes-after-completed-count", RemainingRepeats);
        await Case("pipeline-override-is-applied", Override);
        await Case("resource-order-overlay", Overlay);
        await Case("capture-native-recognition", Capture);
        await Case("mfa-timed-wait-native-custom-action", TimedWait);
        await Case("cancel-mfa-wait-drains-native-callback", CancelWait);
        await Case("cancel-active-callback-drains", CancelCallback);
        await Case("unsafe-resource-rejected-before-native-load", UnsafeResource);
    }
    private async Task Case(string name, Func<Task> test)
    {
        if (selectedCases is not null && !selectedCases.Contains(name, StringComparer.Ordinal)) return;
        try { await test().WaitAsync(TimeSpan.FromSeconds(40)); Results.Add(new(name, "PASS", null)); }
        catch (Exception failure) { Results.Add(new(name, "FAIL", failure.ToString())); }
        Console.WriteLine(JsonSerializer.Serialize(Results[^1]));
    }
    private (MaaTaskSession Session, FixtureInputs Inputs, NoInputController Controller) Create(bool overlay = false, TimeProvider? clock = null)
    {
        var inputs = new FixtureInputs(root, overlay ? [Path.Combine(root, "base"), Path.Combine(root, "overlay")] : [Path.Combine(root, "base")]);
        var controller = new NoInputController(image);
        return (new(inputs, controller, Budget, TimeSpan.FromSeconds(10), clock: clock, outputScope: null, payloadFactory: null, agents: null), inputs, controller);
    }
    private static MaaSessionTask TaskRow(string id, string entry = "Success", int repeat = 1, string pipeline = "{}") =>
        new(id, "source:" + id, entry, Encoding.UTF8.GetBytes(pipeline), repeat);
    private static void Check(bool condition) { if (!condition) throw new IOException("fixture_expectation_failed"); }
    private static async Task Reject(Func<Task> action, string code)
    {
        try { await action(); } catch (Exception failure) when (failure.ToString().Contains(code, StringComparison.Ordinal) ||
            code == "OperationCanceledException" && failure is OperationCanceledException) { return; }
        throw new IOException("fixture_expected_rejection:" + code);
    }
    private async Task Repeats()
    {
        var f = Create(); await using var session = f.Session;
        await session.InitializeAsync(default);
        var facts = await session.RunAsync([TaskRow("a", repeat: 2), TaskRow("b")], default);
        Check(facts.All(fact => fact.Status == 3000) && facts.Select(fact => fact.NativeTaskId).Distinct().Count() == 3);
        Check(facts.Select(fact => fact.OccurrenceId + fact.Repetition).SequenceEqual(new[] { "a1", "a2", "b1" }));
        Check(facts.All(fact => session.Events.Any(item => item.TaskId == fact.NativeTaskId && item.Code == "Tasker.Task.Succeeded")));
        await session.StopAsync(); Check(session.IsDrained && f.Inputs.Disposed && f.Controller.Disposed && f.Controller.Actions == 0);
        Check(!Directory.EnumerateFiles(f.Inputs.LogDirectory).Any());
    }
    private async Task Override()
    {
        var f = Create(); await using var session = f.Session; await session.InitializeAsync(default);
        var facts = await session.RunAsync([TaskRow("override", "Missing", pipeline: "{\"Missing\":{\"recognition\":\"DirectHit\",\"action\":\"DoNothing\"}}")], default);
        Check(facts.Single().Status == 3000);
    }
    private async Task RemainingRepeats()
    {
        var f = Create(); await using var session = f.Session; await session.InitializeAsync(default);
        var facts = await session.RunAsync([TaskRow("a", repeat: 3) with { CompletedRepetitions = 1 }, TaskRow("b")], default);
        Check(facts.All(fact => fact.Status == 3000) && facts.Select(fact => fact.OccurrenceId + fact.Repetition)
            .SequenceEqual(new[] { "a2", "a3", "b1" }));
        await session.StopAsync(); Check(session.IsDrained && f.Controller.Actions == 0);
    }
    private async Task Overlay()
    {
        var f = Create(true); await using var session = f.Session; await session.InitializeAsync(default);
        Check((await session.RunAsync([TaskRow("overlay", "Overlay")], default)).Single().Status == 3000);
    }
    private async Task Capture()
    {
        foreach (var slice in new[] { false, true })
        {
            var f = Create(); await using var session = f.Session;
            f.Controller.SliceImage = slice;
            await session.InitializeAsync(default);
            Check((await session.RunAsync([TaskRow("image", "Capture")], default)).Single().Status == 3000 && f.Controller.Captures > 0);
        }
    }
    private static MaaSessionTask WaitRow(string entry, string parameters) => TaskRow("wait", entry, pipeline:
        "{\"" + entry + "\":{\"action\":\"Custom\",\"custom_action\":\"" + entry + "\",\"custom_action_param\":" + parameters + "}}");
    private async Task TimedWait()
    {
        var f = Create(clock: new WaitClock()); await using var session = f.Session; await session.InitializeAsync(default);
        var facts = await session.RunAsync([WaitRow("TimedWaitAction", "{\"hour\":3,\"minute\":5}")], default);
        Check(facts.Single().Status == 3000 && session.AcceptedWaits == 1);
        await session.StopAsync(); Check(session.IsDrained && f.Controller.Actions == 0);
    }
    private async Task CancelWait()
    {
        var f = Create(); await using var session = f.Session; await session.InitializeAsync(default);
        using var cancellation = new CancellationTokenSource();
        var running = session.RunAsync([WaitRow("CountdownAction", "{\"seconds\":60}")], cancellation.Token);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (session.AcceptedWaits == 0)
        { if (timer.Elapsed > TimeSpan.FromSeconds(3)) throw new TimeoutException("wait_callback_not_started"); await System.Threading.Tasks.Task.Delay(10); }
        cancellation.Cancel(); await Reject(async () => await running, "OperationCanceledException");
        Check(session.IsDrained && f.Inputs.Disposed && f.Controller.Disposed);
    }
    private sealed class WaitClock : TimeProvider
    {
        private int reads;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Interlocked.Increment(ref reads) == 1 ?
            new(2026, 10, 26, 3, 4, 59, TimeSpan.Zero) : new(2026, 10, 26, 3, 5, 0, TimeSpan.Zero);
    }
    private async Task CancelCallback()
    {
        var f = Create(); await using var session = f.Session; await session.InitializeAsync(default);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        f.Controller.CaptureEntered = entered; f.Controller.CaptureRelease = release;
        using var cancellation = new CancellationTokenSource();
        var running = session.RunAsync([TaskRow("image", "Capture")], cancellation.Token);
        Check(await System.Threading.Tasks.Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)))); cancellation.Cancel();
        await Reject(() => running, "OperationCanceledException"); Check(session.IsDrained && f.Controller.Disposed);
    }
    private async Task UnsafeResource()
    {
        var inputs = new FixtureInputs(root, [Path.Combine(root, "unsafe")]);
        var port = new NoInputController(image);
        await using var session = new MaaTaskSession(inputs, port, Budget, TimeSpan.FromSeconds(5), outputScope: null, clock: null, payloadFactory: null, agents: null);
        await Reject(() => session.InitializeAsync(default), "maa_native_action_requires_host_owner:Command");
        Check(session.IsDrained && inputs.Disposed && port.Disposed && port.Captures == 0 && port.Actions == 0);
    }
}
