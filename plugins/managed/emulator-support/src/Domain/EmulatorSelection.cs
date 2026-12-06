using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace NexusPipeline.Extensions.EmulatorSupport;

internal static class EmulatorSelection
{
    internal static string Identity(EmulatorInstallation installation, EmulatorInstance instance) => Hash(new {
        format = "nexus.emulator.instance", version = 1, Vendor = EmulatorVendors.EvidenceCode(installation.Vendor), installation.RootPhysicalId, installation.Id,
        instance.Identity, instance.Index, instance.ControlName });
    internal static EmulatorTarget Select(IReadOnlyList<(EmulatorInstallation Installation, EmulatorEnumeration Enumeration)> sources,
        string selectedId, string? endpoint, bool supportsAndroid)
    {
        if (!supportsAndroid) throw new EmulatorFailure("emulator_script_android_unsupported");
        if (sources.Count > 128 || sources.Select(source => source.Installation.Id).Distinct(StringComparer.Ordinal).Count() != sources.Count)
            throw new EmulatorFailure("emulator_installations_ambiguous");
        var matches = new List<(EmulatorInstallation Installation, EmulatorInstance Instance)>();
        foreach (var source in sources)
        {
            source.Installation.Validate();
            foreach (var instance in source.Enumeration.Instances)
                if (Identity(source.Installation, instance) == selectedId) matches.Add((source.Installation, instance));
        }
        if (matches.Count != 1) throw new EmulatorFailure(matches.Count == 0 ? "emulator_instance_deleted" : "emulator_instance_ambiguous");
        var chosen = matches[0];
        if (chosen.Installation.Adb is null) throw new EmulatorFailure("emulator_bundled_adb_missing");
        if (chosen.Instance.CandidatePorts.Count == 0) throw new EmulatorFailure("emulator_adb_mapping_missing");
        if (endpoint is null && chosen.Instance.CandidatePorts.Count != 1) throw new EmulatorFailure("emulator_endpoint_ambiguous");
        endpoint = EmulatorPaths.Endpoint(endpoint ?? "127.0.0.1:" + chosen.Instance.CandidatePorts[0].ToString(CultureInfo.InvariantCulture));
        var port = EmulatorPaths.Port(endpoint);
        if (!chosen.Instance.CandidatePorts.Contains(port)) throw new EmulatorFailure("emulator_endpoint_mismatch");
        if (sources.SelectMany(source => source.Enumeration.Instances.Select(instance => (source.Installation, Instance: instance)))
            .Count(row => row.Instance.CandidatePorts.Contains(port)) != 1) throw new EmulatorFailure("emulator_endpoint_ambiguous");
        var proof = Fingerprint(chosen.Installation, chosen.Instance, endpoint);
        return new(selectedId, chosen.Installation, chosen.Instance, endpoint, proof);
    }
    internal static string Fingerprint(EmulatorInstallation installation, EmulatorInstance instance, string endpoint)
    {
        installation.Validate();
        return Hash(new { format = "nexus.emulator.target", version = 1, installation.Id, Vendor = EmulatorVendors.EvidenceCode(installation.Vendor), installation.RootPath, installation.RootPhysicalId,
            installation.Control, installation.Adb, Configurations = installation.Configurations.OrderBy(config => config.Id, StringComparer.Ordinal)
                .Select(config => new { config.Id, config.RelativePath, config.PhysicalId, config.Sha256, config.Revision }),
            instance.Identity, instance.ControlName, instance.Index, CandidatePorts = instance.CandidatePorts.Order(), ConfigIds = instance.ConfigIds.Order(StringComparer.Ordinal), Endpoint = EmulatorPaths.Endpoint(endpoint) });
    }
    internal static void Verify(EmulatorTarget target, EmulatorInstallation current, EmulatorInstance instance)
    {
        if (target.Id != Identity(current, instance) || target.Fingerprint != Fingerprint(current, instance, target.Endpoint))
            throw new EmulatorFailure("emulator_target_changed");
    }
    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}

internal static class EmulatorVendors
{
    // Captured installation identities include this spelling; saved selections use lowercase.
    internal const string LdPlayer = "LdPlayer";
    internal const string Mumu = "MuMu";
    internal const string BlueStacks = "BlueStacks";
    internal static readonly string[] All = [LdPlayer, Mumu, BlueStacks];
    internal static int EvidenceCode(string vendor) => vendor switch
    {
        LdPlayer => 0, Mumu => 1, BlueStacks => 2,
        _ => throw new EmulatorFailure("emulator_installation_identity_invalid")
    };
}

