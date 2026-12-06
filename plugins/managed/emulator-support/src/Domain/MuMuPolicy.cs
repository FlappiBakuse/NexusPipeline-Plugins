using System.Globalization;
using System.Text.Json;

namespace NexusPipeline.Extensions.EmulatorSupport;

internal static class MuMuPolicy
{
    internal static EmulatorEnumeration Parse(EmulatorInstallation installation, string output)
    {
        using var document = JsonDocument.Parse(output.TrimStart('\ufeff'), new() { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new EmulatorFailure("mumu_list_invalid");
        var configurations = installation.Configurations.ToDictionary(value => value.RelativePath, StringComparer.OrdinalIgnoreCase);
        var rows = new List<EmulatorInstance>();
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            var row = entry.Value;
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("index", out var indexValue) ||
                !Integer(indexValue, out var index) || index < 0 || index.ToString(CultureInfo.InvariantCulture) != entry.Name ||
                !row.TryGetProperty("name", out var nameValue) || nameValue.ValueKind != JsonValueKind.String ||
                nameValue.GetString() is not { Length: > 0 and <= 512 } name ||
                !row.TryGetProperty("android_version", out var versionValue) || versionValue.ValueKind != JsonValueKind.String ||
                !Version.TryParse(versionValue.GetString(), out var android)) throw new EmulatorFailure("mumu_list_invalid");

            var directory = DirectoryName(android.ToString(), index);
            var config = configurations.GetValueOrDefault(directory + "/configs/vm_config.json");
            var running = Running(row);
            var port = running == true ? LivePort(row) : running == false && config is not null ? Port(config.Bytes) : null;
            rows.Add(new(entry.Name, name, android.ToString(), index, null, port.HasValue ? [port.Value] : [],
                config is null ? [] : [config.Id]) { IsRunning = running });
        }
        return EmulatorText.Result(rows, "mumu_list_ambiguous");
    }

    internal static string DirectoryName(string android, int index) =>
        $"vms/MuMuPlayer-{android}-{index.ToString(CultureInfo.InvariantCulture)}";

    internal static EmulatorCommand Control(EmulatorTarget target, bool launch) => new(target.Installation.Control.Id,
        ["control", "-v", target.Instance.Index?.ToString(CultureInfo.InvariantCulture) ?? throw new EmulatorFailure("mumu_selector_invalid"),
            launch ? "launch" : "shutdown"]);

    private static bool? Running(JsonElement row)
    {
        if (!row.TryGetProperty("is_android_started", out var android) ||
            !row.TryGetProperty("is_process_started", out var process) ||
            android.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            process.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        return android.GetBoolean() || process.GetBoolean();
    }

    private static int? LivePort(JsonElement row) =>
        row.TryGetProperty("adb_host_ip", out var host) && host.ValueKind == JsonValueKind.String &&
        host.GetString() == "127.0.0.1" && row.TryGetProperty("adb_port", out var value) &&
        Integer(value, out var port) && port is > 0 and <= 65535 ? port : null;

    private static int? Port(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 32 });
        var value = document.RootElement;
        foreach (var key in new[] { "vm", "nat", "port_forward", "adb", "host_port" })
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var next)) return null;
            value = next;
        }
        if (!Integer(value, out var port) || port is < 0 or > 65535) throw new EmulatorFailure("mumu_adb_mapping_invalid");
        return port == 0 ? null : port;
    }

    private static bool Integer(JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number) ||
            value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
