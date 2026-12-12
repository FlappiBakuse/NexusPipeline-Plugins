using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;

internal static class DebugFixtureCases
{
    internal static void Run(Action<string, Action> run)
    {
        foreach (var (mode, count) in new[] { ("light", 3), ("heavy", 24) })
            run("debug-fixtures/" + mode, () => Validate(mode, count));
    }

    private static void Validate(string mode, int count)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes($"plugins/managed/game-checkin/debug-fixtures/{mode}.json"));
        var envelope = fixture.RootElement;
        Require(envelope.GetProperty("format").GetString() == "nexus.extension.debug-fixtures");
        Require(envelope.GetProperty("version").GetInt32() == 1);
        Require(envelope.GetProperty("extensionId").GetString() == "game-checkin");
        Require(envelope.GetProperty("images").GetArrayLength() == 0);
        var entries = envelope.GetProperty("documents").EnumerateArray().ToDictionary(
            item => item.GetProperty("name").GetString()!, item => Encoding.UTF8.GetBytes(item.GetProperty("content").GetRawText()));
        var tasks = CheckInJson.Read<CheckInTaskStore>(entries["tasks"]).Validate().Tasks;
        Require(tasks.Length == count && entries.Count == count + 1 && entries.Count <= 64);
        var outcomes = new HashSet<string>();
        foreach (var task in tasks)
        {
            Require(task.Games.Values.Any(games => games.Length > 0));
            var history = CheckInJson.Read<CheckInRunDocument>(entries[$"run-{task.Id:N}"]).Validate();
            Require(history.PreviousRuns is { Length: 2 });
            foreach (var run in history.PreviousRuns!.Prepend(history.Run))
            {
                Require(run.TaskRevision == task.Revision);
                Require(run.Results.Length == task.Games.Values.Sum(games => games.Length));
                Require(run.Results.All(row => task.Games.TryGetValue(row.Platform, out var games) && games.Contains(row.GameCode)));
                outcomes.Add(run.Status);
            }
        }
        Require(new[] { "success", "partial", "failed", "cancelled" }.All(outcomes.Contains));
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException("invalid_checkin_debug_fixture");
    }
}