internal static class EmulatorLayouts
{
    internal static readonly IReadOnlyList<EmulatorLayout> All = [
        new(EmulatorVendors.LdPlayer, "雷电模拟器 14", ["ldplayer", "leidian"],
            ["ldconsole.exe"],
            ["adb.exe"], [], [], ["dnplayer.exe", "LdVBoxHeadless.exe"]) { EnumerationArguments = ["list2"] },
        new(EmulatorVendors.Mumu, "MuMu", ["mumu", "网易模拟器"],
            ["nx_main/MuMuManager.exe"], ["nx_main/adb.exe"], ["vms"], [], ["MuMuNxDevice.exe", "MuMuNxVMMHeadless.exe", "NemuHeadless.exe"])
        {
            ControlParentDirectories = ["nx_main"], EnumerationArguments = ["info", "-v", "all"],
            InstanceConfigurationPath = "configs/vm_config.json"
        },
        new(EmulatorVendors.BlueStacks, "BlueStacks Desktop 16", ["BlueStacks_polar"], ["HD-Player.exe"],
            ["HD-Adb.exe"], [], [], ["HD-Player.exe"])
    ];
}

internal static class EmulatorPaths
{
    internal static bool Absolute(string path) => path.Length is > 3 and <= 32767 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        path[2] is '\\' or '/' && !path.Any(char.IsControl) && !path[2..].Contains(':') && Relative(path[3..]);
    internal static bool Relative(string path) => path.Length > 0 && !path.Any(char.IsControl) && !path.Contains(':') &&
        path.Replace('\\', '/').Split('/').All(segment => segment.Length > 0 && segment is not "." and not ".." &&
            segment[^1] is not ' ' and not '.' && !segment.Any(character => "<>\"|?*".Contains(character)));
    internal static string Name(string path) => path.Replace('\\', '/').Split('/')[^1].ToLowerInvariant();
    internal static bool Within(string root, string path) => path.Replace('\\', '/').StartsWith(root.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
    internal static string Endpoint(string endpoint)
    {
        var split = endpoint.LastIndexOf(':'); if (split < 1) throw new EmulatorFailure("emulator_endpoint_invalid");
        var host = endpoint[..split];
        if (host is not ("127.0.0.1" or "localhost" or "[::1]") || !int.TryParse(endpoint[(split + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new EmulatorFailure("emulator_endpoint_invalid");
        return (host == "localhost" ? "127.0.0.1" : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
    }
    internal static int Port(string endpoint) => int.Parse(Endpoint(endpoint).Split(':')[^1], CultureInfo.InvariantCulture);
    internal static bool Selector(string value) => value.Length is > 0 and <= 128 && value.All(character => char.IsLetterOrDigit(character) || character is ' ' or '_' or '-' or '.');
}

internal static class EmulatorTargetPolicy
{
    internal static EmulatorTargetDescription Describe(EmulatorTarget target)
    {
        var installation = target.Installation;
        var instance = target.Instance;
        if (installation.Vendor == EmulatorVendors.LdPlayer && instance.Index is >= 0)
            return new([new(null, "vms/leidian" + instance.Index.Value)], LdPlayerPolicy.Control(target, true), LdPlayerPolicy.Control(target, false));
        if (installation.Vendor == EmulatorVendors.Mumu && instance.Index is >= 0 && Version.TryParse(instance.ControlName, out var android))
            return new([new(null, MuMuPolicy.DirectoryName(android.ToString(), instance.Index.Value))],
                MuMuPolicy.Control(target, true), MuMuPolicy.Control(target, false));
        if (installation.Vendor == EmulatorVendors.BlueStacks && EmulatorPaths.Selector(instance.Identity))
        {
            var locations = installation.Configurations.Where(config => instance.ConfigIds.Contains(config.Id))
                .Select(config => new EmulatorInstanceLocation(config.Id, config.RelativePath.StartsWith(instance.Identity + "/", StringComparison.OrdinalIgnoreCase) ? "." : instance.Identity)).ToArray();
            return new(locations, null, null);
        }
        throw new EmulatorException("emulator_target_source_unbound");
    }
}

internal static class EmulatorText
{
    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (bytes.StartsWith(new byte[] { 0xff, 0xfe })) return new System.Text.UnicodeEncoding(false, false, true).GetString(bytes[2..]);
            if (bytes.StartsWith(new byte[] { 0xfe, 0xff })) return new System.Text.UnicodeEncoding(true, false, true).GetString(bytes[2..]);
            return new System.Text.UTF8Encoding(false, true).GetString(bytes);
        }
        catch (System.Text.DecoderFallbackException) { throw new EmulatorFailure("emulator_config_encoding_invalid"); }
    }
    internal static string[] Lines(string text)
    {
        if (text.Length > 1048576 || text.Contains('\0')) throw new EmulatorFailure("emulator_output_invalid");
        var lines = text.Split('\n').Select(line => line.Trim().TrimStart('\ufeff')).Where(line => line.Length > 0).ToArray();
        if (lines.Length > 4096 || lines.Any(line => line.Length > 8192 || line.Any(character => char.IsControl(character) && character != '\t')))
            throw new EmulatorFailure("emulator_output_invalid");
        return lines;
    }
    internal static EmulatorEnumeration Result(List<EmulatorInstance> rows, string code)
    {
        if (rows.Select(row => row.Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Count)
            throw new EmulatorFailure(code);
        return new(rows.Count == 0 ? "empty" : "enumerated", rows.ToArray());
    }
}

internal sealed class EmulatorFailure(string code) : EmulatorException(code) { }

internal static class EmulatorValidation
{
    internal static void Validate(this EmulatorTool tool)
    {
        if (string.IsNullOrWhiteSpace(tool.Id) || string.IsNullOrWhiteSpace(tool.PhysicalId) || tool.Revision < 1 ||
            !EmulatorPaths.Absolute(tool.Path) || tool.Sha256.Length != 64 || tool.Sha256.Any(character => !char.IsAsciiHexDigitLower(character)))
            throw new EmulatorFailure("emulator_tool_identity_invalid");
    }
    internal static void Validate(this EmulatorConfig config)
    {
        if (string.IsNullOrEmpty(config.Id) || string.IsNullOrEmpty(config.PhysicalId) || config.Revision < 1 || !EmulatorPaths.Relative(config.RelativePath) ||
            config.Bytes.Length > 2097152 || config.Sha256 != Convert.ToHexStringLower(SHA256.HashData(config.Bytes.Span)))
            throw new EmulatorFailure("emulator_config_identity_invalid");
    }
    internal static void Validate(this EmulatorInstallation installation)
    {
        if (!EmulatorVendors.All.Contains(installation.Vendor) || string.IsNullOrWhiteSpace(installation.Id) || !EmulatorPaths.Absolute(installation.RootPath) || string.IsNullOrWhiteSpace(installation.RootPhysicalId) ||
            installation.Configurations.Count > 4096 || installation.Configurations.Select(config => config.Id).Distinct(StringComparer.Ordinal).Count() != installation.Configurations.Count)
            throw new EmulatorFailure("emulator_installation_identity_invalid");
        if (installation.Configurations.Sum(config => (long)config.Bytes.Length) > 33554432 ||
            installation.Configurations.Select(config => config.RelativePath.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() != installation.Configurations.Count ||
            installation.Configurations.Select(config => config.PhysicalId).Distinct(StringComparer.Ordinal).Count() != installation.Configurations.Count)
            throw new EmulatorFailure("emulator_config_set_invalid");
        installation.Control.Validate(); installation.Adb?.Validate(); foreach (var config in installation.Configurations) config.Validate();
        var control = EmulatorPaths.Name(installation.Control.Path); var adb = installation.Adb is null ? null : EmulatorPaths.Name(installation.Adb.Path);
        var valid = installation.Vendor switch {
            EmulatorVendors.LdPlayer => control == "ldconsole.exe" && (adb is null or "adb.exe"),
            EmulatorVendors.Mumu => control == "mumumanager.exe" && (adb is null or "adb.exe"),
            EmulatorVendors.BlueStacks => control == "hd-player.exe" && (adb is null or "hd-adb.exe"), _ => false };
        if (!valid || !EmulatorPaths.Within(installation.RootPath, installation.Control.Path) || installation.Adb is not null && !EmulatorPaths.Within(installation.RootPath, installation.Adb.Path))
            throw new EmulatorFailure("emulator_tool_location_invalid");
    }
}
