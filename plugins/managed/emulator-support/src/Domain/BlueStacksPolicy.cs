using System.Globalization;

namespace NexusPipeline.Extensions.EmulatorSupport;

internal static class BlueStacksPolicy
{
    internal static EmulatorEnumeration Parse(EmulatorConfig configuration)
    {
        configuration.Validate();
        var name = configuration.RelativePath.Replace('\\', '/').Split('/')[^1];
        if (!name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)) throw new EmulatorFailure("bluestacks_instance_invalid");
        var id = name[..^5];
        if (id.Length is < 1 or > 128 || id.Contains("..", StringComparison.Ordinal) || id[^1] == '.' ||
            !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.'))
            throw new EmulatorFailure("bluestacks_instance_invalid");

        var prefix = "bst.instance." + id + ".";
        var ports = new Dictionary<string, int>(StringComparer.Ordinal);
        var enabled = true;
        foreach (var line in EmulatorText.Lines(EmulatorText.Decode(configuration.Bytes.Span)))
        {
            if (line.StartsWith('#') || line.StartsWith(';')) continue;
            var equals = line.IndexOf('=');
            if (equals < 1) throw new EmulatorFailure("bluestacks_config_line_invalid");
            var key = line[..equals].Trim();
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var value = line[(equals + 1)..].Trim().Trim('"');
            var field = key[prefix.Length..];
            if (field == "enable_adb_access") enabled = value == "1";
            if (field is not ("status.adb_port" or "adb_port")) continue;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 0 or > 65535)
                throw new EmulatorFailure("bluestacks_adb_mapping_invalid");
            if (!ports.TryAdd(field, port)) throw new EmulatorFailure("bluestacks_mapping_duplicate");
        }
        var mapped = ports.GetValueOrDefault("status.adb_port");
        if (mapped == 0) mapped = ports.GetValueOrDefault("adb_port");
        return new("enumerated", [new(id, id, null, null, null, enabled && mapped > 0 ? [mapped] : [], [configuration.Id])]);
    }
}

internal static class LdPlayerPolicy
{
    internal static EmulatorEnumeration Parse(string output)
    {
        var rows = new List<EmulatorInstance>();
        foreach (var line in EmulatorText.Lines(output))
        {
            var fields = line.Split(',').Select(item => item.Trim()).ToArray();
            if (fields.Length < 7 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index is < 0 or > 29990)
                throw new EmulatorFailure("ldplayer_list_invalid");
            // The Android status in a seven-column row occupies the same position as width in a ten-column row.
            var hasDimensions = fields.Length >= 10 && PositiveInteger(fields[^3], 2) &&
                PositiveInteger(fields[^2], 1) && PositiveInteger(fields[^1], 1);
            var tail = hasDimensions ? 8 : 5;
            var state = fields[^(tail - 2)];
            var starting = hasDimensions && state == "2";
            if (!long.TryParse(fields[^tail], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !long.TryParse(fields[^(tail - 1)], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !starting && state is not ("0" or "1") ||
                !int.TryParse(fields[^(tail - 3)], NumberStyles.Integer, CultureInfo.InvariantCulture, out var process) || process < -1 ||
                !int.TryParse(fields[^(tail - 4)], NumberStyles.Integer, CultureInfo.InvariantCulture, out var worker) || worker < -1)
                throw new EmulatorFailure("ldplayer_list_invalid");
            var name = string.Join(',', fields[1..^tail]).Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512) throw new EmulatorFailure("ldplayer_list_invalid");
            int? pid = process > 0 && !starting ? process : null;
            rows.Add(new(index.ToString(CultureInfo.InvariantCulture), name, null, index, pid, [5555 + index * 2], []) { IsRunning = state != "0" });
        }
        return EmulatorText.Result(rows, "ldplayer_list_ambiguous");
    }
    private static bool PositiveInteger(string value, int minimum) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= minimum;
    internal static EmulatorCommand List(EmulatorInstallation installation) => new(installation.Control.Id, ["list2"]);
    internal static EmulatorCommand Control(EmulatorTarget target, bool launch) => new(target.Installation.Control.Id,
        [launch ? "launch" : "quit", "--index", target.Instance.Index?.ToString(CultureInfo.InvariantCulture) ?? throw new EmulatorFailure("ldplayer_selector_invalid")]);
}
