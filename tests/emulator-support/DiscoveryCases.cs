using NexusPipeline.Extensions.EmulatorSupport;
using static Fixtures;

internal static class DiscoveryCases
{
    internal static void Run(Action<string, Action> run)
    {
        run("discovery-collects-all-vendors-and-every-installation-without-first-match", () => {
            var host = new Inventory(); host.Items[EmulatorVendors.LdPlayer] = [Install(EmulatorVendors.LdPlayer, "ld-one"), Install(EmulatorVendors.LdPlayer, "ld-two")];
            host.Items[EmulatorVendors.BlueStacks] = [Install(EmulatorVendors.BlueStacks, "blue", [Config("bst.instance.Pie64.status.adb_port=6610")])];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            Assert(result.State == "discovered" && result.Sources.Select(source => source.Installation.Id).Order().SequenceEqual(new[] { "blue", "ld-one", "ld-two" }));
            Assert(host.Commands.Count == 2 && host.Commands.All(item => item.Vendor == EmulatorVendors.LdPlayer && item.Command.Arguments.SequenceEqual(new[] { "list2" })));
        });
        run("discovery-never-offers-android-to-pc-only-script", () => {
            var host = new Inventory(); var result = new EmulatorDiscovery(host).DiscoverAsync(false, default).GetAwaiter().GetResult(); Assert(result.State == "notApplicable" && host.Calls == 0);
        });
        run("ldplayer-enumerates-only-the-documented-console", () => {
            var main = Install(EmulatorVendors.LdPlayer);
            var alternate = main with { Id = "alias", Control = main.Control with
                { Id = "alias:control", Path = main.RootPath + "\\dnconsole.exe", PhysicalId = "alias:image" } };
            var host = new Inventory(); host.Items[EmulatorVendors.LdPlayer] = [alternate, main];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            Assert(host.Commands.Count == 1 && result.Sources.Single().Installation == main);
            Assert(EmulatorLayouts.All[0].ControlPaths.SequenceEqual(new[] { "ldconsole.exe" }));
            var row = result.Sources.Single().Enumeration.Instances.Single();
            Assert(new EmulatorProvider().Select(result.Sources, row.TargetId!, "127.0.0.1:5555", true).Installation == main);
            Reject(() => new EmulatorProvider().Select(result.Sources, row.TargetId!, "127.0.0.1:5554", true), "emulator_endpoint_mismatch");
        });
        run("bluestacks-never-publishes-multiple-guest-targets", () => {
            var host = new Inventory();
            host.Items[EmulatorVendors.BlueStacks] = [Install(EmulatorVendors.BlueStacks, "blue", [
                Config("bst.instance.Pie64.status.adb_port=6610"), Config("bst.instance.Other.status.adb_port=6611", "Other.conf", "other")])];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            Assert(result.Sources.Count == 0 && result.Diagnostics.Any(item => item.Code == "bluestacks_instance_ambiguous"));
        });
        foreach (var state in new[] { "empty", "exit", "timeout", "malformed" })
            run("discovery-cli-result-is-observable/" + state, () => {
                var host = new Inventory { State = state }; host.Items[EmulatorVendors.LdPlayer] = [Install(EmulatorVendors.LdPlayer)];
                var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
                var expected = state switch { "empty" => "emulator_instance_list_empty", "exit" => "emulator_enumeration_exit", "timeout" => "emulator_enumeration_timeout", _ => "ldplayer_list_invalid" };
                Assert(result.State == "unavailable" && result.Diagnostics.Any(item => item.Code == expected));
            });
        run("one-vendor-failure-does-not-hide-another-discovered-vendor", () => {
            var host = new Inventory { State = "exit" }; host.Items[EmulatorVendors.LdPlayer] = [Install(EmulatorVendors.LdPlayer)];
            host.Items[EmulatorVendors.BlueStacks] = [Install(EmulatorVendors.BlueStacks, "blue", [Config("bst.instance.Pie64.status.adb_port=6610")])];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            Assert(result.Sources.Single().Installation.Vendor == EmulatorVendors.BlueStacks && result.Diagnostics.Any(item => item.Code == "emulator_enumeration_exit"));
        });
        run("missing-vendors-stay-distinct-from-installed-but-unready", () => {
            var result = new EmulatorDiscovery(new Inventory()).DiscoverAsync(true, default).GetAwaiter().GetResult();
            Assert(result.State == "unavailable" && result.Diagnostics.Count == 2 && result.Diagnostics.All(item => item.Code == "emulator_vendor_not_installed"));
        });
    }
    private sealed class Inventory : IEmulatorInventory
    {
        internal readonly Dictionary<string, EmulatorInstallation[]> Items = [];
        internal readonly List<(string Vendor, EmulatorCommand Command)> Commands = [];
        internal string State = "completed";
        internal int Calls;
        public ValueTask<IReadOnlyList<EmulatorInstallation>> DiscoverAsync(EmulatorLayout layout, CancellationToken cancellationToken)
        { Calls++; return ValueTask.FromResult<IReadOnlyList<EmulatorInstallation>>(Items.GetValueOrDefault(layout.Vendor) ?? []); }
        public ValueTask<EmulatorCommandResult> EnumerateAsync(EmulatorInstallation installation, EmulatorCommand command, CancellationToken cancellationToken)
        {
            Commands.Add((installation.Vendor, command)); var output = State switch { "empty" => "", "malformed" => "ERROR not an instance list", _ => "0,same name,0,0,1,123,456,1280,720,240" };
            return ValueTask.FromResult(new EmulatorCommandResult(State == "timeout" ? "timeout" : "completed", State == "exit" ? 1 : 0, output, "", "host-action"));
        }
    }
}
