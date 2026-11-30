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

        var statusKey = "bst.instance." + id + ".status.adb_port";
        int? port = null;
        foreach (var line in EmulatorText.Lines(EmulatorText.Decode(configuration.Bytes.Span)))
        {
            if (line.StartsWith('#') || line.StartsWith(';')) continue;
            var equals = line.IndexOf('=');
            if (equals < 1) throw new EmulatorFailure("bluestacks_config_line_invalid");
            if (!line.AsSpan(0, equals).Trim().SequenceEqual(statusKey)) continue;
            var value = line[(equals + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is not (0 or >= 6610 and <= 6619))
                throw new EmulatorFailure("bluestacks_adb_mapping_invalid");
            if (port.HasValue) throw new EmulatorFailure("bluestacks_mapping_duplicate");
            port = parsed;
        }
        if (port is null) return new("empty", []);
        return new("enumerated", [new(id, id, null, null, null, port is > 0 ? [port.Value] : [], [configuration.Id])]);
    }
}
