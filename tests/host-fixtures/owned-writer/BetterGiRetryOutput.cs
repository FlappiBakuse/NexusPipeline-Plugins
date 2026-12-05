using System.Diagnostics;
using System.Text.Json;
using System.Text;

internal static class BetterGiRetryOutput
{
    internal static async Task<int> RunAsync(string configuration, string log)
    {
        OwnedFixtureEvidence.RequirePath(configuration); OwnedFixtureEvidence.RequirePath(log);
        using var document = JsonDocument.Parse(File.ReadAllBytes(configuration));
        var enabled = document.RootElement.GetProperty("TaskEnabledList");
        var selected = document.RootElement.GetProperty("TaskOrder").EnumerateArray().Select(item => item.GetString()!)
            .Where(id => enabled.GetProperty(id).GetBoolean()).ToArray();
        var retry = File.Exists(log + ".attempts");
        if (retry)
        {
            foreach (var id in File.ReadAllLines(log + ".processes").Select(int.Parse))
                try { using var previous = Process.GetProcessById(id); if (!previous.HasExited) return 81; }
                catch (ArgumentException) { }
            if (!selected.SequenceEqual(["resin"])) return 82;
            File.WriteAllText(log + ".restart-verified", "previous family stopped; original entry retains startup before selected tasks");
        }
        File.AppendAllText(log + ".attempts", JsonSerializer.Serialize(selected) + "\n");
        var lines = new List<string>();
        void Message(string logger, string message, string level = "INF")
        {
            lines.Add($"[12:00:00.123] [{level}] [Primary:S1:P{Environment.ProcessId}:T1792900000000] BetterGenshinImpact.{logger}");
            lines.Add(message);
        }
        for (var index = 0; index < selected.Length; index++)
        {
            Message("ViewModel.Pages.OneDragonFlowViewModel", $"一条龙任务执行: {index + 1}/{selected.Length}");
            Message("GameTask.TaskRunner", "→ \"任务启动！\"");
            if (selected[index] == "resin" && !retry) Message("GameTask.TaskRunner", "受控业务错误", "ERR");
            Message("GameTask.TaskRunner", "→ \"任务结束\"");
        }
        await File.AppendAllTextAsync(log, string.Join("\n", lines) + "\n");
        if (retry) return 0;
        var child = InheritedOutputChild.StartQuiet(Environment.ProcessPath!, log + ".game");
        File.WriteAllLines(log + ".processes", [Environment.ProcessId.ToString(), child.ToString()]);
        await Console.Out.WriteLineAsync("BETTERGI_TEST_FAILURE"); await Console.Out.FlushAsync();
        await Task.Delay(Timeout.InfiniteTimeSpan);
        return 83;
    }
}

internal static class BetterGiOutput
{
    internal static async Task<int> RunAsync(string mode, string configuration, string log)
    {
        OwnedFixtureEvidence.RequirePath(configuration); OwnedFixtureEvidence.RequirePath(log);
        File.WriteAllText(configuration, "{\"TaskEnabledList\":{\"mail\":false},\"TaskDefinitions\":{\"mail\":\"领取邮件\"},\"CompletionAction\":\"None\"}", new UTF8Encoding(false));
        if (mode == "bettergi-output-invalid") { File.WriteAllBytes(log, [255, 10]); return 37; }
        var context = "Main:S1:P" + (Environment.ProcessId + (mode == "bettergi-output-foreign" ? 1 : 0)) + ":T1";
        var text = new StringBuilder();
        void Message(string logger, string value, string level = "INF") => text.Append("[12:00:00.000] [")
            .Append(level).Append("] [").Append(context).Append("] BetterGenshinImpact.").Append(logger).Append('\n').Append(value).Append('\n');
        Message("ViewModel.Pages.OneDragonFlowViewModel", "一条龙任务执行: 1/1");
        Message("GameTask.TaskRunner", "→ 任务启动！");
        for (var index = 0; index < 400; index++) Message("Other.Logger", "bounded unrelated event " + index);
        if (mode != "bettergi-mail-succeeded") Message("GameTask.TaskRunner", "领取邮件奖励异常: controlled installed test", "ERR");
        Message("GameTask.TaskRunner", "→ 任务结束");
        Message("ViewModel.Pages.OneDragonFlowViewModel", "一条龙和配置组任务结束");
        File.WriteAllText(log, text.ToString(), new UTF8Encoding(false));
        await Console.OpenStandardOutput().WriteAsync("unbound pipe output cannot replace the declared file log\n"u8.ToArray());
        return mode == "bettergi-mail-succeeded" ? 0 : 37;
    }
}
