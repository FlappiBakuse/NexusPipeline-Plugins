using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexusPipeline.AndroidToolFixture;

internal static class EmulatorVendorFixture
{
    internal static async Task<int?> RunAsync(string root, string[] args)
    {
        var path = Path.Combine(root, "fixture-vendor.json");
        if (!File.Exists(path)) return null;
        var input = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        var nonce = input["nonce"]!.GetValue<string>();
        if (args.SequenceEqual(new[] { "list2" }) && File.Exists(Path.Combine(root, "fixture-enumeration-delay")))
        {
            using var process = Process.GetCurrentProcess();
            File.WriteAllBytes(Path.Combine(root, "fixture-enumeration-wait.json"), JsonSerializer.SerializeToUtf8Bytes(new
                { processId = Environment.ProcessId, createdAt = process.StartTime.ToUniversalTime(), nonce }));
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }
        if (args.SequenceEqual(new[] { "--fixture-vm", nonce })) return await WaitAsync(root, nonce);
        var devicePath = Path.Combine(root, "fixture-device.json");
        if (args.SequenceEqual(new[] { "list2" }))
        {
            var current = ReadDevice(devicePath).AsObject();
            if (!current["online"]!.GetValue<bool>()) Console.WriteLine("0,Controlled VM,0,0,0,-1,-1,1280,720,240");
            else if (current["bootPolls"] is JsonValue pending && pending.GetValue<int>() > 0)
            {
                current["bootPolls"] = pending.GetValue<int>() - 1;
                WriteDevice(devicePath, current);
                Console.WriteLine("0,Controlled VM,0,0,2,123,-1,1280,720,240");
            }
            else Console.WriteLine("0,Controlled VM,0,0,1,123,456,1280,720,240");
            return 0;
        }
        var launch = args.SequenceEqual(new[] { "launch", "--index", "0" });
        var quit = args.SequenceEqual(new[] { "quit", "--index", "0" });
        if (!launch && !quit) return null;
        var device = ReadDevice(devicePath)!.AsObject(); device["online"] = launch;
        WriteDevice(devicePath, device);
        if (!launch) return 0;
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--fixture-vm"); start.ArgumentList.Add(nonce);
        using var child = Process.Start(start) ?? throw new IOException("fixture_vm_start_failed");
        var wait = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(root, "fixture-vm.json")) && wait.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
        if (!File.Exists(Path.Combine(root, "fixture-vm.json"))) throw new IOException("fixture_vm_start_unconfirmed");
        return 0;
    }

    private static JsonNode ReadDevice(string path)
    {
        // The device command atomically replaces this file while the owned VM polls it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonNode.Parse(stream)!;
    }

    private static void WriteDevice(string path, JsonObject device)
    {
        File.WriteAllBytes(path + ".vendor", JsonSerializer.SerializeToUtf8Bytes(device));
        File.Move(path + ".vendor", path, true);
    }

    private static async Task<int> WaitAsync(string root, string nonce)
    {
        using var process = Process.GetCurrentProcess();
        File.WriteAllBytes(Path.Combine(root, "fixture-vm.json"), JsonSerializer.SerializeToUtf8Bytes(new
        { processId = Environment.ProcessId, createdAt = process.StartTime.ToUniversalTime(), nonce }));
        while (!File.Exists(Path.Combine(root, "fixture-vm-stop")))
        {
            try
            {
                var device = ReadDevice(Path.Combine(root, "fixture-device.json"))!;
                if (!device["online"]!.GetValue<bool>()) return 0;
            }
            catch (IOException) { }
            await Task.Delay(20);
        }
        return 0;
    }
}

internal static partial class FixtureExtensions
{
    static partial void Dispatch(string[] args, ref Task<int?>? result) =>
        result = EmulatorVendorFixture.RunAsync(AppContext.BaseDirectory, args);
}
