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
        run("bluestacks-selects-each-guest-by-its-own-config-and-port", () => {
            var host = new Inventory();
            host.Items[EmulatorVendors.BlueStacks] = [Install(EmulatorVendors.BlueStacks, "blue", [
                Config("bst.instance.Pie64.status.adb_port=6610"), Config("bst.instance.Other.adb_port=6611", "Other/Other.conf", "other")])];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            var rows = result.Sources.Single().Enumeration.Instances;
            Assert(rows.Count == 2);
            var provider = new EmulatorProvider();
            foreach (var row in rows)
            {
                var selected = provider.Select(result.Sources, row.TargetId!, null, true);
                Assert(selected.Endpoint == "127.0.0.1:" + row.CandidatePorts.Single() &&
                    selected.Instance.ConfigIds.Count == 1 && provider.Describe(selected).Locations.Count == 1);
            }
        });
        run("mumu-nx-uses-live-port-for-running-guest-and-config-for-stopped-guest", () =>
        {
            var installation = Install(EmulatorVendors.Mumu, "nx", [
                Config("""{"vm":{"nat":{"port_forward":{"adb":{"host_port":16384}}}}}""",
                    "vms/MuMuPlayer-15.0-0/configs/vm_config.json", "first"),
                Config("""{"vm":{"nat":{"port_forward":{"adb":{"host_port":17316}}}}}""",
                    "vms/MuMuPlayer-15.0-61/configs/vm_config.json", "second")]);
            var enumeration = MuMuPolicy.Parse(installation, """
                {"0":{"index":"0","name":"Main","android_version":"15.0","is_android_started":false,"is_process_started":false},
                 "61":{"index":"61","name":"Second","android_version":"15.0","is_android_started":true,"is_process_started":true,
                 "adb_host_ip":"127.0.0.1","adb_port":18123}}
                """);
            Assert(enumeration.Instances[0].IsRunning == false && enumeration.Instances[0].CandidatePorts.SequenceEqual([16384]));
            var running = enumeration.Instances[1];
            Assert(running.IsRunning == true && running.CandidatePorts.SequenceEqual([18123]));
            var id = EmulatorSelection.Identity(installation, running);
            Reject(() => EmulatorSelection.Select([(installation, enumeration)], id, "127.0.0.1:17316", true), "emulator_endpoint_mismatch");
            var unmapped = MuMuPolicy.Parse(installation, """
                {"61":{"index":"61","name":"Second","android_version":"15.0","is_android_started":false,"is_process_started":true}}
                """);
            Assert(unmapped.Instances.Single().CandidatePorts.Count == 0);
        });
        run("mumu-nx-discovers-stopped-configured-and-pending-ports", () => {
            var host = new Inventory();
            host.Items[EmulatorVendors.Mumu] = [Install(EmulatorVendors.Mumu, "nx", [
                Config("""{"vm":{"nat":{"port_forward":{"adb":{"host_port":"16384"}}}}}""",
                    "vms/MuMuPlayer-15.0-0/configs/vm_config.json")])];
            var result = new EmulatorDiscovery(host).DiscoverAsync(true, default).GetAwaiter().GetResult();
            var command = host.Commands.Single().Command;
            Assert(command.Arguments.SequenceEqual(new[] { "info", "-v", "all" }));
            var rows = result.Sources.Single().Enumeration.Instances;
            Assert(rows.Count == 2 && rows[0].IsRunning == false && rows[1].CandidatePorts.Count == 0);
            var provider = new EmulatorProvider();
            var target = provider.Select(result.Sources, rows[0].TargetId!, null, true);
            var description = provider.Describe(target);
            Assert(target.Endpoint == "127.0.0.1:16384" && description.Locations.Single().RelativePath == "vms/MuMuPlayer-15.0-0");
            Assert(description.Launch!.Arguments.SequenceEqual(new[] { "control", "-v", "0", "launch" }));
            Reject(() => provider.Select(result.Sources, rows[1].TargetId!, null, true), "emulator_adb_mapping_missing");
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
            Assert(result.State == "unavailable" && result.Diagnostics.Count == 3 && result.Diagnostics.All(item => item.Code == "emulator_vendor_not_installed"));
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
            if (installation.Vendor == EmulatorVendors.Mumu)
                output = """{"0":{"index":0,"name":"Main","android_version":"15.0","is_android_started":false,"is_process_started":false},"61":{"index":61,"name":"Second","android_version":"15.0","is_android_started":false,"is_process_started":false}}""";
            return ValueTask.FromResult(new EmulatorCommandResult(State == "timeout" ? "timeout" : "completed", State == "exit" ? 1 : 0, output, "", "host-action"));
        }
    }
}
