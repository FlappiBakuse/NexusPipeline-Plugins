using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;

var cases = new List<object>();
var failures = 0;
void Run(string name, Action body)
{
    try { body(); cases.Add(new { name, status = "PASS" }); }
    catch (Exception error) { failures++; cases.Add(new { name, status = "FAIL", error = error.ToString() }); }
}
void Assert(bool condition) { if (!condition) throw new InvalidOperationException("assertion_failed"); }
Run("catalog-all-fourteen-region-game-pairs", () =>
{
    var expected = new[] { "cn/gi", "cn/hsr", "cn/zzz", "cn/bh3", "os/gi", "os/hsr", "os/zzz", "os/bh3",
        "skland/ak", "skland/endfield", "skport/endfield", "kuro/ww", "kuro/pgr", "tajiduo/nte" };
    Assert(CheckInCatalog.Platforms.SelectMany(platform => platform.Games.Select(game => platform.Id + "/" + game.Code))
        .Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)));
});
foreach (var platform in CheckInCatalog.Platforms)
foreach (var game in platform.Games)
    Run("task/" + platform.Id + "/" + game.Code, () =>
    {
        var task = new CheckInTask { Id = Guid.NewGuid(), Revision = 1, Name = "task", Games = new() { [platform.Id] = [game.Code] }, Notification = new() };
        Assert(task.Validate().Games[platform.Id].Single() == game.Code);
    });
Run("all-six-platforms-in-one-task", () => Assert(new CheckInTask { Id = Guid.NewGuid(), Revision = 1, Name = "task",
    Games = CheckInCatalog.Platforms.ToDictionary(platform => platform.Id, platform => platform.Games.Select(game => game.Code).ToArray()), Notification = new() }.Validate().Games.Count == 6));
Run("weekly-local-time-and-canonical-plan-identity", () =>
{
    var id = Guid.NewGuid(); var plan = new CheckInSchedule { Id = id.ToString("N"), Days = [6, 0], Enabled = true, Time = "23:59" }.Validate();
    Assert(plan.Id == id.ToString("D") && plan.LocalMinute == 1439 && plan.Days.SequenceEqual(new[] { 0, 6 }));
});
ClientCases.Run(Run);
DeviceAndLoginCases.Run(Run);
FrontendCases.Run(Run, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "view-model.json"));
DebugFixtureCases.Run(Run);
Run("all-fourteen-notification-lines-preserve-unknown-without-raw-server-message", () =>
{
    var task = new CheckInTask { Id = Guid.NewGuid(), Revision = 1, Name = "task",
        Games = CheckInCatalog.Platforms.ToDictionary(platform => platform.Id, platform => platform.Games.Select(game => game.Code).ToArray()) };
    var results = CheckInCatalog.Platforms.SelectMany(platform => platform.Games.Select(game => new CheckInGameResult(platform.Id, game.Code,
        "success_unconfirmed", "synthetic-sensitive-server-response", false, "unknown"))).ToArray();
    var started = DateTimeOffset.UtcNow; var run = new CheckInRun(Guid.NewGuid().ToString("D"), "manual", "unknown", started, started, results, Guid.NewGuid().ToString("D"), 1);
    var summary = CheckInSummary.Create(task, run);
    Assert(summary.Title.Contains("结果未知", StringComparison.Ordinal) && summary.Body.Length < 4000);
    foreach (var platform in CheckInCatalog.Platforms)
    foreach (var game in platform.Games)
        Assert(summary.Body.Split('\n').Any(line => line.Contains(platform.Name + " / " + game.Name, StringComparison.Ordinal) && line.Contains("结果未知", StringComparison.Ordinal)));
    Assert(!summary.Body.Contains("synthetic-sensitive-server-response", StringComparison.Ordinal));
});
await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{cases.Count} cases, {failures} failed");
return cases.Count > 0 && failures == 0 ? 0 : 1;
