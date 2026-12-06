using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using NexusPipeline.Extensions.EmulatorSupport;

var cases = new List<object>();
var failed = false;
void Run(string name, Action test)
{
    try { test(); cases.Add(new { name, status = "PASS" }); }
    catch (Exception error) { failed = true; cases.Add(new { name, status = "FAIL", error = error.ToString() }); }
}
ParserCases.Run(Run);
SelectionCases.Run(Run);
TargetDescriptionCases.Run(Run);
SessionCases.Run(Run);
DiscoveryCases.Run(Run);
await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases, new JsonSerializerOptions { WriteIndented = true }));
return cases.Count > 0 && !failed ? 0 : 1;

internal static class Fixtures
{
    internal static void Assert(bool value) { if (!value) throw new InvalidOperationException("assertion_failed"); }
    internal static void Reject(Action action, string? code = null)
    {
        try { action(); } catch (EmulatorFailure error) when (code is null || error.Code == code) { return; }
        throw new InvalidOperationException("rejection_expected_" + code);
    }
    internal static EmulatorConfig Config(string content, string path = "Pie64.conf", string id = "config")
    { var bytes = Encoding.UTF8.GetBytes(content); return new(id, path, "physical:" + id, Convert.ToHexStringLower(SHA256.HashData(bytes)), 1, bytes); }
    internal static EmulatorInstallation Install(string vendor, string id = "installation", EmulatorConfig[]? configs = null)
    {
        var names = vendor switch
        {
            EmulatorVendors.LdPlayer => ("ldconsole.exe", "adb.exe"),
            EmulatorVendors.Mumu => ("nx_main\\MuMuManager.exe", "nx_main\\adb.exe"),
            _ => ("HD-Player.exe", "HD-Adb.exe")
        };
        var root = "C:\\Tools\\" + id; var sha = new string('a', 64);
        return new(id, vendor, root, "physical:" + id, new(id + ":control", root + "\\" + names.Item1, id + ":image", sha, 1),
            new(id + ":adb", root + "\\" + names.Item2, id + ":adb-image", sha, 1), configs ?? []);
    }
    internal static EmulatorTarget Target(string vendor)
    {
        var install = Install(vendor); var row = new EmulatorInstance(vendor == EmulatorVendors.LdPlayer ? "0" : "Pie64",
            "same display", null, vendor == EmulatorVendors.LdPlayer ? 0 : null, 1234, [5555], []);
        return EmulatorSelection.Select([(install, new("enumerated", [row]))], EmulatorSelection.Identity(install, row), "127.0.0.1:5555", true);
    }
    internal static EmulatorProcess Process(EmulatorTarget target) => new("host-process", target.Installation.Id, 1234,
        target.Installation.Control.PhysicalId, target.Installation.Control.Sha256, new(2026, 10, 25, 0, 0, 0, TimeSpan.Zero),
        target.Installation.Vendor == EmulatorVendors.BlueStacks ? ["--instance", target.Instance.Identity] : []);
}
